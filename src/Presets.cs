using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MCPLauncher
{
    /// <summary>
    /// Result of regenerating a project's .cursor\mcp.json.
    /// </summary>
    public class GenerateResult
    {
        public bool Changed;
        public string BackupPath = "";
        public string Error = "";
        public List<string> Warnings = new List<string>();
    }

    /// <summary>
    /// Catalog + presets logic: import of existing mcp.json files, building the server
    /// list of a preset and generating mcp.json. Header values (API keys) are copied
    /// between files as they are and are never shown or logged.
    /// </summary>
    public static class PresetService
    {
        public const string FullPresetName = "Полный";
        public const string NoKdPresetName = "Без КД2";

        // Names of the shared stack servers by port (see Show-McpStatus in McpStack.ps1).
        // Used only by the one-time import of an existing mcp.json.
        private static string SharedName(int port)
        {
            switch (port)
            {
                case 8002: return "SyntaxCheck";
                case 8003: return "Help/Docs";
                case 8004: return "Templates";
                case 8007: return "CodeChecker";
                case 8008: return "SSL/BSP";
                case 8009: return "KD20";
                case 8020: return "QA";
            }
            return null;
        }

        public static string GetMcpJsonPath(ProjectConfig project)
        {
            return Path.Combine(project.ProjectFolder, ".cursor", "mcp.json");
        }

        /// <summary>
        /// Server ids for a new project's default «Полный» preset: local Docker and 1C:EDT
        /// only. External catalog entries that share the same static mcp.json BaseKey as a
        /// local server are skipped so Generate() cannot replace localhost with a remote server
        /// (or the other way around). The user can still tick remotes in the editor.
        /// </summary>
        public static List<string> BuildInitialPresetServerIds(ServerCatalog catalog)
        {
            List<string> ids = new List<string>();
            if (catalog == null || catalog.Servers == null)
                return ids;

            Dictionary<string, bool> usedStaticKeys =
                new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

            // Pass 1: local Docker + EDT (prefer these over remotes with the same BaseKey)
            foreach (CatalogServer s in catalog.Servers)
            {
                if (s == null || String.IsNullOrEmpty(s.Id))
                    continue;
                string mode = ServerKinds.LaunchModeOf(s.Kind);
                if (mode != ServerKinds.ModeLocalDocker && mode != ServerKinds.ModeEdt)
                    continue;
                string sk = StaticMcpKey(s);
                if (sk != null && usedStaticKeys.ContainsKey(sk))
                    continue;
                ids.Add(s.Id);
                if (sk != null)
                    usedStaticKeys[sk] = true;
            }
            return ids;
        }

        /// <summary>
        /// mcp.json key without {placeholders}; null if the key is a template (no clash check).
        /// </summary>
        private static string StaticMcpKey(CatalogServer s)
        {
            string k = String.IsNullOrEmpty(s.BaseKey) ? (s.Id ?? "") : s.BaseKey;
            k = k.Trim();
            if (k.Length == 0)
                return null;
            if (k.IndexOf('{') >= 0)
                return null;
            return k;
        }

        // Local store of full server entries (with headers) for servers that a preset
        // removed from mcp.json, so that they can be restored later. Lives next to
        // mcp.json and is added to .git\info\exclude.
        public static string GetStorePath(ProjectConfig project)
        {
            return Path.Combine(project.ProjectFolder, ".cursor", "mcp.launcher-store.json");
        }

        /// <summary>
        /// Ordered entries of mcpServers from a mcp.json file (empty if missing/broken).
        /// </summary>
        public static List<KeyValuePair<string, Dictionary<string, object>>> ReadEntries(string path, out Dictionary<string, object> root)
        {
            List<KeyValuePair<string, Dictionary<string, object>>> list = new List<KeyValuePair<string, Dictionary<string, object>>>();
            root = null;
            if (!File.Exists(path))
                return list;
            root = JsonText.ParseObject(File.ReadAllText(path, Encoding.UTF8));
            if (root == null)
                return list;
            object servers;
            if (!root.TryGetValue("mcpServers", out servers))
                return list;
            IDictionary dict = servers as IDictionary;
            if (dict == null)
                return list;
            foreach (DictionaryEntry e in dict)
            {
                Dictionary<string, object> entry = JsonText.DeepCopy(e.Value) as Dictionary<string, object>;
                if (entry != null)
                    list.Add(new KeyValuePair<string, Dictionary<string, object>>(Convert.ToString(e.Key), entry));
            }
            return list;
        }

        /// <summary>
        /// Common suffix of keys ("-projecta"): text after the last '-' used by most keys.
        /// </summary>
        public static string DetectSuffix(List<string> keys)
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string k in keys)
            {
                int idx = k.LastIndexOf('-');
                if (idx <= 0 || idx == k.Length - 1)
                    continue;
                string suf = k.Substring(idx + 1);
                int c;
                counts.TryGetValue(suf, out c);
                counts[suf] = c + 1;
            }
            string best = "";
            int bestCount = 0;
            foreach (KeyValuePair<string, int> kv in counts)
            {
                if (kv.Value > bestCount) { best = kv.Key; bestCount = kv.Value; }
            }
            if (bestCount >= 2 && bestCount * 2 >= keys.Count)
                return best;
            return "";
        }

        public static string StripSuffix(string key, string suffix)
        {
            if (!String.IsNullOrEmpty(suffix) && key.Length > suffix.Length + 1 &&
                key.EndsWith("-" + suffix, StringComparison.OrdinalIgnoreCase))
                return key.Substring(0, key.Length - suffix.Length - 1);
            return key;
        }

        /// <summary>
        /// True if the project still has to be imported (no presets yet).
        /// </summary>
        public static bool NeedsImport(ProjectConfig project)
        {
            return project.Presets == null || project.Presets.Count == 0;
        }

        /// <summary>
        /// Imports a project's current mcp.json into the catalog and creates the presets
        /// «Полный» and «Без КД2». Returns false if there is nothing to import.
        /// </summary>
        public static bool ImportProject(ProjectConfig project, ServerCatalog catalog, List<string> log)
        {
            project.Normalize();
            string path = GetMcpJsonPath(project);
            Dictionary<string, object> root;
            List<KeyValuePair<string, Dictionary<string, object>>> entries;
            try
            {
                entries = ReadEntries(path, out root);
            }
            catch (Exception ex)
            {
                log.Add(project.Name + ": не удалось прочитать mcp.json (" + ex.Message + ")");
                return false;
            }
            if (entries.Count == 0)
                return false;

            if (project.Parameters.Count == 0)
                ProjectEnv.FillParametersFromConfigEnv(project);
            ProjectEnv env = ProjectEnv.Load(project);
            List<string> keys = new List<string>();
            foreach (KeyValuePair<string, Dictionary<string, object>> e in entries)
                keys.Add(e.Key);
            string suffix = DetectSuffix(keys);
            if (suffix.Length == 0)
            {
                string slug;
                env.Values.TryGetValue("PROJECT_SLUG", out slug);
                suffix = String.IsNullOrEmpty(slug) ? project.Name.ToLowerInvariant() : slug;
            }

            int codePort = env.GetInt("CODE_METADATA_PORT");
            int graphPort = env.GetInt("GRAPH_PORT");
            int edtPort = env.GetInt("EDT_MCP_PORT");

            PresetConfig full = new PresetConfig();
            full.Name = FullPresetName;

            foreach (KeyValuePair<string, Dictionary<string, object>> e in entries)
            {
                string key = e.Key;
                string baseKey = StripSuffix(key, suffix);
                object urlObj;
                string url = e.Value.TryGetValue("url", out urlObj) ? (urlObj as string ?? "") : "";

                CatalogServer probe = new CatalogServer();
                probe.BaseKey = baseKey;
                probe.Name = baseKey;
                bool local = UrlHelper.IsLocal(url);
                int port = UrlHelper.GetPort(url);
                string pathPart = url.Length > 0 ? UrlHelper.GetPathAndQuery(url) : "";

                if (url.Length == 0)
                {
                    probe.Kind = ServerKinds.Other;   // stdio / command server: entry copied as is
                    probe.UrlTemplate = "";
                }
                else if (local && SharedName(port) != null)
                {
                    probe.Kind = ServerKinds.SharedDocker;
                    probe.UrlTemplate = "http://localhost:" + port + pathPart;
                    probe.Name = SharedName(port);
                }
                else if (local && (port == codePort || port == 8000))
                {
                    probe.Kind = ServerKinds.ProjectDocker;
                    probe.UrlTemplate = "http://localhost:{CODE_METADATA_PORT}" + pathPart;
                }
                else if (local && (port == graphPort || port == 8006))
                {
                    probe.Kind = ServerKinds.ProjectDocker;
                    probe.UrlTemplate = "http://localhost:{GRAPH_PORT}" + pathPart;
                }
                else if (local && (port == edtPort || baseKey.IndexOf("EDT", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                   (port >= 8765 && port <= 8799)))
                {
                    probe.Kind = ServerKinds.Edt;
                    probe.UrlTemplate = "http://localhost:{EDT_MCP_PORT}" + pathPart;
                }
                else if (!local)
                {
                    probe.Kind = ServerKinds.Remote;
                    probe.UrlTemplate = url;
                    try { probe.Name = baseKey + " (" + new Uri(url).Host + ")"; }
                    catch (Exception) { }
                }
                else
                {
                    probe.Kind = ServerKinds.Other;
                    probe.UrlTemplate = url;
                }

                probe.NormalizeKind();   // fills «Многопроектный стек» once (migration of the import)
                CatalogServer entry = catalog.FindByDedupeKey(probe.DedupeKey);
                if (entry == null)
                {
                    entry = probe;
                    string wanted = baseKey;
                    if (probe.Kind == ServerKinds.Remote)
                        wanted = baseKey + "-remote";
                    entry.Id = catalog.MakeUniqueId(wanted);
                    catalog.Servers.Add(entry);
                    log.Add("Справочник: добавлен сервер «" + entry.Name + "» (" + ServerKinds.ToRussian(entry.Kind) + ")");
                }

                project.ServerKeys[entry.Id] = key;
                project.UrlOverrides.Remove(entry.Id);
                if (entry.Kind == ServerKinds.SharedDocker || entry.Kind == ServerKinds.Other)
                {
                    string resolved = env.Resolve(entry.UrlTemplate);
                    if (url.Length > 0 && !String.Equals(resolved, url, StringComparison.Ordinal))
                        project.UrlOverrides[entry.Id] = url;
                }
                if (!full.ServerIds.Contains(entry.Id))
                    full.ServerIds.Add(entry.Id);
            }

            project.Presets.Clear();
            project.Presets.Add(full);

            PresetConfig noKd = new PresetConfig();
            noKd.Name = NoKdPresetName;
            bool hasKd = false;
            foreach (string id in full.ServerIds)
            {
                CatalogServer s = catalog.Find(id);
                if (s != null && s.IsKd)
                    hasKd = true;
                else
                    noKd.ServerIds.Add(id);
            }
            if (hasKd)
                project.Presets.Add(noKd);

            project.ActivePreset = FullPresetName;
            // Placeholders from the new presets (incl. NEO4J_* for Graph, PROJECT_KEY): add
            // missing parameters only; values from config.env / the table stay as they are.
            ProjectEnv.EnsureParametersFromPresets(project, SettingsManager.Current.Projects, catalog);
            log.Add(project.Name + ": импортировано серверов: " + full.ServerIds.Count + (hasKd ? ", пресеты «Полный» и «Без КД2»" : ", пресет «Полный»"));
            return true;
        }

        public static string GetKey(ProjectConfig project, CatalogServer server)
        {
            string baseKey = String.IsNullOrEmpty(server.BaseKey) ? server.Id : server.BaseKey;
            // Key template with {PARAM}: filled from the project parameters / config.env / PROJECT.
            // The template always wins over a key kept from the original mcp.json (ServerKeys),
            // so a changed parameter takes effect at once.
            if (baseKey.IndexOf('{') >= 0 && baseKey.IndexOf('}') > baseKey.IndexOf('{'))
                return ProjectEnv.Load(project).Resolve(baseKey);
            // No template: keep the key imported from the original mcp.json, if there is one
            string key;
            if (project.ServerKeys.TryGetValue(server.Id, out key) && !String.IsNullOrEmpty(key))
                return key;
            // Otherwise the key is used exactly as written in the catalog (no automatic suffix)
            return baseKey;
        }

        public static string GetUrl(ProjectConfig project, CatalogServer server, ProjectEnv env)
        {
            string url;
            if (project.UrlOverrides.TryGetValue(server.Id, out url) && !String.IsNullOrEmpty(url))
                return url;
            return env.Resolve(server.UrlTemplate);
        }

        /// <summary>
        /// Server list (for status display) of the project's selected preset.
        /// Reads headers from mcp.json for each server so that status checks
        /// include the same HTTP headers as the client uses. Falls back to
        /// catalog headers if mcp.json doesn't have them (same source Generate() uses).
        /// </summary>
        public static List<McpServerInfo> BuildServers(ProjectConfig project, ServerCatalog catalog)
        {
            List<McpServerInfo> list = new List<McpServerInfo>();
            PresetConfig preset = project.GetActivePreset();
            if (preset == null)
                return list;
            ProjectEnv env = ProjectEnv.Load(project);

            foreach (string id in preset.ServerIds)
            {
                CatalogServer cs = catalog.Find(id);
                if (cs == null)
                    continue;
                McpServerInfo s = new McpServerInfo();
                s.CatalogId = cs.Id;
                s.Name = GetKey(project, cs);
                s.DisplayName = cs.Name;
                s.Url = GetUrl(project, cs, env);
                s.IsLocal = UrlHelper.IsLocal(s.Url);
                s.Port = UrlHelper.GetPort(s.Url);
                if (String.IsNullOrEmpty(cs.UrlTemplate))
                {
                    s.IsStdio = true;
                    s.Status = McpServerStatus.Stdio;
                }
                McpConfigReader.ClassifyByKind(s, cs.Kind, cs.IsMultiProject);

                // Read headers from mcp.json, with fallback to catalog headers.
                // Resolves ${env:NAME} and {PARAM} placeholders.
                // Sets HasConfiguredHeaders, HeadersIncomplete, MissingEnvVars, HeaderWarning.
                McpConfigReader.LoadHeadersForServer(s, project.ProjectFolder, s.Name, cs, env);

                list.Add(s);
            }
            return list;
        }

        private static string NormUrl(object url)
        {
            string u = url as string;
            return (u ?? "").Trim().TrimEnd('/').ToLowerInvariant();
        }

        private static bool HasHeaders(Dictionary<string, object> e)
        {
            object h;
            return e != null && e.TryGetValue("headers", out h) && h != null;
        }

        private static string HostOf(object url)
        {
            try { return new Uri(((url as string) ?? "").Trim()).Host.ToLowerInvariant(); }
            catch { return ""; }
        }

        /// <summary>
        /// Key of an entry (mcp.json first, then the launcher store) whose headers this server
        /// should get: its previous key (project.ServerKeys), the same url, or (mcp.json only)
        /// the same remote host. how: short reason for the log.
        /// </summary>
        private static string FindHeadersDonor(ProjectConfig project, CatalogServer cs, string url, string key,
            Dictionary<string, Dictionary<string, object>> current,
            Dictionary<string, Dictionary<string, object>> store, out string how)
        {
            how = "";
            Dictionary<string, Dictionary<string, object>>[] maps = new Dictionary<string, Dictionary<string, object>>[] { current, store };

            string oldKey;
            if (project.ServerKeys.TryGetValue(cs.Id, out oldKey) && !String.IsNullOrEmpty(oldKey) && oldKey != key)
            {
                foreach (Dictionary<string, Dictionary<string, object>> map in maps)
                {
                    Dictionary<string, object> e;
                    if (map.TryGetValue(oldKey, out e) && HasHeaders(e))
                    {
                        how = "прежний ключ сервера";
                        return oldKey;
                    }
                }
            }

            string want = NormUrl(url);
            if (want.Length == 0)
                return null;
            foreach (Dictionary<string, Dictionary<string, object>> map in maps)
            {
                foreach (KeyValuePair<string, Dictionary<string, object>> kv in map)
                {
                    if (kv.Key == key || !HasHeaders(kv.Value))
                        continue;
                    object u;
                    if (kv.Value.TryGetValue("url", out u) && NormUrl(u) == want)
                    {
                        how = "тот же адрес";
                        return kv.Key;
                    }
                }
            }

            // Remote servers only: another entry of this mcp.json on the same host
            if (!UrlHelper.IsLocal(url))
            {
                string host = HostOf(url);
                if (host.Length > 0)
                {
                    foreach (KeyValuePair<string, Dictionary<string, object>> kv in current)
                    {
                        if (kv.Key == key || !HasHeaders(kv.Value))
                            continue;
                        object u;
                        if (kv.Value.TryGetValue("url", out u) && HostOf(u) == host)
                        {
                            how = "тот же хост " + host;
                            return kv.Key;
                        }
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Regenerates .cursor\mcp.json from the selected preset. Writes only if the
        /// content really changes (Grok Build asks to re-enable servers after every change).
        /// Keeps keys, headers and all other fields of existing entries.
        /// </summary>
        public static GenerateResult Generate(ProjectConfig project, ServerCatalog catalog)
        {
            GenerateResult result = new GenerateResult();
            PresetConfig preset = project.GetActivePreset();
            if (preset == null)
            {
                result.Error = "у проекта нет пресетов";
                return result;
            }

            string path = GetMcpJsonPath(project);
            string storePath = GetStorePath(project);
            try
            {
                Dictionary<string, object> root;
                List<KeyValuePair<string, Dictionary<string, object>>> existing = ReadEntries(path, out root);
                if (root == null)
                    root = new Dictionary<string, object>();

                // Store: remember every full entry ever seen (keeps headers of removed servers)
                Dictionary<string, object> storeRoot;
                List<KeyValuePair<string, Dictionary<string, object>>> stored = ReadEntries(storePath, out storeRoot);
                Dictionary<string, Dictionary<string, object>> store = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, Dictionary<string, object>> e in stored)
                    store[e.Key] = e.Value;
                Dictionary<string, Dictionary<string, object>> current = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, Dictionary<string, object>> e in existing)
                {
                    current[e.Key] = e.Value;
                    store[e.Key] = (Dictionary<string, object>)JsonText.DeepCopy(e.Value);
                }

                ProjectEnv env = ProjectEnv.Load(project);
                Dictionary<string, object> servers = new Dictionary<string, object>();
                foreach (string id in preset.ServerIds)
                {
                    CatalogServer cs = catalog.Find(id);
                    if (cs == null)
                    {
                        result.Warnings.Add("сервер «" + id + "» не найден в справочнике, пропущен");
                        continue;
                    }
                    string key = GetKey(project, cs);
                    if (!project.ServerKeys.ContainsKey(cs.Id))
                        project.ServerKeys[cs.Id] = key;

                    Dictionary<string, object> entry;
                    Dictionary<string, object> found;
                    if (current.TryGetValue(key, out found))
                        entry = (Dictionary<string, object>)JsonText.DeepCopy(found);
                    else if (store.TryGetValue(key, out found))
                        entry = (Dictionary<string, object>)JsonText.DeepCopy(found);
                    else
                    {
                        entry = new Dictionary<string, object>();
                        if (!String.IsNullOrEmpty(cs.UrlTemplate))
                            entry["type"] = "http";
                    }

                    if (!String.IsNullOrEmpty(cs.UrlTemplate))
                    {
                        string url = GetUrl(project, cs, env);
                        if (url.IndexOf('{') >= 0)
                            result.Warnings.Add("«" + key + "»: в адресе не подставлено значение (" + url + ")");
                        entry["url"] = url;

                        // Headers. Values are never logged.
                        // 1) «Заголовки» of the catalog entry win;
                        // 2) otherwise the entry's own headers stay; if it has none (the key
                        //    changed, e.g. by a {PROJECT_KEY} template), they are carried over from
                        //    the server's previous key, then from an entry with the same address,
                        //    then from another entry of this mcp.json on the same host.
                        if (cs.Headers != null && cs.Headers.Count > 0)
                        {
                            Dictionary<string, object> h = new Dictionary<string, object>();
                            foreach (KeyValuePair<string, string> kv in cs.Headers)
                                h[kv.Key] = env.Resolve(kv.Value ?? "");
                            entry["headers"] = h;
                        }
                        else if (!entry.ContainsKey("headers") || entry["headers"] == null)
                        {
                            string how;
                            string donor = FindHeadersDonor(project, cs, url, key, current, store, out how);
                            if (donor != null)
                            {
                                Dictionary<string, object> d;
                                if (!current.TryGetValue(donor, out d))
                                    d = store[donor];
                                entry["headers"] = JsonText.DeepCopy(d["headers"]);
                                result.Warnings.Add("«" + key + "»: заголовки (headers) взяты из «" + donor + "» (" + how + ")");
                            }
                        }
                    }
                    else if (entry.Count == 0)
                    {
                        result.Warnings.Add("«" + key + "»: нет адреса и сохранённой настройки, пропущен");
                        continue;
                    }
                    servers[key] = entry;
                }

                // Same top-level fields as before, only mcpServers replaced (order kept)
                Dictionary<string, object> newRoot = new Dictionary<string, object>();
                bool placed = false;
                foreach (KeyValuePair<string, object> kv in root)
                {
                    if (kv.Key == "mcpServers") { newRoot["mcpServers"] = servers; placed = true; }
                    else newRoot[kv.Key] = kv.Value;
                }
                if (!placed)
                    newRoot["mcpServers"] = servers;

                // Save the store (only if it changed), and keep it out of git
                Dictionary<string, object> storeOut = new Dictionary<string, object>();
                Dictionary<string, object> storeServers = new Dictionary<string, object>();
                foreach (KeyValuePair<string, Dictionary<string, object>> kv in store)
                    storeServers[kv.Key] = kv.Value;
                storeOut["mcpServers"] = storeServers;
                JsonText.WriteFileIfChanged(storePath, JsonText.Serialize(storeOut), false);
                GitExclude.Ensure(project.ProjectFolder, storePath);

                // Compare canonical forms: formatting differences alone never cause a write
                string newText = JsonText.Serialize(newRoot);
                if (File.Exists(path))
                {
                    Dictionary<string, object> oldRoot = JsonText.ParseObject(File.ReadAllText(path, Encoding.UTF8));
                    if (JsonText.Serialize(oldRoot) == newText)
                        return result;
                }

                // No backup copy: mcp.json is rewritten without creating mcp.json.bak-* files
                string written = JsonText.WriteFileIfChanged(path, newText, false);
                result.Changed = written != null;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }
            return result;
        }

        /// <summary>
        /// Safe URL refresh after the user changed project parameters in the editor.
        /// Updates only <c>url</c> of existing mcp.json entries for servers that appear in
        /// the project's presets, and only when a changed parameter is used in that server's
        /// UrlTemplate. Never adds/removes servers, never changes headers, never switches
        /// local↔remote, never overwrites a URL that does not match the template resolved
        /// with the baseline (pre-edit) parameters (manual / UrlOverrides).
        /// No-op when <paramref name="changedParamNames"/> is null/empty or mcp.json is missing.
        /// </summary>
        public static GenerateResult UpdateUrlsOnly(
            ProjectConfig project,
            ServerCatalog catalog,
            Dictionary<string, string> baselineParams,
            HashSet<string> changedParamNames)
        {
            GenerateResult result = new GenerateResult();
            if (project == null || catalog == null)
                return result;
            if (changedParamNames == null || changedParamNames.Count == 0)
                return result;
            string path = GetMcpJsonPath(project);
            if (!File.Exists(path))
                return result;
            try
            {
                Dictionary<string, object> root;
                List<KeyValuePair<string, Dictionary<string, object>>> existing = ReadEntries(path, out root);
                if (root == null || existing.Count == 0)
                    return result;

                Dictionary<string, Dictionary<string, object>> current =
                    new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, Dictionary<string, object>> e in existing)
                    current[e.Key] = e.Value;

                // Only servers the project actually uses (any preset)
                Dictionary<string, bool> usedIds =
                    new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                if (project.Presets != null)
                {
                    foreach (PresetConfig preset in project.Presets)
                    {
                        if (preset == null || preset.ServerIds == null)
                            continue;
                        foreach (string id in preset.ServerIds)
                        {
                            if (!String.IsNullOrEmpty(id))
                                usedIds[id] = true;
                        }
                    }
                }
                if (usedIds.Count == 0)
                    return result;

                ProjectConfig baselineProject = CloneWithParams(project, baselineParams);
                ProjectEnv oldEnv = ProjectEnv.Load(baselineProject);
                ProjectEnv newEnv = ProjectEnv.Load(project);
                bool any = false;

                foreach (string id in usedIds.Keys)
                {
                    CatalogServer cs = catalog.Find(id);
                    if (cs == null || String.IsNullOrEmpty(cs.UrlTemplate))
                        continue;
                    if (!TemplateUsesChangedParam(cs.UrlTemplate, changedParamNames) &&
                        !TemplateUsesChangedParam(cs.BaseKey, changedParamNames))
                        continue;

                    string key = FindExistingMcpKey(project, cs, current);
                    if (key == null)
                        continue;

                    Dictionary<string, object> entry = current[key];
                    if (entry == null)
                        continue;

                    object oldObj;
                    string oldUrl = "";
                    if (entry.TryGetValue("url", out oldObj) && oldObj != null)
                        oldUrl = Convert.ToString(oldObj) ?? "";

                    string expectedOld = GetUrl(baselineProject, cs, oldEnv);
                    // Manual address or UrlOverride / different catalog variant — leave alone
                    if (!String.Equals(oldUrl, expectedOld, StringComparison.Ordinal))
                        continue;

                    string newUrl = GetUrl(project, cs, newEnv);
                    if (String.IsNullOrEmpty(newUrl) || newUrl.IndexOf('{') >= 0)
                        continue;
                    if (String.Equals(oldUrl, newUrl, StringComparison.Ordinal))
                        continue;
                    // Never flip localhost ↔ a remote server (headers would go to the wrong host)
                    if (UrlHelper.IsLocal(oldUrl) != UrlHelper.IsLocal(newUrl))
                        continue;

                    entry["url"] = newUrl;
                    any = true;
                }

                if (!any)
                    return result;

                Dictionary<string, object> servers = new Dictionary<string, object>();
                foreach (KeyValuePair<string, Dictionary<string, object>> e in existing)
                    servers[e.Key] = e.Value;

                Dictionary<string, object> newRoot = new Dictionary<string, object>();
                bool placed = false;
                foreach (KeyValuePair<string, object> kv in root)
                {
                    if (kv.Key == "mcpServers") { newRoot["mcpServers"] = servers; placed = true; }
                    else newRoot[kv.Key] = kv.Value;
                }
                if (!placed)
                    newRoot["mcpServers"] = servers;

                string newText = JsonText.Serialize(newRoot);
                string written = JsonText.WriteFileIfChanged(path, newText, false);
                result.Changed = written != null;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }
            return result;
        }

        private static bool TemplateUsesChangedParam(string template, HashSet<string> changed)
        {
            if (String.IsNullOrEmpty(template) || changed == null || changed.Count == 0)
                return false;
            foreach (string name in changed)
            {
                if (String.IsNullOrEmpty(name))
                    continue;
                if (template.IndexOf("{" + name + "}", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static string FindExistingMcpKey(
            ProjectConfig project, CatalogServer cs, Dictionary<string, Dictionary<string, object>> current)
        {
            string mapped;
            if (project.ServerKeys != null && project.ServerKeys.TryGetValue(cs.Id, out mapped) &&
                !String.IsNullOrEmpty(mapped) && current.ContainsKey(mapped))
                return mapped;
            string resolved = GetKey(project, cs);
            if (current.ContainsKey(resolved))
                return resolved;
            if (!String.IsNullOrEmpty(cs.BaseKey) && current.ContainsKey(cs.BaseKey))
                return cs.BaseKey;
            return null;
        }

        private static ProjectConfig CloneWithParams(
            ProjectConfig project, Dictionary<string, string> paramValues)
        {
            ProjectConfig c = project.Clone();
            c.Parameters = new List<ProjectParameter>();
            if (paramValues != null)
            {
                foreach (KeyValuePair<string, string> kv in paramValues)
                    c.Parameters.Add(new ProjectParameter(kv.Key, kv.Value));
            }
            return c;
        }
    }

    /// <summary>
    /// Adds a file to .git\info\exclude of the repository that contains it
    /// (local ignore list, no tracked files are changed).
    /// </summary>
    public static class GitExclude
    {
        public static void Ensure(string startFolder, string filePath)
        {
            try
            {
                string dir = Path.GetFullPath(startFolder);
                while (!String.IsNullOrEmpty(dir))
                {
                    string git = Path.Combine(dir, ".git");
                    if (Directory.Exists(git))
                    {
                        string rel = Path.GetFullPath(filePath).Substring(dir.Length).TrimStart('\\', '/').Replace('\\', '/');
                        string info = Path.Combine(git, "info");
                        if (!Directory.Exists(info))
                            Directory.CreateDirectory(info);
                        string exclude = Path.Combine(info, "exclude");
                        string text = File.Exists(exclude) ? File.ReadAllText(exclude) : "";
                        string line = "/" + rel;
                        foreach (string l in text.Split('\n'))
                        {
                            if (l.Trim() == line)
                                return;
                        }
                        string add = (text.Length > 0 && !text.EndsWith("\n") ? "\n" : "") +
                                     "# MCP Launcher: local store of mcp.json entries (may contain API keys)\n" + line + "\n";
                        File.AppendAllText(exclude, add);
                        return;
                    }
                    if (File.Exists(git))
                        return; // worktree / submodule: leave it alone
                    DirectoryInfo parent = Directory.GetParent(dir);
                    dir = parent == null ? null : parent.FullName;
                }
            }
            catch (Exception) { }
        }
    }
}

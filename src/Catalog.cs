using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace MCPLauncher
{
    /// <summary>
    /// Kind of a catalog server (stored as text in MCPLauncher.catalog.json).
    /// The user sees only the launch mode («Локальный Docker», «1C:EDT», «Внешний»);
    /// for local docker the kind also remembers which docker stack starts the server:
    /// SharedDocker = multi-project container (used by many projects, never stopped by a project),
    /// ProjectDocker = the project's own container (started and stopped with the project).
    /// The stack is chosen by the «Многопроектный стек» flag of the catalog server
    /// (CatalogServer.IsMultiProject); the kind is derived from it. Port ranges and URL
    /// placeholders are used only once, to fill the flag of old catalog entries.
    /// </summary>
    public static class ServerKinds
    {
        public const string SharedDocker = "SharedDocker";   // local docker, multi-project stack (IsMultiProject)
        public const string ProjectDocker = "ProjectDocker"; // local docker, project stack (own ports from project parameters)
        public const string Edt = "Edt";                     // EDT MCP inside 1C:EDT
        public const string Remote = "Remote";               // external HTTP server (not managed)
        public const string Other = "Other";                 // anything else (not managed)

        public static readonly string[] All = new string[] { SharedDocker, ProjectDocker, Edt, Remote, Other };

        // Launch modes (what the user chooses in the catalog)
        public const string ModeLocalDocker = "LocalDocker";
        public const string ModeEdt = "Edt";
        public const string ModeExternal = "External";

        public static readonly string[] LaunchModes = new string[] { ModeLocalDocker, ModeEdt, ModeExternal };

        public static bool IsKnown(string kind)
        {
            return Array.IndexOf(All, kind) >= 0;
        }

        public static string LaunchModeOf(string kind)
        {
            switch (kind)
            {
                case SharedDocker:
                case ProjectDocker:
                    return ModeLocalDocker;
                case Edt:
                    return ModeEdt;
                default:
                    return ModeExternal;
            }
        }

        public static string LaunchModeToRussian(string mode)
        {
            switch (mode)
            {
                case ModeLocalDocker: return "Локальный Docker";
                case ModeEdt: return "1C:EDT";
                default: return "Внешний";
            }
        }

        public static string LaunchModeFromRussian(string text)
        {
            foreach (string m in LaunchModes)
            {
                if (LaunchModeToRussian(m) == text)
                    return m;
            }
            return ModeExternal;
        }

        /// <summary>
        /// Launch mode text for a kind, e.g. «Локальный Docker».
        /// </summary>
        public static string LaunchModeText(string kind)
        {
            return LaunchModeToRussian(LaunchModeOf(kind));
        }

        /// <summary>
        /// Kept for old call sites: the same as LaunchModeText.
        /// </summary>
        public static string ToRussian(string kind)
        {
            return LaunchModeText(kind);
        }

        /// <summary>
        /// Sort order of the first column «Способ запуска»:
        /// Локальный Docker, 1C:EDT, Внешний.
        /// </summary>
        public static int SortOrder(string kind)
        {
            switch (LaunchModeOf(kind))
            {
                case ModeLocalDocker: return 0;
                case ModeEdt: return 1;
                default: return 2;
            }
        }

        /// <summary>
        /// MIGRATION ONLY (old catalogs without the «Многопроектный стек» flag):
        /// ports of the project's own docker stack: 8000/8006 and 8100-8499.
        /// </summary>
        public static bool IsProjectDockerPort(int port)
        {
            return port == 8000 || port == 8006 || (port >= 8100 && port <= 8499);
        }

        /// <summary>
        /// MIGRATION ONLY: ports of the multi-project docker stack (mcp-shared): 8002-8020.
        /// </summary>
        public static bool IsMultiProjectDockerPort(int port)
        {
            return port >= 8002 && port <= 8020 && port != 8006;
        }

        public static bool IsEdtPort(int port)
        {
            return port >= 8765 && port <= 8769;
        }

        /// <summary>
        /// Templates with per-project placeholders belong to the project's own stack.
        /// </summary>
        public static bool HasAnyPlaceholder(string template)
        {
            return Regex.IsMatch(template ?? "", @"\{[A-Za-z0-9_]+\}");
        }

        private static bool HasProjectPlaceholder(string template)
        {
            string t = (template ?? "").ToUpperInvariant();
            return t.Contains("{CODE_METADATA_PORT}") || t.Contains("{GRAPH_PORT}") ||
                   t.Contains("{NEO4J_HTTP_PORT}") || t.Contains("{NEO4J_BOLT_PORT}");
        }

        private static string NoPlaceholders(string template)
        {
            // {EDT_MCP_PORT} -> 8765 etc., only to read host and port
            string t = template ?? "";
            t = Regex.Replace(t, @"\{EDT_MCP_PORT\}", "8765", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"\{CODE_METADATA_PORT\}", "8000", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"\{GRAPH_PORT\}", "8006", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"\{[A-Za-z0-9_]+\}", "1", RegexOptions.IgnoreCase);
            return t;
        }

        /// <summary>
        /// Kind for a launch mode chosen by the user. For local docker the stack comes from
        /// the «Многопроектный стек» flag: multi-project stack or the project's own stack.
        /// </summary>
        public static string KindFromLaunchMode(string mode, bool isMultiProject)
        {
            if (mode == ModeEdt)
                return Edt;
            if (mode == ModeLocalDocker)
                return isMultiProject ? SharedDocker : ProjectDocker;
            return Remote;
        }

        /// <summary>
        /// MIGRATION ONLY: kind of a catalog entry that has a launch mode but no valid kind.
        /// </summary>
        public static string KindFromLaunchModeLegacy(string mode, string urlTemplate)
        {
            if (mode == ModeLocalDocker)
            {
                if (HasProjectPlaceholder(urlTemplate))
                    return ProjectDocker;
                int port = UrlHelper.GetPort(NoPlaceholders(urlTemplate));
                return IsProjectDockerPort(port) ? ProjectDocker : SharedDocker;
            }
            return KindFromLaunchMode(mode, false);
        }

        /// <summary>
        /// MIGRATION ONLY: value of the «Многопроектный стек» flag for an old catalog entry
        /// that does not have the flag yet.
        /// </summary>
        public static bool GuessMultiProject(string kind, string urlTemplate)
        {
            switch (kind)
            {
                case SharedDocker:
                    return true;
                case ProjectDocker:
                case Edt:
                    return false;
                case Remote:
                    return !HasAnyPlaceholder(urlTemplate);
                default:
                    return false;
            }
        }

        /// <summary>
        /// Kind from the URL and key/name (migration of entries without a valid kind).
        /// </summary>
        public static string InferKind(string urlTemplate, string keyOrName)
        {
            string url = NoPlaceholders(urlTemplate);
            if (String.IsNullOrEmpty(urlTemplate))
                return Other;   // stdio
            if (!UrlHelper.IsLocal(url))
                return Remote;
            if (HasProjectPlaceholder(urlTemplate))
                return ProjectDocker;
            int port = UrlHelper.GetPort(url);
            string name = (keyOrName ?? "").ToLowerInvariant();
            if (IsEdtPort(port) || name.Contains("edt") || (urlTemplate ?? "").ToUpperInvariant().Contains("{EDT_MCP_PORT}"))
                return Edt;
            if (IsProjectDockerPort(port))
                return ProjectDocker;
            if (IsMultiProjectDockerPort(port))
                return SharedDocker;
            return Other;
        }
    }

    /// <summary>
    /// One unique MCP server in the catalog. Contains no secrets: headers
    /// (API keys) stay in the project's own .cursor\mcp.json.
    /// </summary>
    [Serializable]
    public class CatalogServer
    {
        public string Id { get; set; }          // unique id, e.g. "1c-docs-mcp"
        public string Name { get; set; }        // display name
        public string BaseKey { get; set; }     // key in mcp.json, may contain {PARAM} templates
        public string Kind { get; set; }        // see ServerKinds
        public string UrlTemplate { get; set; } // e.g. http://localhost:{CODE_METADATA_PORT}/mcp
        public string LaunchMode { get; set; }  // LocalDocker / Edt / External (derived from Kind)

        // Local docker only, optional: docker container name(s) of the server, may contain
        // {PARAM} templates (e.g. 1c_code_metadata_mcp__{PROJECT}); several names separated
        // by commas. Empty = the container publishing the server's port is found automatically.
        public string ContainerName { get; set; }

        // Optional HTTP headers written into mcp.json for this server (name -> value).
        // Values may contain {PARAM} templates and Cursor env references such as
        // Bearer ${env:MY_MCP_TOKEN}. Never put real tokens here: the catalog is plain text.
        public Dictionary<string, string> Headers { get; set; }

        // «Многопроектный стек»: the server (docker container) is shared by several projects.
        // Local docker: started by the launcher when needed and never stopped by the
        // project's «Остановить». External: one server for all projects (not per project).
        public bool IsMultiProject { get; set; }

        // True once IsMultiProject is known (read from the catalog file or set by the form).
        // Old catalog files do not have the flag: then it is guessed once (see GuessMultiProject).
        [ScriptIgnore]
        public bool MultiProjectSet;

        public CatalogServer()
        {
            Id = "";
            Name = "";
            BaseKey = "";
            Kind = ServerKinds.Other;
            UrlTemplate = "";
            LaunchMode = "";
            ContainerName = "";
            Headers = new Dictionary<string, string>();
            IsMultiProject = false;
            MultiProjectSet = false;
        }

        /// <summary>
        /// Gives the server a valid kind and launch mode (migration of old catalog files).
        /// Returns true if something was changed.
        /// </summary>
        public bool NormalizeKind()
        {
            string oldKind = Kind;
            string oldMode = LaunchMode;
            bool oldMulti = IsMultiProject;
            bool oldSet = MultiProjectSet;
            if (Id == null) Id = "";
            if (Name == null) Name = "";
            if (BaseKey == null) BaseKey = "";
            if (UrlTemplate == null) UrlTemplate = "";
            if (ContainerName == null) ContainerName = "";
            if (Headers == null) Headers = new Dictionary<string, string>();
            if (!ServerKinds.IsKnown(Kind))
            {
                if (Array.IndexOf(ServerKinds.LaunchModes, LaunchMode) >= 0)
                    Kind = ServerKinds.KindFromLaunchModeLegacy(LaunchMode, UrlTemplate);
                else
                    Kind = ServerKinds.InferKind(UrlTemplate, Id + " " + BaseKey + " " + Name);
            }

            // Migration: old entries have no «Многопроектный стек» flag yet
            if (!MultiProjectSet)
            {
                IsMultiProject = ServerKinds.GuessMultiProject(Kind, UrlTemplate);
                MultiProjectSet = true;
            }

            // The flag decides the docker stack; 1C:EDT is always per project
            string mode = ServerKinds.LaunchModeOf(Kind);
            if (mode == ServerKinds.ModeEdt)
                IsMultiProject = false;
            else if (mode == ServerKinds.ModeLocalDocker)
                Kind = IsMultiProject ? ServerKinds.SharedDocker : ServerKinds.ProjectDocker;
            LaunchMode = ServerKinds.LaunchModeOf(Kind);
            return oldKind != Kind || oldMode != LaunchMode || oldMulti != IsMultiProject || !oldSet;
        }

        public CatalogServer Clone()
        {
            CatalogServer c = new CatalogServer();
            c.Id = Id; c.Name = Name; c.BaseKey = BaseKey; c.Kind = Kind; c.UrlTemplate = UrlTemplate; c.LaunchMode = LaunchMode;
            c.IsMultiProject = IsMultiProject; c.MultiProjectSet = MultiProjectSet;
            c.ContainerName = ContainerName;
            c.Headers = new Dictionary<string, string>(Headers ?? new Dictionary<string, string>());
            return c;
        }

        /// <summary>
        /// Two entries describe the same server if this key is equal.
        /// </summary>
        public string DedupeKey
        {
            get
            {
                string t = (UrlTemplate ?? "").Trim().TrimEnd('/').ToLowerInvariant();
                if (Kind == ServerKinds.SharedDocker)
                    return "shared:" + UrlHelper.GetPort(t.Replace("{", "").Replace("}", ""));
                if (Kind == ServerKinds.Edt)
                    return "edt";
                if (Kind == ServerKinds.Remote || Kind == ServerKinds.Other)
                    return Kind.ToLowerInvariant() + ":" + (t.Length > 0 ? t : (BaseKey ?? "").ToLowerInvariant());
                return Kind.ToLowerInvariant() + ":" + t;
            }
        }

        /// <summary>
        /// KD2 / KD20 rules server (excluded by the «Без КД2» preset).
        /// </summary>
        public bool IsKd
        {
            get
            {
                string all = ((Id ?? "") + " " + (BaseKey ?? "") + " " + (Name ?? "")).ToLowerInvariant();
                if (all.Contains("kd2") || all.Contains("кд2"))
                    return true;
                return false;
            }
        }
    }

    /// <summary>
    /// Server catalog stored in MCPLauncher.catalog.json next to the exe.
    /// </summary>
    [Serializable]
    public class ServerCatalog
    {
        public List<CatalogServer> Servers { get; set; }

        public ServerCatalog()
        {
            Servers = new List<CatalogServer>();
        }

        public CatalogServer Find(string id)
        {
            foreach (CatalogServer s in Servers)
            {
                if (String.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))
                    return s;
            }
            return null;
        }

        public CatalogServer FindByDedupeKey(string key)
        {
            foreach (CatalogServer s in Servers)
            {
                if (s.DedupeKey == key)
                    return s;
            }
            return null;
        }

        public string MakeUniqueId(string wanted)
        {
            string baseId = Regex.Replace((wanted ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9а-яё_.\-]+", "-").Trim('-');
            if (baseId.Length == 0)
                baseId = "server";
            string id = baseId;
            int n = 2;
            while (Find(id) != null)
            {
                id = baseId + "-" + n;
                n++;
            }
            return id;
        }
    }

    public static class CatalogManager
    {
        private static ServerCatalog _current;

        public static string GetCatalogPath()
        {
            string dir = Path.GetDirectoryName(SettingsManager.GetSettingsPath());
            return Path.Combine(dir, "MCPLauncher.catalog.json");
        }

        public static bool Exists
        {
            get { return File.Exists(GetCatalogPath()); }
        }

        public static ServerCatalog Current
        {
            get
            {
                if (_current == null)
                    Load();
                return _current;
            }
        }

        public static void Load()
        {
            _current = null;
            string path = GetCatalogPath();
            if (File.Exists(path))
            {
                try
                {
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    string text = File.ReadAllText(path, Encoding.UTF8);
                    _current = ser.Deserialize<ServerCatalog>(text);
                    MarkKnownMultiProjectFlags(text, _current);
                }
                catch (Exception)
                {
                    // Broken file: keep a copy and start with an empty catalog
                    try { File.Copy(path, path + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); }
                    catch (Exception) { }
                    _current = null;
                }
            }
            if (_current == null)
                _current = new ServerCatalog();
            if (_current.Servers == null)
                _current.Servers = new List<CatalogServer>();
            _current.Servers.RemoveAll(delegate(CatalogServer s) { return s == null; });

            // Migration: every server gets a launch mode (LocalDocker / Edt / External)
            bool migrated = false;
            foreach (CatalogServer s in _current.Servers)
            {
                if (s.NormalizeKind())
                    migrated = true;
            }
            if (migrated && File.Exists(path))
            {
                try
                {
                    JsonText.WriteFileIfChanged(path, JsonText.Serialize(ToPlain(_current)), true);
                }
                catch (Exception) { }
            }
        }

        /// <summary>
        /// Entries whose JSON has "IsMultiProject" keep their value; the others are migrated.
        /// </summary>
        private static void MarkKnownMultiProjectFlags(string json, ServerCatalog catalog)
        {
            if (catalog == null || catalog.Servers == null)
                return;
            try
            {
                Dictionary<string, object> root = JsonText.ParseObject(json);
                object serversObj;
                if (root == null || !root.TryGetValue("Servers", out serversObj))
                    return;
                IList list = serversObj as IList;
                if (list == null)
                    return;
                for (int i = 0; i < list.Count && i < catalog.Servers.Count; i++)
                {
                    IDictionary d = list[i] as IDictionary;
                    if (d != null && d.Contains("IsMultiProject") && catalog.Servers[i] != null)
                        catalog.Servers[i].MultiProjectSet = true;
                }
            }
            catch (Exception) { }
        }

        public static void Save()
        {
            if (_current == null)
                return;
            JsonText.WriteFileIfChanged(GetCatalogPath(), JsonText.Serialize(ToPlain(_current)), false);
        }

        private static object ToPlain(ServerCatalog c)
        {
            List<object> list = new List<object>();
            foreach (CatalogServer s in c.Servers)
            {
                s.NormalizeKind();
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["Id"] = s.Id;
                d["Name"] = s.Name;
                d["BaseKey"] = s.BaseKey;
                d["LaunchMode"] = s.LaunchMode;
                d["Kind"] = s.Kind;
                d["UrlTemplate"] = s.UrlTemplate;
                d["IsMultiProject"] = s.IsMultiProject;
                // Written only when set, so existing catalog files stay unchanged
                if (!String.IsNullOrEmpty(s.ContainerName) && s.LaunchMode == ServerKinds.ModeLocalDocker)
                    d["ContainerName"] = s.ContainerName;
                if (s.Headers != null && s.Headers.Count > 0 && !String.IsNullOrEmpty(s.UrlTemplate))
                {
                    Dictionary<string, object> h = new Dictionary<string, object>();
                    foreach (KeyValuePair<string, string> kv in s.Headers)
                        h[kv.Key] = kv.Value ?? "";
                    d["Headers"] = h;
                }
                list.Add(d);
            }
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["Servers"] = list;
            return root;
        }
    }

    public static class UrlHelper
    {
        public static int GetPort(string url)
        {
            if (String.IsNullOrEmpty(url))
                return 0;
            Match m = Regex.Match(url, @"^[a-zA-Z]+://[^/:]+:(\d+)");
            if (m.Success)
                return Int32.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            try { return new Uri(url).Port; }
            catch { return 0; }
        }

        public static bool IsLocal(string url)
        {
            if (String.IsNullOrEmpty(url))
                return false;
            try
            {
                string host = new Uri(url).Host.ToLowerInvariant();
                return host == "localhost" || host == "127.0.0.1" || host == "::1" || host == "[::1]";
            }
            catch
            {
                return false;
            }
        }

        public static string GetPathAndQuery(string url)
        {
            try { return new Uri(url).PathAndQuery; }
            catch { return "/mcp"; }
        }
    }

    /// <summary>
    /// Values of the {NAME} placeholders of one project. Order of lookup:
    /// 1) the «Параметры» table of the project (case-insensitive),
    /// 2) stack\projects\&lt;name&gt;\config.env (safe keys only: *_PORT, PATH_*, PROJECT_SLUG,
    ///    CODE_METADATA_*; never LICENSE_KEY / tokens / passwords),
    /// 3) defaults of the stack (see Get-McpProjectPorts in McpStack.ps1) and {PROJECT}.
    /// </summary>
    public class ProjectEnv
    {
        public Dictionary<string, string> Values;      // config.env
        public Dictionary<string, string> Overrides;   // project parameters
        private string _projectFallback = "";

        public static readonly string[] PortNames = new string[]
        {
            "CODE_METADATA_PORT", "GRAPH_PORT", "EDT_MCP_PORT", "NEO4J_HTTP_PORT", "NEO4J_BOLT_PORT"
        };

        public ProjectEnv()
        {
            Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public static string GetConfigEnvPath(ProjectConfig project)
        {
            return Path.Combine(project.GetEffectiveStackFolder(SettingsManager.Current.McpRootPath), "config.env");
        }

        /// <summary>
        /// Keys from config.env that may be shown in «Параметры» / reused for fills.
        /// Never includes LICENSE_KEY, tokens, passwords or API keys.
        /// </summary>
        private static bool IsSafeConfigEnvKey(string key)
        {
            if (String.IsNullOrEmpty(key))
                return false;
            if (key.EndsWith("_PORT", StringComparison.OrdinalIgnoreCase))
                return true;
            if (key.StartsWith("PATH_", StringComparison.OrdinalIgnoreCase))
                return true;
            string u = key.ToUpperInvariant();
            if (u == "PROJECT_SLUG" || u == "PROJECT_NAME" || u == "PROJECT")
                return true;
            if (u == "CODE_METADATA_SOURCE_FORMAT" ||
                u == "CODE_METADATA_INDEX_EXTENSIONS" ||
                u == "CODE_METADATA_EXTENSION_PATHS")
                return true;
            return false;
        }

        /// <summary>
        /// Only config.env (without the project parameters).
        /// </summary>
        public static ProjectEnv LoadConfigEnvOnly(ProjectConfig project)
        {
            ProjectEnv env = new ProjectEnv();
            try
            {
                string file = GetConfigEnvPath(project);
                if (File.Exists(file))
                {
                    foreach (string raw in File.ReadAllLines(file, Encoding.UTF8))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#"))
                            continue;
                        int idx = line.IndexOf('=');
                        if (idx < 1)
                            continue;
                        string key = line.Substring(0, idx).Trim();
                        if (!IsSafeConfigEnvKey(key))
                            continue;
                        string value = line.Substring(idx + 1).Trim().Trim('"', '\'');
                        int hash = value.IndexOf(" #", StringComparison.Ordinal);
                        if (hash >= 0)
                            value = value.Substring(0, hash).Trim();
                        env.Values[key] = value;
                    }
                }
            }
            catch (Exception) { }
            return env;
        }

        /// <summary>
        /// Project parameters + config.env + defaults.
        /// </summary>
        public static ProjectEnv Load(ProjectConfig project)
        {
            ProjectEnv env = LoadConfigEnvOnly(project);
            if (project.Parameters != null)
            {
                foreach (ProjectParameter p in project.Parameters)
                {
                    if (p != null && !String.IsNullOrEmpty(p.Name) && !String.IsNullOrEmpty(p.Value))
                        env.Overrides[p.Name.Trim()] = p.Value.Trim();
                }
            }
            env._projectFallback = (project.Name ?? "").ToLowerInvariant();
            return env;
        }

        /// <summary>
        /// Migration: fills the empty «Параметры» of a project from config.env (safe keys:
        /// *_PORT, PATH_* including intentional empties, CODE_METADATA_*; PROJECT_SLUG → PROJECT).
        /// Returns true if something was added.
        /// </summary>
        public static bool FillParametersFromConfigEnv(ProjectConfig project)
        {
            return ProjectScaffold.ImportConfigEnvIntoParameters(project);
        }

        private static readonly Regex PlaceholderNameRegex =
            new Regex(@"\{([A-Za-z0-9_]+)\}", RegexOptions.Compiled);

        /// <summary>
        /// Collects {NAME} placeholders from a template into the set (case-preserving first seen).
        /// </summary>
        public static void CollectPlaceholders(string text, Dictionary<string, bool> into)
        {
            if (String.IsNullOrEmpty(text) || into == null)
                return;
            foreach (Match m in PlaceholderNameRegex.Matches(text))
            {
                string name = m.Groups[1].Value;
                if (name.Length == 0)
                    continue;
                if (!into.ContainsKey(name))
                    into[name] = true;
            }
        }

        /// <summary>
        /// Project slug for PROJECT / PROJECT_KEY: lower-case letters, digits and underscores.
        /// Empty if the project name is not set yet (caller should wait before adding PROJECT_KEY).
        /// </summary>
        public static string MakeProjectSlug(string projectName)
        {
            string raw = (projectName ?? "").Trim();
            if (raw.Length == 0)
                return "";
            string s = Regex.Replace(raw.ToLowerInvariant(), @"[^a-z0-9]+", "_");
            s = s.Trim('_');
            while (s.IndexOf("__", StringComparison.Ordinal) >= 0)
                s = s.Replace("__", "_");
            return s.Length > 0 ? s : "project";
        }

        /// <summary>
        /// Names of parameters required by the project's presets (placeholders in catalog
        /// UrlTemplate / BaseKey / ContainerName / Headers). GraphMetadata also requires
        /// NEO4J_HTTP_PORT and NEO4J_BOLT_PORT (used by docker compose, not by the URL).
        /// </summary>
        public static List<string> CollectRequiredParameterNames(ProjectConfig project, ServerCatalog catalog)
        {
            Dictionary<string, bool> names = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            if (project == null || project.Presets == null || catalog == null)
                return new List<string>();

            bool needsNeo4j = false;
            bool needsProjectKey = false;
            foreach (PresetConfig preset in project.Presets)
            {
                if (preset == null || preset.ServerIds == null)
                    continue;
                foreach (string id in preset.ServerIds)
                {
                    CatalogServer s = catalog.Find(id);
                    if (s == null)
                        continue;
                    CollectPlaceholders(s.UrlTemplate, names);
                    CollectPlaceholders(s.BaseKey, names);
                    CollectPlaceholders(s.ContainerName, names);
                    if (s.Headers != null)
                    {
                        foreach (KeyValuePair<string, string> kv in s.Headers)
                            CollectPlaceholders(kv.Value, names);
                    }
                    if (IsGraphRelatedServer(s) || names.ContainsKey("GRAPH_PORT"))
                        needsNeo4j = true;
                    // Project docker / EDT: identity param used in keys and container names
                    if (s.Kind == ServerKinds.ProjectDocker || s.Kind == ServerKinds.Edt ||
                        IsGraphRelatedServer(s) || names.ContainsKey("CODE_METADATA_PORT") ||
                        names.ContainsKey("GRAPH_PORT") || names.ContainsKey("EDT_MCP_PORT"))
                        needsProjectKey = true;
                }
            }
            if (needsNeo4j)
            {
                if (!names.ContainsKey("NEO4J_HTTP_PORT"))
                    names["NEO4J_HTTP_PORT"] = true;
                if (!names.ContainsKey("NEO4J_BOLT_PORT"))
                    names["NEO4J_BOLT_PORT"] = true;
                if (!names.ContainsKey("GRAPH_PORT"))
                    names["GRAPH_PORT"] = true;
            }
            if (needsProjectKey && !names.ContainsKey("PROJECT_KEY"))
                names["PROJECT_KEY"] = true;

            // Project docker stack needs PATH_* in «Параметры» / config.env
            if (ProjectScaffold.NeedsProjectStack(project, catalog))
            {
                foreach (string pathName in ProjectScaffold.PathParameterNames)
                {
                    if (!names.ContainsKey(pathName))
                        names[pathName] = true;
                }
            }

            List<string> list = new List<string>();
            foreach (KeyValuePair<string, bool> kv in names)
                list.Add(kv.Key);
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        private static bool IsGraphRelatedServer(CatalogServer s)
        {
            string all = ((s.Id ?? "") + " " + (s.BaseKey ?? "") + " " + (s.Name ?? "") + " " + (s.UrlTemplate ?? "")).ToUpperInvariant();
            return all.Contains("GRAPH") || all.Contains("NEO4J");
        }

        /// <summary>
        /// Adds missing parameters required by presets. Non-empty values already in the table
        /// are never overwritten. Explicit values from this project's config.env are reused.
        /// Missing *_PORT values are always allocated against occupied ports (other projects'
        /// effective ports + shared locals + ports already chosen for this project) — stack
        /// defaults are never copied in just because some other parameter was already filled.
        /// Returns true if at least one parameter was added or filled.
        /// </summary>
        public static bool EnsureParametersFromPresets(ProjectConfig project, IList<ProjectConfig> allProjects, ServerCatalog catalog)
        {
            if (project == null)
                return false;
            project.Normalize();
            List<string> required = CollectRequiredParameterNames(project, catalog);
            if (required.Count == 0)
                return false;

            Dictionary<string, ProjectParameter> existing =
                new Dictionary<string, ProjectParameter>(StringComparer.OrdinalIgnoreCase);
            foreach (ProjectParameter p in project.Parameters)
            {
                if (p != null && !String.IsNullOrEmpty(p.Name) && !existing.ContainsKey(p.Name))
                    existing[p.Name] = p;
            }

            // Only config.env (and PROJECT_SLUG) count as "already configured" for reuse.
            // Having some parameters, or being listed in settings after Save, must not pull
            // stack defaults (8006/7474/…) for the remaining ports of a new project.
            ProjectEnv ownConfig = LoadConfigEnvOnly(project);

            HashSet<int> occupied = CollectOccupiedPorts(allProjects, project, catalog);
            // Ports already chosen for this project must not collide with newly allocated ones
            foreach (ProjectParameter p in project.Parameters)
                AddPortValue(occupied, p);
            foreach (string portName in PortNames)
            {
                string v;
                if (ownConfig.Values.TryGetValue(portName, out v))
                    AddPortValue(occupied, portName, v);
            }

            int slot = DerivePortSlot(project, ownConfig);
            if (slot <= 0)
                slot = FindFreePortSlot(occupied);

            string slug = MakeProjectSlug(project.Name);
            bool added = false;
            foreach (string name in required)
            {
                ProjectParameter have;
                existing.TryGetValue(name, out have);
                if (have != null && !String.IsNullOrEmpty(have.Value))
                    continue;
                // PROJECT_ADDRESS / PATH_* may already be present and intentionally empty
                if (have != null && (IsProjectAddressName(name) || IsPathLikeParameter(name)))
                    continue;
                // config.env already has this key (even empty for PATH_*) — do not suggest over it
                if (ownConfig.Values.ContainsKey(name) && IsPathLikeParameter(name))
                {
                    string fileVal = ownConfig.Values[name] ?? "";
                    if (have != null)
                        have.Value = fileVal;
                    else
                    {
                        ProjectParameter p = new ProjectParameter(name, fileVal);
                        project.Parameters.Add(p);
                        existing[name] = p;
                    }
                    added = true;
                    continue;
                }

                string value = LookupExplicitProjectValue(name, ownConfig, existing);
                if (value == null)
                    value = SuggestParameterValue(name, slug, slot, occupied, project);
                if (value == null)
                    continue;

                if (have != null)
                {
                    have.Value = value;
                }
                else
                {
                    ProjectParameter p = new ProjectParameter(name, value);
                    project.Parameters.Add(p);
                    existing[name] = p;
                }
                AddPortValue(occupied, name, value);
                added = true;
            }
            return added;
        }

        private static bool IsProjectAddressName(string name)
        {
            return String.Equals(name, "PROJECT_ADDRESS", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPathLikeParameter(string name)
        {
            if (String.IsNullOrEmpty(name))
                return false;
            if (name.StartsWith("PATH_", StringComparison.OrdinalIgnoreCase))
                return true;
            string u = name.ToUpperInvariant();
            return u == "CODE_METADATA_SOURCE_FORMAT" ||
                   u == "CODE_METADATA_INDEX_EXTENSIONS" ||
                   u == "CODE_METADATA_EXTENSION_PATHS";
        }

        /// <summary>
        /// Value already stored for this project in config.env (or PROJECT_SLUG / PROJECT for
        /// identity params). Does not return stack defaults from Get() — those are not "owned"
        /// configuration and must not be copied into a new project's parameter table.
        /// </summary>
        private static string LookupExplicitProjectValue(
            string name,
            ProjectEnv ownConfig,
            Dictionary<string, ProjectParameter> existing)
        {
            if (String.IsNullOrEmpty(name))
                return null;

            string v;
            if (ownConfig != null)
            {
                if (ownConfig.Values.TryGetValue(name, out v))
                {
                    if (v.Length > 0)
                        return v;
                    // Intentional empty PATH_* in config.env — treat as explicit (no suggestion)
                    if (IsPathLikeParameter(name))
                        return v ?? "";
                }
                if (String.Equals(name, "PROJECT", StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(name, "PROJECT_KEY", StringComparison.OrdinalIgnoreCase))
                {
                    if (ownConfig.Values.TryGetValue("PROJECT_SLUG", out v) && v.Length > 0)
                        return v;
                }
            }

            if (IsProjectAddressName(name))
                return null;

            if (String.Equals(name, "PROJECT_KEY", StringComparison.OrdinalIgnoreCase) && existing != null)
            {
                ProjectParameter projectParam;
                if (existing.TryGetValue("PROJECT", out projectParam) &&
                    projectParam != null && !String.IsNullOrEmpty(projectParam.Value))
                    return projectParam.Value;
            }

            return null;
        }

        /// <summary>
        /// Host ports already taken: other projects' effective *_PORT values (parameters,
        /// config.env, and stack defaults they resolve to), plus fixed local ports of
        /// shared/multi-project servers from the catalog.
        /// </summary>
        public static HashSet<int> CollectOccupiedPorts(IList<ProjectConfig> allProjects, ProjectConfig exclude, ServerCatalog catalog)
        {
            HashSet<int> occupied = new HashSet<int>();
            if (allProjects != null)
            {
                foreach (ProjectConfig other in allProjects)
                {
                    if (other == null)
                        continue;
                    if (exclude != null &&
                        !String.IsNullOrEmpty(exclude.Name) &&
                        String.Equals(other.Name, exclude.Name, StringComparison.OrdinalIgnoreCase))
                        continue;
                    // Effective ports (table → config.env → defaults), so a project without
                    // explicit parameters still reserves 8000/8006/7474/…
                    ProjectEnv env = Load(other);
                    foreach (string portName in PortNames)
                        AddPortValue(occupied, portName, env.Get(portName));
                    if (other.Parameters != null)
                    {
                        foreach (ProjectParameter p in other.Parameters)
                            AddPortValue(occupied, p);
                    }
                }
            }
            AddSharedLocalPorts(occupied, catalog);
            return occupied;
        }

        /// <summary>
        /// Fixed localhost ports of multi-project / shared docker servers (catalog templates
        /// without {PARAM}, plus well-known mcp-shared defaults).
        /// </summary>
        private static void AddSharedLocalPorts(HashSet<int> occupied, ServerCatalog catalog)
        {
            // Well-known shared stack ports (SyntaxCheck, Help, Templates, CodeChecker, SSL, KD20, QA)
            foreach (int p in new int[] { 8002, 8003, 8004, 8007, 8008, 8009, 8020 })
                occupied.Add(p);

            if (catalog == null || catalog.Servers == null)
                return;
            foreach (CatalogServer s in catalog.Servers)
            {
                if (s == null)
                    continue;
                if (s.Kind != ServerKinds.SharedDocker &&
                    !(s.Kind == ServerKinds.ProjectDocker && s.IsMultiProject))
                {
                    // Local multi-project flag on docker servers
                    if (!(ServerKinds.LaunchModeOf(s.Kind) == ServerKinds.ModeLocalDocker && s.IsMultiProject))
                        continue;
                }
                string url = s.UrlTemplate ?? "";
                if (ServerKinds.HasAnyPlaceholder(url))
                    continue;
                if (!UrlHelper.IsLocal(url))
                    continue;
                int port = UrlHelper.GetPort(url);
                if (port > 0 && port <= 65535)
                    occupied.Add(port);
            }
        }

        private static void AddPortValue(HashSet<int> occupied, ProjectParameter p)
        {
            if (p == null || String.IsNullOrEmpty(p.Name))
                return;
            AddPortValue(occupied, p.Name, p.Value);
        }

        private static void AddPortValue(HashSet<int> occupied, string name, string value)
        {
            if (occupied == null || String.IsNullOrEmpty(name) || String.IsNullOrEmpty(value))
                return;
            if (!name.Trim().EndsWith("_PORT", StringComparison.OrdinalIgnoreCase))
                return;
            int n;
            if (Int32.TryParse(value.Trim(), out n) && n > 0 && n <= 65535)
                occupied.Add(n);
        }

        /// <summary>
        /// Slot index from CODE_METADATA_PORT in parameters or config.env (8100→1, 8200→2, …), else 0.
        /// </summary>
        private static int DerivePortSlot(ProjectConfig project, ProjectEnv ownConfig)
        {
            int fromParams = PortToSlot(FindParameterValue(project, "CODE_METADATA_PORT"));
            if (fromParams > 0)
                return fromParams;
            if (ownConfig != null)
            {
                string v;
                if (ownConfig.Values.TryGetValue("CODE_METADATA_PORT", out v))
                    return PortToSlot(v);
            }
            return 0;
        }

        private static string FindParameterValue(ProjectConfig project, string name)
        {
            if (project == null || project.Parameters == null)
                return null;
            foreach (ProjectParameter p in project.Parameters)
            {
                if (p != null && String.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                    return p.Value;
            }
            return null;
        }

        private static int PortToSlot(string value)
        {
            int port;
            if (!Int32.TryParse((value ?? "").Trim(), out port))
                return 0;
            if (port >= 8100 && port <= 8900 && (port - 8000) % 100 == 0)
                return (port - 8000) / 100;
            return 0;
        }

        /// <summary>
        /// First free slot 1..50 whose CODE/GRAPH/Neo4j/EDT candidates are all unused.
        /// Matches the documented per-project port layout (e.g. ProjectA 8100/8106/7174/7187).
        /// </summary>
        private static int FindFreePortSlot(HashSet<int> occupied)
        {
            for (int slot = 1; slot <= 50; slot++)
            {
                if (SlotPortsFree(slot, occupied))
                    return slot;
            }
            return 1;
        }

        private static bool SlotPortsFree(int slot, HashSet<int> occupied)
        {
            int[] ports = new int[]
            {
                8000 + slot * 100,
                8000 + slot * 100 + 6,
                7000 + slot * 100 + 74,
                7000 + slot * 100 + 87,
                8764 + slot
            };
            foreach (int p in ports)
            {
                if (occupied != null && occupied.Contains(p))
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Suggests a value for a missing parameter when config.env / effective values had none.
        /// PROJECT_ADDRESS is left empty for the user. Returns null if it cannot be filled yet.
        /// </summary>
        private static string SuggestParameterValue(
            string name, string slug, int slot, HashSet<int> occupied, ProjectConfig project)
        {
            string key = (name ?? "").Trim().ToUpperInvariant();
            if (key == "PROJECT_ADDRESS")
                return "";   // external path — do not invent a slug
            if (key == "PROJECT" || key == "PROJECT_KEY" || key == "PROJECT_SLUG")
            {
                // No name yet (new project dialog): skip; OK / «Из пресетов» will fill after the name is set
                if (String.IsNullOrEmpty(slug))
                    return null;
                return slug;
            }

            // PATH_* and CODE_METADATA_* for the project docker stack
            string pathValue = ProjectScaffold.SuggestPathValue(project, name);
            if (pathValue != null)
                return pathValue;

            if (!key.EndsWith("_PORT"))
                return null;

            int preferred;
            int step;
            switch (key)
            {
                case "CODE_METADATA_PORT":
                    preferred = 8000 + slot * 100;
                    step = 100;
                    break;
                case "GRAPH_PORT":
                    preferred = 8000 + slot * 100 + 6;
                    step = 100;
                    break;
                case "NEO4J_HTTP_PORT":
                    preferred = 7000 + slot * 100 + 74;
                    step = 100;
                    break;
                case "NEO4J_BOLT_PORT":
                    preferred = 7000 + slot * 100 + 87;
                    step = 100;
                    break;
                case "EDT_MCP_PORT":
                    preferred = 8764 + slot;
                    step = 1;
                    break;
                default:
                    string def = new ProjectEnv().Get(name);
                    preferred = 0;
                    Int32.TryParse(def ?? "", out preferred);
                    if (preferred <= 0)
                        preferred = 9000;
                    step = 1;
                    break;
            }
            return AllocateFreePort(preferred, step, occupied).ToString();
        }

        private static int AllocateFreePort(int preferred, int step, HashSet<int> occupied)
        {
            if (preferred < 1)
                preferred = 1;
            if (step < 1)
                step = 1;
            int port = preferred;
            for (int i = 0; i < 200; i++)
            {
                if (port > 0 && port <= 65535 && (occupied == null || !occupied.Contains(port)))
                    return port;
                port += step;
                if (port > 65535)
                    port = preferred + i + 1;
            }
            return preferred;
        }

        /// <summary>
        /// Writes managed stack keys (ports, PATH_*, PROJECT_*) from «Параметры» into
        /// config.env (creates the file if missing). Unknown keys are kept. Backup of an
        /// existing file goes to %TEMP%. Returns the log lines (empty if already up to date).
        /// </summary>
        public static List<string> SyncPortsToConfigEnv(ProjectConfig project)
        {
            List<string> log;
            bool created;
            // «Запустить»: never overwrite existing config.env keys (e.g. Neo4j ports that
            // intentionally differ from «Параметры»); only fill keys that are still missing.
            ProjectScaffold.SyncConfigEnv(project, out log, out created, null);
            return log;
        }

        /// <summary>
        /// Value of a parameter (project parameters, config.env, defaults), null if unknown.
        /// </summary>
        public string Get(string name)
        {
            string v;
            if (Overrides.TryGetValue(name, out v) && v.Length > 0)
                return v;
            if (Values.TryGetValue(name, out v) && v.Length > 0)
                return v;
            switch (name.ToUpperInvariant())
            {
                case "CODE_METADATA_PORT": return "8000";
                case "GRAPH_PORT": return "8006";
                case "NEO4J_HTTP_PORT": return "7474";
                case "NEO4J_BOLT_PORT": return "7687";
                case "EDT_MCP_PORT": return "8765";
                case "PROJECT":
                    // Unchanged from pre-fill behavior: do not resolve via PROJECT_KEY
                    // (projects may keep different PROJECT and PROJECT_KEY on purpose).
                    if (Values.TryGetValue("PROJECT_SLUG", out v) && v.Length > 0)
                        return v;
                    return _projectFallback.Length > 0 ? _projectFallback : null;
            }
            return null;
        }

        public int GetInt(string name)
        {
            int n;
            string v = Get(name);
            if (v != null && Int32.TryParse(v, out n))
                return n;
            return 0;
        }

        /// <summary>
        /// Replaces every {NAME} of a template (unknown names stay as they are).
        /// </summary>
        public string Resolve(string template)
        {
            if (String.IsNullOrEmpty(template))
                return "";
            ProjectEnv self = this;
            return Regex.Replace(template, @"\{([A-Za-z0-9_]+)\}", delegate(Match m)
            {
                string v = self.Get(m.Groups[1].Value);
                return v ?? m.Value;
            });
        }

        public string Describe()
        {
            StringBuilder sb = new StringBuilder();
            foreach (string n in PortNames)
            {
                string v = Get(n);
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(n).Append('=').Append(v);
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Minimal ordered JSON reader/writer on top of JavaScriptSerializer.
    /// </summary>
    public static class JsonText
    {
        public static Dictionary<string, object> ParseObject(string json)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = Int32.MaxValue;
            return ser.Deserialize<Dictionary<string, object>>(json);
        }

        public static string Serialize(object value)
        {
            StringBuilder sb = new StringBuilder();
            Write(sb, value, 0);
            sb.Append("\r\n");
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, object value, int indent)
        {
            if (value == null)
            {
                sb.Append("null");
            }
            else if (value is string)
            {
                WriteString(sb, (string)value);
            }
            else if (value is bool)
            {
                sb.Append((bool)value ? "true" : "false");
            }
            else if (value is int || value is long || value is decimal || value is double || value is float || value is short || value is byte)
            {
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
            }
            else if (value is IDictionary)
            {
                IDictionary d = (IDictionary)value;
                if (d.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\r\n");
                int i = 0;
                foreach (DictionaryEntry e in d)
                {
                    sb.Append(' ', (indent + 1) * 2);
                    WriteString(sb, Convert.ToString(e.Key, CultureInfo.InvariantCulture));
                    sb.Append(": ");
                    Write(sb, e.Value, indent + 1);
                    i++;
                    if (i < d.Count) sb.Append(',');
                    sb.Append("\r\n");
                }
                sb.Append(' ', indent * 2);
                sb.Append('}');
            }
            else if (value is IEnumerable)
            {
                List<object> items = new List<object>();
                foreach (object o in (IEnumerable)value) items.Add(o);
                if (items.Count == 0) { sb.Append("[]"); return; }
                sb.Append("[\r\n");
                for (int i = 0; i < items.Count; i++)
                {
                    sb.Append(' ', (indent + 1) * 2);
                    Write(sb, items[i], indent + 1);
                    if (i < items.Count - 1) sb.Append(',');
                    sb.Append("\r\n");
                }
                sb.Append(' ', indent * 2);
                sb.Append(']');
            }
            else
            {
                WriteString(sb, Convert.ToString(value, CultureInfo.InvariantCulture));
            }
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        /// <summary>
        /// Deep copy of parsed JSON (dictionaries and lists).
        /// </summary>
        public static object DeepCopy(object value)
        {
            IDictionary d = value as IDictionary;
            if (d != null)
            {
                Dictionary<string, object> copy = new Dictionary<string, object>();
                foreach (DictionaryEntry e in d)
                    copy[Convert.ToString(e.Key, CultureInfo.InvariantCulture)] = DeepCopy(e.Value);
                return copy;
            }
            if (value is string || value == null)
                return value;
            IEnumerable list = value as IEnumerable;
            if (list != null)
            {
                List<object> copy = new List<object>();
                foreach (object o in list) copy.Add(DeepCopy(o));
                return copy;
            }
            return value;
        }

        /// <summary>
        /// Writes UTF-8 without BOM. Returns the backup path ("" if no backup, null if not written).
        /// </summary>
        public static string WriteFileIfChanged(string path, string content, bool backup)
        {
            if (File.Exists(path))
            {
                string old = File.ReadAllText(path, Encoding.UTF8);
                if (old == content)
                    return null;
            }
            string backupPath = "";
            if (backup && File.Exists(path))
            {
                backupPath = path + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(path, backupPath, true);
            }
            string dir = Path.GetDirectoryName(path);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(path, content, new UTF8Encoding(false));
            return backupPath;
        }
    }
}

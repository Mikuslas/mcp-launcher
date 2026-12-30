using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace MCPLauncher
{
    /// <summary>
    /// Creates and completes the on-disk stack of a launcher project: stack folder,
    /// config.env, start/stop scripts, graph\docker-compose.yml, metadata/bases folders,
    /// and (only if missing) .cursor\mcp.json. Never starts containers. Existing
    /// config.env values are never overwritten by auto-suggestions; a key is updated
    /// only when «Параметры» differ from the file. Backup of config.env goes to %TEMP%.
    /// </summary>
    public static class ProjectScaffold
    {
        /// <summary>
        /// Path / format keys written into config.env and shown in «Параметры».
        /// </summary>
        public static readonly string[] PathParameterNames = new string[]
        {
            "PATH_CODE",
            "PATH_EXTENSIONS",
            "PATH_METADATA",
            "PATH_BASES_PROJECT",
            "CODE_METADATA_SOURCE_FORMAT",
            "CODE_METADATA_INDEX_EXTENSIONS",
            "CODE_METADATA_EXTENSION_PATHS"
        };

        public class Result
        {
            public List<string> Log = new List<string>();
            public bool Changed;
            public bool ConfigCreated;
            public bool McpJsonCreated;
            public string Error = "";
        }

        /// <summary>
        /// True when the project's presets need the project's own docker stack
        /// (CodeMetadata / GraphMetadata) and therefore PATH_* in config.env.
        /// </summary>
        public static bool NeedsProjectStack(ProjectConfig project, ServerCatalog catalog)
        {
            if (project == null || project.Presets == null || catalog == null)
                return false;
            foreach (PresetConfig preset in project.Presets)
            {
                if (preset == null || preset.ServerIds == null)
                    continue;
                foreach (string id in preset.ServerIds)
                {
                    CatalogServer s = catalog.Find(id);
                    if (s == null)
                        continue;
                    if (s.Kind == ServerKinds.ProjectDocker)
                        return true;
                    if (ServerKinds.LaunchModeOf(s.Kind) == ServerKinds.ModeLocalDocker && !s.IsMultiProject)
                        return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Suggested value for a path / format parameter, or null if unknown / cannot guess yet.
        /// </summary>
        public static string SuggestPathValue(ProjectConfig project, string name)
        {
            if (project == null || String.IsNullOrEmpty(name))
                return null;
            string key = name.Trim().ToUpperInvariant();
            PathSuggestions s = BuildSuggestions(project);
            switch (key)
            {
                case "PATH_CODE":
                    return String.IsNullOrEmpty(s.PathCode) ? null : s.PathCode;
                case "PATH_EXTENSIONS":
                    return String.IsNullOrEmpty(s.PathExtensions) ? null : s.PathExtensions;
                case "PATH_METADATA":
                    return String.IsNullOrEmpty(s.PathMetadata) ? null : s.PathMetadata;
                case "PATH_BASES_PROJECT":
                    return String.IsNullOrEmpty(s.PathBases) ? null : s.PathBases;
                case "CODE_METADATA_SOURCE_FORMAT":
                    return "edt";
                case "CODE_METADATA_INDEX_EXTENSIONS":
                    return s.ExtensionDockerPaths.Count > 0 ? "true" : "false";
                case "CODE_METADATA_EXTENSION_PATHS":
                    // Empty string is valid (no extensions); still return it so the param appears
                    return String.Join(",", s.ExtensionDockerPaths.ToArray());
                default:
                    return null;
            }
        }

        /// <summary>
        /// Copies safe keys from config.env into «Параметры» when the table has no such
        /// row yet (including intentionally empty PATH_*). Never overwrites existing rows.
        /// </summary>
        public static bool ImportConfigEnvIntoParameters(ProjectConfig project)
        {
            if (project == null)
                return false;
            project.Normalize();
            ProjectEnv env = ProjectEnv.LoadConfigEnvOnly(project);
            if (env.Values.Count == 0)
                return false;

            Dictionary<string, ProjectParameter> existing =
                new Dictionary<string, ProjectParameter>(StringComparer.OrdinalIgnoreCase);
            foreach (ProjectParameter p in project.Parameters)
            {
                if (p != null && !String.IsNullOrEmpty(p.Name) && !existing.ContainsKey(p.Name))
                    existing[p.Name] = p;
            }

            bool added = false;
            foreach (KeyValuePair<string, string> kv in env.Values)
            {
                if (String.Equals(kv.Key, "PROJECT_NAME", StringComparison.OrdinalIgnoreCase))
                    continue;
                string paramName = kv.Key;
                if (String.Equals(kv.Key, "PROJECT_SLUG", StringComparison.OrdinalIgnoreCase))
                {
                    if (existing.ContainsKey("PROJECT") || existing.ContainsKey("PROJECT_KEY"))
                        continue;
                    paramName = "PROJECT";
                }
                if (existing.ContainsKey(paramName))
                    continue;
                // Keep intentional empties for PATH_* / EXTENSION_PATHS; skip other empties
                if (kv.Value.Length == 0 && !IsEmptyAllowedKey(paramName))
                    continue;
                ProjectParameter row = new ProjectParameter(paramName, kv.Value ?? "");
                project.Parameters.Add(row);
                existing[paramName] = row;
                added = true;
            }
            return added;
        }

        /// <summary>
        /// Adds missing PATH_* / format parameters required for the project stack.
        /// Prefers config.env (including empty). Suggestions only when the key is absent
        /// from both config.env and «Параметры». Never overwrites existing rows.
        /// </summary>
        public static bool EnsurePathParameters(ProjectConfig project, ServerCatalog catalog)
        {
            if (project == null)
                return false;
            project.Normalize();
            if (!NeedsProjectStack(project, catalog))
                return false;

            ImportConfigEnvIntoParameters(project);

            Dictionary<string, ProjectParameter> existing =
                new Dictionary<string, ProjectParameter>(StringComparer.OrdinalIgnoreCase);
            foreach (ProjectParameter p in project.Parameters)
            {
                if (p != null && !String.IsNullOrEmpty(p.Name) && !existing.ContainsKey(p.Name))
                    existing[p.Name] = p;
            }

            ProjectEnv ownConfig = ProjectEnv.LoadConfigEnvOnly(project);
            bool added = false;
            foreach (string name in PathParameterNames)
            {
                if (existing.ContainsKey(name))
                    continue;
                // Key already in config.env (even empty) — ImportConfigEnv should have added it;
                // if it is still missing from the table, surface the file value, never a suggestion.
                string fileVal;
                if (ownConfig.Values.TryGetValue(name, out fileVal))
                {
                    ProjectParameter fromFile = new ProjectParameter(name, fileVal ?? "");
                    project.Parameters.Add(fromFile);
                    existing[name] = fromFile;
                    added = true;
                    continue;
                }

                string value = SuggestPathValue(project, name);
                if (value == null)
                    continue;
                if (value.Length == 0 &&
                    !String.Equals(name, "CODE_METADATA_EXTENSION_PATHS", StringComparison.OrdinalIgnoreCase))
                    continue;

                ProjectParameter p = new ProjectParameter(name, value);
                project.Parameters.Add(p);
                existing[name] = p;
                added = true;
            }
            return added;
        }

        /// <summary>
        /// Creates missing stack folders/files and syncs config.env. mcp.json is created
        /// only when missing; an existing file is never rewritten from the preset —
        /// URLs may be refreshed only for parameters the user changed in this session
        /// (<paramref name="changedParamNames"/>). Does not start Docker.
        /// </summary>
        public static Result Ensure(
            ProjectConfig project,
            ServerCatalog catalog,
            Dictionary<string, string> baselineParams,
            HashSet<string> changedParamNames)
        {
            Result result = new Result();
            if (project == null)
            {
                result.Error = "проект не задан";
                return result;
            }
            project.Normalize();

            try
            {
                string mcpRoot = SettingsManager.Current.McpRootPath ?? "";
                string stackFolder = project.GetEffectiveStackFolder(mcpRoot);
                string stackRoot = Path.Combine(mcpRoot, "stack");
                string templateRoot = Path.Combine(Path.Combine(stackRoot, "projects"), "_template");
                bool needsStack = NeedsProjectStack(project, catalog);
                bool stackExists = Directory.Exists(stackFolder);

                if (needsStack || stackExists)
                {
                    if (!Directory.Exists(stackFolder))
                    {
                        Directory.CreateDirectory(stackFolder);
                        result.Log.Add("создана папка стека: " + stackFolder);
                        result.Changed = true;
                    }

                    string projectName = (project.Name ?? "").Trim();
                    CopyTemplateFile(templateRoot, stackFolder, "start-project.ps1", projectName, result);
                    CopyTemplateFile(templateRoot, stackFolder, "start-project.bat", projectName, result);
                    CopyTemplateFile(templateRoot, stackFolder, "stop-project.ps1", projectName, result);
                    CopyTemplateFile(templateRoot, stackFolder, "stop-project.bat", projectName, result);
                    CopyTemplateFile(templateRoot, stackFolder, "metadata-README.md", projectName, result);

                    string graphDir = Path.Combine(stackFolder, "graph");
                    if (!Directory.Exists(graphDir))
                    {
                        Directory.CreateDirectory(graphDir);
                        result.Log.Add("создана папка: graph");
                        result.Changed = true;
                    }
                    string composeDst = Path.Combine(graphDir, "docker-compose.yml");
                    if (!File.Exists(composeDst))
                    {
                        string composeSrc = Path.Combine(Path.Combine(templateRoot, "graph"), "docker-compose.yml");
                        if (File.Exists(composeSrc))
                        {
                            File.Copy(composeSrc, composeDst, false);
                            result.Log.Add("скопирован graph\\docker-compose.yml из шаблона");
                            result.Changed = true;
                        }
                        else
                            result.Log.Add("нет шаблона graph\\docker-compose.yml в " + composeSrc + " — будет создан при первом запуске Graph");
                    }

                    EnsurePathParameters(project, catalog);
                    string pathMeta = ResolvePathForDirs(project, "PATH_METADATA");
                    string pathBases = ResolvePathForDirs(project, "PATH_BASES_PROJECT");
                    CreateDirIfMissing(pathMeta, "PATH_METADATA", result);
                    CreateDirIfMissing(pathBases, "PATH_BASES_PROJECT", result);

                    List<string> syncLog;
                    bool created;
                    if (SyncConfigEnv(project, out syncLog, out created, changedParamNames))
                    {
                        result.Changed = true;
                        result.ConfigCreated = created;
                        foreach (string line in syncLog)
                            result.Log.Add(line);
                    }
                    else
                    {
                        foreach (string line in syncLog)
                            result.Log.Add(line);
                    }
                }

                // mcp.json: create only if missing; existing → URL refresh only if params changed
                if (project.Presets != null && project.Presets.Count > 0 && catalog != null &&
                    !String.IsNullOrEmpty(project.ProjectFolder) && Directory.Exists(project.ProjectFolder))
                {
                    string mcpPath = PresetService.GetMcpJsonPath(project);
                    if (!File.Exists(mcpPath))
                    {
                        string cursorDir = Path.Combine(project.ProjectFolder, ".cursor");
                        if (!Directory.Exists(cursorDir))
                        {
                            Directory.CreateDirectory(cursorDir);
                            result.Log.Add("создана папка: .cursor");
                            result.Changed = true;
                        }
                        GenerateResult gen = PresetService.Generate(project, catalog);
                        if (!String.IsNullOrEmpty(gen.Error))
                            result.Log.Add("mcp.json: " + gen.Error);
                        else
                        {
                            foreach (string w in gen.Warnings)
                                result.Log.Add("mcp.json: " + w);
                            if (gen.Changed || File.Exists(mcpPath))
                            {
                                result.Changed = true;
                                result.McpJsonCreated = true;
                                result.Log.Add("создан .cursor\\mcp.json по пресету");
                            }
                        }
                    }
                    else if (changedParamNames != null && changedParamNames.Count > 0)
                    {
                        GenerateResult upd = PresetService.UpdateUrlsOnly(
                            project, catalog, baselineParams, changedParamNames);
                        if (!String.IsNullOrEmpty(upd.Error))
                            result.Log.Add("mcp.json: " + upd.Error);
                        else if (upd.Changed)
                        {
                            result.Changed = true;
                            result.Log.Add("обновлены адреса в .cursor\\mcp.json (серверы не удалялись)");
                            foreach (string w in upd.Warnings)
                                result.Log.Add("mcp.json: " + w);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                result.Log.Add("ошибка: " + ex.Message);
            }
            return result;
        }

        /// <summary>
        /// Creates config.env when missing (from «Параметры» + suggestions for absent keys).
        /// When the file exists: keeps every existing value (including empty); updates a key
        /// only if it is listed in <paramref name="changedParamNames"/> (user edited it in
        /// this session). When <paramref name="changedParamNames"/> is null (e.g. «Запустить»),
        /// existing keys are never overwritten — only missing keys may be added.
        /// Unknown keys and comments are preserved. Backup → %TEMP%.
        /// </summary>
        public static bool SyncConfigEnv(
            ProjectConfig project, out List<string> log, out bool created, HashSet<string> changedParamNames)
        {
            log = new List<string>();
            created = false;
            try
            {
                string file = ProjectEnv.GetConfigEnvPath(project);
                string dir = Path.GetDirectoryName(file);
                if (!String.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                bool exists = File.Exists(file);
                if (!exists)
                {
                    Dictionary<string, string> wanted = BuildWantedConfigForCreate(project);
                    if (wanted.Count == 0)
                        return false;
                    WriteConfigEnvFile(file, wanted, project.Name, true);
                    created = true;
                    log.Add("создан config.env");
                    return true;
                }

                Dictionary<string, string> current = EnvFile.Read(file);
                Dictionary<string, string> updates = BuildConfigEnvUpdates(project, current, changedParamNames);
                if (updates.Count == 0)
                    return false;

                string text = File.ReadAllText(file, Encoding.UTF8);
                string newText = text;
                List<string> changes = new List<string>();
                foreach (KeyValuePair<string, string> kv in updates)
                {
                    string value = kv.Value ?? "";
                    bool had = current.ContainsKey(kv.Key);
                    Regex line = new Regex(
                        @"(?m)^(\s*" + Regex.Escape(kv.Key) + @"\s*=)[^\r\n]*",
                        RegexOptions.IgnoreCase);
                    if (line.IsMatch(newText))
                    {
                        string v = value;
                        newText = line.Replace(newText, delegate(Match m) { return m.Groups[1].Value + v; });
                        changes.Add(kv.Key + (had ? " (обновлён)" : " (добавлен)"));
                    }
                    else
                    {
                        newText = newText.TrimEnd('\r', '\n') + "\r\n" + kv.Key + "=" + value + "\r\n";
                        changes.Add(kv.Key + " (добавлен)");
                    }
                }

                if (changes.Count == 0 || newText == text)
                    return false;

                string bak = Path.Combine(
                    Path.GetTempPath(),
                    "MCPLauncher-" + SafeFilePart(project.Name) + "-config.env-" +
                    DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                File.Copy(file, bak, true);
                log.Add("резервная копия config.env: " + bak);
                File.WriteAllText(file, newText, new UTF8Encoding(false));
                log.Add("config.env: " + String.Join(", ", changes.ToArray()));
                return true;
            }
            catch (Exception ex)
            {
                log.Add("не удалось обновить config.env: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Human-readable list of missing stack pieces (empty if complete enough to run).
        /// </summary>
        public static List<string> MissingPieces(ProjectConfig project)
        {
            List<string> missing = new List<string>();
            if (project == null)
                return missing;
            string mcpRoot = SettingsManager.Current.McpRootPath ?? "";
            string stackFolder = project.GetEffectiveStackFolder(mcpRoot);
            if (!Directory.Exists(stackFolder))
                missing.Add("папка стека");
            string config = Path.Combine(stackFolder, "config.env");
            if (!File.Exists(config))
                missing.Add("config.env");
            else
            {
                Dictionary<string, string> env = EnvFile.Read(config);
                if (String.IsNullOrEmpty(EnvFile.Get(env, "PATH_CODE", "")))
                    missing.Add("PATH_CODE в config.env");
                if (String.IsNullOrEmpty(EnvFile.Get(env, "PATH_BASES_PROJECT", "")))
                    missing.Add("PATH_BASES_PROJECT в config.env");
            }
            if (!File.Exists(Path.Combine(Path.Combine(stackFolder, "graph"), "docker-compose.yml")))
                missing.Add("graph\\docker-compose.yml");
            string mcpJson = Path.Combine(Path.Combine(project.ProjectFolder ?? "", ".cursor"), "mcp.json");
            if (!String.IsNullOrEmpty(project.ProjectFolder) && !File.Exists(mcpJson))
                missing.Add(".cursor\\mcp.json");
            return missing;
        }

        // --- internals ---

        private class PathSuggestions
        {
            public string PathCode = "";
            public string PathExtensions = "";
            public string PathMetadata = "";
            public string PathBases = "";
            public List<string> ExtensionDockerPaths = new List<string>();
        }

        private static PathSuggestions BuildSuggestions(ProjectConfig project)
        {
            PathSuggestions s = new PathSuggestions();
            string mcpRoot = SettingsManager.Current.McpRootPath ?? "";
            string name = (project.Name ?? "").Trim();
            if (name.Length == 0)
                name = "project";

            s.PathMetadata = Path.Combine(Path.Combine(mcpRoot, "metadata"), name);
            s.PathBases = Path.Combine(Path.Combine(mcpRoot, "bases"), name);

            string folder = (project.ProjectFolder ?? "").Trim();
            if (folder.Length == 0 || !Directory.Exists(folder))
            {
                s.PathExtensions = folder;
                s.PathCode = folder;
                return s;
            }

            List<string> edtProjects = FindEdtProjectDirs(folder);
            string main = PickMainEdtProject(edtProjects, name, folder);
            if (String.IsNullOrEmpty(main))
            {
                // Project folder itself may be the configuration root (nested path layout)
                if (File.Exists(Path.Combine(folder, ".project")))
                    main = folder;
                else
                    main = folder;
            }
            s.PathCode = main;

            // PATH_EXTENSIONS: workspace/GIT that contains the main config and extensions
            if (String.Equals(NormalizePath(main), NormalizePath(folder), StringComparison.OrdinalIgnoreCase))
            {
                string parent = Path.GetDirectoryName(main.TrimEnd('\\', '/'));
                s.PathExtensions = !String.IsNullOrEmpty(parent) ? parent : folder;
            }
            else
                s.PathExtensions = folder;

            string mainNorm = NormalizePath(main);
            foreach (string edt in edtProjects)
            {
                if (String.Equals(NormalizePath(edt), mainNorm, StringComparison.OrdinalIgnoreCase))
                    continue;
                string leaf = Path.GetFileName(edt.TrimEnd('\\', '/'));
                if (String.IsNullOrEmpty(leaf))
                    continue;
                if (IsExternalProcessorsFolder(leaf))
                    continue;
                string dockerPath = "/app/extensions/" + leaf;
                if (!s.ExtensionDockerPaths.Contains(dockerPath))
                    s.ExtensionDockerPaths.Add(dockerPath);
            }
            return s;
        }

        /// <summary>
        /// EDT configuration folders under the project folder (contain .project), depth 0..2.
        /// </summary>
        public static List<string> FindEdtProjectDirs(string projectFolder)
        {
            List<string> found = new List<string>();
            try
            {
                if (String.IsNullOrEmpty(projectFolder) || !Directory.Exists(projectFolder))
                    return found;
                if (File.Exists(Path.Combine(projectFolder, ".project")))
                    found.Add(Path.GetFullPath(projectFolder));

                DirectoryInfo root = new DirectoryInfo(projectFolder);
                CollectEdtProjects(root, found, 0, 2);
            }
            catch (Exception) { }
            return found;
        }

        private static void CollectEdtProjects(DirectoryInfo dir, List<string> found, int depth, int maxDepth)
        {
            if (dir == null || depth > maxDepth)
                return;
            DirectoryInfo[] subs;
            try { subs = dir.GetDirectories(); }
            catch (Exception) { return; }
            foreach (DirectoryInfo sub in subs)
            {
                if (sub.Name.StartsWith("."))
                    continue;
                try
                {
                    if (File.Exists(Path.Combine(sub.FullName, ".project")))
                    {
                        string full = Path.GetFullPath(sub.FullName);
                        if (!ContainsPath(found, full))
                            found.Add(full);
                    }
                    if (depth + 1 <= maxDepth)
                        CollectEdtProjects(sub, found, depth + 1, maxDepth);
                }
                catch (Exception) { }
            }
        }

        private static string PickMainEdtProject(List<string> candidates, string projectName, string projectFolder)
        {
            if (candidates == null || candidates.Count == 0)
                return "";
            if (candidates.Count == 1)
                return candidates[0];

            string slug = ProjectEnv.MakeProjectSlug(projectName);
            string nameNorm = NormalizeName(projectName);
            string folderNorm = NormalizePath(projectFolder);

            // Prefer exact / near name match that is not an extension (name contains '.')
            string best = "";
            int bestScore = -1;
            foreach (string path in candidates)
            {
                string leaf = Path.GetFileName(path.TrimEnd('\\', '/'));
                if (IsExternalProcessorsFolder(leaf))
                    continue;
                int score = 0;
                string leafNorm = NormalizeName(leaf);
                if (String.Equals(leafNorm, nameNorm, StringComparison.OrdinalIgnoreCase))
                    score += 100;
                else if (leafNorm.IndexOf(nameNorm, StringComparison.OrdinalIgnoreCase) >= 0 ||
                         nameNorm.IndexOf(leafNorm, StringComparison.OrdinalIgnoreCase) >= 0)
                    score += 50;
                string leafSlug = ProjectEnv.MakeProjectSlug(leaf);
                if (slug.Length > 0 && String.Equals(leafSlug, slug, StringComparison.OrdinalIgnoreCase))
                    score += 40;
                // Extension folders usually look like Name.Something
                if (leaf.IndexOf('.') >= 0)
                    score -= 30;
                // Prefer direct child of the project folder over deeper nesting
                string parent = Path.GetDirectoryName(path);
                if (!String.IsNullOrEmpty(parent) &&
                    String.Equals(NormalizePath(parent), folderNorm, StringComparison.OrdinalIgnoreCase))
                    score += 10;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = path;
                }
            }
            if (best.Length > 0)
                return best;

            // Fallback: first non-processors folder
            foreach (string path in candidates)
            {
                if (!IsExternalProcessorsFolder(Path.GetFileName(path.TrimEnd('\\', '/'))))
                    return path;
            }
            return candidates[0];
        }

        private static bool IsExternalProcessorsFolder(string leaf)
        {
            string n = (leaf ?? "").Replace(" ", "");
            return n.IndexOf("ExternalDataProcessors", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("ExternalDataProcessorsOrReports", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string NormalizeName(string s)
        {
            return Regex.Replace((s ?? "").ToLowerInvariant(), @"[^a-z0-9]+", "");
        }

        private static string NormalizePath(string path)
        {
            if (String.IsNullOrEmpty(path))
                return "";
            try { return Path.GetFullPath(path).TrimEnd('\\', '/').ToLowerInvariant(); }
            catch (Exception) { return path.Trim().TrimEnd('\\', '/').ToLowerInvariant(); }
        }

        private static bool ContainsPath(List<string> list, string path)
        {
            string n = NormalizePath(path);
            foreach (string p in list)
            {
                if (String.Equals(NormalizePath(p), n, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool IsEmptyAllowedKey(string name)
        {
            if (String.IsNullOrEmpty(name))
                return false;
            if (name.StartsWith("PATH_", StringComparison.OrdinalIgnoreCase))
                return true;
            return String.Equals(name, "CODE_METADATA_EXTENSION_PATHS", StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasParam(ProjectConfig project, string name)
        {
            if (project == null || project.Parameters == null || String.IsNullOrEmpty(name))
                return false;
            foreach (ProjectParameter p in project.Parameters)
            {
                if (p != null && String.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static string GetParam(ProjectConfig project, string name)
        {
            if (project == null || project.Parameters == null)
                return "";
            foreach (ProjectParameter p in project.Parameters)
            {
                if (p != null && String.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                    return p.Value ?? "";
            }
            return "";
        }

        /// <summary>
        /// Path for creating directories: parameter if present, else config.env, else suggestion
        /// only when the key is absent from the file.
        /// </summary>
        private static string ResolvePathForDirs(ProjectConfig project, string key)
        {
            if (HasParam(project, key))
                return GetParam(project, key);
            ProjectEnv env = ProjectEnv.LoadConfigEnvOnly(project);
            string v;
            if (env.Values.TryGetValue(key, out v))
                return v ?? "";
            return SuggestPathValue(project, key) ?? "";
        }

        /// <summary>
        /// Values for a brand-new config.env (file does not exist yet).
        /// </summary>
        private static Dictionary<string, string> BuildWantedConfigForCreate(ProjectConfig project)
        {
            Dictionary<string, string> wanted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string name = (project.Name ?? "").Trim();
            string slug = ProjectEnv.MakeProjectSlug(name);
            if (name.Length > 0)
                wanted["PROJECT_NAME"] = name;
            if (slug.Length > 0)
                wanted["PROJECT_SLUG"] = slug;

            string projectParam = GetParam(project, "PROJECT");
            if (projectParam.Length > 0)
                wanted["PROJECT_SLUG"] = projectParam;
            else
            {
                string projectKey = GetParam(project, "PROJECT_KEY");
                if (projectKey.Length > 0)
                    wanted["PROJECT_SLUG"] = projectKey;
            }

            foreach (string key in PathParameterNames)
            {
                string v = HasParam(project, key) ? GetParam(project, key) : (SuggestPathValue(project, key) ?? "");
                if (v.Length > 0 ||
                    String.Equals(key, "CODE_METADATA_EXTENSION_PATHS", StringComparison.OrdinalIgnoreCase))
                    wanted[key] = v;
            }

            foreach (string port in ProjectEnv.PortNames)
            {
                string v = GetParam(project, port);
                if (v.Length > 0)
                    wanted[port] = v;
            }
            return wanted;
        }

        /// <summary>
        /// Keys to write into an existing config.env: (a) keys the user changed in this
        /// session (must be in <paramref name="changedParamNames"/>), or (b) managed keys
        /// completely absent from the file. When <paramref name="changedParamNames"/> is
        /// null, existing file values are never overwritten (used by «Запустить»).
        /// </summary>
        private static Dictionary<string, string> BuildConfigEnvUpdates(
            ProjectConfig project, Dictionary<string, string> fileValues, HashSet<string> changedParamNames)
        {
            Dictionary<string, string> updates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (fileValues == null)
                fileValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            string[] managed = new string[]
            {
                "PROJECT_NAME", "PROJECT_SLUG",
                "PATH_CODE", "PATH_EXTENSIONS", "PATH_METADATA", "PATH_BASES_PROJECT",
                "CODE_METADATA_SOURCE_FORMAT", "CODE_METADATA_INDEX_EXTENSIONS", "CODE_METADATA_EXTENSION_PATHS",
                "EDT_MCP_PORT", "CODE_METADATA_PORT", "GRAPH_PORT", "NEO4J_HTTP_PORT", "NEO4J_BOLT_PORT"
            };

            foreach (string key in managed)
            {
                string fileVal;
                bool inFile = fileValues.TryGetValue(key, out fileVal);
                if (fileVal == null)
                    fileVal = "";

                if (inFile)
                {
                    // Existing value: only when the user edited this parameter in this session
                    if (changedParamNames == null || !ContainsIgnoreCase(changedParamNames, key))
                        continue;
                    if (!HasParam(project, key))
                        continue;
                    string paramVal = GetParam(project, key);
                    if (String.Equals(paramVal, fileVal, StringComparison.Ordinal))
                        continue;
                    updates[key] = paramVal;
                }
                else
                {
                    // Absent from file — fill once (never invent PROJECT_NAME/SLUG over rename by surprise:
                    // only add identity keys when we have a clear value)
                    string v = "";
                    if (HasParam(project, key))
                        v = GetParam(project, key);
                    else if (String.Equals(key, "PROJECT_NAME", StringComparison.OrdinalIgnoreCase))
                        v = (project.Name ?? "").Trim();
                    else if (String.Equals(key, "PROJECT_SLUG", StringComparison.OrdinalIgnoreCase))
                    {
                        v = GetParam(project, "PROJECT");
                        if (v.Length == 0)
                            v = GetParam(project, "PROJECT_KEY");
                        if (v.Length == 0)
                            v = ProjectEnv.MakeProjectSlug(project.Name);
                    }
                    else if (IsPathOrFormatKey(key))
                        v = SuggestPathValue(project, key) ?? "";
                    // ports: only from parameters (no stack-default copy)
                    else if (key.EndsWith("_PORT", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (v.Length == 0)
                    {
                        // Empty EXTENSION_PATHS only when the user has the row in «Параметры»
                        if (String.Equals(key, "CODE_METADATA_EXTENSION_PATHS", StringComparison.OrdinalIgnoreCase) &&
                            HasParam(project, key))
                            updates[key] = v;
                        continue;
                    }
                    updates[key] = v;
                }
            }

            // Also allow any other *_PORT present in Parameters but missing from file
            if (project.Parameters != null)
            {
                foreach (ProjectParameter p in project.Parameters)
                {
                    if (p == null || String.IsNullOrEmpty(p.Name))
                        continue;
                    if (!p.Name.Trim().EndsWith("_PORT", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (fileValues.ContainsKey(p.Name) || updates.ContainsKey(p.Name))
                        continue;
                    string v = p.Value ?? "";
                    if (v.Length == 0)
                        continue;
                    updates[p.Name.Trim()] = v;
                }
            }
            return updates;
        }

        private static bool IsPathOrFormatKey(string key)
        {
            foreach (string n in PathParameterNames)
            {
                if (String.Equals(n, key, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool ContainsIgnoreCase(HashSet<string> set, string key)
        {
            if (set == null || String.IsNullOrEmpty(key))
                return false;
            if (set.Contains(key))
                return true;
            foreach (string s in set)
            {
                if (String.Equals(s, key, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static void WriteConfigEnvFile(
            string file, Dictionary<string, string> values, string projectName, bool isNew)
        {
            // Stable order for managed keys; unknown keys appended alphabetically
            string[] order = new string[]
            {
                "PROJECT_NAME", "PROJECT_SLUG",
                "PATH_CODE", "PATH_EXTENSIONS", "PATH_METADATA", "PATH_BASES_PROJECT",
                "CODE_METADATA_SOURCE_FORMAT", "CODE_METADATA_INDEX_EXTENSIONS", "CODE_METADATA_EXTENSION_PATHS",
                "EDT_MCP_PORT", "CODE_METADATA_PORT", "GRAPH_PORT", "NEO4J_HTTP_PORT", "NEO4J_BOLT_PORT"
            };
            Dictionary<string, bool> written = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            StringBuilder sb = new StringBuilder();
            if (isNew)
            {
                sb.Append("# MCP Launcher — config.env проекта ");
                sb.Append(projectName ?? "");
                sb.Append("\r\n");
                sb.Append("# Создано автоматически. Секреты и LICENSE_KEY — в stack\\shared\\config.env.\r\n");
                sb.Append("\r\n");
            }

            foreach (string key in order)
            {
                string v;
                if (!values.TryGetValue(key, out v))
                    continue;
                sb.Append(key).Append('=').Append(v ?? "").Append("\r\n");
                written[key] = true;
            }

            List<string> rest = new List<string>();
            foreach (KeyValuePair<string, string> kv in values)
            {
                if (written.ContainsKey(kv.Key))
                    continue;
                // Never write secrets into a freshly structured block from parameters —
                // but preserve whatever was already in the file (already in values).
                rest.Add(kv.Key);
            }
            rest.Sort(StringComparer.OrdinalIgnoreCase);
            if (rest.Count > 0)
                sb.Append("\r\n");
            foreach (string key in rest)
            {
                string v;
                values.TryGetValue(key, out v);
                sb.Append(key).Append('=').Append(v ?? "").Append("\r\n");
            }

            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
        }

        /// <summary>
        /// Copies a template file, replacing __PROJECT_NAME__ while preserving the original
        /// encoding and BOM (required for Windows PowerShell 5 scripts).
        /// </summary>
        private static void CopyTemplateFile(
            string templateRoot, string stackFolder, string relative, string projectName, Result result)
        {
            string src = Path.Combine(templateRoot, relative);
            string dst = Path.Combine(stackFolder, relative);
            if (File.Exists(dst))
                return;
            if (!File.Exists(src))
                return;
            string dstDir = Path.GetDirectoryName(dst);
            if (!String.IsNullOrEmpty(dstDir) && !Directory.Exists(dstDir))
                Directory.CreateDirectory(dstDir);

            byte[] raw = File.ReadAllBytes(src);
            int bomLen = 0;
            Encoding enc = DetectEncoding(raw, out bomLen);
            string text;
            if (bomLen > 0)
                text = enc.GetString(raw, bomLen, raw.Length - bomLen);
            else
                text = enc.GetString(raw);

            string name = projectName ?? "";
            if (text.IndexOf("__PROJECT_NAME__", StringComparison.Ordinal) >= 0)
                text = text.Replace("__PROJECT_NAME__", name);

            byte[] body = enc.GetBytes(text);
            byte[] output;
            if (bomLen > 0)
            {
                output = new byte[bomLen + body.Length];
                Buffer.BlockCopy(raw, 0, output, 0, bomLen);
                Buffer.BlockCopy(body, 0, output, bomLen, body.Length);
            }
            else
                output = body;
            File.WriteAllBytes(dst, output);
            result.Log.Add("скопирован " + relative + " из шаблона");
            result.Changed = true;
        }

        private static Encoding DetectEncoding(byte[] raw, out int bomLength)
        {
            bomLength = 0;
            if (raw == null || raw.Length == 0)
                return new UTF8Encoding(false);
            if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            {
                bomLength = 3;
                return new UTF8Encoding(true);
            }
            if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
            {
                bomLength = 2;
                return Encoding.Unicode; // UTF-16 LE
            }
            if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF)
            {
                bomLength = 2;
                return Encoding.BigEndianUnicode;
            }
            // No BOM: treat as UTF-8 (scripts without BOM stay without BOM)
            return new UTF8Encoding(false);
        }

        private static void CreateDirIfMissing(string path, string label, Result result)
        {
            if (String.IsNullOrEmpty(path))
                return;
            try
            {
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                    result.Log.Add("создана папка " + label + ": " + path);
                    result.Changed = true;
                }
            }
            catch (Exception ex)
            {
                result.Log.Add("не удалось создать " + label + " (" + path + "): " + ex.Message);
            }
        }

        private static string SafeFilePart(string name)
        {
            string s = Regex.Replace(name ?? "project", @"[^\w\-]+", "_");
            if (s.Length == 0)
                s = "project";
            if (s.Length > 40)
                s = s.Substring(0, 40);
            return s;
        }
    }
}

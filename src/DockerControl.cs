using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace MCPLauncher
{
    /// <summary>
    /// Log callback of the docker helpers. level: 0 = normal, 1 = success, 2 = warning, 3 = error, 4 = detail.
    /// </summary>
    public delegate void DockerLog(string message, int level);

    /// <summary>
    /// Result of one docker CLI call.
    /// </summary>
    public class DockerResult
    {
        public int ExitCode = -1;
        public string Output = "";
        public string Error = "";
        public bool TimedOut;

        public bool Ok
        {
            get { return !TimedOut && ExitCode == 0; }
        }

        /// <summary>
        /// Short error text for the log (stderr, otherwise stdout).
        /// </summary>
        public string Message
        {
            get
            {
                if (TimedOut)
                    return "команда не завершилась вовремя";
                string t = (Error ?? "").Trim();
                if (t.Length == 0)
                    t = (Output ?? "").Trim();
                if (t.Length > 400)
                    t = t.Substring(0, 400) + "...";
                return t.Length > 0 ? t : ("код " + ExitCode);
            }
        }
    }

    /// <summary>
    /// One docker container (running or stopped) from "docker inspect".
    /// </summary>
    public class DockerContainer
    {
        public string Name = "";
        public string State = "";          // running / exited / created / restarting / paused / dead
        public string RestartPolicy = "";  // no / always / unless-stopped / on-failure
        public string Image = "";
        public List<int> HostPorts = new List<int>();
        public Dictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public bool IsRunning
        {
            get { return State == "running" || State == "restarting"; }
        }

        public bool IsBackup
        {
            get { return Name.IndexOf("_backup_", StringComparison.OrdinalIgnoreCase) >= 0; }
        }

        public string Label(string key)
        {
            string v;
            return Labels.TryGetValue(key, out v) ? (v ?? "") : "";
        }

        public string ComposeProject
        {
            get { return Label("com.docker.compose.project"); }
        }

        /// <summary>
        /// Container of the multi-project stack (label mcp.scope=shared or compose project mcp-shared).
        /// </summary>
        public bool IsShared
        {
            get
            {
                return String.Equals(Label("mcp.scope"), "shared", StringComparison.OrdinalIgnoreCase) ||
                       String.Equals(ComposeProject, "mcp-shared", StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Project slug of the container ("" for shared / unknown containers).
        /// </summary>
        public string Slug
        {
            get
            {
                if (IsShared)
                    return "";
                string p = Label("mcp.project");
                if (p.Length > 0)
                    return p.ToLowerInvariant();
                return DockerOwnership.ExtractSlug(Name, ComposeProject);
            }
        }
    }

    /// <summary>
    /// Thin wrapper over the docker CLI (docker.exe from Docker Desktop): hidden window,
    /// captured output, timeouts. All container work of the launcher goes through here;
    /// no PowerShell scripts are used.
    /// </summary>
    public static class DockerCli
    {
        public static DockerResult Run(string arguments, int timeoutMs)
        {
            return Run(arguments, timeoutMs, null);
        }

        public static DockerResult Run(string arguments, int timeoutMs, string workingDirectory)
        {
            return Run(arguments, timeoutMs, workingDirectory, null);
        }

        /// <summary>
        /// env: extra environment variables for docker (e.g. COMPOSE_IGNORE_ORPHANS), may be null.
        /// </summary>
        public static DockerResult Run(string arguments, int timeoutMs, string workingDirectory, Dictionary<string, string> env)
        {
            DockerResult result = new DockerResult();
            StringBuilder output = new StringBuilder();
            StringBuilder error = new StringBuilder();
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "docker";
                psi.Arguments = arguments;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
                if (!String.IsNullOrEmpty(workingDirectory))
                    psi.WorkingDirectory = workingDirectory;
                if (env != null)
                {
                    foreach (KeyValuePair<string, string> kv in env)
                        psi.EnvironmentVariables[kv.Key] = kv.Value;
                }

                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs a)
                    {
                        if (a.Data != null) { lock (output) { output.AppendLine(a.Data); } }
                    };
                    p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs a)
                    {
                        if (a.Data != null) { lock (error) { error.AppendLine(a.Data); } }
                    };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        result.TimedOut = true;
                    }
                    else
                    {
                        p.WaitForExit();
                        result.ExitCode = p.ExitCode;
                    }
                }
            }
            catch (Exception ex)
            {
                result.ExitCode = -1;
                lock (error) { error.AppendLine("docker не запустился: " + ex.Message); }
            }
            lock (output) { result.Output = output.ToString(); }
            lock (error) { result.Error = error.ToString(); }
            return result;
        }

        /// <summary>
        /// Quotes one argument for the Windows command line (CommandLineToArgvW rules).
        /// </summary>
        public static string Quote(string arg)
        {
            if (arg == null)
                arg = "";
            if (arg.Length > 0 && arg.IndexOfAny(new char[] { ' ', '\t', '"' }) < 0)
                return arg;
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }
                if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                }
                else
                {
                    sb.Append('\\', backslashes);
                    sb.Append(c);
                }
                backslashes = 0;
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        public static string JoinArgs(IList<string> args)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string a in args)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(Quote(a));
            }
            return sb.ToString();
        }

        private static readonly Regex SecretName = new Regex(@"(KEY|TOKEN|PASSWORD|SECRET|PASS|AUTH)", RegexOptions.IgnoreCase);

        /// <summary>
        /// Command line for the log: values of secret-looking -e variables are hidden.
        /// </summary>
        public static string ForLog(IList<string> args)
        {
            List<string> safe = new List<string>();
            for (int i = 0; i < args.Count; i++)
            {
                string a = args[i];
                if (i > 0 && (args[i - 1] == "-e" || args[i - 1] == "--env"))
                {
                    int eq = a.IndexOf('=');
                    if (eq > 0 && SecretName.IsMatch(a.Substring(0, eq)))
                        a = a.Substring(0, eq) + "=***";
                }
                safe.Add(a);
            }
            return "docker " + JoinArgs(safe);
        }

        public static bool IsDockerRunning()
        {
            DockerResult r = Run("info --format \"{{.ServerVersion}}\"", 10000);
            return r.Ok;
        }

        /// <summary>
        /// All containers (running and stopped) with state, restart policy, published host
        /// ports (from HostConfig, so stopped containers have them too) and labels.
        /// Returns null if docker could not be queried (error is set).
        /// </summary>
        public static List<DockerContainer> InspectAll(out string error)
        {
            error = "";
            List<DockerContainer> list = new List<DockerContainer>();
            DockerResult ids = Run("ps -aq", 15000);
            if (!ids.Ok)
            {
                error = "docker ps: " + ids.Message;
                return null;
            }
            List<string> idList = new List<string>();
            foreach (string raw in ids.Output.Split(new char[] { '\r', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                idList.Add(raw.Trim());
            if (idList.Count == 0)
                return list;

            string format = "{{.Name}}|{{.State.Status}}|{{.HostConfig.RestartPolicy.Name}}|{{.Config.Image}}|" +
                            "{{range .HostConfig.PortBindings}}{{range .}}{{.HostPort}};{{end}}{{end}}|{{json .Config.Labels}}";
            DockerResult r = Run("inspect --format " + Quote(format) + " " + String.Join(" ", idList.ToArray()), 20000);
            if (!r.Ok && r.Output.Trim().Length == 0)
            {
                error = "docker inspect: " + r.Message;
                return null;
            }
            JavaScriptSerializer ser = new JavaScriptSerializer();
            foreach (string raw in r.Output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = raw.Split(new char[] { '|' }, 6);
                if (parts.Length < 6)
                    continue;
                DockerContainer c = new DockerContainer();
                c.Name = parts[0].Trim().TrimStart('/');
                c.State = parts[1].Trim().ToLowerInvariant();
                c.RestartPolicy = parts[2].Trim();
                c.Image = parts[3].Trim();
                foreach (string ps in parts[4].Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int port;
                    if (Int32.TryParse(ps.Trim(), out port) && port > 0 && !c.HostPorts.Contains(port))
                        c.HostPorts.Add(port);
                }
                try
                {
                    string json = parts[5].Trim();
                    if (json.Length > 0 && json != "null")
                    {
                        Dictionary<string, object> labels = ser.Deserialize<Dictionary<string, object>>(json);
                        if (labels != null)
                        {
                            foreach (KeyValuePair<string, object> kv in labels)
                                c.Labels[kv.Key] = kv.Value == null ? "" : kv.Value.ToString();
                        }
                    }
                }
                catch (Exception) { }
                list.Add(c);
            }
            return list;
        }

        public static DockerContainer Find(List<DockerContainer> all, string name)
        {
            if (all == null)
                return null;
            foreach (DockerContainer c in all)
            {
                if (String.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                    return c;
            }
            return null;
        }

        /// <summary>
        /// Container health and running status from "docker inspect".
        /// </summary>
        public class ContainerHealth
        {
            public bool Found;              // Container exists
            public bool Running;            // State.Running == true
            public bool HasHealthcheck;     // Container has a healthcheck configured
            public string HealthStatus;     // healthy / unhealthy / starting / none
            public int ExitCode;            // State.ExitCode
            public string Error;            // Error message if inspect failed
        }

        /// <summary>
        /// Inspects one container for health/running status.
        /// </summary>
        public static ContainerHealth InspectHealth(string name)
        {
            ContainerHealth h = new ContainerHealth();
            h.Found = false;
            h.Running = false;
            h.HasHealthcheck = false;
            h.HealthStatus = "";
            h.ExitCode = 0;
            h.Error = "";

            string format = "{{.State.Running}}|{{.State.ExitCode}}|{{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}";
            DockerResult r = Run("inspect --format " + Quote(format) + " " + Quote(name), 15000);
            if (!r.Ok)
            {
                if (r.Output.Contains("No such object") || r.Output.Contains("Error: No such"))
                {
                    h.Error = "контейнер не найден";
                    return h;
                }
                h.Error = r.Message;
                return h;
            }

            string[] parts = r.Output.Trim().Split('|');
            if (parts.Length < 3)
            {
                h.Error = "неожиданный формат вывода docker inspect";
                return h;
            }

            h.Found = true;
            h.Running = String.Equals(parts[0].Trim(), "true", StringComparison.OrdinalIgnoreCase);
            Int32.TryParse(parts[1].Trim(), out h.ExitCode);
            h.HealthStatus = parts[2].Trim().ToLowerInvariant();
            h.HasHealthcheck = h.HealthStatus != "none" && h.HealthStatus.Length > 0;

            return h;
        }

        /// <summary>
        /// Waits for container to become ready (healthy if healthcheck configured, running otherwise).
        /// Returns true if ready, false if timed out or container failed.
        /// </summary>
        public static bool WaitForContainerReady(string name, int timeoutSeconds, Action<string, int> log)
        {
            int pollIntervalMs = 2000;
            int elapsed = 0;
            int maxMs = timeoutSeconds * 1000;

            while (elapsed < maxMs)
            {
                ContainerHealth h = InspectHealth(name);
                if (!h.Found)
                {
                    if (log != null)
                        log("Контейнер " + name + " не найден", 3);
                    return false;
                }

                if (!h.Running)
                {
                    if (h.ExitCode != 0)
                    {
                        if (log != null)
                            log("Контейнер " + name + " остановился с кодом " + h.ExitCode, 3);
                        return false;
                    }
                    if (log != null)
                        log("Контейнер " + name + " не запущен", 3);
                    return false;
                }

                if (!h.HasHealthcheck)
                {
                    return true;
                }

                if (h.HealthStatus == "healthy")
                {
                    return true;
                }

                if (h.HealthStatus == "unhealthy")
                {
                    if (log != null)
                        log("Контейнер " + name + " нездоров (unhealthy)", 3);
                    return false;
                }

                Thread.Sleep(pollIntervalMs);
                elapsed += pollIntervalMs;
            }

            if (log != null)
                log("Превышено время ожидания готовности " + name + " (" + timeoutSeconds + " с)", 2);
            return false;
        }
    }

    /// <summary>
    /// Reads KEY=VALUE files of the stack (same rules as Read-EnvFile of the old McpStack.ps1).
    /// Values may be secrets (license keys): they are only passed to docker, never logged.
    /// </summary>
    public static class EnvFile
    {
        public static Dictionary<string, string> Read(string path)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(path))
                    return result;
                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#"))
                        continue;
                    int idx = line.IndexOf('=');
                    if (idx < 1)
                        continue;
                    result[line.Substring(0, idx).Trim()] = line.Substring(idx + 1).Trim();
                }
            }
            catch (Exception) { }
            return result;
        }

        /// <summary>
        /// Later maps win; empty values never overwrite (Merge-EnvMaps).
        /// </summary>
        public static Dictionary<string, string> Merge(params Dictionary<string, string>[] maps)
        {
            Dictionary<string, string> merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, string> map in maps)
            {
                if (map == null) continue;
                foreach (KeyValuePair<string, string> kv in map)
                {
                    if (!String.IsNullOrEmpty(kv.Value))
                        merged[kv.Key] = kv.Value;
                }
            }
            return merged;
        }

        public static string Get(Dictionary<string, string> map, string key, string def)
        {
            string v;
            if (map != null && map.TryGetValue(key, out v) && v != null)
                return v;
            return def;
        }
    }

    /// <summary>
    /// Everything about one launcher project that the docker logic needs: stack folders,
    /// slug, merged configuration (stack\shared\config.env + project config.env + the
    /// project «Параметры») and the names of the project's own containers.
    /// </summary>
    public class StackProject
    {
        public ProjectConfig Project;
        public string StackRoot = "";      // <MCP>\stack
        public string StackFolder = "";    // <MCP>\stack\projects\<Name> (or «Папка стека»)
        public string Slug = "";
        public ProjectEnv Env;             // {PARAM} resolution (ports etc.)
        public Dictionary<string, string> Shared;   // stack\shared\config.env
        public Dictionary<string, string> Config;   // shared + project config.env + parameters

        public string CodeMetaName = "";
        public string GraphName = "";
        public string Neo4jName = "";

        public static StackProject Create(ProjectConfig project)
        {
            StackProject sp = new StackProject();
            sp.Project = project;
            string root = SettingsManager.Current.McpRootPath ?? "";
            sp.StackRoot = Path.Combine(root, "stack");
            sp.StackFolder = project.GetEffectiveStackFolder(root);
            sp.Env = ProjectEnv.Load(project);
            sp.Shared = EnvFile.Read(Path.Combine(Path.Combine(sp.StackRoot, "shared"), "config.env"));
            Dictionary<string, string> own = EnvFile.Read(Path.Combine(sp.StackFolder, "config.env"));
            Dictionary<string, string> pars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (project.Parameters != null)
            {
                foreach (ProjectParameter p in project.Parameters)
                {
                    if (p != null && !String.IsNullOrEmpty(p.Name) && !String.IsNullOrEmpty(p.Value))
                        pars[p.Name.Trim()] = p.Value.Trim();
                }
            }
            sp.Config = EnvFile.Merge(sp.Shared, own, pars);

            string slug = EnvFile.Get(own, "PROJECT_SLUG", "");
            if (slug.Length == 0)
                slug = Path.GetFileName(sp.StackFolder.TrimEnd('\\', '/'));
            sp.Slug = slug.ToLowerInvariant();

            sp.CodeMetaName = EnvFile.Get(sp.Config, "CODEMETADATA_CONTAINER_NAME", "");
            if (sp.CodeMetaName.Length == 0)
                sp.CodeMetaName = "1c_code_metadata_mcp__" + sp.Slug;
            sp.GraphName = "1c_graph_metadata__" + sp.Slug;
            sp.Neo4jName = "neo4j__" + sp.Slug;
            return sp;
        }

        public int Port(string name)
        {
            return Env.GetInt(name);
        }

        public string ProjectName
        {
            get { return Path.GetFileName(StackFolder.TrimEnd('\\', '/')); }
        }
    }

    /// <summary>
    /// Which docker containers serve which launcher servers, and how missing containers
    /// are created. Replaces stack\scripts\start-shared.ps1, start-project.ps1 and
    /// stop-project.ps1: the launcher starts/stops only the containers it needs.
    /// </summary>
    public static class StackContainers
    {
        public const string GraphPrefix = "1c_graph_metadata";

        // Containers of the multi-project stack by their (default) host port.
        public static readonly string[] SharedNames = new string[]
        {
            "1c_syntaxcheck_mcp", "1c_help_mcp", "1c_templates_mcp", "1c_code_checker", "1c_ssl_mcp", "qa-mcp", "1c_kd20_mcp"
        };

        public static int SharedPort(Dictionary<string, string> shared, string name)
        {
            switch (name)
            {
                case "1c_syntaxcheck_mcp": return 8002;
                case "1c_help_mcp": return 8003;
                case "1c_templates_mcp": return 8004;
                case "1c_code_checker": return 8007;
                case "1c_ssl_mcp": return 8008;
                case "qa-mcp": return ParseInt(EnvFile.Get(shared, "QA_HTTP_PORT", "8020"), 8020);
                case "1c_kd20_mcp": return ParseInt(EnvFile.Get(shared, "KD20_HTTP_PORT", "8009"), 8009);
            }
            return 0;
        }

        private static int ParseInt(string s, int def)
        {
            int n;
            return Int32.TryParse(s, out n) ? n : def;
        }

        /// <summary>
        /// Containers that must run before this one (graph metadata needs its neo4j).
        /// </summary>
        public static List<string> Dependencies(string name)
        {
            List<string> deps = new List<string>();
            if (name.StartsWith(GraphPrefix, StringComparison.OrdinalIgnoreCase))
                deps.Add("neo4j" + name.Substring(GraphPrefix.Length));
            return deps;
        }

        /// <summary>
        /// Container name(s) of one Local Docker server of the project.
        /// 1) «Контейнер Docker» of the catalog entry (template with {PARAM});
        /// 2) the container that publishes the server's port (preferring this project's
        ///    container for project servers; another project's container is never chosen);
        /// 3) the standard names of the stack (by port).
        /// how: short description for the log.
        /// </summary>
        public static List<string> Resolve(StackProject sp, McpServerInfo s, List<DockerContainer> all, out string how)
        {
            List<string> names = new List<string>();
            how = "";

            CatalogServer entry = String.IsNullOrEmpty(s.CatalogId) ? null : CatalogManager.Current.Find(s.CatalogId);
            if (entry != null && !String.IsNullOrEmpty(entry.ContainerName))
            {
                string resolved = sp.Env.Resolve(entry.ContainerName);
                foreach (string part in resolved.Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string n = part.Trim();
                    if (n.IndexOf('{') >= 0)
                    {
                        how = "в шаблоне контейнера «" + entry.ContainerName + "» не заполнен параметр";
                        names.Clear();
                        return names;
                    }
                    if (!names.Contains(n))
                        names.Add(n);
                }
                if (names.Count > 0)
                {
                    how = "из справочника";
                    return names;
                }
            }

            bool isProject = s.Scope == McpServerScope.Project;
            if (s.Port > 0 && all != null)
            {
                DockerContainer best = null;
                int bestScore = -1;
                foreach (DockerContainer c in all)
                {
                    if (c.IsBackup || !c.HostPorts.Contains(s.Port))
                        continue;
                    int score;
                    if (isProject)
                    {
                        if (!String.Equals(c.Slug, sp.Slug, StringComparison.OrdinalIgnoreCase))
                            continue;   // another project's container: never touch it
                        score = c.IsRunning ? 2 : 1;
                    }
                    else
                    {
                        score = (c.IsShared ? 2 : 0) + (c.IsRunning ? 1 : 0);
                    }
                    if (score > bestScore)
                    {
                        best = c;
                        bestScore = score;
                    }
                }
                if (best != null)
                {
                    names.Add(best.Name);
                    how = "по порту " + s.Port;
                    return names;
                }
            }

            if (isProject)
            {
                if (s.Port > 0 && s.Port == sp.Port("CODE_METADATA_PORT"))
                    names.Add(sp.CodeMetaName);
                else if (s.Port > 0 && s.Port == sp.Port("GRAPH_PORT"))
                    names.Add(sp.GraphName);
            }
            else
            {
                foreach (string n in SharedNames)
                {
                    if (s.Port > 0 && SharedPort(sp.Shared, n) == s.Port)
                    {
                        names.Add(n);
                        break;
                    }
                }
            }
            if (names.Count > 0)
                how = "стандартное имя стека";
            else
                how = "контейнер не найден (порт " + s.Port + "); укажите «Контейнер Docker» в справочнике";
            return names;
        }

        /// <summary>
        /// True if the launcher knows how to create this container from the stack settings.
        /// </summary>
        public static bool CanCreate(StackProject sp, string name)
        {
            if (Array.IndexOf(SharedNames, name) >= 0)
                return true;
            return String.Equals(name, sp.CodeMetaName, StringComparison.OrdinalIgnoreCase) ||
                   String.Equals(name, sp.GraphName, StringComparison.OrdinalIgnoreCase) ||
                   String.Equals(name, sp.Neo4jName, StringComparison.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------------
        // Creation (same arguments as the old lib\McpStack.ps1)
        // ------------------------------------------------------------------

        private static string ReleaseChannel(Dictionary<string, string> cfg)
        {
            return EnvFile.Get(cfg, "RELEASE_CHANNEL", "stable").ToLowerInvariant() == "beta" ? "beta" : "stable";
        }

        private static string ImageTag(Dictionary<string, string> cfg, string server)
        {
            string explicitTag = EnvFile.Get(cfg, "IMAGE_TAG", "");
            if (explicitTag.Trim().Length > 0)
                return explicitTag;
            string channel = ReleaseChannel(cfg);
            string variant = EnvFile.Get(cfg, "IMAGE_VARIANT", "latest");
            if (variant.Trim().Length == 0) variant = "latest";
            if (server == "syntax")
                return channel == "beta" ? "latest-beta" : "latest";
            if (server == "codechecker" && variant == "light" && channel != "beta")
                return "latest";
            if (channel == "beta" && !variant.EndsWith("-beta"))
                return variant + "-beta";
            return variant;
        }

        private static string LicenseKey(Dictionary<string, string> cfg, string server)
        {
            string name = "LICENSE_KEY_" + server;
            if (ReleaseChannel(cfg) == "beta")
            {
                string beta = EnvFile.Get(cfg, name + "_BETA", "");
                if (beta.Trim().Length > 0)
                    return beta;
            }
            return EnvFile.Get(cfg, name, "");
        }

        private static void AddEmbedding(Dictionary<string, string> cfg, List<string> a)
        {
            string key = EnvFile.Get(cfg, "EMBEDDING_API_KEY", "");
            if (key.Trim().Length == 0)
                return;
            a.Add("-e"); a.Add("EMBEDDING_API_BASE=" + EnvFile.Get(cfg, "EMBEDDING_API_BASE", ""));
            a.Add("-e"); a.Add("EMBEDDING_API_KEY=" + key);
            a.Add("-e"); a.Add("EMBEDDING_MODEL=" + EnvFile.Get(cfg, "EMBEDDING_MODEL", ""));
        }

        private static List<string> RunHead(Dictionary<string, string> cfg, string name, bool gpu, params string[] extra)
        {
            List<string> a = new List<string>();
            a.Add("run"); a.Add("-d");
            if (gpu && EnvFile.Get(cfg, "USE_GPU", "") == "true")
            {
                a.Add("--gpus"); a.Add("all");
            }
            a.Add("--name"); a.Add(name);
            a.AddRange(extra);
            a.Add("--restart"); a.Add("no");
            return a;
        }

        private static void AddLabels(List<string> a, string scope, string slug)
        {
            a.Add("--label"); a.Add("mcp.stack=1c");
            a.Add("--label"); a.Add("mcp.scope=" + scope);
            if (scope == "shared")
            {
                a.Add("--label"); a.Add("com.docker.compose.project=mcp-shared");
            }
            else if (!String.IsNullOrEmpty(slug))
            {
                a.Add("--label"); a.Add("mcp.project=" + slug);
                a.Add("--label"); a.Add("com.docker.compose.project=mcp-" + slug);
            }
        }

        private static void EnsureDir(string path)
        {
            if (!String.IsNullOrEmpty(path) && !Directory.Exists(path))
                Directory.CreateDirectory(path);
        }

        /// <summary>
        /// "docker run" arguments of a multi-project container, null (with reason) if it
        /// cannot be created (missing license key / settings).
        /// </summary>
        public static List<string> BuildSharedRunArgs(StackProject sp, string name, out string reason)
        {
            reason = "";
            Dictionary<string, string> cfg = sp.Shared;
            string bases = EnvFile.Get(cfg, "PATH_BASES", "");
            if (bases.Length == 0)
            {
                reason = "в stack\\shared\\config.env не задан PATH_BASES";
                return null;
            }
            const string bind = "127.0.0.1";
            string tag = ImageTag(cfg, "");
            List<string> a;
            switch (name)
            {
                case "1c_syntaxcheck_mcp":
                    a = RunHead(cfg, name, true);
                    AddLabels(a, "shared", "");
                    a.AddRange(new string[] { "-e", "LICENSE_KEY=" + LicenseKey(cfg, "SYNTAX"), "-e", "USESSE=false",
                        // Session limits: Grok Build polls GET /mcp every ~3 s (gets 406), and the server
                        // still opens a session per request; without a TTL they pile up to the cap of 64.
                        "-e", "MCP_SESSION_IDLE_TTL_SECONDS=" + EnvFile.Get(cfg, "SYNTAX_SESSION_IDLE_TTL_SECONDS", "120"),
                        "-e", "MCP_SESSION_REAP_INTERVAL_SECONDS=" + EnvFile.Get(cfg, "SYNTAX_SESSION_REAP_INTERVAL_SECONDS", "30"),
                        "-e", "MCP_SESSION_MAX_CONCURRENT=" + EnvFile.Get(cfg, "SYNTAX_SESSION_MAX_CONCURRENT", "256"),
                        "-p", bind + ":8002:8002", "comol/1c_syntaxcheck_mcp:" + ImageTag(cfg, "syntax") });
                    return a;
                case "1c_help_mcp":
                    EnsureDir(Path.Combine(bases, "mcp_docs"));
                    a = RunHead(cfg, name, true);
                    AddLabels(a, "shared", "");
                    a.AddRange(new string[] { "-e", "LICENSE_KEY=" + LicenseKey(cfg, "HELP"), "-e", "1C_BIN_PATH=/1c_docs",
                        "-e", "RESET_CACHE=false", "-e", "RESET_DATABASE=false", "-e", "USESSE=false",
                        "-p", bind + ":8003:8003",
                        "-v", EnvFile.Get(cfg, "PATH_1C_BIN", "") + ":/1c_docs",
                        "-v", bases + "/mcp_docs:/app/index" });
                    AddEmbedding(cfg, a);
                    a.Add("comol/1c_help_mcp:" + tag);
                    return a;
                case "1c_templates_mcp":
                    EnsureDir(Path.Combine(bases, "mcp_templates"));
                    a = RunHead(cfg, name, true);
                    AddLabels(a, "shared", "");
                    a.AddRange(new string[] { "-e", "LICENSE_KEY=" + LicenseKey(cfg, "TEMPLATES"),
                        "-e", "RESET_CACHE=false", "-e", "RESET_DATABASE=false", "-e", "USESSE=false",
                        "-p", bind + ":8004:8004", "-v", bases + "/mcp_templates:/app/chroma_db" });
                    AddEmbedding(cfg, a);
                    a.Add("comol/template-search-mcp:" + tag);
                    return a;
                case "1c_code_checker":
                {
                    string envFile = EnvFile.Get(cfg, "ONEC_AI_TOKEN_ENV_FILE", "");
                    if (envFile.Trim().Length == 0)
                        envFile = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mcp-secrets"), "1c-code-checker.env");
                    if (!File.Exists(envFile))
                    {
                        reason = "не найден env-файл токена 1CCodeChecker (" + envFile + ")";
                        return null;
                    }
                    a = RunHead(cfg, name, true);
                    AddLabels(a, "shared", "");
                    a.AddRange(new string[] { "--env-file", envFile, "-e", "LICENSE_KEY=" + LicenseKey(cfg, "CODECHECKER"),
                        "-e", "USESSE=false", "-p", bind + ":8007:8007", "comol/1c-code-checker:" + ImageTag(cfg, "codechecker") });
                    return a;
                }
                case "1c_ssl_mcp":
                    EnsureDir(Path.Combine(bases, "mcp_ssl"));
                    a = RunHead(cfg, name, true);
                    AddLabels(a, "shared", "");
                    a.AddRange(new string[] { "-e", "LICENSE_KEY=" + LicenseKey(cfg, "SSL"),
                        "-e", "SSL_VERSION=" + EnvFile.Get(cfg, "SSL_VERSION", ""),
                        "-e", "RESET_CACHE=false", "-e", "RESET_DATABASE=false", "-e", "USESSE=false",
                        "-p", bind + ":8008:8008", "-v", bases + "/mcp_ssl:/app/zvec_db" });
                    AddEmbedding(cfg, a);
                    a.Add("comol/mcp_ssl_server:" + tag);
                    return a;
                case "qa-mcp":
                {
                    string key = LicenseKey(cfg, "QA");
                    if (key.Trim().Length == 0)
                    {
                        reason = "пустой LICENSE_KEY_QA";
                        return null;
                    }
                    EnsureDir(Path.Combine(bases, "qa"));
                    a = RunHead(cfg, name, false, "--add-host", "host.docker.internal:host-gateway");
                    AddLabels(a, "shared", "");
                    a.AddRange(new string[] { "-e", "LICENSE_KEY=" + key, "-e", "MCP_QA_EXECUTOR=native",
                        "-e", "MCP_QA_TESTCLIENT=" + EnvFile.Get(cfg, "MCP_QA_TESTCLIENT", "host.docker.internal:1538"),
                        "-p", bind + ":" + EnvFile.Get(cfg, "QA_HTTP_PORT", "8020") + ":8020",
                        "-v", bases + "/qa:/data", EnvFile.Get(cfg, "QA_IMAGE", "comol/qa_mcp:latest") });
                    return a;
                }
                case "1c_kd20_mcp":
                {
                    string key = LicenseKey(cfg, "KD20");
                    string ws = EnvFile.Get(cfg, "KD20_WORKSPACE", "");
                    if (key.Trim().Length == 0 || ws.Trim().Length == 0)
                    {
                        reason = "пустой LICENSE_KEY_KD20 или KD20_WORKSPACE";
                        return null;
                    }
                    EnsureDir(ws);
                    string data = Path.Combine(bases, "kd20");
                    EnsureDir(data);
                    string kdTag = ImageTag(cfg, "") == "arm64" ? "arm64" : "latest";
                    string pathMap = ws + "=/workspace;" + data + "=/data";
                    string allowed = "/data;/workspace";
                    List<KeyValuePair<string, string>> mounts = Kd20RulesMounts(sp);
                    foreach (KeyValuePair<string, string> m in mounts)
                    {
                        EnsureDir(m.Key);
                        pathMap += ";" + m.Key + "=" + m.Value;
                        if (allowed.IndexOf(m.Value, StringComparison.Ordinal) < 0)
                            allowed += ";" + m.Value;
                    }
                    if (mounts.Count > 0 && allowed.IndexOf("/rules", StringComparison.Ordinal) < 0)
                        allowed += ";/rules";
                    a = RunHead(cfg, name, false, "--init", "--add-host", "host.docker.internal:host-gateway");
                    // RunHead puts --restart after the extra args; McpStack.ps1 had the same set of options
                    AddLabels(a, "shared", "");
                    a.AddRange(new string[] { "-e", "LICENSE_KEY=" + key, "-e", "KD20_PATH_MAP=" + pathMap,
                        "-e", "KD20_ALLOWED_ROOTS=" + allowed,
                        "-e", "KD20_SANDBOX_DATA_URL=" + EnvFile.Get(cfg, "KD20_SANDBOX_DATA_URL", ""),
                        "-p", bind + ":" + EnvFile.Get(cfg, "KD20_HTTP_PORT", "8009") + ":8009",
                        "-v", ws + ":/workspace:ro", "-v", data + ":/data" });
                    foreach (KeyValuePair<string, string> m in mounts)
                    {
                        a.Add("-v"); a.Add(m.Key + ":" + m.Value);
                    }
                    a.Add("comol/1c_conversion_data_mcp:" + kdTag);
                    return a;
                }
            }
            reason = "неизвестный контейнер общего стека";
            return null;
        }

        /// <summary>
        /// KD20_RULES_PATH of stack\shared\config.env and of every stack\projects\*\config.env,
        /// each mounted as /rules/&lt;leaf&gt; (host path -> container path).
        /// </summary>
        private static List<KeyValuePair<string, string>> Kd20RulesMounts(StackProject sp)
        {
            List<string> paths = new List<string>();
            AddRulePaths(paths, EnvFile.Get(sp.Shared, "KD20_RULES_PATH", ""));
            string projectsRoot = Path.Combine(sp.StackRoot, "projects");
            if (Directory.Exists(projectsRoot))
            {
                string[] dirs = Directory.GetDirectories(projectsRoot);
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                foreach (string dir in dirs)
                {
                    if (String.Equals(Path.GetFileName(dir), "_template", StringComparison.OrdinalIgnoreCase))
                        continue;
                    AddRulePaths(paths, EnvFile.Get(EnvFile.Read(Path.Combine(dir, "config.env")), "KD20_RULES_PATH", ""));
                }
            }
            List<KeyValuePair<string, string>> result = new List<KeyValuePair<string, string>>();
            Dictionary<string, bool> leaves = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (string hostPath in paths)
            {
                string leaf = Path.GetFileName(hostPath.TrimEnd('\\', '/'));
                if (String.IsNullOrEmpty(leaf) || leaves.ContainsKey(leaf))
                    continue;
                leaves[leaf] = true;
                result.Add(new KeyValuePair<string, string>(hostPath, "/rules/" + leaf));
            }
            return result;
        }

        private static void AddRulePaths(List<string> paths, string value)
        {
            foreach (string p in (value ?? "").Split(';'))
            {
                string t = p.Trim();
                if (t.Length > 0 && !paths.Contains(t))
                    paths.Add(t);
            }
        }

        private static string ProjectRoot(Dictionary<string, string> cfg)
        {
            string code = EnvFile.Get(cfg, "PATH_CODE", "");
            if (code.Length == 0)
                return code;
            string trimmed = code.TrimEnd('\\', '/');
            if (String.Equals(Path.GetFileName(trimmed), "src", StringComparison.OrdinalIgnoreCase))
            {
                string parent = Path.GetDirectoryName(trimmed);
                if (!String.IsNullOrEmpty(parent) && File.Exists(Path.Combine(parent, ".project")))
                    return parent;
            }
            return code;
        }

        private static string WorkspaceRoot(Dictionary<string, string> cfg, string projectRoot)
        {
            string ext = EnvFile.Get(cfg, "PATH_EXTENSIONS", "");
            if (ext.Trim().Length > 0)
                return ext;
            return Path.GetDirectoryName(projectRoot.TrimEnd('\\', '/')) ?? projectRoot;
        }

        /// <summary>
        /// "docker run" arguments of the project's code metadata container.
        /// </summary>
        public static List<string> BuildCodeMetaRunArgs(StackProject sp, out string reason)
        {
            reason = "";
            Dictionary<string, string> cfg = sp.Config;
            string root = ProjectRoot(cfg);
            if (root.Length == 0 || !Directory.Exists(root))
            {
                reason = "PATH_CODE не найден: " + root;
                return null;
            }
            string basesProject = EnvFile.Get(cfg, "PATH_BASES_PROJECT", "");
            if (basesProject.Length == 0)
            {
                reason = "в config.env проекта не задан PATH_BASES_PROJECT";
                return null;
            }
            string metadataDir = EnvFile.Get(cfg, "PATH_METADATA", "");
            if (metadataDir.Trim().Length > 0)
                EnsureDir(metadataDir);
            string dbPath = Path.Combine(basesProject, EnvFile.Get(cfg, "CODEMETADATA_DB_SUBDIR", "mcp_codemetadata"));
            EnsureDir(dbPath);
            string ws = WorkspaceRoot(cfg, root);
            int port = sp.Port("CODE_METADATA_PORT");

            List<string> a = RunHead(cfg, sp.CodeMetaName, true);
            AddLabels(a, "project", sp.Slug);
            a.AddRange(new string[] {
                "-e", "LICENSE_KEY=" + LicenseKey(cfg, "CODEMETADATA"),
                "-e", "CODE_PATH=/app/code",
                "-e", "SOURCE_FORMAT=" + EnvFile.Get(cfg, "CODE_METADATA_SOURCE_FORMAT", "edt"),
                "-e", "RESET_CACHE=false", "-e", "RESET_DATABASE=false", "-e", "USESSE=false",
                "-e", "INDEX_EXTENSIONS=" + EnvFile.Get(cfg, "CODE_METADATA_INDEX_EXTENSIONS", "false"),
                "-e", "EXTENSION_PATHS=" + EnvFile.Get(cfg, "CODE_METADATA_EXTENSION_PATHS", ""),
                "-e", "EXTENSION_DISCOVERY_DEPTH=0",
                "-p", "127.0.0.1:" + port + ":8000",
                "-v", root + ":/app/code:ro",
                "-v", ws + ":/app/extensions:ro",
                "-v", dbPath + ":/app/chroma_db" });
            AddEmbedding(cfg, a);
            a.Add("comol/1c_code_metadata_mcp:" + ImageTag(cfg, ""));
            return a;
        }

        private static string DockerPath(string p)
        {
            return (p ?? "").Replace('\\', '/');
        }

        /// <summary>
        /// Writes graph\.env of the project (as Update-ProjectGraphEnv did) and makes sure
        /// graph\docker-compose.yml exists (copied from projects\_template\graph).
        /// Returns the graph folder, null on error.
        /// </summary>
        public static string PrepareGraphCompose(StackProject sp, out string reason)
        {
            reason = "";
            Dictionary<string, string> cfg = sp.Config;
            string root = ProjectRoot(cfg);
            if (root.Length == 0 || !Directory.Exists(root))
            {
                reason = "PATH_CODE не найден: " + root;
                return null;
            }
            string basesProject = EnvFile.Get(cfg, "PATH_BASES_PROJECT", "");
            if (basesProject.Length == 0)
            {
                reason = "в config.env проекта не задан PATH_BASES_PROJECT";
                return null;
            }
            string graphDir = Path.Combine(sp.StackFolder, "graph");
            string compose = Path.Combine(graphDir, "docker-compose.yml");
            if (!File.Exists(compose))
            {
                string tpl = Path.Combine(Path.Combine(Path.Combine(Path.Combine(sp.StackRoot, "projects"), "_template"), "graph"), "docker-compose.yml");
                if (!File.Exists(tpl))
                {
                    reason = "нет docker-compose.yml ни в " + graphDir + ", ни в шаблоне " + tpl;
                    return null;
                }
                EnsureDir(graphDir);
                File.Copy(tpl, compose, false);
            }
            string ws = WorkspaceRoot(cfg, root);
            string neo4jData = Path.Combine(basesProject, "neo4j_data");
            string graphState = Path.Combine(basesProject, "mcp_graph");
            EnsureDir(neo4jData);
            EnsureDir(graphState);

            StringBuilder sb = new StringBuilder();
            Action<string, string> line = delegate(string k, string v) { sb.Append(k).Append('=').Append(v ?? "").Append('\n'); };
            line("LICENSE_KEY", LicenseKey(cfg, "GRAPH"));
            line("ADMIN_TOKEN", EnvFile.Get(cfg, "ADMIN_TOKEN", ""));
            line("IMAGE_TAG", ImageTag(cfg, ""));
            line("PROJECT_SLUG", sp.Slug);
            line("PROJECT_NAME", EnvFile.Get(cfg, "PROJECT_NAME", sp.ProjectName));
            line("METADATA_FILES_HOST_PATH", DockerPath(root));
            line("EXTENSIONS_HOST_PATH", DockerPath(ws));
            line("NEO4J_DATA_PATH", DockerPath(neo4jData));
            line("GRAPH_STATE_PATH", DockerPath(graphState));
            line("EXTENSION_CATALOG_ENABLED", EnvFile.Get(cfg, "EXTENSION_CATALOG_ENABLED", "true"));
            line("EXTENSION_CATALOG_SYNC", EnvFile.Get(cfg, "EXTENSION_CATALOG_SYNC", "true"));
            line("SOURCE_FORMAT", EnvFile.Get(cfg, "CODE_METADATA_SOURCE_FORMAT", "edt"));
            line("GRAPH_ONLY", EnvFile.Get(cfg, "GRAPH_ONLY", "true"));
            line("CALCULATE_BUSINESS_INFO", "false");
            line("OPENAI_API_KEY", EnvFile.Get(cfg, "CHAT_API_KEY", ""));
            line("OPENAI_API_BASE", EnvFile.Get(cfg, "CHAT_API_BASE", "https://routerai.ru/api/v1"));
            line("OPENAI_MODEL", EnvFile.Get(cfg, "CHAT_MODEL", "qwen/qwen3-235b-a22b"));
            line("EMBEDDING_API_KEY", EnvFile.Get(cfg, "EMBEDDING_API_KEY", ""));
            line("EMBEDDING_API_BASE", EnvFile.Get(cfg, "EMBEDDING_API_BASE", "https://routerai.ru/api/v1"));
            line("EMBEDDING_MODEL", EnvFile.Get(cfg, "EMBEDDING_MODEL", "qwen/qwen3-embedding-8b"));
            line("NEO4J_PASSWORD", "password123");
            line("GRAPH_PORT", sp.Port("GRAPH_PORT").ToString());
            line("NEO4J_HTTP_PORT", sp.Port("NEO4J_HTTP_PORT").ToString());
            line("NEO4J_BOLT_PORT", sp.Port("NEO4J_BOLT_PORT").ToString());
            File.WriteAllText(Path.Combine(graphDir, ".env"), sb.ToString(), new UTF8Encoding(false));
            return graphDir;
        }

        /// <summary>
        /// Compose project (= group in Docker Desktop) for the graph containers. New containers go
        /// into the project's single group "mcp-&lt;slug&gt;" together with code metadata. If the
        /// project's neo4j / graph container already exists under another compose project (old
        /// "mcp_graph_&lt;slug&gt;"), that name is kept, otherwise compose would hit the
        /// container_name conflict. All data are bind mounts under PATH_BASES_PROJECT, so the
        /// compose project name never changes where the data live.
        /// </summary>
        public static string GraphComposeProject(StackProject sp, List<DockerContainer> all)
        {
            foreach (string name in new string[] { sp.Neo4jName, sp.GraphName })
            {
                DockerContainer c = DockerCli.Find(all, name);
                if (c != null && c.ComposeProject.Length > 0)
                    return c.ComposeProject;
            }
            return ProjectGroup(sp);
        }

        /// <summary>
        /// The single Docker Desktop group of a launcher project: mcp-&lt;slug&gt;.
        /// </summary>
        public static string ProjectGroup(StackProject sp)
        {
            return "mcp-" + sp.Slug;
        }

        /// <summary>
        /// Creates missing containers (the launcher knows only the stack containers).
        /// Returns the names that were created.
        /// </summary>
        public static List<string> CreateMissing(StackProject sp, List<string> missing, DockerLog log)
        {
            List<string> created = new List<string>();
            bool graphDone = false;
            foreach (string name in missing)
            {
                string reason;
                bool isGraph = String.Equals(name, sp.GraphName, StringComparison.OrdinalIgnoreCase) ||
                               String.Equals(name, sp.Neo4jName, StringComparison.OrdinalIgnoreCase);
                if (isGraph)
                {
                    if (graphDone)
                        continue;
                    graphDone = true;
                    string graphDir = PrepareGraphCompose(sp, out reason);
                    if (graphDir == null)
                    {
                        log("Не могу создать " + name + ": " + reason, 3);
                        continue;
                    }
                    string err;
                    List<DockerContainer> existing = DockerCli.InspectAll(out err);
                    string composeProject = GraphComposeProject(sp, existing);
                    string args = "compose -p " + composeProject + " --env-file .env up -d";
                    log("Создание контейнеров GraphMetadata: (в " + graphDir + ") docker " + args, 0);
                    if (composeProject != ProjectGroup(sp))
                        log("Группа " + composeProject + " сохранена: в ней уже есть контейнер GraphMetadata/neo4j этого проекта", 4);
                    // The code metadata container shares the group but is not in the compose file:
                    // compose must not treat it as an orphan.
                    Dictionary<string, string> env = new Dictionary<string, string>();
                    env["COMPOSE_IGNORE_ORPHANS"] = "True";
                    DockerResult r = DockerCli.Run(args, 600000, graphDir, env);
                    if (r.Ok)
                    {
                        log("Созданы/запущены: " + sp.Neo4jName + ", " + sp.GraphName, 1);
                        created.Add(sp.Neo4jName);
                        created.Add(sp.GraphName);
                    }
                    else
                        log("docker compose up не удался: " + r.Message, 3);
                    continue;
                }

                List<string> runArgs;
                if (String.Equals(name, sp.CodeMetaName, StringComparison.OrdinalIgnoreCase))
                    runArgs = BuildCodeMetaRunArgs(sp, out reason);
                else
                    runArgs = BuildSharedRunArgs(sp, name, out reason);
                if (runArgs == null)
                {
                    log("Не могу создать " + name + ": " + reason, 3);
                    continue;
                }
                log("Создание контейнера: " + DockerCli.ForLog(runArgs), 0);
                DockerResult rr = DockerCli.Run(DockerCli.JoinArgs(runArgs), 900000);
                if (rr.Ok)
                {
                    log("Создан и запущен: " + name, 1);
                    created.Add(name);
                }
                else
                    log("docker run " + name + " не удался: " + rr.Message, 3);
            }
            return created;
        }
    }
}

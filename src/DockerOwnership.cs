using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace MCPLauncher
{
    /// <summary>
    /// One running docker container that publishes a host port.
    /// </summary>
    public class DockerContainerOwner
    {
        public string Name;             // container name, e.g. 1c_code_metadata_mcp__projecta
        public string ComposeProject;   // label com.docker.compose.project, e.g. mcp-projecta
        public string Slug;             // project slug, e.g. projecta (empty = shared/unknown)
        public bool IsShared;
    }

    /// <summary>
    /// Result of one "docker ps" call: which container publishes which host port.
    /// A port can be answered by a container of another project (ports come from the project parameters), so port reachability alone
    /// does not tell which project a server belongs to.
    /// </summary>
    public class DockerOwnership
    {
        public bool Available;
        public string Error;
        public Dictionary<int, DockerContainerOwner> PortOwners;

        public DockerOwnership()
        {
            Available = false;
            Error = "";
            PortOwners = new Dictionary<int, DockerContainerOwner>();
        }

        /// <summary>
        /// Runs "docker ps" once and parses container names, compose labels and port mappings.
        /// Never throws.
        /// </summary>
        public static DockerOwnership Query()
        {
            DockerOwnership result = new DockerOwnership();
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "docker";
                psi.Arguments = "ps --format \"{{.Names}}|{{.Labels}}|{{.Ports}}\"";
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                psi.StandardOutputEncoding = Encoding.UTF8;

                StringBuilder output = new StringBuilder();
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs a)
                    {
                        if (a.Data != null)
                        {
                            lock (output) { output.AppendLine(a.Data); }
                        }
                    };
                    p.ErrorDataReceived += delegate { };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();

                    if (!p.WaitForExit(8000))
                    {
                        try { p.Kill(); } catch { }
                        result.Error = "docker ps не ответил за 8 сек.";
                        return result;
                    }
                    p.WaitForExit();

                    if (p.ExitCode != 0)
                    {
                        result.Error = "Docker не запущен или недоступен";
                        return result;
                    }
                }

                string text;
                lock (output) { text = output.ToString(); }
                Parse(text, result);
                result.Available = true;
            }
            catch (Exception ex)
            {
                result.Available = false;
                result.Error = "Docker недоступен: " + ex.Message;
            }
            return result;
        }

        private static void Parse(string text, DockerOwnership result)
        {
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string line in lines)
            {
                string[] parts = line.Split('|');
                if (parts.Length < 3)
                    continue;

                string name = parts[0].Trim();
                string compose = ExtractComposeProject(parts[1]);
                string ports = parts[2];

                if (name.IndexOf("_backup_", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                DockerContainerOwner owner = new DockerContainerOwner();
                owner.Name = name;
                owner.ComposeProject = compose;
                owner.IsShared = String.Equals(compose, "mcp-shared", StringComparison.OrdinalIgnoreCase);
                owner.Slug = owner.IsShared ? "" : ExtractSlug(name, compose);

                // Host port mappings look like "127.0.0.1:8006->8006/tcp" or "0.0.0.0:8000->8000/tcp"
                MatchCollection matches = Regex.Matches(ports, @":(\d+)->");
                foreach (Match m in matches)
                {
                    int port;
                    if (Int32.TryParse(m.Groups[1].Value, out port))
                    {
                        if (!result.PortOwners.ContainsKey(port))
                            result.PortOwners[port] = owner;
                    }
                }
            }
        }

        /// <summary>
        /// Gets the value of the com.docker.compose.project label from the Labels column.
        /// </summary>
        private static string ExtractComposeProject(string labels)
        {
            if (String.IsNullOrEmpty(labels))
                return "";
            string[] items = labels.Split(',');
            foreach (string item in items)
            {
                string t = item.Trim();
                const string key = "com.docker.compose.project=";
                if (t.StartsWith(key, StringComparison.OrdinalIgnoreCase))
                    return t.Substring(key.Length);
            }
            return "";
        }

        /// <summary>
        /// Finds the project slug from the container name ("...__projecta") or the compose
        /// project label ("mcp-projecta", "mcp_graph_projecta"). Returns "" when neither
        /// yields a slug (shared / unknown).
        /// </summary>
        public static string ExtractSlug(string name, string compose)
        {
            string n = name ?? "";
            int idx = n.LastIndexOf("__", StringComparison.Ordinal);
            if (idx >= 0 && idx + 2 < n.Length)
                return n.Substring(idx + 2).ToLowerInvariant();

            string c = (compose ?? "").ToLowerInvariant();
            if (c.StartsWith("mcp_graph_") && c.Length > 10)
                return c.Substring(10);
            if (c.StartsWith("mcp-") && c.Length > 4)
                return c.Substring(4);
            if (c.StartsWith("mcp_") && c.Length > 4)
                return c.Substring(4);

            return "";
        }
    }

    /// <summary>
    /// Maps launcher projects to stack slugs (PROJECT_SLUG in
    /// stack\projects\<Name>\config.env, otherwise the stack folder name in lower case).
    /// </summary>
    public static class ProjectSlugResolver
    {
        public static string GetStackProjectName(ProjectConfig project, string mcpRootPath)
        {
            string folder = project.GetEffectiveStackFolder(mcpRootPath);
            return Path.GetFileName(folder.TrimEnd('\\', '/'));
        }

        public static string GetSlug(ProjectConfig project, string mcpRootPath)
        {
            string stackProject = GetStackProjectName(project, mcpRootPath);
            try
            {
                string env = Path.Combine(mcpRootPath, "stack", "projects", stackProject, "config.env");
                if (File.Exists(env))
                {
                    foreach (string raw in File.ReadAllLines(env))
                    {
                        string line = raw.Trim();
                        if (line.StartsWith("#"))
                            continue;
                        if (line.StartsWith("PROJECT_SLUG=", StringComparison.OrdinalIgnoreCase))
                        {
                            string v = line.Substring("PROJECT_SLUG=".Length).Trim().Trim('"', '\'');
                            if (v.Length > 0)
                                return v.ToLowerInvariant();
                        }
                    }
                }
            }
            catch (Exception) { }
            return stackProject.ToLowerInvariant();
        }
    }

    /// <summary>
    /// Applies container ownership to project docker servers after the HTTP check.
    /// </summary>
    public static class OwnershipApplier
    {
        /// <summary>
        /// slugToName: slug -> display name of launcher projects.
        /// </summary>
        public static void Apply(List<McpServerInfo> servers, string projectSlug,
            DockerOwnership snapshot, Dictionary<string, string> slugToName)
        {
            if (servers == null)
                return;

            foreach (McpServerInfo s in servers)
            {
                s.OwnerSlug = "";
                s.OwnerDisplay = "";
                s.OwnershipUnknown = false;
                s.OwnershipNote = "";

                if (s.IsStdio)
                    continue;
                if (!(s.Launch == McpServerLaunch.Docker && s.Scope == McpServerScope.Project))
                    continue;

                // Ownership only matters when the port answers
                if (s.Status == McpServerStatus.Busy)
                    s.Status = McpServerStatus.Up; // re-evaluate from scratch
                if (s.Status != McpServerStatus.Up)
                    continue;

                if (snapshot == null || !snapshot.Available)
                {
                    s.OwnershipUnknown = true;
                    s.OwnershipNote = "Docker недоступен — принадлежность порта не проверена";
                    continue;
                }

                DockerContainerOwner owner;
                if (s.Port <= 0 || !snapshot.PortOwners.TryGetValue(s.Port, out owner))
                {
                    s.OwnershipUnknown = true;
                    s.OwnershipNote = "контейнер для этого порта не найден в docker";
                    continue;
                }

                if (String.IsNullOrEmpty(owner.Slug))
                {
                    s.OwnershipUnknown = true;
                    s.OwnershipNote = "владелец порта не определён (" + owner.Name + ")";
                    continue;
                }

                s.OwnerSlug = owner.Slug;
                s.OwnerDisplay = DisplayName(owner.Slug, slugToName);

                if (!String.Equals(owner.Slug, projectSlug, StringComparison.OrdinalIgnoreCase))
                {
                    s.Status = McpServerStatus.Busy;
                    s.LastError = "порт обслуживает контейнер проекта " + s.OwnerDisplay;
                }
            }
        }

        public static string DisplayName(string slug, Dictionary<string, string> slugToName)
        {
            string name;
            if (slugToName != null && slugToName.TryGetValue(slug.ToLowerInvariant(), out name))
                return name;
            return slug;
        }
    }
}

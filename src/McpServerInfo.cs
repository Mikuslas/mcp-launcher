using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace MCPLauncher
{
    /// <summary>
    /// Status of an MCP server.
    /// </summary>
    public enum McpServerStatus
    {
        Unknown,    // Not checked yet
        Checking,   // Check in progress
        Up,         // Server is responding
        Down,       // Server is not responding
        Stdio,      // stdio transport, not checked
        Busy        // Port answers, but the container belongs to another project
    }

    /// <summary>
    /// Internal only (not shown in the UI): which docker stack starts a local docker server.
    /// Project = the project's own stack (code metadata, graph - own ports per project);
    /// Shared = the multi-project stack (help, syntax check, templates, ... on :8002-:8020),
    /// whose containers are used by several projects and are never stopped by «Остановить».
    /// </summary>
    public enum McpServerScope
    {
        Project,
        Shared
    }

    /// <summary>
    /// How a server is started, i.e. whether the launcher is able to start it.
    /// </summary>
    public enum McpServerLaunch
    {
        Docker,     // Local docker container - launcher starts/stops it with the docker CLI
        Edt,        // Runs inside 1C:EDT - launcher starts 1C:EDT with the project's workspace
        Remote,     // External HTTP server - nothing to start
        Stdio,      // stdio server - started by the client itself
        Other       // Unknown local server - launcher cannot start it
    }

    /// <summary>
    /// Represents an MCP server entry from mcp.json.
    /// </summary>
    public class McpServerInfo
    {
        public string Name { get; set; }          // key in mcp.json (with the project suffix)
        public string DisplayName { get; set; }   // catalog name (without suffix), "" = use Name
        public string CatalogId { get; set; }     // id in the server catalog, "" = not from catalog
        public string Url { get; set; }
        public bool IsStdio { get; set; }
        public bool IsLocal { get; set; }
        public int Port { get; set; }
        public McpServerScope Scope { get; set; }

        // «Многопроектный стек» flag of the catalog server (shared by several projects)
        public bool IsMultiProject { get; set; }
        public McpServerLaunch Launch { get; set; }
        public McpServerStatus Status { get; set; }
        public string LastError { get; set; }
        public DateTime LastCheckTime { get; set; }

        // For project docker servers: who owns the container publishing the port
        public string OwnerSlug { get; set; }          // slug of the owning project ("" = unknown)
        public string OwnerDisplay { get; set; }       // display name of the owning project
        public bool OwnershipUnknown { get; set; }     // docker could not be queried
        public string OwnershipNote { get; set; }

        // HTTP headers for server checks (resolved values, never logged).
        // null = no headers configured; empty dictionary = had headers but all resolution failed.
        public Dictionary<string, string> Headers { get; set; }

        // True if the mcp.json entry has a "headers" field (even if empty or unresolved).
        public bool HasConfiguredHeaders { get; set; }

        // True if any header value could not be resolved (missing env variable).
        public bool HeadersIncomplete { get; set; }

        // Names of environment variables that could not be resolved (for error messages).
        // Never contains values, only variable names like "MY_MCP_TOKEN".
        public List<string> MissingEnvVars { get; set; }

        // Warning message about headers (shown even after successful check).
        public string HeaderWarning { get; set; }

        public McpServerInfo()
        {
            Name = "";
            DisplayName = "";
            CatalogId = "";
            Url = "";
            IsStdio = false;
            IsLocal = false;
            Port = 0;
            Scope = McpServerScope.Project;
            IsMultiProject = false;
            Launch = McpServerLaunch.Other;
            Status = McpServerStatus.Unknown;
            LastError = "";
            LastCheckTime = DateTime.MinValue;
            OwnerSlug = "";
            OwnerDisplay = "";
            OwnershipUnknown = false;
            OwnershipNote = "";
            Headers = null;
            HasConfiguredHeaders = false;
            HeadersIncomplete = false;
            MissingEnvVars = null;
            HeaderWarning = "";
        }

        /// <summary>
        /// True if the launcher is able to start this server (local docker container).
        /// </summary>
        public bool CanBeStarted
        {
            get { return Launch == McpServerLaunch.Docker; }
        }

        /// <summary>
        /// True for local docker containers of the multi-project stack (used by several projects).
        /// </summary>
        public bool IsMultiProjectDocker
        {
            get { return Launch == McpServerLaunch.Docker && Scope == McpServerScope.Shared; }
        }

        /// <summary>
        /// Short Russian label of the launch kind for the UI.
        /// </summary>
        public string LaunchText
        {
            get
            {
                switch (Launch)
                {
                    case McpServerLaunch.Docker: return "Локальный Docker";
                    case McpServerLaunch.Edt: return "1C:EDT";
                    case McpServerLaunch.Remote: return "Внешний";
                    case McpServerLaunch.Stdio: return "stdio";
                    default: return "Внешний";
                }
            }
        }

        /// <summary>
        /// Checks if this server name contains "EDT" (special handling).
        /// </summary>
        public bool IsEdtServer
        {
            get
            {
                return Name != null && Name.IndexOf("EDT", StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }
    }

    /// <summary>
    /// Reads and parses mcp.json from a project folder.
    /// </summary>
    public static class McpConfigReader
    {
        /// <summary>
        /// Reads MCP servers from project's .cursor/mcp.json file.
        /// </summary>
        public static List<McpServerInfo> ReadServers(string projectFolder)
        {
            List<McpServerInfo> servers = new List<McpServerInfo>();
            
            string mcpJsonPath = Path.Combine(projectFolder, ".cursor", "mcp.json");
            if (!File.Exists(mcpJsonPath))
            {
                return servers;
            }

            try
            {
                string json = File.ReadAllText(mcpJsonPath);
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                Dictionary<string, object> root = serializer.Deserialize<Dictionary<string, object>>(json);
                
                if (root == null || !root.ContainsKey("mcpServers"))
                {
                    return servers;
                }

                Dictionary<string, object> mcpServers = root["mcpServers"] as Dictionary<string, object>;
                if (mcpServers == null)
                {
                    return servers;
                }

                foreach (KeyValuePair<string, object> entry in mcpServers)
                {
                    Dictionary<string, object> serverConfig = entry.Value as Dictionary<string, object>;
                    if (serverConfig == null)
                    {
                        continue;
                    }

                    McpServerInfo server = new McpServerInfo();
                    server.Name = entry.Key;

                    // Check if it's stdio (has "command" instead of "url")
                    if (serverConfig.ContainsKey("command"))
                    {
                        server.IsStdio = true;
                        server.Status = McpServerStatus.Stdio;
                    }
                    else if (serverConfig.ContainsKey("url"))
                    {
                        server.Url = serverConfig["url"] as string;
                        server.IsLocal = IsLocalUrl(server.Url);
                        server.Port = GetPort(server.Url);
                    }

                    // Read and resolve headers
                    ReadAndResolveHeaders(server, serverConfig);

                    Classify(server);
                    server.IsMultiProject = server.Scope == McpServerScope.Shared;

                    servers.Add(server);
                }
            }
            catch (Exception)
            {
                // Failed to parse mcp.json
            }

            return servers;
        }

        /// <summary>
        /// Scope and launch method from the catalog kind and the «Многопроектный стек» flag
        /// (see ServerKinds). No port numbers are looked at.
        /// </summary>
        public static void ClassifyByKind(McpServerInfo server, string kind, bool isMultiProject)
        {
            server.IsMultiProject = isMultiProject;
            if (server.IsStdio)
            {
                server.Launch = McpServerLaunch.Stdio;
                server.Scope = McpServerScope.Project;
                server.IsMultiProject = false;
                return;
            }
            switch (ServerKinds.LaunchModeOf(kind))
            {
                case ServerKinds.ModeLocalDocker:
                    server.Launch = McpServerLaunch.Docker;
                    server.Scope = isMultiProject ? McpServerScope.Shared : McpServerScope.Project;
                    break;
                case ServerKinds.ModeEdt:
                    server.Launch = McpServerLaunch.Edt;
                    server.Scope = McpServerScope.Project;
                    server.IsMultiProject = false;
                    break;
                default:
                    server.Launch = kind == ServerKinds.Remote ? McpServerLaunch.Remote : McpServerLaunch.Other;
                    server.Scope = McpServerScope.Project;
                    break;
            }
        }

        /// <summary>
        /// Fallback classification by port, ONLY for projects that have no presets/catalog yet
        /// (old single-project layout, mcp.json read as is). Normal path: ClassifyByKind.
        /// </summary>
        public static void Classify(McpServerInfo server)
        {
            if (server.IsStdio)
            {
                server.Launch = McpServerLaunch.Stdio;
                server.Scope = McpServerScope.Project;
                return;
            }

            if (!server.IsLocal)
            {
                server.Launch = McpServerLaunch.Remote;
                server.Scope = McpServerScope.Project;
                return;
            }

            if (SharedStack.IsSharedPort(server.Port))
            {
                server.Launch = McpServerLaunch.Docker;
                server.Scope = McpServerScope.Shared;
            }
            else if (SharedStack.IsProjectDockerPort(server.Port))
            {
                server.Launch = McpServerLaunch.Docker;
                server.Scope = McpServerScope.Project;
            }
            else if (server.IsEdtServer || ServerKinds.IsEdtPort(server.Port))
            {
                // EDT MCP plugin runs inside 1C:EDT (ports 8765-8769)
                server.Launch = McpServerLaunch.Edt;
                server.Scope = McpServerScope.Project;
            }
            else
            {
                server.Launch = McpServerLaunch.Other;
                server.Scope = McpServerScope.Project;
            }
        }

        private static int GetPort(string url)
        {
            if (String.IsNullOrEmpty(url))
            {
                return 0;
            }
            try
            {
                return new Uri(url).Port;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// Checks if a URL points to localhost.
        /// </summary>
        private static bool IsLocalUrl(string url)
        {
            if (String.IsNullOrEmpty(url))
            {
                return false;
            }
            
            try
            {
                Uri uri = new Uri(url);
                string host = uri.Host.ToLowerInvariant();
                return host == "localhost" || 
                       host == "127.0.0.1" || 
                       host == "::1" ||
                       host.StartsWith("192.168.") ||
                       host.StartsWith("10.");
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Reads headers from server config and resolves ${env:...} references.
        /// Also resolves {PARAM} placeholders if projectEnv is provided.
        /// </summary>
        internal static void ReadAndResolveHeaders(McpServerInfo server, Dictionary<string, object> serverConfig, ProjectEnv projectEnv)
        {
            server.Headers = null;
            server.HasConfiguredHeaders = false;
            server.HeadersIncomplete = false;
            server.MissingEnvVars = null;
            server.HeaderWarning = "";

            if (serverConfig == null || !serverConfig.ContainsKey("headers"))
            {
                return;
            }

            object headersObj = serverConfig["headers"];
            Dictionary<string, object> headersDict = headersObj as Dictionary<string, object>;
            if (headersDict == null || headersDict.Count == 0)
            {
                return;
            }

            // Server has configured headers
            server.HasConfiguredHeaders = true;
            server.Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<string> missingVars = new List<string>();

            foreach (KeyValuePair<string, object> kv in headersDict)
            {
                string headerName = kv.Key;
                string headerValue = kv.Value as string;
                if (String.IsNullOrEmpty(headerName))
                    continue;

                if (headerValue == null)
                {
                    headerValue = "";
                }

                // First resolve {PARAM} placeholders from project parameters (if available)
                if (projectEnv != null && headerValue.IndexOf('{') >= 0)
                {
                    headerValue = projectEnv.Resolve(headerValue);
                }

                // Then resolve ${env:NAME} references
                bool incomplete;
                string resolved = EnvResolver.Resolve(headerValue, out incomplete, missingVars);
                
                if (incomplete)
                {
                    server.HeadersIncomplete = true;
                    // Don't add the header if resolution failed (would send literal ${env:...})
                }
                else
                {
                    server.Headers[headerName] = resolved;
                }
            }

            // Store missing variable names for error messages
            if (missingVars.Count > 0)
            {
                server.MissingEnvVars = missingVars;
                server.HeaderWarning = "Не найдены переменные окружения: " + String.Join(", ", missingVars.ToArray());
            }
        }

        /// <summary>
        /// Overload without project environment (for backward compatibility with ReadServers).
        /// </summary>
        internal static void ReadAndResolveHeaders(McpServerInfo server, Dictionary<string, object> serverConfig)
        {
            ReadAndResolveHeaders(server, serverConfig, null);
        }

        /// <summary>
        /// Reads headers from mcp.json for a specific server key and populates
        /// all header-related fields on the McpServerInfo.
        /// If mcp.json doesn't have headers for this key, falls back to catalog headers.
        /// </summary>
        public static void LoadHeadersForServer(McpServerInfo server, string projectFolder, string serverKey, 
            CatalogServer catalogServer, ProjectEnv projectEnv)
        {
            // Reset header fields
            server.Headers = null;
            server.HasConfiguredHeaders = false;
            server.HeadersIncomplete = false;
            server.MissingEnvVars = null;
            server.HeaderWarning = "";

            if (String.IsNullOrEmpty(projectFolder) || String.IsNullOrEmpty(serverKey))
                return;

            // Try to read headers from mcp.json first
            string mcpJsonPath = Path.Combine(projectFolder, ".cursor", "mcp.json");
            Dictionary<string, object> serverConfig = null;

            if (File.Exists(mcpJsonPath))
            {
                try
                {
                    string json = File.ReadAllText(mcpJsonPath);
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    Dictionary<string, object> root = serializer.Deserialize<Dictionary<string, object>>(json);

                    if (root != null && root.ContainsKey("mcpServers"))
                    {
                        Dictionary<string, object> mcpServers = root["mcpServers"] as Dictionary<string, object>;
                        if (mcpServers != null)
                        {
                            object serverConfigObj;
                            if (mcpServers.TryGetValue(serverKey, out serverConfigObj) && serverConfigObj != null)
                            {
                                serverConfig = serverConfigObj as Dictionary<string, object>;
                            }
                        }
                    }
                }
                catch (Exception)
                {
                    // Failed to read mcp.json, will try catalog
                }
            }

            // If mcp.json has headers for this server, use them
            if (serverConfig != null && serverConfig.ContainsKey("headers"))
            {
                ReadAndResolveHeaders(server, serverConfig, projectEnv);
                return;
            }

            // Fallback: use catalog headers if available (same source Generate() uses)
            if (catalogServer != null && catalogServer.Headers != null && catalogServer.Headers.Count > 0)
            {
                server.HasConfiguredHeaders = true;
                server.Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                List<string> missingVars = new List<string>();

                foreach (KeyValuePair<string, string> kv in catalogServer.Headers)
                {
                    string headerName = kv.Key;
                    string headerValue = kv.Value ?? "";
                    if (String.IsNullOrEmpty(headerName))
                        continue;

                    // Resolve {PARAM} placeholders from project parameters
                    if (projectEnv != null && headerValue.IndexOf('{') >= 0)
                    {
                        headerValue = projectEnv.Resolve(headerValue);
                    }

                    // Resolve ${env:NAME} references
                    bool incomplete;
                    string resolved = EnvResolver.Resolve(headerValue, out incomplete, missingVars);

                    if (incomplete)
                    {
                        server.HeadersIncomplete = true;
                    }
                    else
                    {
                        server.Headers[headerName] = resolved;
                    }
                }

                if (missingVars.Count > 0)
                {
                    server.MissingEnvVars = missingVars;
                    server.HeaderWarning = "Не найдены переменные окружения: " + String.Join(", ", missingVars.ToArray());
                }
            }
        }

        /// <summary>
        /// Backward-compatible method for reading headers (returns only the dictionary).
        /// </summary>
        public static Dictionary<string, string> ReadHeadersForKey(string projectFolder, string serverKey)
        {
            McpServerInfo temp = new McpServerInfo();
            LoadHeadersForServer(temp, projectFolder, serverKey, null, null);
            return temp.Headers;
        }
    }

    /// <summary>
    /// Resolves ${env:NAME} placeholders in header values.
    /// Looks up environment variables from the process, then from Windows registry
    /// (user and machine levels) if running on Windows.
    /// </summary>
    public static class EnvResolver
    {
        // Pattern for Cursor-style ${env:NAME} references
        private static readonly Regex EnvPattern = new Regex(@"\$\{env:([A-Za-z_][A-Za-z0-9_]*)\}", RegexOptions.Compiled);

        /// <summary>
        /// Resolves all ${env:NAME} references in the value.
        /// Returns the resolved value, sets incomplete=true if any reference could not be resolved,
        /// and adds missing variable names to the missingVars list.
        /// </summary>
        public static string Resolve(string value, out bool incomplete, List<string> missingVars)
        {
            incomplete = false;
            if (String.IsNullOrEmpty(value))
                return value;

            // Check if there are any ${env:...} patterns
            if (value.IndexOf("${env:", StringComparison.Ordinal) < 0)
                return value;

            bool anyMissing = false;
            string result = EnvPattern.Replace(value, delegate(Match m)
            {
                string varName = m.Groups[1].Value;
                string resolved = GetEnvironmentVariable(varName);
                if (resolved == null)
                {
                    anyMissing = true;
                    if (missingVars != null && !missingVars.Contains(varName))
                        missingVars.Add(varName);
                    // Return empty string to avoid sending literal ${env:...}
                    return "";
                }
                return resolved;
            });

            incomplete = anyMissing;
            return result;
        }

        /// <summary>
        /// Overload for backward compatibility.
        /// </summary>
        public static string Resolve(string value, out bool incomplete)
        {
            return Resolve(value, out incomplete, null);
        }

        /// <summary>
        /// Gets environment variable value from process, then from Windows registry if not found.
        /// </summary>
        private static string GetEnvironmentVariable(string name)
        {
            if (String.IsNullOrEmpty(name))
                return null;

            // 1. Try process environment (includes parent process and system variables)
            string value = Environment.GetEnvironmentVariable(name);
            if (!String.IsNullOrEmpty(value))
                return value;

            // 2. On Windows, try registry for user-level variables
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                value = GetRegistryVariable(name, true);  // User level
                if (!String.IsNullOrEmpty(value))
                    return value;

                value = GetRegistryVariable(name, false); // Machine level
                if (!String.IsNullOrEmpty(value))
                    return value;
            }

            return null;
        }

        /// <summary>
        /// Reads environment variable from Windows registry.
        /// </summary>
        private static string GetRegistryVariable(string name, bool userLevel)
        {
            try
            {
                string keyPath = userLevel
                    ? @"Environment"
                    : @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
                RegistryKey baseKey = userLevel ? Registry.CurrentUser : Registry.LocalMachine;

                using (RegistryKey key = baseKey.OpenSubKey(keyPath, false))
                {
                    if (key == null)
                        return null;
                    object value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (value == null)
                        return null;
                    string strValue = value.ToString();
                    // Expand any %VAR% references in REG_EXPAND_SZ values
                    if (strValue.IndexOf('%') >= 0)
                        strValue = Environment.ExpandEnvironmentVariables(strValue);
                    return strValue;
                }
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Port ranges of the local docker stacks (see ServerKinds).
    /// </summary>
    public static class SharedStack
    {
        public static bool IsSharedPort(int port)
        {
            return ServerKinds.IsMultiProjectDockerPort(port);
        }

        public static bool IsProjectDockerPort(int port)
        {
            return ServerKinds.IsProjectDockerPort(port);
        }
    }

    /// <summary>
    /// Checks MCP server availability.
    /// </summary>
    public static class McpServerChecker
    {
        private const int TimeoutMs = 3000;

        /// <summary>
        /// Enables TLS 1.2 / 1.1 / 1.0 for HTTPS checks. Must be called once at startup:
        /// by default .NET 4.x may offer only SSL3/TLS 1.0, which modern servers reject
        /// ("The request was aborted: Could not create SSL/TLS secure channel").
        /// </summary>
        public static void InitSecurity()
        {
            try
            {
                ServicePointManager.SecurityProtocol =
                    (SecurityProtocolType)3072 | (SecurityProtocolType)768 | SecurityProtocolType.Tls;
            }
            catch (Exception)
            {
                // Old framework without TLS 1.2 support - keep defaults
            }
        }

        /// <summary>
        /// Checks if a single server is reachable. Any HTTP response means up.
        /// Sends HTTP headers from the server's mcp.json entry if present.
        /// If headers are configured but couldn't be resolved, skips the check
        /// entirely to avoid sending unauthenticated requests.
        /// </summary>
        public static void CheckServer(McpServerInfo server)
        {
            if (server.IsStdio)
            {
                server.Status = McpServerStatus.Stdio;
                server.LastError = "";
                server.LastCheckTime = DateTime.Now;
                return;
            }

            if (String.IsNullOrEmpty(server.Url))
            {
                server.Status = McpServerStatus.Down;
                server.LastError = "URL не указан";
                server.LastCheckTime = DateTime.Now;
                return;
            }

            // If server has configured headers but they couldn't be resolved,
            // DO NOT send an unauthenticated request when required env vars are missing.
            if (server.HasConfiguredHeaders && server.HeadersIncomplete)
            {
                server.Status = McpServerStatus.Down;
                // Show which variables are missing (names only, never values)
                if (server.MissingEnvVars != null && server.MissingEnvVars.Count > 0)
                {
                    server.LastError = "Не найдены переменные окружения: " + 
                        String.Join(", ", server.MissingEnvVars.ToArray());
                }
                else
                {
                    server.LastError = "Не удалось разрешить переменные окружения в заголовках";
                }
                server.LastCheckTime = DateTime.Now;
                return;
            }

            // Keep the previous status while re-checking (avoids flicker in the UI)
            if (server.Status == McpServerStatus.Unknown)
            {
                server.Status = McpServerStatus.Checking;
            }
            
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(server.Url);
                request.Method = "GET";
                request.Timeout = TimeoutMs;
                request.ReadWriteTimeout = TimeoutMs;
                
                // Don't follow redirects automatically
                request.AllowAutoRedirect = false;

                // Add headers from mcp.json (resolved values)
                if (server.Headers != null && server.Headers.Count > 0)
                {
                    foreach (KeyValuePair<string, string> header in server.Headers)
                    {
                        string name = header.Key;
                        string value = header.Value;

                        // Some headers must be set via properties, not Add()
                        if (String.Equals(name, "Authorization", StringComparison.OrdinalIgnoreCase))
                        {
                            // Authorization goes into the Headers collection directly
                            request.Headers["Authorization"] = value;
                        }
                        else if (String.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
                        {
                            request.ContentType = value;
                        }
                        else if (String.Equals(name, "Accept", StringComparison.OrdinalIgnoreCase))
                        {
                            request.Accept = value;
                        }
                        else if (String.Equals(name, "User-Agent", StringComparison.OrdinalIgnoreCase))
                        {
                            request.UserAgent = value;
                        }
                        else
                        {
                            // Other custom headers
                            try
                            {
                                request.Headers[name] = value;
                            }
                            catch (ArgumentException)
                            {
                                // Some headers are restricted and cannot be set
                            }
                        }
                    }
                }

                // Certificates are validated normally (no custom callback).

                try
                {
                    using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                    {
                        // Any response means server is up
                        server.Status = McpServerStatus.Up;
                        // Keep HeaderWarning if set (env var issues), clear other errors
                        server.LastError = server.HeaderWarning;
                    }
                }
                catch (WebException ex)
                {
                    // Check if we got an HTTP response (even error codes mean server is up)
                    if (ex.Response != null)
                    {
                        HttpWebResponse errorResponse = ex.Response as HttpWebResponse;
                        if (errorResponse != null)
                        {
                            int statusCode = (int)errorResponse.StatusCode;
                            errorResponse.Close();

                            // Server is responding - it's up, even with error codes.
                            // 401/403 with a token: the server received the request but
                            // the token may be wrong/expired. This is still "reachable".
                            // We show the status code for diagnostics (never the token value).
                            server.Status = McpServerStatus.Up;
                            
                            if (statusCode == 401 || statusCode == 403)
                            {
                                // Show auth error for tooltip (token issue, not connection issue)
                                string authNote = String.Format("HTTP {0}", statusCode);
                                if (!String.IsNullOrEmpty(server.HeaderWarning))
                                    server.LastError = server.HeaderWarning + " | " + authNote;
                                else
                                    server.LastError = authNote;
                            }
                            else
                            {
                                // Other status codes: keep header warning if any
                                server.LastError = server.HeaderWarning;
                            }
                        }
                        else
                        {
                            server.Status = McpServerStatus.Down;
                            server.LastError = ex.Message;
                        }
                    }
                    else
                    {
                        // Connection refused, timeout, DNS failure
                        server.Status = McpServerStatus.Down;
                        server.LastError = GetFriendlyErrorMessage(ex);
                    }
                }
            }
            catch (Exception ex)
            {
                server.Status = McpServerStatus.Down;
                server.LastError = ex.Message;
            }

            server.LastCheckTime = DateTime.Now;
        }

        /// <summary>
        /// Returns a user-friendly error message.
        /// </summary>
        private static string GetFriendlyErrorMessage(WebException ex)
        {
            switch (ex.Status)
            {
                case WebExceptionStatus.Timeout:
                    return "Превышено время ожидания";
                case WebExceptionStatus.ConnectFailure:
                    return "Не удалось подключиться";
                case WebExceptionStatus.NameResolutionFailure:
                    return "Не удалось разрешить имя хоста";
                case WebExceptionStatus.TrustFailure:
                    return "Сертификат сервера не прошёл проверку";
                case WebExceptionStatus.SecureChannelFailure:
                    return "Ошибка TLS: " + ex.Message;
                default:
                    return ex.Message;
            }
        }

        /// <summary>
        /// Checks multiple servers in parallel.
        /// </summary>
        public static void CheckServersParallel(List<McpServerInfo> servers)
        {
            if (servers == null || servers.Count == 0)
            {
                return;
            }

            List<Thread> threads = new List<Thread>();
            
            foreach (McpServerInfo server in servers)
            {
                if (server.IsStdio)
                {
                    server.Status = McpServerStatus.Stdio;
                    continue;
                }
                
                McpServerInfo s = server;
                Thread t = new Thread(delegate() { CheckServer(s); });
                t.IsBackground = true;
                threads.Add(t);
                t.Start();
            }

            // Wait for all checks to complete
            foreach (Thread t in threads)
            {
                t.Join(TimeoutMs + 1000);
            }
        }
    }
}

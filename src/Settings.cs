using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace MCPLauncher
{
    /// <summary>
    /// Application settings container. Stored as JSON next to the executable.
    /// </summary>
    [Serializable]
    public class AppSettings
    {
        // Path to the MCP root folder (contains stack/projects/...)
        public string McpRootPath { get; set; }
        
        // Path to Grok Build (Cursor) executable
        public string GrokBuildPath { get; set; }
        
        // Run at Windows startup
        public bool RunAtStartup { get; set; }
        
        // Status poll interval in seconds
        public int PollIntervalSeconds { get; set; }
        
        // Timeout for starting servers (seconds)
        public int StartTimeoutSeconds { get; set; }
        
        // Minimize to tray instead of taskbar
        public bool MinimizeToTray { get; set; }

        // Path to 1cedt.exe. Used only for workspaces that are not registered in
        // «1C:EDT Start» (projects.json); otherwise the version from 1C:EDT Start is used.
        public string EdtExePath { get; set; }
        
        // List of projects
        public List<ProjectConfig> Projects { get; set; }

        // Window sizes/positions, splitter and column widths (optional: absent in old files)
        public UiLayout UiLayout { get; set; }

        public AppSettings()
        {
            UiLayout = new UiLayout();
            McpRootPath = @"D:\MCP";
            GrokBuildPath = Environment.ExpandEnvironmentVariables(
                @"%LOCALAPPDATA%\Programs\cursor\Cursor.exe");
            RunAtStartup = false;
            PollIntervalSeconds = 5;
            StartTimeoutSeconds = 180;
            MinimizeToTray = true;
            EdtExePath = "";
            Projects = new List<ProjectConfig>();
        }
    }

    /// <summary>
    /// Saved geometry of one window (and optional extra values of that window).
    /// A window that was never saved has Width = 0.
    /// </summary>
    [Serializable]
    public class WindowLayout
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool Maximized { get; set; }

        // MainWindow only
        public int SplitterDistance { get; set; }
        public bool LogExpanded { get; set; }
        public int LogHeight { get; set; }
        public int[] ProjectColumnWidths { get; set; }
        public int[] ServerColumnWidths { get; set; }

        // ProjectForm only (the «Параметры» table)
        public int[] ParamColumnWidths { get; set; }

        // CatalogForm only (the list of servers)
        public int[] ColumnWidths { get; set; }

        [ScriptIgnore]
        public bool HasBounds
        {
            get { return Width > 0 && Height > 0; }
        }
    }

    /// <summary>
    /// Layout of all windows of the launcher. Every part is optional.
    /// </summary>
    [Serializable]
    public class UiLayout
    {
        public WindowLayout MainWindow { get; set; }
        public WindowLayout ProjectForm { get; set; }
        public WindowLayout CatalogForm { get; set; }
        public WindowLayout SettingsForm { get; set; }
        public WindowLayout ServerEditForm { get; set; }

        public UiLayout()
        {
            MainWindow = new WindowLayout();
            ProjectForm = new WindowLayout();
            CatalogForm = new WindowLayout();
            SettingsForm = new WindowLayout();
            ServerEditForm = new WindowLayout();
        }

        /// <summary>
        /// Never null: fills a missing layout and missing windows with empty ones.
        /// </summary>
        public static UiLayout Ensure(UiLayout layout)
        {
            if (layout == null)
                layout = new UiLayout();
            if (layout.MainWindow == null) layout.MainWindow = new WindowLayout();
            if (layout.ProjectForm == null) layout.ProjectForm = new WindowLayout();
            if (layout.CatalogForm == null) layout.CatalogForm = new WindowLayout();
            if (layout.SettingsForm == null) layout.SettingsForm = new WindowLayout();
            if (layout.ServerEditForm == null) layout.ServerEditForm = new WindowLayout();
            return layout;
        }
    }

    /// <summary>
    /// Project configuration entry.
    /// </summary>
    [Serializable]
    public class ProjectConfig
    {
        // Display name
        public string Name { get; set; }
        
        // Path to project folder (contains .cursor/mcp.json)
        public string ProjectFolder { get; set; }
        
        // Optional: path to stack folder (default: <MCP root>/stack/projects/<name>)
        public string StackFolder { get; set; }
        
        // 1C:EDT workspace folder (contains .metadata), e.g. D:\EDT\MyProject\EDT.
        // Used to start 1C:EDT when an EDT MCP server of the project is down.
        // (The old per-project "UsesLocalDocker" flag is gone: the launch mode is now
        // a property of each server in the catalog. Old settings files still load.)
        public string EdtWorkspacePath { get; set; }

        // Server presets (named subsets of catalog servers)
        public List<PresetConfig> Presets { get; set; }

        // Name of the selected preset
        public string ActivePreset { get; set; }

        // Catalog id -> exact key in mcp.json (kept from the original file)
        public Dictionary<string, string> ServerKeys { get; set; }

        // Catalog id -> exact URL when it differs from the catalog template
        // only for fixed (shared) servers, e.g. 127.0.0.1 instead of localhost
        public Dictionary<string, string> UrlOverrides { get; set; }

        // Project parameters («Параметры»): {NAME} placeholders of catalog URL templates,
        // e.g. CODE_METADATA_PORT = 8100. They win over stack\projects\<name>\config.env.
        // Contain no secrets (ports, project name).
        public List<ProjectParameter> Parameters { get; set; }

        public ProjectConfig()
        {
            Name = "";
            ProjectFolder = "";
            StackFolder = "";
            EdtWorkspacePath = "";
            Presets = new List<PresetConfig>();
            ActivePreset = "";
            ServerKeys = new Dictionary<string, string>();
            UrlOverrides = new Dictionary<string, string>();
            Parameters = new List<ProjectParameter>();
        }

        /// <summary>
        /// Fixes nulls after deserialization of old settings files.
        /// </summary>
        public void Normalize()
        {
            if (Name == null) Name = "";
            if (ProjectFolder == null) ProjectFolder = "";
            if (StackFolder == null) StackFolder = "";
            if (EdtWorkspacePath == null) EdtWorkspacePath = "";
            if (Presets == null) Presets = new List<PresetConfig>();
            if (ActivePreset == null) ActivePreset = "";
            if (ServerKeys == null) ServerKeys = new Dictionary<string, string>();
            if (UrlOverrides == null) UrlOverrides = new Dictionary<string, string>();
            if (Parameters == null) Parameters = new List<ProjectParameter>();
            Parameters.RemoveAll(delegate(ProjectParameter x) { return x == null; });
            foreach (ProjectParameter x in Parameters)
            {
                if (x.Name == null) x.Name = "";
                if (x.Value == null) x.Value = "";
            }
            foreach (PresetConfig p in Presets)
            {
                if (p.Name == null) p.Name = "";
                if (p.ServerIds == null) p.ServerIds = new List<string>();
            }
        }

        public ProjectConfig Clone()
        {
            ProjectConfig c = new ProjectConfig();
            c.Name = Name;
            c.ProjectFolder = ProjectFolder;
            c.StackFolder = StackFolder;
            c.EdtWorkspacePath = EdtWorkspacePath;
            c.ActivePreset = ActivePreset;
            foreach (PresetConfig p in Presets)
                c.Presets.Add(p.Clone());
            foreach (KeyValuePair<string, string> kv in ServerKeys)
                c.ServerKeys[kv.Key] = kv.Value;
            foreach (KeyValuePair<string, string> kv in UrlOverrides)
                c.UrlOverrides[kv.Key] = kv.Value;
            foreach (ProjectParameter x in Parameters)
                c.Parameters.Add(x.Clone());
            return c;
        }

        public PresetConfig FindPreset(string name)
        {
            foreach (PresetConfig p in Presets)
            {
                if (String.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                    return p;
            }
            return null;
        }

        /// <summary>
        /// The selected preset, or the first one.
        /// </summary>
        public PresetConfig GetActivePreset()
        {
            PresetConfig p = FindPreset(ActivePreset);
            if (p == null && Presets.Count > 0)
                p = Presets[0];
            return p;
        }

        /// <summary>
        /// Returns the effective stack folder path.
        /// </summary>
        public string GetEffectiveStackFolder(string mcpRootPath)
        {
            if (!String.IsNullOrEmpty(StackFolder))
            {
                return StackFolder;
            }
            return Path.Combine(mcpRootPath, "stack", "projects", Name);
        }
    }

    /// <summary>
    /// One project parameter: name (without braces) and value.
    /// </summary>
    [Serializable]
    public class ProjectParameter
    {
        public string Name { get; set; }
        public string Value { get; set; }

        public ProjectParameter()
        {
            Name = "";
            Value = "";
        }

        public ProjectParameter(string name, string value)
        {
            Name = name ?? "";
            Value = value ?? "";
        }

        public ProjectParameter Clone()
        {
            return new ProjectParameter(Name, Value);
        }
    }

    /// <summary>
    /// Named subset of catalog servers for a project.
    /// </summary>
    [Serializable]
    public class PresetConfig
    {
        public string Name { get; set; }
        public List<string> ServerIds { get; set; }

        public PresetConfig()
        {
            Name = "";
            ServerIds = new List<string>();
        }

        public PresetConfig Clone()
        {
            PresetConfig c = new PresetConfig();
            c.Name = Name;
            c.ServerIds = new List<string>(ServerIds);
            return c;
        }
    }

    /// <summary>
    /// Settings manager - handles loading and saving settings to JSON file.
    /// </summary>
    public static class SettingsManager
    {
        private static string _settingsPath;
        private static AppSettings _current;

        /// <summary>
        /// True if Load() filled project parameters from config.env (settings must be saved).
        /// </summary>
        public static bool ParametersMigrated;

        /// <summary>
        /// Current application settings.
        /// </summary>
        public static AppSettings Current
        {
            get
            {
                if (_current == null)
                {
                    Load();
                }
                return _current;
            }
        }

        /// <summary>
        /// Gets the settings file path (next to executable).
        /// </summary>
        public static string GetSettingsPath()
        {
            if (_settingsPath == null)
            {
                string exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                string exeDir = Path.GetDirectoryName(exePath);
                _settingsPath = Path.Combine(exeDir, "MCPLauncher.settings.json");
            }
            return _settingsPath;
        }

        /// <summary>
        /// Loads settings from JSON file. Creates default settings if file doesn't exist.
        /// </summary>
        public static void Load()
        {
            string path = GetSettingsPath();
            
            if (File.Exists(path))
            {
                try
                {
                    string json = File.ReadAllText(path);
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    _current = serializer.Deserialize<AppSettings>(json);
                    
                    if (_current == null)
                    {
                        _current = new AppSettings();
                    }
                    if (_current.Projects == null)
                    {
                        _current.Projects = new List<ProjectConfig>();
                    }
                    foreach (ProjectConfig p in _current.Projects)
                    {
                        p.Normalize();
                    }
                    ParametersMigrated = false;
                    foreach (ProjectConfig p in _current.Projects)
                    {
                        // Migration: empty «Параметры» are filled once from config.env of the stack
                        if (p.Parameters.Count == 0 && ProjectEnv.FillParametersFromConfigEnv(p))
                            ParametersMigrated = true;
                    }
                    if (_current.EdtExePath == null)
                    {
                        _current.EdtExePath = "";
                    }
                    _current.UiLayout = UiLayout.Ensure(_current.UiLayout);
                }
                catch (Exception)
                {
                    // If loading fails, keep a copy of the file (so nothing is lost) and use defaults
                    try { File.Copy(path, path + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); }
                    catch (Exception) { }
                    _current = new AppSettings();
                }
            }
            else
            {
                _current = new AppSettings();
            }
        }

        /// <summary>
        /// Saves current settings to JSON file.
        /// </summary>
        public static void Save()
        {
            if (_current == null)
            {
                return;
            }
            
            string path = GetSettingsPath();
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            string json = FormatJson(serializer.Serialize(_current));
            File.WriteAllText(path, json);
        }

        /// <summary>
        /// Writes ONLY the «UiLayout» part into the settings file: everything else in the file
        /// stays as it is on disk, so cancelled edits never get saved by a dialog that was closed.
        /// </summary>
        public static void SaveUiLayout()
        {
            try
            {
                if (_current == null)
                    return;
                string path = GetSettingsPath();
                if (!File.Exists(path))
                {
                    Save();
                    return;
                }
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = Int32.MaxValue;
                Dictionary<string, object> root = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
                if (root == null)
                    return;
                root["UiLayout"] = serializer.DeserializeObject(serializer.Serialize(_current.UiLayout));
                File.WriteAllText(path, FormatJson(serializer.Serialize(root)));
            }
            catch (Exception)
            {
                // The layout is not important enough to interrupt the user
            }
        }

        /// <summary>
        /// Simple JSON formatter for readability.
        /// </summary>
        private static string FormatJson(string json)
        {
            // Basic pretty-print: add newlines and indentation
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            int indent = 0;
            bool inString = false;
            
            foreach (char c in json)
            {
                if (c == '"' && (sb.Length == 0 || sb[sb.Length - 1] != '\\'))
                {
                    inString = !inString;
                    sb.Append(c);
                }
                else if (!inString)
                {
                    if (c == '{' || c == '[')
                    {
                        sb.Append(c);
                        sb.AppendLine();
                        indent++;
                        sb.Append(new string(' ', indent * 2));
                    }
                    else if (c == '}' || c == ']')
                    {
                        sb.AppendLine();
                        indent--;
                        sb.Append(new string(' ', indent * 2));
                        sb.Append(c);
                    }
                    else if (c == ',')
                    {
                        sb.Append(c);
                        sb.AppendLine();
                        sb.Append(new string(' ', indent * 2));
                    }
                    else if (c == ':')
                    {
                        sb.Append(c);
                        sb.Append(' ');
                    }
                    else if (!Char.IsWhiteSpace(c))
                    {
                        sb.Append(c);
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            
            return sb.ToString();
        }
    }
}

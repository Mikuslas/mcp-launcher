using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace MCPLauncher
{
    /// <summary>
    /// How to start 1C:EDT for one workspace.
    /// </summary>
    public class EdtLaunchPlan
    {
        public string ExePath;      // full path to 1cedt.exe
        public string Arguments;    // command line arguments (-data ... -vm ... -vmargs ...)
        public string Source;       // where the settings came from (for the log)
        public string Error;        // non-empty = cannot start

        public EdtLaunchPlan()
        {
            ExePath = "";
            Arguments = "";
            Source = "";
            Error = "";
        }
    }

    /// <summary>
    /// Starts 1C:EDT (an Eclipse application) for a project's workspace, so that the
    /// EDT MCP plugin inside it comes up. If the workspace is registered in «1C:EDT Start»
    /// (%LOCALAPPDATA%\1C\1cedtstart\projects.json), the same EDT version, Java and memory
    /// options are used as when the project is opened from 1C:EDT Start.
    /// 1C:EDT is never closed by the launcher (unsaved work must not be lost).
    /// </summary>
    public static class EdtLauncher
    {
        private static string StarterFolder
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    Path.Combine("1C", "1cedtstart"));
            }
        }

        /// <summary>
        /// Finds an installed 1cedt.exe: the newest installation of 1C:EDT Start,
        /// then the classic 1C:EDT installations in Program Files. "" if none found.
        /// </summary>
        public static string DetectDefaultExe()
        {
            try
            {
                string inst = Path.Combine(StarterFolder, "installations");
                if (Directory.Exists(inst))
                {
                    List<string> dirs = new List<string>(Directory.GetDirectories(inst));
                    dirs.Sort(StringComparer.OrdinalIgnoreCase);
                    dirs.Reverse();
                    foreach (string d in dirs)
                    {
                        string exe = Path.Combine(Path.Combine(d, "1cedt"), "1cedt.exe");
                        if (File.Exists(exe))
                            return exe;
                    }
                }
            }
            catch (Exception) { }

            string[] roots = new string[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };
            foreach (string root in roots)
            {
                try
                {
                    if (String.IsNullOrEmpty(root))
                        continue;
                    string components = Path.Combine(Path.Combine(Path.Combine(root, "1C"), "1CE"), "components");
                    if (!Directory.Exists(components))
                        continue;
                    List<string> dirs = new List<string>(Directory.GetDirectories(components, "1c-edt-*"));
                    dirs.Sort(StringComparer.OrdinalIgnoreCase);
                    dirs.Reverse();
                    foreach (string d in dirs)
                    {
                        string exe = Path.Combine(d, "1cedt.exe");
                        if (File.Exists(exe))
                            return exe;
                    }
                }
                catch (Exception) { }
            }
            return "";
        }

        /// <summary>
        /// Guesses the EDT workspace (folder with .metadata) of a project from its folder:
        /// e.g. D:\EDT\MyProject\GIT -> D:\EDT\MyProject\EDT. "" if nothing is found.
        /// </summary>
        public static string GuessWorkspace(string projectFolder)
        {
            try
            {
                if (String.IsNullOrEmpty(projectFolder) || !Directory.Exists(projectFolder))
                    return "";
                DirectoryInfo dir = new DirectoryInfo(projectFolder);
                for (int depth = 0; depth < 3 && dir != null && dir.Parent != null; depth++)
                {
                    if (Directory.Exists(Path.Combine(dir.FullName, ".metadata")))
                        return dir.FullName;

                    string preferred = Path.Combine(dir.FullName, "EDT");
                    if (Directory.Exists(Path.Combine(preferred, ".metadata")))
                        return preferred;

                    List<string> found = new List<string>();
                    foreach (DirectoryInfo sub in dir.GetDirectories())
                    {
                        if (Directory.Exists(Path.Combine(sub.FullName, ".metadata")))
                            found.Add(sub.FullName);
                    }
                    if (found.Count == 1)
                        return found[0];
                    if (found.Count > 1)
                        return "";   // ambiguous: let the user choose
                    dir = dir.Parent;
                }
            }
            catch (Exception) { }
            return "";
        }

        private static string NormalizePath(string path)
        {
            if (String.IsNullOrEmpty(path))
                return "";
            string p = path.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
            try { p = Path.GetFullPath(p).TrimEnd('\\'); }
            catch (Exception) { }
            return p.ToLowerInvariant();
        }

        private static List<Dictionary<string, object>> ReadStarterList(string fileName)
        {
            List<Dictionary<string, object>> result = new List<Dictionary<string, object>>();
            try
            {
                string path = Path.Combine(StarterFolder, fileName);
                if (!File.Exists(path))
                    return result;
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                if (root == null || !root.ContainsKey("data"))
                    return result;
                IEnumerable list = root["data"] as IEnumerable;
                if (list == null)
                    return result;
                foreach (object o in list)
                {
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d != null)
                        result.Add(d);
                }
            }
            catch (Exception) { }
            return result;
        }

        private static string GetString(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null)
                return Convert.ToString(v);
            return "";
        }

        private static List<string> GetStrings(Dictionary<string, object> d, string key)
        {
            List<string> list = new List<string>();
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null && !(v is string))
            {
                IEnumerable items = v as IEnumerable;
                if (items != null)
                {
                    foreach (object o in items)
                    {
                        if (o != null && Convert.ToString(o).Trim().Length > 0)
                            list.Add(Convert.ToString(o).Trim());
                    }
                }
            }
            return list;
        }

        /// <summary>
        /// "file:///C:/Program%20Files/Zulu/zulu-17/bin/" -> "C:\Program Files\Zulu\zulu-17\bin"
        /// </summary>
        private static string JvmUriToPath(string uri)
        {
            if (String.IsNullOrEmpty(uri))
                return "";
            string p = uri;
            try
            {
                if (uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                    p = new Uri(uri).LocalPath;
            }
            catch (Exception) { }
            // A trailing backslash before the closing quote would escape it
            return p.TrimEnd('\\', '/');
        }

        private static string QuoteArg(string a)
        {
            if (a.IndexOf(' ') >= 0 || a.IndexOf('\t') >= 0)
                return "\"" + a.TrimEnd('\\') + "\"";
            return a;
        }

        /// <summary>
        /// Builds the command line for 1C:EDT with the given workspace.
        /// </summary>
        public static EdtLaunchPlan BuildPlan(string workspace, string fallbackExe)
        {
            EdtLaunchPlan plan = new EdtLaunchPlan();
            string ws = (workspace ?? "").Trim().TrimEnd('\\');

            if (ws.Length == 0)
            {
                plan.Error = "в карточке проекта не указан «Workspace 1C:EDT» (кнопка «Изменить»)";
                return plan;
            }
            if (!Directory.Exists(ws))
            {
                plan.Error = "папка workspace не найдена: " + ws + " (исправьте в карточке проекта)";
                return plan;
            }

            // 1) The workspace is registered in 1C:EDT Start: same EDT version, Java and options
            string wsKey = NormalizePath(ws);
            foreach (Dictionary<string, object> proj in ReadStarterList("projects.json"))
            {
                if (NormalizePath(GetString(proj, "location")) != wsKey)
                    continue;

                string productId = GetString(proj, "productId");
                Dictionary<string, object> product = null;
                foreach (Dictionary<string, object> prod in ReadStarterList("products.json"))
                {
                    if (String.Equals(GetString(prod, "id"), productId, StringComparison.OrdinalIgnoreCase))
                    {
                        product = prod;
                        break;
                    }
                }
                string exe = GetString(product, "location");
                if (exe.Length == 0 || !File.Exists(exe))
                    break;   // product not found: use the fallback below

                string jvm = JvmUriToPath(GetString(proj, "jvmPath"));
                if (jvm.Length == 0)
                    jvm = JvmUriToPath(GetString(product, "jvmPath"));

                List<string> vmArgs = new List<string>();
                foreach (string a in GetStrings(product, "args"))
                    if (!vmArgs.Contains(a)) vmArgs.Add(a);
                foreach (string a in GetStrings(proj, "args"))
                    if (!vmArgs.Contains(a)) vmArgs.Add(a);

                StringBuilder sb = new StringBuilder();
                sb.Append("-data ").Append(QuoteArg(ws));
                if (jvm.Length > 0 && Directory.Exists(jvm))
                    sb.Append(" -vm ").Append("\"").Append(jvm).Append("\"");
                if (vmArgs.Count > 0)
                {
                    sb.Append(" --launcher.appendVmargs -vmargs");
                    foreach (string a in vmArgs)
                        sb.Append(' ').Append(QuoteArg(a));
                }

                plan.ExePath = exe;
                plan.Arguments = sb.ToString();
                string label = GetString(proj, "label");
                string version = "";
                object iv;
                if (product != null && product.TryGetValue("installedVersion", out iv))
                    version = GetString(iv as Dictionary<string, object>, "label");
                plan.Source = "как в 1C:EDT Start (проект «" + label + "»" + (version.Length > 0 ? ", EDT " + version : "") + ")";
                return plan;
            }

            // 2) Fallback: 1cedt.exe from the launcher settings (or auto-detected)
            string fb = Environment.ExpandEnvironmentVariables(fallbackExe ?? "").Trim();
            if (fb.Length == 0)
                fb = DetectDefaultExe();
            if (fb.Length == 0 || !File.Exists(fb))
            {
                plan.Error = "не найден 1cedt.exe — укажите «Путь к 1cedt.exe» в «Настройках»";
                return plan;
            }
            plan.ExePath = fb;
            plan.Arguments = "-data " + QuoteArg(ws);
            plan.Source = "1cedt.exe из настроек лаунчера";
            return plan;
        }

        /// <summary>
        /// True if a 1cedt.exe process with this workspace (-data) is already running.
        /// Null if it could not be checked.
        /// </summary>
        public static bool? IsRunningForWorkspace(string workspace)
        {
            string wsKey = NormalizePath(workspace);
            if (wsKey.Length == 0)
                return false;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "powershell.exe";
                psi.Arguments = "-NoProfile -NonInteractive -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; Get-CimInstance Win32_Process -Filter \\\"Name='1cedt.exe'\\\" | ForEach-Object { $_.CommandLine }\"";
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                psi.StandardOutputEncoding = Encoding.UTF8;

                StringBuilder output = new StringBuilder();
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                    {
                        if (e.Data != null)
                            lock (output) { output.AppendLine(e.Data); }
                    };
                    p.ErrorDataReceived += delegate { };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(15000))
                    {
                        try { p.Kill(); } catch (Exception) { }
                        return null;
                    }
                    p.WaitForExit();
                    if (p.ExitCode != 0)
                        return null;
                }

                string text;
                lock (output) { text = output.ToString(); }
                foreach (string raw in text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string data = ExtractDataArg(raw);
                    if (data.Length > 0 && NormalizePath(data) == wsKey)
                        return true;
                }
                return false;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Value of the -data argument from a command line ("" if absent).
        /// </summary>
        private static string ExtractDataArg(string commandLine)
        {
            int i = commandLine.IndexOf(" -data ", StringComparison.OrdinalIgnoreCase);
            if (i < 0)
                return "";
            string rest = commandLine.Substring(i + 7).TrimStart();
            if (rest.StartsWith("\""))
            {
                int end = rest.IndexOf('"', 1);
                return end > 0 ? rest.Substring(1, end - 1) : rest.Substring(1);
            }
            int sp = rest.IndexOf(' ');
            return sp > 0 ? rest.Substring(0, sp) : rest;
        }

        /// <summary>
        /// Starts 1C:EDT and returns immediately (EDT needs 20-60 s and more to load).
        /// </summary>
        public static string Start(EdtLaunchPlan plan)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = plan.ExePath;
                psi.Arguments = plan.Arguments;
                psi.WorkingDirectory = Path.GetDirectoryName(plan.ExePath);
                psi.UseShellExecute = false;
                Process.Start(psi);
                return "";
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
    }
}

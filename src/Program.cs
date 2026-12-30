using System;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace MCPLauncher
{
    /// <summary>
    /// Application entry point.
    /// </summary>
    static class Program
    {
        /// <summary>
        /// Main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main(string[] args)
        {
            // Enable visual styles for modern look
            McpServerChecker.InitSecurity();

            // Diagnostics without UI: "MCPLauncher.exe /containers [Project]" writes which docker
            // containers «Запустить»/«Остановить» would touch to %TEMP%\MCPLauncher-containers.txt.
            // Read-only: nothing is started, stopped or saved.
            if (args != null && args.Length >= 1 && String.Equals(args[0], "/containers", StringComparison.OrdinalIgnoreCase))
            {
                SettingsManager.Load();
                string file = Path.Combine(Path.GetTempPath(), "MCPLauncher-containers.txt");
                File.WriteAllText(file, ContainerReport.Build(args.Length > 1 ? args[1] : null), new UTF8Encoding(false));
                return;
            }
            // One window only: a second start shows the running copy (from the tray) and exits
            if (!SingleInstance.TryAcquire())
                return;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Load settings on startup
            SettingsManager.Load();

            // Run the main form
            try
            {
                Application.Run(new MainForm());
            }
            finally
            {
                SingleInstance.Release();
            }
        }
    }
}

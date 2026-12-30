using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace MCPLauncher
{
    /// <summary>
    /// Only one launcher window per exe path and user session. A second start (e.g. the
    /// autostart entry in HKCU\...\Run while the launcher already runs) does not open a
    /// second window: it asks the running copy to show itself and exits.
    /// Service modes such as "/containers" are handled before the guard and are never blocked.
    /// </summary>
    public static class SingleInstance
    {
        private static Mutex _mutex;
        private static int _showMessage;

        private const int HWND_BROADCAST = 0xFFFF;
        private const int ASFW_ANY = -1;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int RegisterWindowMessage(string message);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AllowSetForegroundWindow(int processId);

        /// <summary>
        /// Short stable hash of the exe path (lower case), so copies in other folders are independent.
        /// </summary>
        private static string PathHash()
        {
            string path = "";
            try { path = System.Reflection.Assembly.GetExecutingAssembly().Location ?? ""; }
            catch (Exception) { }
            using (SHA1 sha = SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < 8; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>
        /// Registered window message «show yourself» (the same number in every process).
        /// </summary>
        public static int ShowMessage
        {
            get
            {
                if (_showMessage == 0)
                {
                    try { _showMessage = RegisterWindowMessage("MCPLauncher-Show-" + PathHash()); }
                    catch (Exception) { _showMessage = 0; }
                }
                return _showMessage;
            }
        }

        /// <summary>
        /// True if this process is the first copy (keeps the mutex until the process ends).
        /// False: another copy already runs; it has been asked to show its window.
        /// </summary>
        public static bool TryAcquire()
        {
            bool createdNew;
            try
            {
                _mutex = new Mutex(true, "Local\\MCPLauncher-" + PathHash(), out createdNew);
            }
            catch (Exception)
            {
                return true;   // no guard rather than no launcher
            }
            if (createdNew)
                return true;

            // Wait briefly in case the other copy is just closing
            try
            {
                if (_mutex.WaitOne(500))
                    return true;
            }
            catch (AbandonedMutexException)
            {
                return true;   // the other copy died without releasing: we own it now
            }

            try
            {
                AllowSetForegroundWindow(ASFW_ANY);
                int msg = ShowMessage;
                if (msg != 0)
                    PostMessage(new IntPtr(HWND_BROADCAST), msg, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception) { }
            _mutex.Close();
            _mutex = null;
            return false;
        }

        public static void Release()
        {
            try
            {
                if (_mutex != null)
                {
                    _mutex.ReleaseMutex();
                    _mutex.Close();
                    _mutex = null;
                }
            }
            catch (Exception) { }
        }
    }
}

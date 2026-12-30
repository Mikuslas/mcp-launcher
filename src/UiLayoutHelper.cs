using System;
using System.Drawing;
using System.Windows.Forms;

namespace MCPLauncher
{
    /// <summary>
    /// Saves and restores window geometry and column widths (see UiLayout in the settings).
    /// </summary>
    public static class UiLayoutHelper
    {
        private const int MinVisibleWidth = 80;
        private const int MinVisibleHeight = 40;
        private const int MinColumnWidth = 20;

        /// <summary>
        /// Applies saved bounds before the form is shown. The saved position is used only if
        /// the window is visible enough on some monitor; otherwise the form stays centered,
        /// but the saved size (clamped to the screen) is still applied.
        /// </summary>
        public static void ApplyBounds(Form form, WindowLayout layout)
        {
            if (form == null || layout == null || !layout.HasBounds)
                return;
            try
            {
                Size min = form.MinimumSize;
                int width = Math.Max(layout.Width, Math.Max(min.Width, 200));
                int height = Math.Max(layout.Height, Math.Max(min.Height, 120));
                Rectangle saved = new Rectangle(layout.X, layout.Y, width, height);

                Rectangle? bestArea = null;
                long bestVisible = 0;
                foreach (Screen screen in Screen.AllScreens)
                {
                    Rectangle area = screen.WorkingArea;
                    Rectangle common = Rectangle.Intersect(area, saved);
                    if (common.Width < MinVisibleWidth || common.Height < MinVisibleHeight)
                        continue;
                    long visible = (long)common.Width * common.Height;
                    if (visible > bestVisible)
                    {
                        bestVisible = visible;
                        bestArea = area;
                    }
                }

                if (bestArea.HasValue)
                {
                    Rectangle wa = bestArea.Value;
                    width = Math.Min(width, wa.Width);
                    height = Math.Min(height, wa.Height);
                    int x = Math.Max(wa.Left, Math.Min(layout.X, wa.Right - width));
                    int y = Math.Max(wa.Top, Math.Min(layout.Y, wa.Bottom - height));
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(x, y);
                    form.Size = new Size(width, height);
                }
                else
                {
                    // Saved place is off-screen: keep the form centered, apply only the size
                    Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                    width = Math.Min(width, wa.Width);
                    height = Math.Min(height, wa.Height);
                    form.Size = new Size(width, height);
                }

                if (layout.Maximized)
                    form.WindowState = FormWindowState.Maximized;
            }
            catch (Exception)
            {
                // A broken layout must never prevent the window from opening
            }
        }

        /// <summary>
        /// Remembers the bounds of the form: Bounds in the normal state, RestoreBounds when
        /// the form is maximized or minimized.
        /// </summary>
        public static void CaptureBounds(Form form, WindowLayout layout)
        {
            if (form == null || layout == null)
                return;
            try
            {
                Rectangle r;
                if (form.WindowState == FormWindowState.Normal)
                    r = form.Bounds;
                else
                    r = form.RestoreBounds;
                if (r.Width <= 0 || r.Height <= 0)
                    return;
                layout.X = r.X;
                layout.Y = r.Y;
                layout.Width = r.Width;
                layout.Height = r.Height;
                layout.Maximized = form.WindowState == FormWindowState.Maximized;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// True if the saved widths have the expected count and every width is sane.
        /// </summary>
        public static bool IsValidWidths(int[] widths, int count)
        {
            if (widths == null || widths.Length != count)
                return false;
            for (int i = 0; i < widths.Length; i++)
            {
                if (widths[i] <= MinColumnWidth || widths[i] > 5000)
                    return false;
            }
            return true;
        }

        public static int[] GetWidths(ListView lv)
        {
            int[] widths = new int[lv.Columns.Count];
            for (int i = 0; i < widths.Length; i++)
                widths[i] = lv.Columns[i].Width;
            return widths;
        }

        /// <summary>
        /// Sets saved widths of a ListView; returns false if they do not fit the list.
        /// </summary>
        public static bool ApplyWidths(ListView lv, int[] widths)
        {
            if (lv == null || !IsValidWidths(widths, lv.Columns.Count))
                return false;
            for (int i = 0; i < widths.Length; i++)
                lv.Columns[i].Width = widths[i];
            return true;
        }

        public static int[] GetWidths(DataGridView grid)
        {
            int[] widths = new int[grid.Columns.Count];
            for (int i = 0; i < widths.Length; i++)
                widths[i] = grid.Columns[i].Width;
            return widths;
        }

        /// <summary>
        /// Sets the width of the columns of a grid that have a fixed width
        /// (a column in "Fill" mode takes the rest of the width by itself).
        /// </summary>
        public static bool ApplyWidths(DataGridView grid, int[] widths)
        {
            if (grid == null || !IsValidWidths(widths, grid.Columns.Count))
                return false;
            for (int i = 0; i < widths.Length; i++)
            {
                if (grid.Columns[i].AutoSizeMode == DataGridViewAutoSizeColumnMode.Fill)
                    continue;
                grid.Columns[i].Width = widths[i];
            }
            return true;
        }
    }
}

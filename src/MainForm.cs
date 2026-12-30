using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MCPLauncher
{
    /// <summary>
    /// Main application window.
    /// </summary>
    public class MainForm : Form
    {
        // Controls
        private ListView projectListView;
        // Header rows and bars of both panels have the same heights, so the project
        // list and the server list start on one horizontal line.
        private const int HeaderHeight = 28;
        private const int BarHeight = 34;
        private const int ButtonHeight = 26;

        private ListView serverListView;
        private Label serverHeaderLabel;
        private RichTextBox logTextBox;
        private Button startButton;
        private Button stopButton;
        private Button refreshButton;
        private Button openButton;
        private Button addProjectButton;
        private Button editProjectButton;
        private Button deleteProjectButton;
        private Button menuButton;
        private ContextMenuStrip appMenu;
        private ToolTip toolTip;
        private ComboBox presetComboBox;
        private Button applyPresetButton;
        private Panel presetPanel;
        private bool fillingPresetCombo;
        private SplitContainer leftSplitContainer;
        private Panel logContainerPanel;
        private Splitter logSplitter;
        private Label logToggleLabel;
        private Label logPreviewLabel;
        private Button logClearButton;
        private bool isLogExpanded;
        private int savedLogHeight;
        private string lastLogMessage;
        private NotifyIcon trayIcon;
        private ContextMenuStrip trayMenu;
        private System.Windows.Forms.Timer statusTimer;

        // State
        private Dictionary<string, List<McpServerInfo>> projectServers;
        private string activeDockerProject;
        private volatile bool isStarting;
        private volatile bool isStopping;
        private volatile bool isChecking;
        private volatile bool pendingRefresh;      // A refresh was requested while checking
        private volatile bool isManualRefresh;     // Current or pending check is manual (show completion message)
        private volatile bool isPreparingOpen;
        private bool layoutApplied;

        // Saved UI layout: columns whose widths were set by the user (or restored from the
        // settings) are not auto-fitted any more; refitting inside RefitAllColumns is not a user action.
        private bool hasCustomProjectColumns;
        private bool hasCustomServerColumns;
        private bool inRefitColumns;
        private int lastSplitterDistance;

        // Docker ownership of project ports (one "docker ps" per poll cycle)
        private DockerOwnership dockerSnapshot;
        private Dictionary<string, string> slugByProject;   // project name -> slug
        private Dictionary<string, string> nameBySlug;      // slug -> project name

        // Image list for status icons
        private ImageList statusImageList;

        public MainForm()
        {
            projectServers = new Dictionary<string, List<McpServerInfo>>();
            activeDockerProject = null;
            isStarting = false;
            isStopping = false;
            isChecking = false;
            pendingRefresh = false;
            isManualRefresh = false;
            isPreparingOpen = false;
            layoutApplied = false;
            isLogExpanded = false;
            savedLogHeight = 180;
            lastLogMessage = "";
            dockerSnapshot = null;
            slugByProject = new Dictionary<string, string>();
            nameBySlug = new Dictionary<string, string>();

            InitializeComponent();
            RestoreWindowLayout();
            LoadProjects();
            SetupTrayIcon();
            SetupStatusTimer();
        }

        private void InitializeComponent()
        {
            this.Text = "MCP Launcher";
            this.Size = new Size(1200, 700);
            this.MinimumSize = new Size(900, 520);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Icon = CreateAppIcon();

            // Create status image list (colored circles)
            CreateStatusImageList();

            // Split container (project list on the left + servers on the right)
            leftSplitContainer = new SplitContainer();
            leftSplitContainer.Dock = DockStyle.Fill;
            leftSplitContainer.Orientation = Orientation.Vertical;

            // Project list panel
            Panel projectPanel = CreateProjectPanel();
            leftSplitContainer.Panel1.Controls.Add(projectPanel);

            // Server details panel
            Panel serverPanel = CreateServerPanel();
            leftSplitContainer.Panel2.Controls.Add(serverPanel);

            // Collapsible log at the bottom (collapsed by default)
            CreateLogPanel();

            // Docking order: the Fill control is added first (lowest z-order, docked last),
            // then the bottom log and its splitter. There is no top bar: the "..." menu
            // button sits at the right edge of the «MCP серверы» header row.
            this.Controls.Add(leftSplitContainer);
            this.Controls.Add(logContainerPanel);
            this.Controls.Add(logSplitter);

            toolTip = new ToolTip();
            toolTip.SetToolTip(menuButton, "Меню");

            // Events
            this.Load += MainForm_Load;
            this.Shown += delegate { RefitAllColumns(); };
            this.SizeChanged += delegate { RefitAllColumns(); };
            leftSplitContainer.SplitterMoved += delegate { RefitAllColumns(); };
            this.FormClosing += MainForm_FormClosing;
            this.Resize += MainForm_Resize;
        }

        /// <summary>
        /// Splitter positions are set when the real window size is known.
        /// Right panel (servers + buttons) gets ~55% of the width and never gets
        /// narrower than the width of its buttons.
        /// </summary>
        private void MainForm_Load(object sender, EventArgs e)
        {
            ApplyLayout();
        }

        private void ApplyLayout()
        {
            if (layoutApplied)
                return;
            layoutApplied = true;

            try
            {
                int width = leftSplitContainer.Width;
                int minLeft = 380;
                int minRight = 560;
                leftSplitContainer.Panel1MinSize = minLeft;
                leftSplitContainer.Panel2MinSize = minRight;
                int dist = (int)(width * 0.45);
                WindowLayout saved = SettingsManager.Current.UiLayout.MainWindow;
                if (saved.SplitterDistance > 0)
                    dist = saved.SplitterDistance;
                // Clamp between the minimum sizes of both panels
                int maxDist = width - minRight - leftSplitContainer.SplitterWidth;
                if (dist > maxDist)
                    dist = maxDist;
                if (dist < minLeft)
                    dist = minLeft;
                leftSplitContainer.SplitterDistance = dist;
            }
            catch (Exception) { }

            lastSplitterDistance = leftSplitContainer.SplitterDistance;

            // Log: expanded as it was when the launcher was closed (collapsed by default)
            WindowLayout main = SettingsManager.Current.UiLayout.MainWindow;
            if (main.LogHeight >= 80)
                savedLogHeight = main.LogHeight;
            if (main.LogExpanded)
                SetLogExpanded(true);

            RefitAllColumns();
        }

        /// <summary>
        /// Restores the saved window bounds and column widths (before the window is shown).
        /// The splitter and the log are restored in ApplyLayout, when the real size is known.
        /// </summary>
        private void RestoreWindowLayout()
        {
            WindowLayout main = SettingsManager.Current.UiLayout.MainWindow;
            UiLayoutHelper.ApplyBounds(this, main);

            if (UiLayoutHelper.ApplyWidths(projectListView, main.ProjectColumnWidths))
                hasCustomProjectColumns = true;
            if (UiLayoutHelper.ApplyWidths(serverListView, main.ServerColumnWidths))
                hasCustomServerColumns = true;

            // From now on a width change made by the user marks the columns as custom
            projectListView.ColumnWidthChanged += delegate
            {
                if (!inRefitColumns) hasCustomProjectColumns = true;
            };
            serverListView.ColumnWidthChanged += delegate
            {
                if (!inRefitColumns) hasCustomServerColumns = true;
            };
            leftSplitContainer.SplitterMoved += delegate
            {
                if (layoutApplied && this.WindowState == FormWindowState.Normal)
                    lastSplitterDistance = leftSplitContainer.SplitterDistance;
            };
        }

        /// <summary>
        /// Writes the window layout into the «UiLayout» part of the settings file.
        /// </summary>
        private void SaveWindowLayout()
        {
            try
            {
                WindowLayout main = SettingsManager.Current.UiLayout.MainWindow;
                UiLayoutHelper.CaptureBounds(this, main);
                if (layoutApplied && lastSplitterDistance > 0)
                    main.SplitterDistance = lastSplitterDistance;
                main.LogExpanded = isLogExpanded;
                main.LogHeight = isLogExpanded ? logContainerPanel.Height : savedLogHeight;
                // Only widths set by the user are saved; the rest stay proportional
                main.ProjectColumnWidths = hasCustomProjectColumns ? UiLayoutHelper.GetWidths(projectListView) : null;
                main.ServerColumnWidths = hasCustomServerColumns ? UiLayoutHelper.GetWidths(serverListView) : null;
                SettingsManager.SaveUiLayout();
            }
            catch (Exception) { }
        }

        private void RefitAllColumns()
        {
            if (projectListView == null || serverListView == null)
                return;
            inRefitColumns = true;
            try
            {
                if (!hasCustomProjectColumns)
                    FitColumns(projectListView, new int[] { 35, 65 });
                if (!hasCustomServerColumns)
                    FitColumns(serverListView, new int[] { 22, 13, 28, 13, 24 });
            }
            finally
            {
                inRefitColumns = false;
            }
        }

        /// <summary>
        /// Distributes the width of a ListView between its columns by weights,
        /// so that all columns are always visible without horizontal scrolling.
        /// </summary>
        private static void FitColumns(ListView lv, int[] weights)
        {
            if (lv == null || lv.Columns.Count != weights.Length)
                return;

            int total = lv.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 6;
            if (total < 100)
                return;

            int sum = 0;
            for (int i = 0; i < weights.Length; i++)
                sum += weights[i];

            for (int i = 0; i < weights.Length; i++)
            {
                lv.Columns[i].Width = total * weights[i] / sum;
            }
        }

        private void CreateStatusImageList()
        {
            statusImageList = new ImageList();
            statusImageList.ImageSize = new Size(16, 16);
            statusImageList.ColorDepth = ColorDepth.Depth32Bit;

            // Create colored circle images
            statusImageList.Images.Add("green", CreateCircleImage(Color.LimeGreen));
            statusImageList.Images.Add("yellow", CreateCircleImage(Color.Gold));
            statusImageList.Images.Add("red", CreateCircleImage(Color.Red));
            statusImageList.Images.Add("gray", CreateCircleImage(Color.Gray));
            statusImageList.Images.Add("orange", CreateCircleImage(Color.DarkOrange));
        }

        private Bitmap CreateCircleImage(Color color)
        {
            Bitmap bmp = new Bitmap(16, 16);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (SolidBrush brush = new SolidBrush(color))
                {
                    g.FillEllipse(brush, 2, 2, 12, 12);
                }
                using (Pen pen = new Pen(Color.FromArgb(100, 0, 0, 0), 1))
                {
                    g.DrawEllipse(pen, 2, 2, 12, 12);
                }
            }
            return bmp;
        }

        private Icon CreateAppIcon()
        {
            // Create a simple app icon (green circle)
            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(0, 122, 204)))
                {
                    g.FillEllipse(brush, 2, 2, 28, 28);
                }
                using (Font font = new Font("Arial", 14, FontStyle.Bold))
                using (SolidBrush textBrush = new SolidBrush(Color.White))
                {
                    StringFormat sf = new StringFormat();
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("M", font, textBrush, new RectangleF(0, 0, 32, 32), sf);
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        private Panel CreateProjectPanel()
        {
            Panel panel = new Panel();
            panel.Dock = DockStyle.Fill;

            // Header label
            Label headerLabel = new Label();
            headerLabel.Text = "Проекты";
            headerLabel.Font = new Font(this.Font.FontFamily, 10, FontStyle.Bold);
            headerLabel.Dock = DockStyle.Top;
            headerLabel.Height = HeaderHeight;
            headerLabel.TextAlign = ContentAlignment.MiddleLeft;
            headerLabel.Padding = new Padding(5, 0, 0, 0);

            // Project list view
            projectListView = new ListView();
            projectListView.View = View.Details;
            projectListView.FullRowSelect = true;
            projectListView.GridLines = true;
            projectListView.HideSelection = false;
            projectListView.MultiSelect = false;
            projectListView.Dock = DockStyle.Fill;
            projectListView.SmallImageList = statusImageList;
            projectListView.Columns.Add("Название", 120);
            projectListView.Columns.Add("Путь", 200);
            projectListView.SelectedIndexChanged += ProjectListView_SelectedIndexChanged;
            projectListView.DoubleClick += ProjectListView_DoubleClick;
            projectListView.Resize += delegate { RefitAllColumns(); };

            // Project buttons above the list: a fixed bar (BarHeight) with buttons of ButtonHeight,
            // exactly as tall as the preset bar on the right, so both lists start on one line.
            Panel buttonPanel = new Panel();
            buttonPanel.Dock = DockStyle.Top;
            buttonPanel.Height = BarHeight;

            int btnTop = (BarHeight - ButtonHeight) / 2;

            addProjectButton = new Button();
            addProjectButton.Text = "Добавить";
            addProjectButton.Size = new Size(90, ButtonHeight);
            addProjectButton.Location = new Point(4, btnTop);
            addProjectButton.Click += AddProjectButton_Click;

            editProjectButton = new Button();
            editProjectButton.Text = "Изменить";
            editProjectButton.Size = new Size(90, ButtonHeight);
            editProjectButton.Location = new Point(98, btnTop);
            editProjectButton.Click += EditProjectButton_Click;

            deleteProjectButton = new Button();
            deleteProjectButton.Text = "Удалить";
            deleteProjectButton.Size = new Size(90, ButtonHeight);
            deleteProjectButton.Location = new Point(192, btnTop);
            deleteProjectButton.Click += DeleteProjectButton_Click;

            buttonPanel.Controls.Add(addProjectButton);
            buttonPanel.Controls.Add(editProjectButton);
            buttonPanel.Controls.Add(deleteProjectButton);

            // "Открыть в Grok Build" under the project list
            FlowLayoutPanel openPanel = new FlowLayoutPanel();
            openPanel.Dock = DockStyle.Bottom;
            openPanel.AutoSize = true;
            openPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            openPanel.FlowDirection = FlowDirection.LeftToRight;
            openPanel.WrapContents = true;
            openPanel.Padding = new Padding(3);

            openButton = new Button();
            openButton.Text = "Открыть в Grok Build";
            openButton.Size = new Size(180, 30);
            openButton.Click += OpenButton_Click;

            openPanel.Controls.Add(openButton);

            // Docking order: list (Fill) first, then the buttons, then the header, which
            // ends up above the buttons (the last added docked control is placed outermost)
            panel.Controls.Add(projectListView);
            panel.Controls.Add(buttonPanel);
            panel.Controls.Add(headerLabel);
            panel.Controls.Add(openPanel);

            return panel;
        }

        private Panel CreateServerPanel()
        {
            Panel panel = new Panel();
            panel.Dock = DockStyle.Fill;

            // Header row: «MCP серверы» on the left, the flat "..." menu button at the right edge
            Panel serverHeaderPanel = new Panel();
            serverHeaderPanel.Dock = DockStyle.Top;
            serverHeaderPanel.Height = HeaderHeight;
            serverHeaderPanel.Padding = new Padding(0, 2, 4, 2);

            serverHeaderLabel = new Label();
            serverHeaderLabel.Text = "MCP серверы";
            serverHeaderLabel.Font = new Font(this.Font.FontFamily, 10, FontStyle.Bold);
            serverHeaderLabel.Dock = DockStyle.Fill;
            serverHeaderLabel.TextAlign = ContentAlignment.MiddleLeft;
            serverHeaderLabel.Padding = new Padding(5, 0, 0, 0);

            appMenu = new ContextMenuStrip();
            appMenu.ShowImageMargin = false;
            appMenu.Items.Add("Справочник серверов...", null, CatalogButton_Click);
            appMenu.Items.Add("Настройки...", null, SettingsButton_Click);

            menuButton = new Button();
            menuButton.Text = "\u22EF";
            menuButton.Font = new Font("Segoe UI", 12, FontStyle.Bold);
            menuButton.Size = new Size(32, 24);
            menuButton.FlatStyle = FlatStyle.Flat;
            menuButton.FlatAppearance.BorderSize = 0;
            menuButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(225, 225, 225);
            menuButton.FlatAppearance.MouseDownBackColor = Color.FromArgb(205, 205, 205);
            menuButton.TabStop = false;
            menuButton.Dock = DockStyle.Right;
            menuButton.AccessibleName = "Меню";
            menuButton.Click += MenuButton_Click;

            // Fill is added first, the right-docked button after it
            serverHeaderPanel.Controls.Add(serverHeaderLabel);
            serverHeaderPanel.Controls.Add(menuButton);

            // Server list view
            serverListView = new ListView();
            serverListView.View = View.Details;
            serverListView.FullRowSelect = true;
            serverListView.GridLines = true;
            serverListView.ShowItemToolTips = true;
            serverListView.ShowGroups = true;
            serverListView.Dock = DockStyle.Fill;
            serverListView.SmallImageList = statusImageList;
            serverListView.Columns.Add("Сервер", 120);
            serverListView.Columns.Add("Способ запуска", 110);
            serverListView.Columns.Add("URL", 180);
            serverListView.Columns.Add("Статус", 80);
            serverListView.Columns.Add("Ошибка", 150);
            serverListView.Resize += delegate { RefitAllColumns(); };

            // Action button panel (wraps if narrow, so buttons are never hidden)
            FlowLayoutPanel actionPanel = new FlowLayoutPanel();
            actionPanel.Dock = DockStyle.Bottom;
            actionPanel.AutoSize = true;
            actionPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            actionPanel.FlowDirection = FlowDirection.LeftToRight;
            actionPanel.WrapContents = true;
            actionPanel.Padding = new Padding(3);

            startButton = new Button();
            startButton.Text = "Запустить";
            startButton.Size = new Size(120, 30);
            startButton.UseVisualStyleBackColor = true;
            startButton.Click += StartButton_Click;

            stopButton = new Button();
            stopButton.Text = "Остановить";
            stopButton.Size = new Size(120, 30);
            stopButton.UseVisualStyleBackColor = true;
            stopButton.Click += StopButton_Click;

            refreshButton = new Button();
            refreshButton.Text = "Обновить";
            refreshButton.Size = new Size(100, 30);
            refreshButton.UseVisualStyleBackColor = true;
            refreshButton.Click += RefreshButton_Click;

            actionPanel.Controls.Add(startButton);
            actionPanel.Controls.Add(stopButton);
            actionPanel.Controls.Add(refreshButton);

            // Preset selector (above the server list)
            presetPanel = new Panel();
            presetPanel.Dock = DockStyle.Top;
            presetPanel.Height = BarHeight;

            int presetTop = (BarHeight - ButtonHeight) / 2;

            Label presetLabel = new Label();
            presetLabel.Text = "Пресет:";
            presetLabel.Location = new Point(5, presetTop);
            presetLabel.Size = new Size(60, ButtonHeight);
            presetLabel.TextAlign = ContentAlignment.MiddleLeft;

            // A ComboBox keeps its own height (about 23 px); it is centered in the bar
            presetComboBox = new ComboBox();
            presetComboBox.DropDownStyle = ComboBoxStyle.DropDownList;
            presetComboBox.Size = new Size(220, 23);
            presetComboBox.Location = new Point(68, (BarHeight - presetComboBox.Height) / 2);
            presetComboBox.SelectedIndexChanged += PresetComboBox_SelectedIndexChanged;

            applyPresetButton = new Button();
            applyPresetButton.Text = "Применить пресет";
            applyPresetButton.Location = new Point(296, presetTop);
            applyPresetButton.Size = new Size(150, ButtonHeight);
            applyPresetButton.Click += ApplyPresetButton_Click;

            presetPanel.Controls.Add(presetLabel);
            presetPanel.Controls.Add(presetComboBox);
            presetPanel.Controls.Add(applyPresetButton);

            // Docking order: last added docks first (action panel, header, preset bar, list)
            panel.Controls.Add(serverListView);
            panel.Controls.Add(presetPanel);
            panel.Controls.Add(serverHeaderPanel);
            panel.Controls.Add(actionPanel);

            return panel;
        }

        /// <summary>
        /// Opens the menu under the "..." button, right-aligned so it does not go off-screen.
        /// </summary>
        private void MenuButton_Click(object sender, EventArgs e)
        {
            Size size = appMenu.GetPreferredSize(Size.Empty);
            appMenu.Show(menuButton, new Point(menuButton.Width - size.Width, menuButton.Height));
        }

        /// <summary>
        /// Collapsible log: a header strip ("Журнал" toggle, last message preview, "Очистить")
        /// and the white log text box. Collapsed by default.
        /// </summary>
        private void CreateLogPanel()
        {
            const int stripHeight = 28;

            logContainerPanel = new Panel();
            logContainerPanel.Dock = DockStyle.Bottom;
            logContainerPanel.Height = stripHeight;

            logSplitter = new Splitter();
            logSplitter.Dock = DockStyle.Bottom;
            logSplitter.Height = 4;
            logSplitter.MinExtra = 220;
            logSplitter.MinSize = 80;
            logSplitter.Visible = false;
            logSplitter.SplitterMoved += delegate
            {
                if (isLogExpanded)
                    savedLogHeight = logContainerPanel.Height;
            };

            // Header strip
            Panel strip = new Panel();
            strip.Dock = DockStyle.Top;
            strip.Height = stripHeight;
            strip.BackColor = SystemColors.Control;
            strip.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (Pen pen = new Pen(SystemColors.ControlDark))
                {
                    e.Graphics.DrawLine(pen, 0, 0, strip.Width, 0);
                }
            };

            logToggleLabel = new Label();
            logToggleLabel.Text = "\u25B8 Журнал";
            logToggleLabel.Font = new Font(this.Font, FontStyle.Bold);
            logToggleLabel.Dock = DockStyle.Left;
            logToggleLabel.Width = 90;
            logToggleLabel.TextAlign = ContentAlignment.MiddleLeft;
            logToggleLabel.Padding = new Padding(6, 0, 0, 0);
            logToggleLabel.Cursor = Cursors.Hand;
            logToggleLabel.Click += delegate { SetLogExpanded(!isLogExpanded); };

            logPreviewLabel = new Label();
            logPreviewLabel.Text = "";
            logPreviewLabel.Dock = DockStyle.Fill;
            logPreviewLabel.AutoEllipsis = true;
            logPreviewLabel.ForeColor = Color.DimGray;
            logPreviewLabel.TextAlign = ContentAlignment.MiddleLeft;
            logPreviewLabel.Padding = new Padding(6, 0, 6, 0);
            logPreviewLabel.Cursor = Cursors.Hand;
            logPreviewLabel.Click += delegate { SetLogExpanded(!isLogExpanded); };

            logClearButton = new Button();
            logClearButton.Text = "Очистить";
            logClearButton.Dock = DockStyle.Right;
            logClearButton.Width = 80;
            logClearButton.Visible = false;
            logClearButton.Click += delegate
            {
                logTextBox.Clear();
                lastLogMessage = "";
                logPreviewLabel.Text = "";
            };

            // Right-docked first, then left, then fill
            strip.Controls.Add(logPreviewLabel);
            strip.Controls.Add(logToggleLabel);
            strip.Controls.Add(logClearButton);

            // Log text box
            logTextBox = new RichTextBox();
            logTextBox.Dock = DockStyle.Fill;
            logTextBox.ReadOnly = true;
            logTextBox.BackColor = Color.White;
            logTextBox.ForeColor = Color.Black;
            logTextBox.Font = new Font("Consolas", 9);
            logTextBox.WordWrap = false;
            logTextBox.BorderStyle = BorderStyle.None;
            logTextBox.Visible = false;

            logContainerPanel.Controls.Add(logTextBox);
            logContainerPanel.Controls.Add(strip);
        }

        /// <summary>
        /// Expands or collapses the log. The expanded height chosen by the user is remembered.
        /// </summary>
        private void SetLogExpanded(bool expanded)
        {
            if (isLogExpanded && !expanded)
                savedLogHeight = logContainerPanel.Height;

            isLogExpanded = expanded;
            logToggleLabel.Text = expanded ? "\u25BE Журнал" : "\u25B8 Журнал";
            logPreviewLabel.Visible = !expanded;
            logClearButton.Visible = expanded;

            if (expanded)
            {
                int maxHeight = this.ClientSize.Height - 260;
                int h = savedLogHeight;
                if (maxHeight > 80 && h > maxHeight)
                    h = maxHeight;
                if (h < 80)
                    h = 80;
                logContainerPanel.Height = h;
                logTextBox.Visible = true;
                logSplitter.Visible = true;
                logTextBox.Select(logTextBox.TextLength, 0);
                logTextBox.ScrollToCaret();
            }
            else
            {
                logSplitter.Visible = false;
                logTextBox.Visible = false;
                logContainerPanel.Height = 28;
            }
        }

        private void SetupTrayIcon()
        {
            trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add("Показать", null, delegate { ShowFromTray(); });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Выход", null, delegate { ExitApplication(); });

            trayIcon = new NotifyIcon();
            trayIcon.Icon = this.Icon;
            trayIcon.Text = "MCP Launcher";
            trayIcon.ContextMenuStrip = trayMenu;
            trayIcon.DoubleClick += delegate { ShowFromTray(); };
            trayIcon.Visible = true;
        }

        private void SetupStatusTimer()
        {
            statusTimer = new System.Windows.Forms.Timer();
            statusTimer.Interval = SettingsManager.Current.PollIntervalSeconds * 1000;
            statusTimer.Tick += StatusTimer_Tick;
            statusTimer.Start();
        }

        // --- Selection helpers ---

        private object GetSelectedTag()
        {
            if (projectListView.SelectedItems.Count == 0)
                return null;
            return projectListView.SelectedItems[0].Tag;
        }

        private ProjectConfig GetSelectedProject()
        {
            return GetSelectedTag() as ProjectConfig;
        }

        private string GetSelectedKey()
        {
            ProjectConfig p = GetSelectedTag() as ProjectConfig;
            return p != null ? p.Name : null;
        }

        private string StackRoot
        {
            get { return Path.Combine(SettingsManager.Current.McpRootPath, "stack"); }
        }

        // --- Loading and status display ---

        private void LoadProjects()
        {
            string previousKey = GetSelectedKey();

            projectListView.BeginUpdate();
            projectListView.Items.Clear();

            // A new dictionary is built and swapped in, so the background status
            // checker never enumerates a collection that is being changed.
            Dictionary<string, List<McpServerInfo>> newServers = new Dictionary<string, List<McpServerInfo>>();

            Dictionary<string, string> newSlugByProject = new Dictionary<string, string>();
            Dictionary<string, string> newNameBySlug = new Dictionary<string, string>();

            EnsureCatalogAndPresets();

            foreach (ProjectConfig project in SettingsManager.Current.Projects)
            {
                string slug = ProjectSlugResolver.GetSlug(project, SettingsManager.Current.McpRootPath);
                newSlugByProject[project.Name] = slug;
                if (!newNameBySlug.ContainsKey(slug))
                    newNameBySlug[slug] = project.Name;

                ListViewItem item = new ListViewItem(project.Name);
                item.SubItems.Add(project.ProjectFolder);
                item.Tag = project;
                item.ImageKey = "gray";
                projectListView.Items.Add(item);

                // Servers of the selected preset (catalog); old mcp.json reading only as fallback
                if (project.Presets.Count > 0)
                    newServers[project.Name] = PresetService.BuildServers(project, CatalogManager.Current);
                else
                    newServers[project.Name] = McpConfigReader.ReadServers(project.ProjectFolder);
            }

            projectServers = newServers;
            slugByProject = newSlugByProject;
            nameBySlug = newNameBySlug;

            // Restore selection (or select the first project)
            ListViewItem toSelect = null;
            foreach (ListViewItem item in projectListView.Items)
            {
                ProjectConfig tagged = item.Tag as ProjectConfig;
                if (tagged == null)
                    continue;
                string key = tagged.Name;
                if (previousKey != null && key == previousKey)
                {
                    toSelect = item;
                    break;
                }
            }
            if (toSelect == null && projectListView.Items.Count > 0)
                toSelect = projectListView.Items[0];
            if (toSelect != null)
                toSelect.Selected = true;

            projectListView.EndUpdate();

            UpdateServerListView();
            UpdateButtonStates();

            // Start initial status check
            CheckAllProjectStatuses();
        }

        /// <summary>
        /// Creates the server catalog from the projects' current mcp.json files
        /// (first start) and presets «Полный» / «Без КД2» for projects without presets.
        /// </summary>
        private void EnsureCatalogAndPresets()
        {
            List<string> log = new List<string>();
            bool catalogExisted = CatalogManager.Exists;
            ServerCatalog catalog = CatalogManager.Current;
            bool changed = false;

            foreach (ProjectConfig project in SettingsManager.Current.Projects)
            {
                project.Normalize();
                if (PresetService.NeedsImport(project))
                {
                    if (PresetService.ImportProject(project, catalog, log))
                        changed = true;
                }
            }

            if (changed || !catalogExisted)
            {
                try
                {
                    CatalogManager.Save();
                    if (changed)
                    {
                        BackupSettingsOnce();
                        SettingsManager.Save();
                    }
                }
                catch (Exception ex)
                {
                    log.Add("ОШИБКА сохранения справочника/настроек: " + ex.Message);
                }
            }

            // «Параметры» filled from config.env while the settings were loaded (migration)
            if (SettingsManager.ParametersMigrated)
            {
                try
                {
                    BackupSettingsOnce();
                    SettingsManager.Save();
                    SettingsManager.ParametersMigrated = false;
                    log.Add("Параметры проектов заполнены из config.env (см. карточку проекта)");
                }
                catch (Exception ex)
                {
                    log.Add("ОШИБКА сохранения настроек: " + ex.Message);
                }
            }

            // EDT launch settings: workspace of every project and the default 1cedt.exe
            if (EnsureEdtDefaults(log))
            {
                try
                {
                    BackupSettingsOnce();
                    SettingsManager.Save();
                }
                catch (Exception ex)
                {
                    log.Add("ОШИБКА сохранения настроек: " + ex.Message);
                }
            }

            foreach (string line in log)
                LogMessage(line, Color.DarkBlue);
        }

        /// <summary>
        /// Fills empty EDT settings once: the workspace of each project (folder with .metadata
        /// next to the project folder) and the path to 1cedt.exe. Never overwrites values.
        /// </summary>
        private bool EnsureEdtDefaults(List<string> log)
        {
            bool changed = false;
            AppSettings settings = SettingsManager.Current;
            if (String.IsNullOrEmpty(settings.EdtExePath))
            {
                string exe = EdtLauncher.DetectDefaultExe();
                if (exe.Length > 0)
                {
                    settings.EdtExePath = exe;
                    changed = true;
                    log.Add("Найден 1C:EDT: " + exe + " (можно изменить в «Настройках»)");
                }
            }
            foreach (ProjectConfig project in settings.Projects)
            {
                if (!String.IsNullOrEmpty(project.EdtWorkspacePath))
                    continue;
                string ws = EdtLauncher.GuessWorkspace(project.ProjectFolder);
                if (ws.Length > 0)
                {
                    project.EdtWorkspacePath = ws;
                    changed = true;
                    log.Add("«" + project.Name + "»: workspace 1C:EDT — " + ws);
                }
            }
            return changed;
        }

        private bool settingsBackedUp;

        /// <summary>
        /// One backup of the settings file per launcher session, before the first change.
        /// </summary>
        private void BackupSettingsOnce()
        {
            if (settingsBackedUp)
                return;
            settingsBackedUp = true;
            try
            {
                string path = SettingsManager.GetSettingsPath();
                if (File.Exists(path))
                    File.Copy(path, path + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true);
            }
            catch (Exception) { }
        }

        /// <summary>
        /// Requests a status check. If manual=true, shows completion message in the log.
        /// If a check is already running, queues a fresh check to run after it completes.
        /// </summary>
        private void CheckAllProjectStatuses(bool manual)
        {
            if (isChecking)
            {
                // Queue a refresh to run after the current check completes
                pendingRefresh = true;
                if (manual)
                    isManualRefresh = true;
                return;
            }
            
            isChecking = true;
            bool showCompletion = manual || isManualRefresh;
            isManualRefresh = manual;
            pendingRefresh = false;

            Dictionary<string, List<McpServerInfo>> snapshot = projectServers;
            string selectedKey = null;
            SafeInvoke(delegate { selectedKey = GetSelectedKey(); });

            Thread bgThread = new Thread(delegate()
            {
                try
                {
                    // One docker query per cycle, on this background thread
                    DockerOwnership docker = DockerOwnership.Query();

                    // Build list of project keys, with selected project first
                    List<string> keys = new List<string>();
                    if (selectedKey != null && snapshot.ContainsKey(selectedKey))
                    {
                        keys.Add(selectedKey);
                    }
                    foreach (string k in snapshot.Keys)
                    {
                        if (k != selectedKey)
                            keys.Add(k);
                    }

                    // Check projects one by one with incremental UI updates
                    foreach (string key in keys)
                    {
                        List<McpServerInfo> servers;
                        if (!snapshot.TryGetValue(key, out servers))
                            continue;

                        McpServerChecker.CheckServersParallel(servers);
                        ApplyOwnership(key, servers, docker);

                        // Update UI for this project immediately
                        string projectKey = key;
                        SafeInvoke(delegate { UpdateProjectStatusIcon(projectKey); });
                    }

                    dockerSnapshot = docker;

                    // Final UI update (button states, etc.)
                    SafeInvoke(delegate
                    {
                        UpdateServerListView();
                        UpdateButtonStates();
                    });

                    // Show completion message for manual refresh
                    if (showCompletion)
                    {
                        SafeInvoke(delegate { LogMessage("Обновление статусов завершено", Color.DarkGreen); });
                    }
                }
                finally
                {
                    isChecking = false;
                    
                    // If a refresh was requested while we were checking, start a new check
                    if (pendingRefresh)
                    {
                        SafeInvoke(delegate { CheckAllProjectStatuses(isManualRefresh); });
                    }
                }
            });
            bgThread.IsBackground = true;
            bgThread.Start();
        }

        /// <summary>
        /// Backward-compatible overload (non-manual check).
        /// </summary>
        private void CheckAllProjectStatuses()
        {
            CheckAllProjectStatuses(false);
        }

        /// <summary>
        /// Updates the status icon for a single project in the project list.
        /// </summary>
        private void UpdateProjectStatusIcon(string projectKey)
        {
            foreach (ListViewItem item in projectListView.Items)
            {
                ProjectConfig project = item.Tag as ProjectConfig;
                if (project == null || project.Name != projectKey)
                    continue;

                List<McpServerInfo> servers;
                if (!projectServers.TryGetValue(project.Name, out servers) || servers.Count == 0)
                {
                    item.ImageKey = "gray";
                    break;
                }

                item.ImageKey = ComputeIconKey(servers);
                
                // If this project is currently selected, also update the server list and buttons
                if (GetSelectedKey() == projectKey)
                {
                    UpdateServerListView();
                    UpdateButtonStates();
                }
                break;
            }
        }

        /// <summary>
        /// Applies docker ownership info to servers of a single project.
        /// </summary>
        private void ApplyOwnership(string projectKey, List<McpServerInfo> servers, DockerOwnership docker)
        {
            if (docker == null)
                return;
            
            ProjectConfig project = null;
            foreach (ProjectConfig p in SettingsManager.Current.Projects)
            {
                if (p.Name == projectKey)
                {
                    project = p;
                    break;
                }
            }
            if (project == null)
                return;

            OwnershipApplier.Apply(servers, GetProjectSlug(project), docker, nameBySlug);
        }

        private string GetProjectSlug(ProjectConfig project)
        {
            string slug;
            if (project != null && slugByProject.TryGetValue(project.Name, out slug))
                return slug;
            return ProjectSlugResolver.GetSlug(project, SettingsManager.Current.McpRootPath);
        }

        /// <summary>
        /// Returns the display name of another project whose containers publish ports 8000/8006,
        /// or null if nobody else holds them. Uses the cached snapshot from the last poll
        /// (no docker call on the UI thread).
        /// </summary>
        private string FindOtherPortHolder(ProjectConfig project)
        {
            string mySlug = GetProjectSlug(project);

            DockerOwnership docker = dockerSnapshot;
            if (docker != null && docker.Available)
            {
                List<string> holders = new List<string>();
                List<int> ports = GetProjectDockerPorts(project);
                foreach (int port in ports)
                {
                    DockerContainerOwner owner;
                    if (docker.PortOwners.TryGetValue(port, out owner) &&
                        !String.IsNullOrEmpty(owner.Slug) &&
                        !String.Equals(owner.Slug, mySlug, StringComparison.OrdinalIgnoreCase))
                    {
                        string display = OwnershipApplier.DisplayName(owner.Slug, nameBySlug);
                        if (!holders.Contains(display))
                            holders.Add(display);
                    }
                }
                if (holders.Count > 0)
                    return String.Join(", ", holders.ToArray());
                return null;
            }

            // Docker could not be queried: fall back to what this session started
            if (activeDockerProject != null && activeDockerProject != project.Name)
                return activeDockerProject;
            return null;
        }

        /// <summary>
        /// Host ports of the project's own docker servers (code metadata, graph) from the preset.
        /// </summary>
        private List<int> GetProjectDockerPorts(ProjectConfig project)
        {
            List<int> ports = new List<int>();
            foreach (McpServerInfo s in GetProjectServers(project))
            {
                if (s.Launch == McpServerLaunch.Docker && s.Scope == McpServerScope.Project && s.Port > 0 && !ports.Contains(s.Port))
                    ports.Add(s.Port);
            }
            return ports;
        }

        /// <summary>
        /// Applies docker container ownership to the project docker servers of every project.
        /// </summary>
        private void ApplyOwnershipAll(Dictionary<string, List<McpServerInfo>> snapshot, DockerOwnership docker)
        {
            foreach (ProjectConfig project in SettingsManager.Current.Projects)
            {
                List<McpServerInfo> servers;
                if (snapshot.TryGetValue(project.Name, out servers))
                {
                    OwnershipApplier.Apply(servers, GetProjectSlug(project), docker, nameBySlug);
                }
            }
        }

        /// <summary>
        /// Fresh docker query (background thread only) + ownership for one project's servers.
        /// </summary>
        private DockerOwnership RefreshOwnership(ProjectConfig project, List<McpServerInfo> servers)
        {
            DockerOwnership docker = DockerOwnership.Query();
            dockerSnapshot = docker;
            if (project != null)
                OwnershipApplier.Apply(servers, GetProjectSlug(project), docker, nameBySlug);
            return docker;
        }

        private static string ComputeIconKey(List<McpServerInfo> servers)
        {
            if (servers == null || servers.Count == 0)
                return "gray";

            int upCount = 0;
            int downCount = 0;
            int busyCount = 0;
            int checkableCount = 0;

            foreach (McpServerInfo server in servers)
            {
                if (server.Status == McpServerStatus.Stdio)
                    continue;

                checkableCount++;
                if (server.Status == McpServerStatus.Up)
                    upCount++;
                else if (server.Status == McpServerStatus.Down)
                    downCount++;
                else if (server.Status == McpServerStatus.Busy)
                    busyCount++;
            }

            if (checkableCount == 0)
                return "gray";
            if (busyCount > 0)
                return "orange";
            if (upCount == checkableCount)
                return "green";
            if (downCount == checkableCount)
                return "red";
            return "yellow";
        }

        private void UpdateProjectStatusIcons()
        {
            foreach (ListViewItem item in projectListView.Items)
            {
                ProjectConfig project = item.Tag as ProjectConfig;
                if (project == null) continue;
                string key = project.Name;

                List<McpServerInfo> servers;
                if (!projectServers.TryGetValue(key, out servers))
                {
                    item.ImageKey = "gray";
                    continue;
                }

                item.ImageKey = ComputeIconKey(servers);
            }

            // Update server details for the selected row
            UpdateServerListView();
        }

        private static string StatusText(McpServerInfo server)
        {
            switch (server.Status)
            {
                case McpServerStatus.Up: return "Доступен";
                case McpServerStatus.Busy: return "Занят: " + (String.IsNullOrEmpty(server.OwnerDisplay) ? "?" : server.OwnerDisplay);
                case McpServerStatus.Down: return "Недоступен";
                case McpServerStatus.Checking: return "Проверка...";
                default: return "Не проверен";
            }
        }

        /// <summary>
        /// UI-only name: the project's key suffix (e.g. "-myproject", "-projecta") is hidden. The mcp.json keys themselves are unchanged.
        /// </summary>
        private string DisplayServerName(string key, McpServerInfo server)
        {
            if (!String.IsNullOrEmpty(server.DisplayName))
                return server.DisplayName;
            List<McpServerInfo> servers;
            if (!projectServers.TryGetValue(key, out servers))
                return server.Name;

            string suffix = GetCommonKeySuffix(servers);
            if (suffix.Length > 0 && server.Name.Length > suffix.Length + 1 &&
                server.Name.EndsWith("-" + suffix, StringComparison.OrdinalIgnoreCase))
            {
                return server.Name.Substring(0, server.Name.Length - suffix.Length - 1);
            }
            return server.Name;
        }

        /// <summary>
        /// Finds the suffix shared by (almost) all server keys of a project: the text after
        /// the last '-' that occurs most often. Returns "" if there is no clear common suffix.
        /// </summary>
        private static string GetCommonKeySuffix(List<McpServerInfo> servers)
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int total = 0;
            foreach (McpServerInfo s in servers)
            {
                if (String.IsNullOrEmpty(s.Name))
                    continue;
                total++;
                int idx = s.Name.LastIndexOf('-');
                if (idx <= 0 || idx == s.Name.Length - 1)
                    continue;
                string suf = s.Name.Substring(idx + 1);
                int c;
                counts.TryGetValue(suf, out c);
                counts[suf] = c + 1;
            }

            string best = "";
            int bestCount = 0;
            foreach (KeyValuePair<string, int> kv in counts)
            {
                if (kv.Value > bestCount)
                {
                    best = kv.Key;
                    bestCount = kv.Value;
                }
            }

            // Need at least two keys with the same suffix and at least half of all keys
            if (bestCount >= 2 && bestCount * 2 >= total)
                return best;
            return "";
        }

        private void UpdateServerListView()
        {
            UpdateServerListViewCore();
            // Start/Stop depend on the current statuses of the servers
            UpdateButtonStates();
        }

        private void UpdateServerListViewCore()
        {
            string key = GetSelectedKey();
            if (key == null)
            {
                serverListView.Items.Clear();
                serverHeaderLabel.Text = "MCP серверы";
                return;
            }

            List<McpServerInfo> servers;
            if (!projectServers.TryGetValue(key, out servers))
            {
                serverListView.Items.Clear();
                return;
            }

            serverHeaderLabel.Text = "MCP серверы проекта: " + key;

            FillPresetCombo();

            serverListView.BeginUpdate();
            serverListView.Items.Clear();
            serverListView.Groups.Clear();

            // Two groups by the «Многопроектный» flag of the server
            ListViewGroup projectGroup = new ListViewGroup("Серверы проекта");
            ListViewGroup multiGroup = new ListViewGroup("Многопроектные серверы");
            serverListView.Groups.Add(projectGroup);
            serverListView.Groups.Add(multiGroup);

            foreach (McpServerInfo server in servers)
            {
                ListViewItem item = new ListViewItem(DisplayServerName(key, server));
                item.Group = server.IsMultiProject ? multiGroup : projectGroup;
                item.SubItems.Add(server.LaunchText);

                if (server.IsStdio)
                {
                    item.SubItems.Add("stdio");
                    item.SubItems.Add("не проверяется");
                    item.SubItems.Add("");
                    item.ImageKey = "gray";
                }
                else
                {
                    item.SubItems.Add(server.Url);
                    item.SubItems.Add(StatusText(server));

                    string error = "";
                    if (server.Status == McpServerStatus.Busy)
                    {
                        error = "порт занят другим проектом (" + server.OwnerDisplay + ")";
                    }
                    else if (server.Status == McpServerStatus.Up && server.OwnershipUnknown)
                    {
                        error = server.OwnershipNote;
                    }
                    else if (server.Status == McpServerStatus.Down)
                    {
                        if (server.Launch == McpServerLaunch.Edt)
                            error = "1C:EDT не запущен (кнопка «Запустить» откроет EDT)";
                        else
                            error = server.LastError;
                    }
                    item.SubItems.Add(error);

                    switch (server.Status)
                    {
                        case McpServerStatus.Up: item.ImageKey = "green"; break;
                        case McpServerStatus.Busy: item.ImageKey = "orange"; break;
                        case McpServerStatus.Down: item.ImageKey = "red"; break;
                        default: item.ImageKey = "gray"; break;
                    }

                    item.ToolTipText = server.Url + (String.IsNullOrEmpty(server.LastError) ? "" : "\n" + server.LastError);
                }

                item.ToolTipText = "Ключ в mcp.json: " + server.Name +
                    (server.IsMultiProjectDocker ? "\nКонтейнер используется несколькими проектами" : "") +
                    "\n" + item.ToolTipText;
                item.Tag = server;
                serverListView.Items.Add(item);
            }

            serverListView.EndUpdate();
        }

        // --- Presets ---

        private string presetComboProject;

        private void FillPresetCombo()
        {
            ProjectConfig project = GetSelectedProject();
            string projectName = project == null ? null : project.Name;
            string active = project == null ? null : (project.GetActivePreset() == null ? null : project.GetActivePreset().Name);

            // Do not rebuild on every status refresh (the drop-down would close)
            if (projectName == presetComboProject && presetComboBox.SelectedItem as string == active &&
                project != null && presetComboBox.Items.Count == project.Presets.Count)
                return;

            fillingPresetCombo = true;
            try
            {
                presetComboProject = projectName;
                presetComboBox.Items.Clear();
                if (project != null)
                {
                    foreach (PresetConfig p in project.Presets)
                        presetComboBox.Items.Add(p.Name);
                    if (active != null)
                        presetComboBox.SelectedItem = active;
                }
                presetPanel.Visible = true;
                presetComboBox.Enabled = project != null && project.Presets.Count > 0;
                applyPresetButton.Enabled = project != null && project.Presets.Count > 0 && !isStarting && !isStopping;
            }
            finally
            {
                fillingPresetCombo = false;
            }
        }

        private void PresetComboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (fillingPresetCombo)
                return;
            ProjectConfig project = GetSelectedProject();
            string name = presetComboBox.SelectedItem as string;
            if (project == null || name == null || name == project.ActivePreset)
                return;
            project.ActivePreset = name;
            BackupSettingsOnce();
            SettingsManager.Save();
            LogMessage("«" + project.Name + "»: выбран пресет «" + name + "». Нажмите «Применить пресет» или «Открыть в Grok Build», чтобы обновить mcp.json", Color.Black);
            this.BeginInvoke((MethodInvoker)LoadProjects);
        }

        private void ApplyPresetButton_Click(object sender, EventArgs e)
        {
            ProjectConfig project = GetSelectedProject();
            if (project == null)
                return;
            ApplyPreset(project);
        }

        /// <summary>
        /// Regenerates .cursor\mcp.json of the project from its selected preset.
        /// Returns false on error. Never logs header values.
        /// </summary>
        private bool ApplyPreset(ProjectConfig project)
        {
            if (project.Presets.Count == 0)
                return true;
            PresetConfig preset = project.GetActivePreset();
            if (ProjectEnv.EnsureParametersFromPresets(project, SettingsManager.Current.Projects, CatalogManager.Current))
            {
                BackupSettingsOnce();
                SettingsManager.Save();
                LogMessage("«" + project.Name + "»: параметры дополнены из пресета (порты / PROJECT_KEY и т. п.)", Color.DarkBlue);
            }
            int keysBefore = project.ServerKeys.Count;
            GenerateResult r = PresetService.Generate(project, CatalogManager.Current);
            foreach (string w in r.Warnings)
                LogMessage("ВНИМАНИЕ: " + w, Color.FromArgb(180, 100, 0));
            if (!String.IsNullOrEmpty(r.Error))
            {
                LogMessage("ОШИБКА: не удалось обновить mcp.json проекта «" + project.Name + "»: " + r.Error, Color.DarkRed);
                return false;
            }
            if (project.ServerKeys.Count != keysBefore)
            {
                BackupSettingsOnce();
                SettingsManager.Save();
            }
            if (r.Changed)
                LogMessage("«" + project.Name + "»: mcp.json обновлён по пресету «" + preset.Name + "»" +
                    (r.BackupPath.Length > 0 ? " (копия: " + Path.GetFileName(r.BackupPath) + ")" : "") +
                    ". Grok Build может попросить заново включить серверы.", Color.DarkGreen);
            else
                LogMessage("«" + project.Name + "»: mcp.json уже соответствует пресету «" + preset.Name + "», без изменений", Color.DimGray);
            return true;
        }

        private void CatalogButton_Click(object sender, EventArgs e)
        {
            using (CatalogForm form = new CatalogForm(CatalogManager.Current))
            {
                if (form.ShowDialog(this) != DialogResult.OK)
                    return;

                ServerCatalog catalog = CatalogManager.Current;
                catalog.Servers = form.Servers;

                // Remove deleted servers from presets
                bool settingsChanged = false;
                foreach (ProjectConfig p in SettingsManager.Current.Projects)
                {
                    foreach (PresetConfig preset in p.Presets)
                    {
                        int removed = preset.ServerIds.RemoveAll(delegate(string id) { return catalog.Find(id) == null; });
                        if (removed > 0)
                            settingsChanged = true;
                    }
                }

                try
                {
                    CatalogManager.Save();
                    if (settingsChanged)
                    {
                        BackupSettingsOnce();
                        SettingsManager.Save();
                    }
                    LogMessage("Справочник серверов сохранён (" + catalog.Servers.Count + " серверов)", Color.DarkGreen);
                }
                catch (Exception ex)
                {
                    LogMessage("ОШИБКА сохранения справочника: " + ex.Message, Color.DarkRed);
                }
                LoadProjects();
            }
        }

        // --- Event Handlers ---

        private void StatusTimer_Tick(object sender, EventArgs e)
        {
            if (!isStarting && !isStopping)
            {
                CheckAllProjectStatuses();
            }
        }

        private void ProjectListView_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdateServerListView();
            UpdateButtonStates();
        }

        private void ProjectListView_DoubleClick(object sender, EventArgs e)
        {
            if (GetSelectedProject() != null)
            {
                EditSelectedProject();
            }
        }

        /// <summary>
        /// «Запустить» is available when some locally startable server (Docker or EDT) of the
        /// selected preset is not up; «Остановить» when at least one local Docker server
        /// (project-level or multi-project) is running.
        /// </summary>
        private void GetStartStopAvailability(out bool canStart, out bool canStop)
        {
            canStart = false;
            canStop = false;
            string key = GetSelectedKey();
            List<McpServerInfo> servers;
            if (key == null || !projectServers.TryGetValue(key, out servers))
                return;
            foreach (McpServerInfo server in servers)
            {
                if (server.Launch == McpServerLaunch.Docker || server.Launch == McpServerLaunch.Edt)
                {
                    if (server.Status != McpServerStatus.Up)
                        canStart = true;
                }
                // Can stop if any local Docker server (project-level OR multi-project) is running
                if (server.Launch == McpServerLaunch.Docker && server.Status == McpServerStatus.Up)
                    canStop = true;
            }
        }

        private void UpdateButtonStates()
        {
            bool isProject = GetSelectedProject() != null;
            bool busy = isStarting || isStopping;

            editProjectButton.Enabled = isProject;
            deleteProjectButton.Enabled = isProject;

            bool canStart = false;
            bool canStop = false;
            if (isProject && !busy)
                GetStartStopAvailability(out canStart, out canStop);
            startButton.Enabled = canStart;
            stopButton.Enabled = canStop;
            openButton.Enabled = isProject && !busy && !isPreparingOpen;

            if (applyPresetButton != null)
            {
                ProjectConfig sel = GetSelectedProject();
                applyPresetButton.Enabled = sel != null && sel.Presets.Count > 0 && !busy;
            }
        }

        private void AddProjectButton_Click(object sender, EventArgs e)
        {
            using (ProjectForm form = new ProjectForm())
            {
                if (form.ShowDialog(this) == DialogResult.OK)
                {
                    SettingsManager.Current.Projects.Add(form.Project);
                    BackupSettingsOnce();
                    SettingsManager.Save();
                    LogScaffoldResult(form.Project.Name, form.LastScaffoldLog);
                    LoadProjects();
                }
            }
        }

        private void EditProjectButton_Click(object sender, EventArgs e)
        {
            EditSelectedProject();
        }

        private void EditSelectedProject()
        {
            ProjectConfig project = GetSelectedProject();
            if (project == null)
                return;

            using (ProjectForm form = new ProjectForm(project))
            {
                if (form.ShowDialog(this) == DialogResult.OK)
                {
                    // Update the project in the list
                    int index = SettingsManager.Current.Projects.IndexOf(project);
                    if (index >= 0)
                    {
                        SettingsManager.Current.Projects[index] = form.Project;
                    }
                    BackupSettingsOnce();
                    SettingsManager.Save();
                    LogScaffoldResult(form.Project.Name, form.LastScaffoldLog);
                    LoadProjects();
                }
            }
        }

        private void LogScaffoldResult(string projectName, List<string> log)
        {
            if (log == null || log.Count == 0)
                return;
            LogMessage("«" + projectName + "»: файлы проекта", Color.DarkBlue);
            foreach (string line in log)
                LogMessage("  " + line, Color.DimGray);
        }

        private void DeleteProjectButton_Click(object sender, EventArgs e)
        {
            ProjectConfig project = GetSelectedProject();
            if (project == null)
                return;

            string message = String.Format(
                "Вы уверены, что хотите удалить проект «{0}»?", project.Name);
            
            DialogResult result = MessageBox.Show(
                message, "Подтверждение", 
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);

            if (result == DialogResult.Yes)
            {
                SettingsManager.Current.Projects.Remove(project);
                SettingsManager.Save();
                LoadProjects();
            }
        }

        private void SettingsButton_Click(object sender, EventArgs e)
        {
            using (SettingsForm form = new SettingsForm())
            {
                if (form.ShowDialog(this) == DialogResult.OK)
                {
                    // Update timer interval
                    statusTimer.Interval = SettingsManager.Current.PollIntervalSeconds * 1000;
                    // Reload projects (stack folder paths may have changed)
                    LoadProjects();
                }
            }
        }

        /// <summary>
        /// "Запустить": starts only servers (never Grok Build).
        /// Starts only the servers of the selected project.
        /// </summary>
        private void StartButton_Click(object sender, EventArgs e)
        {
            if (isStarting || isStopping)
                return;

            ProjectConfig project = GetSelectedProject();
            if (project == null)
                return;

            BeginStart(project, false);
        }

        private void StopButton_Click(object sender, EventArgs e)
        {
            if (isStarting || isStopping)
                return;

            ProjectConfig project = GetSelectedProject();
            if (project == null)
                return;

            // Determine which servers are running
            List<McpServerInfo> runningOwn = new List<McpServerInfo>();
            List<McpServerInfo> runningMulti = new List<McpServerInfo>();
            foreach (McpServerInfo s in GetProjectServers(project))
            {
                if (s.Launch != McpServerLaunch.Docker || s.Status != McpServerStatus.Up)
                    continue;
                if (s.IsMultiProject)
                    runningMulti.Add(s);
                else
                    runningOwn.Add(s);
            }

            bool stopOwn = false;
            bool stopMulti = false;

            if (runningOwn.Count > 0 && runningMulti.Count == 0)
            {
                // Only project-level servers running: stop them without asking
                stopOwn = true;
            }
            else if (runningOwn.Count > 0 && runningMulti.Count > 0)
            {
                // Both project-level and multi-project servers running: show 3-option dialog
                string multiNames = GetServerDisplayNames(runningMulti);
                string message = String.Format(
                    "Среди запущенных серверов пресета есть многопроектные:\n{0}\n\n" +
                    "Они могут использоваться другими проектами.\n\n" +
                    "Остановить вместе с многопроектными?",
                    multiNames);

                DialogResult result = MessageBox.Show(this, message, "Остановка серверов",
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2);

                if (result == DialogResult.Yes)
                {
                    stopOwn = true;
                    stopMulti = true;
                }
                else if (result == DialogResult.No)
                {
                    stopOwn = true;
                    stopMulti = false;
                }
                else
                {
                    return; // Cancel
                }
            }
            else if (runningOwn.Count == 0 && runningMulti.Count > 0)
            {
                // Only multi-project servers running (e.g. a project with KD20): confirm
                string multiNames = GetServerDisplayNames(runningMulti);
                string message = String.Format(
                    "В пресете проекта запущены только многопроектные серверы:\n{0}\n\n" +
                    "Они могут использоваться другими проектами.\n\n" +
                    "Остановить их?",
                    multiNames);

                DialogResult result = MessageBox.Show(this, message, "Остановка многопроектных серверов",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);

                if (result == DialogResult.Yes)
                {
                    stopMulti = true;
                }
                else
                {
                    return; // No
                }
            }
            else
            {
                // Nothing to stop
                return;
            }

            BeginStop(project, stopOwn, stopMulti, runningOwn, runningMulti);
        }

        /// <summary>
        /// Returns display names of servers for dialogs (without project suffix).
        /// </summary>
        private string GetServerDisplayNames(List<McpServerInfo> servers)
        {
            List<string> names = new List<string>();
            foreach (McpServerInfo s in servers)
            {
                string name = !String.IsNullOrEmpty(s.DisplayName) ? s.DisplayName : s.Name;
                names.Add("  • " + name);
            }
            return String.Join("\n", names.ToArray());
        }

        /// <summary>
        /// "Обновить": manually refresh all server statuses right now.
        /// If a check is already running, queues a fresh check to run after.
        /// </summary>
        private void RefreshButton_Click(object sender, EventArgs e)
        {
            LogMessage("Обновление статусов серверов...", Color.Black);
            
            if (isChecking)
            {
                // Queue a refresh; CheckAllProjectStatuses will handle the pending flag
                LogMessage("(ожидание завершения текущей проверки)", Color.Gray);
            }
            
            CheckAllProjectStatuses(true);
        }

        /// <summary>
        /// "Открыть в Grok Build": first checks the servers; if some are unavailable,
        /// tells the user and offers to start them.
        /// </summary>
        private void OpenButton_Click(object sender, EventArgs e)
        {
            ProjectConfig project = GetSelectedProject();
            if (project == null || isStarting || isStopping || isPreparingOpen)
                return;

            // mcp.json is brought in line with the selected preset first (written only if it changes)
            if (!ApplyPreset(project))
            {
                if (MessageBox.Show(this, "Не удалось обновить mcp.json по пресету (см. журнал).\n\nВсё равно продолжить открытие?",
                        "MCP Launcher", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    return;
            }

            List<McpServerInfo> servers;
            if (!projectServers.TryGetValue(project.Name, out servers))
            {
                OpenInGrokBuild(project.ProjectFolder);
                return;
            }

            isPreparingOpen = true;
            UpdateButtonStates();

            Thread t = new Thread(delegate()
            {
                try
                {
                    // Fresh check so the answer is not older than the last timer tick
                    McpServerChecker.CheckServersParallel(servers);
                    RefreshOwnership(project, servers);
                }
                finally
                {
                    SafeInvoke(delegate
                    {
                        isPreparingOpen = false;
                        UpdateButtonStates();
                        AfterCheckBeforeOpen(project, servers);
                    });
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void AfterCheckBeforeOpen(ProjectConfig project, List<McpServerInfo> servers)
        {
            List<McpServerInfo> down = GetDownServers(servers);

            if (down.Count == 0)
            {
                OpenInGrokBuild(project.ProjectFolder);
                return;
            }

            bool canStart = false;
            foreach (McpServerInfo s in down)
            {
                if (IsStartableFor(project, s))
                {
                    canStart = true;
                    break;
                }
            }

            LogMessage("Перед открытием «" + project.Name + "» недоступны серверы: " + JoinNames(down), Color.FromArgb(180, 100, 0));

            using (UnavailableServersForm dialog = new UnavailableServersForm(project.Name, down, canStart))
            {
                DialogResult result = dialog.ShowDialog(this);

                if (result == DialogResult.Yes)
                {
                    BeginStart(project, true);
                }
                else if (result == DialogResult.No)
                {
                    LogMessage("Открытие «" + project.Name + "» в Grok Build при недоступных серверах (по выбору пользователя)", Color.FromArgb(180, 100, 0));
                    OpenInGrokBuild(project.ProjectFolder);
                }
            }
        }

        // --- Server list helpers ---

        private static List<McpServerInfo> GetDownServers(List<McpServerInfo> servers)
        {
            List<McpServerInfo> down = new List<McpServerInfo>();
            foreach (McpServerInfo s in servers)
            {
                if (s.IsStdio)
                    continue;
                if (s.Status != McpServerStatus.Up)
                    down.Add(s);
            }
            return down;
        }

        private static string JoinNames(List<McpServerInfo> servers)
        {
            StringBuilder sb = new StringBuilder();
            foreach (McpServerInfo s in servers)
            {
                if (sb.Length > 0)
                    sb.Append(", ");
                sb.Append(s.Name);
            }
            return sb.ToString();
        }

        /// <summary>
        /// True if the launcher can start this server: local docker containers always,
        /// EDT MCP servers by starting 1C:EDT with the project's workspace.
        /// External servers are never started.
        /// </summary>
        private static bool IsStartableFor(ProjectConfig project, McpServerInfo s)
        {
            if (s.Status == McpServerStatus.Busy)
                return false;
            if (s.Launch == McpServerLaunch.Docker)
                return true;
            if (s.Launch == McpServerLaunch.Edt)
                return true;
            return false;
        }

        // --- Start logic ---

        /// <summary>
        /// Starts the unavailable servers of the project's current preset on a background thread:
        /// local docker (multi-project stack and the project's own stack), 1C:EDT.
        /// External servers are not started. thenOpen: open Grok Build afterwards.
        /// </summary>
        private void BeginStart(ProjectConfig project, bool thenOpen)
        {
            if (isStarting || isStopping || project == null)
                return;

            // Port conflict between local docker projects (only if two projects were given the
            // same ports in config.env): docker ownership tells who publishes the ports.
            if (GetProjectDockerPorts(project).Count > 0)
            {
                string holder = FindOtherPortHolder(project);
                if (holder != null)
                {
                    string message = String.Format(
                        "Порты docker-серверов проекта «{1}» сейчас заняты контейнерами проекта «{0}».\n" +
                        "Обычно у каждого проекта свои порты (карточка проекта, таблица «Параметры»: CODE_METADATA_PORT, GRAPH_PORT) — проверьте настройки.\n\n" +
                        "Запуск проекта «{1}», скорее всего, не получится из-за конфликта портов.\n\n" +
                        "Всё равно попробовать?",
                        holder, project.Name);

                    DialogResult result = MessageBox.Show(
                        message, "Конфликт портов",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning);

                    if (result != DialogResult.Yes)
                        return;
                }
            }

            isStarting = true;
            UpdateButtonStates();

            LogMessage("=== Запуск: проект " + project.Name + " ===", Color.DarkBlue);

            Thread startThread = new Thread(delegate() { StartAsync(project, thenOpen); });
            startThread.IsBackground = true;
            startThread.Start();
        }

        private void StartAsync(ProjectConfig project, bool thenOpen)
        {
            try
            {
                List<McpServerInfo> servers = GetProjectServers(project);
                McpServerChecker.CheckServersParallel(servers);
                RefreshOwnership(project, servers);

                List<McpServerInfo> multiDown = new List<McpServerInfo>();
                List<McpServerInfo> projectDown = new List<McpServerInfo>();
                List<McpServerInfo> edtDown = new List<McpServerInfo>();
                List<McpServerInfo> externalDown = new List<McpServerInfo>();
                foreach (McpServerInfo s in servers)
                {
                    if (s.IsStdio || s.Status == McpServerStatus.Up)
                        continue;
                    if (s.Launch == McpServerLaunch.Docker)
                    {
                        if (s.Status == McpServerStatus.Busy)
                            continue;   // reported below
                        if (s.Scope == McpServerScope.Shared)
                            multiDown.Add(s);
                        else
                            projectDown.Add(s);
                    }
                    else if (s.Launch == McpServerLaunch.Edt)
                        edtDown.Add(s);
                    else
                        externalDown.Add(s);
                }

                if (multiDown.Count == 0 && projectDown.Count == 0 && edtDown.Count == 0)
                    LogMessage("Все серверы, которые запускает лаунчер, уже доступны — перезапуск не нужен", Color.DarkGreen);

                // 1C:EDT first: it loads longest, docker starts meanwhile
                bool edtStarted = false;
                if (edtDown.Count > 0)
                    edtStarted = EnsureEdtStarted(project, edtDown);

                // Only the containers of the down servers are started (no stack scripts)
                List<McpServerInfo> dockerDown = new List<McpServerInfo>();
                dockerDown.AddRange(multiDown);
                dockerDown.AddRange(projectDown);
                if (dockerDown.Count > 0)
                    EnsureDockerServersStarted(project, dockerDown);

                if (edtStarted && thenOpen)
                {
                    // Grok Build connects to the servers on open: give 1C:EDT a chance to come up
                    WaitForServers(edtDown, "EDT MCP (1C:EDT загружается)", null, 180);
                }

                ReportUnstartable(project, edtStarted && !thenOpen);

                LogMessage("=== Запуск завершён ===", Color.DarkGreen);

                if (thenOpen)
                {
                    LogMessage("Открываю Grok Build...", Color.Black);
                    OpenInGrokBuild(project.ProjectFolder);
                }
            }
            catch (Exception ex)
            {
                LogMessage("ОШИБКА: " + ex.Message, Color.DarkRed);
            }
            finally
            {
                isStarting = false;
                SafeInvoke(UpdateButtonStates);
                SafeInvoke(delegate { CheckAllProjectStatuses(); });
            }
        }

        /// <summary>
        /// Starts 1C:EDT with the project's workspace (asynchronously; EDT needs 20-60 s or more).
        /// Returns true if EDT was started or is already loading.
        /// </summary>
        private bool EnsureEdtStarted(ProjectConfig project, List<McpServerInfo> edtDown)
        {
            LogMessage("Недоступен EDT MCP: " + JoinNames(edtDown), Color.Black);

            EdtLaunchPlan plan = EdtLauncher.BuildPlan(project.EdtWorkspacePath, SettingsManager.Current.EdtExePath);
            if (!String.IsNullOrEmpty(plan.Error))
            {
                LogMessage("1C:EDT не запущен: " + plan.Error, Color.FromArgb(180, 100, 0));
                return false;
            }

            bool? running = EdtLauncher.IsRunningForWorkspace(project.EdtWorkspacePath);
            if (running == true)
            {
                LogMessage("1C:EDT с workspace " + project.EdtWorkspacePath +
                    " уже запущен — второй экземпляр не открываю. Если MCP так и не появится, проверьте EDT MCP в самом 1C:EDT.",
                    Color.FromArgb(180, 100, 0));
                return true;
            }
            if (running == null)
                LogMessage("Не удалось проверить запущенные экземпляры 1C:EDT — запускаю.", Color.DimGray);

            LogMessage("Запуск 1C:EDT (" + plan.Source + "): " + plan.ExePath + " " + plan.Arguments, Color.Black);
            string err = EdtLauncher.Start(plan);
            if (err.Length > 0)
            {
                LogMessage("ОШИБКА запуска 1C:EDT: " + err, Color.DarkRed);
                return false;
            }
            LogMessage("1C:EDT запускается; его MCP-порт появится примерно через 20–60 секунд (статус обновится сам).", Color.DarkGreen);
            return true;
        }


        private List<McpServerInfo> GetProjectServers(ProjectConfig project)
        {
            List<McpServerInfo> servers;
            if (!projectServers.TryGetValue(project.Name, out servers))
                servers = new List<McpServerInfo>();
            return servers;
        }

        /// <summary>
        /// Starts ONLY the containers of the down local docker servers of the preset
        /// (multi-project and the project's own), plus their dependencies (neo4j for graph
        /// metadata). Existing containers: "docker start"; missing stack containers are
        /// created natively ("docker run" / "docker compose up" for graph). Containers of
        /// other projects are never touched. No PowerShell scripts are used.
        /// </summary>
        private void EnsureDockerServersStarted(ProjectConfig project, List<McpServerInfo> down)
        {
            LogMessage("Недоступны docker-серверы: " + JoinNames(down), Color.Black);

            if (!EnsureDockerRunning())
                return;

            StackProject sp = StackProject.Create(project);
            string error;
            List<DockerContainer> all = DockerCli.InspectAll(out error);
            if (all == null)
            {
                LogMessage("ОШИБКА: не удалось получить список контейнеров: " + error, Color.DarkRed);
                return;
            }

            List<string> depsToStart = new List<string>();
            List<string> toStart = new List<string>();
            List<string> toRecreate = new List<string>();
            List<string> missing = new List<string>();
            bool projectContainers = false;

            foreach (McpServerInfo s in down)
            {
                string how;
                List<string> names = StackContainers.Resolve(sp, s, all, out how);
                if (names.Count == 0)
                {
                    LogMessage(s.Name + ": " + how, Color.FromArgb(180, 100, 0));
                    continue;
                }
                LogMessage("  " + s.Name + " → контейнер " + String.Join(", ", names.ToArray()) + " (" + how + ")", Color.DimGray);
                if (s.Scope == McpServerScope.Project)
                    projectContainers = true;

                foreach (string name in names)
                {
                    foreach (string dep in StackContainers.Dependencies(name))
                        PlanContainerStart(sp, s, dep, all, depsToStart, toRecreate, missing);
                    PlanContainerStart(sp, s, name, all, toStart, toRecreate, missing);
                }
            }

            if (depsToStart.Count > 0)
            {
                RunDockerStart(depsToStart);
                // Wait for each dependency to become healthy before starting dependent containers
                if (!WaitForDependencies(depsToStart))
                {
                    LogMessage("Не все зависимости готовы — запуск зависимых контейнеров отменён", Color.FromArgb(180, 100, 0));
                    // Only wait for servers whose containers actually exist / were started
                    List<McpServerInfo> afterDeps = FilterServersWorthWaiting(sp, down);
                    if (afterDeps.Count > 0)
                        WaitForServers(afterDeps, "docker-серверы", project);
                    return;
                }
            }
            if (toStart.Count > 0)
                RunDockerStart(toStart);

            foreach (string name in toRecreate)
            {
                LogMessage("docker stop " + name + " && docker rm " + name + " (пересоздание с портом из «Параметров»)", Color.Black);
                DockerCli.Run("stop " + DockerCli.Quote(name), 120000);
                DockerResult rm = DockerCli.Run("rm " + DockerCli.Quote(name), 60000);
                if (!rm.Ok)
                    LogMessage("docker rm " + name + ": " + rm.Message, Color.FromArgb(180, 100, 0));
                if (!missing.Contains(name))
                    missing.Add(name);
            }

            if (missing.Count > 0)
            {
                // config.env of the stack keeps the same ports / paths as «Параметры»
                foreach (string line in ProjectEnv.SyncPortsToConfigEnv(project))
                    LogMessage("Параметры → " + line, Color.Black);
                // Refresh StackProject so newly written config.env is visible to CreateMissing
                sp = StackProject.Create(project);
                StackContainers.CreateMissing(sp, missing, DockerLogToForm);
            }

            if (depsToStart.Count == 0 && toStart.Count == 0 && missing.Count == 0)
                LogMessage("Нужные контейнеры уже запущены — ждём, пока серверы ответят", Color.DimGray);

            if (projectContainers)
                activeDockerProject = project.Name;

            // Do not burn the full start timeout on servers whose containers were never created
            List<McpServerInfo> waitable = FilterServersWorthWaiting(sp, down);
            if (waitable.Count == 0)
            {
                LogMessage("Ожидание docker-серверов пропущено: нужные контейнеры не созданы или не найдены",
                    Color.FromArgb(180, 100, 0));
                return;
            }
            if (waitable.Count < down.Count)
            {
                List<McpServerInfo> skipped = new List<McpServerInfo>();
                foreach (McpServerInfo s in down)
                {
                    if (!waitable.Contains(s))
                        skipped.Add(s);
                }
                if (skipped.Count > 0)
                    LogMessage("Без ожидания (контейнер не создан): " + JoinNames(skipped),
                        Color.FromArgb(180, 100, 0));
            }
            WaitForServers(waitable, "docker-серверы", project);
        }

        /// <summary>
        /// Servers from <paramref name="down"/> whose docker containers exist after start/create
        /// attempts. Servers that still have no container are excluded so the UI is not blocked
        /// for the full start timeout when creation failed (e.g. PATH_CODE missing).
        /// </summary>
        private List<McpServerInfo> FilterServersWorthWaiting(StackProject sp, List<McpServerInfo> down)
        {
            List<McpServerInfo> result = new List<McpServerInfo>();
            if (down == null || down.Count == 0)
                return result;
            string error;
            List<DockerContainer> all = DockerCli.InspectAll(out error);
            if (all == null)
                all = new List<DockerContainer>();

            foreach (McpServerInfo s in down)
            {
                string how;
                List<string> names = StackContainers.Resolve(sp, s, all, out how);
                if (names.Count == 0)
                    continue;

                bool anyExists = false;
                bool anyMissing = false;
                List<string> check = new List<string>();
                foreach (string name in names)
                {
                    check.Add(name);
                    foreach (string dep in StackContainers.Dependencies(name))
                    {
                        if (!check.Contains(dep))
                            check.Add(dep);
                    }
                }
                foreach (string name in check)
                {
                    if (DockerCli.Find(all, name) != null)
                        anyExists = true;
                    else
                        anyMissing = true;
                }

                // Worth waiting if at least one related container exists (start/create progressed)
                if (anyExists)
                    result.Add(s);
                else if (anyMissing)
                {
                    // No container at all — creation failed; skip the long wait
                }
            }
            return result;
        }

        /// <summary>
        /// Decides what to do with one container: start it, recreate it (code metadata
        /// published on another port than «Параметры» say) or create it.
        /// </summary>
        private void PlanContainerStart(StackProject sp, McpServerInfo s, string name, List<DockerContainer> all,
            List<string> startList, List<string> recreate, List<string> missing)
        {
            if (startList.Contains(name) || recreate.Contains(name) || missing.Contains(name))
                return;
            DockerContainer c = DockerCli.Find(all, name);
            if (c == null)
            {
                if (StackContainers.CanCreate(sp, name))
                    missing.Add(name);
                else
                    LogMessage("Контейнер " + name + " не найден, и лаунчер не знает, как его создать", Color.FromArgb(180, 100, 0));
                return;
            }
            if (s.Scope == McpServerScope.Project && !c.IsShared && c.Slug.Length > 0 &&
                !String.Equals(c.Slug, sp.Slug, StringComparison.OrdinalIgnoreCase))
            {
                LogMessage("Контейнер " + name + " принадлежит проекту «" + c.Slug + "» — не трогаю", Color.FromArgb(180, 100, 0));
                return;
            }
            if (String.Equals(name, sp.CodeMetaName, StringComparison.OrdinalIgnoreCase))
            {
                int wanted = sp.Port("CODE_METADATA_PORT");
                if (wanted > 0 && c.HostPorts.Count > 0 && !c.HostPorts.Contains(wanted))
                {
                    LogMessage(name + ": опубликован порт " + c.HostPorts[0] + ", а в «Параметрах» CODE_METADATA_PORT = " + wanted, Color.Black);
                    recreate.Add(name);
                    return;
                }
            }
            if (c.IsRunning)
            {
                LogMessage("  " + name + ": уже запущен", Color.DimGray);
                return;
            }
            startList.Add(name);
        }

        private void RunDockerStart(List<string> names)
        {
            List<string> args = new List<string>();
            args.Add("start");
            args.AddRange(names);
            LogMessage(DockerCli.ForLog(args), Color.Black);
            DockerResult r = DockerCli.Run(DockerCli.JoinArgs(args), 180000);
            if (r.Ok)
                LogMessage("Запущены: " + String.Join(", ", names.ToArray()), Color.DarkGreen);
            else
                LogMessage("docker start: " + r.Message, Color.DarkRed);
        }

        /// <summary>
        /// Waits for all dependency containers to become healthy (or running if no healthcheck).
        /// Returns true if all dependencies are ready, false otherwise.
        /// </summary>
        private bool WaitForDependencies(List<string> deps)
        {
            if (deps == null || deps.Count == 0)
                return true;

            const int timeoutSeconds = 90;
            bool allReady = true;

            foreach (string name in deps)
            {
                LogMessage("Ожидание готовности " + name + "...", Color.DimGray);

                DockerCli.ContainerHealth h = DockerCli.InspectHealth(name);
                if (h.Found && h.Running && (!h.HasHealthcheck || h.HealthStatus == "healthy"))
                {
                    LogMessage("  " + name + ": готов" + (h.HasHealthcheck ? " (healthy)" : ""), Color.DarkGreen);
                    continue;
                }

                if (DockerCli.WaitForContainerReady(name, timeoutSeconds, DockerLogToForm))
                {
                    LogMessage("  " + name + ": готов", Color.DarkGreen);
                }
                else
                {
                    allReady = false;
                }
            }

            return allReady;
        }

        private void DockerLogToForm(string message, int level)
        {
            Color color;
            switch (level)
            {
                case 1: color = Color.DarkGreen; break;
                case 2: color = Color.FromArgb(180, 100, 0); break;
                case 3: color = Color.DarkRed; break;
                case 4: color = Color.DimGray; break;
                default: color = Color.Black; break;
            }
            LogMessage(message, color);
        }

        /// <summary>
        /// Tells the user about down servers that are still unavailable after the start.
        /// edtLoading: 1C:EDT was just started, its MCP is expected later (no warning).
        /// </summary>
        private void ReportUnstartable(ProjectConfig project, bool edtLoading)
        {
            List<McpServerInfo> servers = GetProjectServers(project);
            McpServerChecker.CheckServersParallel(servers);

            foreach (McpServerInfo s in servers)
            {
                if (s.IsStdio || s.Status == McpServerStatus.Up)
                    continue;

                switch (s.Launch)
                {
                    case McpServerLaunch.Edt:
                        if (edtLoading)
                            LogMessage(String.Format(
                                "{0}: ждём загрузки 1C:EDT", s.Name), Color.DimGray);
                        else
                            LogMessage(String.Format(
                                "{0} пока недоступен — проверьте, что 1C:EDT открыт и EDT MCP включён", s.Name),
                                Color.FromArgb(180, 100, 0));
                        break;
                    case McpServerLaunch.Remote:
                        LogMessage(String.Format(
                            "Внешний сервер {0} недоступен (лаунчер внешние серверы не запускает): {1}", s.Name, s.LastError),
                            Color.FromArgb(180, 100, 0));
                        break;
                    case McpServerLaunch.Docker:
                        if (s.Status == McpServerStatus.Busy)
                            LogMessage(String.Format(
                                "{0}: порт занят проектом {1}", s.Name, s.OwnerDisplay),
                                Color.FromArgb(180, 100, 0));
                        else
                            LogMessage(String.Format(
                                "Docker-сервер {0} всё ещё недоступен (см. журнал выше)", s.Name),
                                Color.FromArgb(180, 100, 0));
                        break;
                    default:
                        LogMessage(String.Format(
                            "Внешний сервер {0} недоступен; лаунчер его не запускает", s.Name),
                            Color.FromArgb(180, 100, 0));
                        break;
                }
            }
        }

        /// <summary>
        /// Waits until all listed servers answer (or the start timeout expires).
        /// </summary>
        private bool WaitForServers(List<McpServerInfo> servers, string what)
        {
            return WaitForServers(servers, what, null);
        }

        private bool WaitForServers(List<McpServerInfo> servers, string what, ProjectConfig waitingProject)
        {
            return WaitForServers(servers, what, waitingProject, SettingsManager.Current.StartTimeoutSeconds);
        }

        private bool WaitForServers(List<McpServerInfo> servers, string what, ProjectConfig waitingProject, int timeoutSeconds)
        {
            DateTime deadline = DateTime.Now.AddSeconds(timeoutSeconds);
            LogMessage("Ожидание: " + what + "...", Color.Black);

            while (true)
            {
                McpServerChecker.CheckServersParallel(servers);
                if (waitingProject != null)
                    RefreshOwnership(waitingProject, servers);

                List<McpServerInfo> down = GetDownServers(servers);
                if (down.Count == 0)
                {
                    LogMessage("Доступны: " + what, Color.DarkGreen);
                    return true;
                }

                if (DateTime.Now >= deadline)
                {
                    LogMessage("ВНИМАНИЕ: за " + timeoutSeconds + " сек. не поднялись: " + JoinNames(down), Color.FromArgb(180, 100, 0));
                    return false;
                }

                LogMessage("  ещё недоступны: " + JoinNames(down), Color.DimGray);
                Thread.Sleep(3000);
            }
        }

        /// <summary>
        /// Makes sure Docker is running; starts Docker Desktop if needed and waits up to 3 minutes.
        /// </summary>
        private bool EnsureDockerRunning()
        {
            LogMessage("Проверка Docker...", Color.Black);

            if (IsDockerRunning())
            {
                LogMessage("Docker уже запущен", Color.DarkGreen);
                return true;
            }

            LogMessage("Docker не запущен. Запуск Docker Desktop...", Color.FromArgb(180, 100, 0));

            if (!StartDockerDesktop())
            {
                LogMessage("ОШИБКА: Не удалось запустить Docker Desktop", Color.DarkRed);
                return false;
            }

            int maxWaitSeconds = 180;
            int waited = 0;
            while (waited < maxWaitSeconds)
            {
                Thread.Sleep(5000);
                waited += 5;

                LogMessage(String.Format(
                    "Ожидание Docker... ({0}/{1} сек)", waited, maxWaitSeconds),
                    Color.Black);

                if (IsDockerRunning())
                {
                    LogMessage("Docker готов!", Color.DarkGreen);
                    return true;
                }
            }

            LogMessage("ОШИБКА: Docker не запустился за " + maxWaitSeconds + " секунд", Color.DarkRed);
            return false;
        }

        // --- Stop logic ---

        private void BeginStop(ProjectConfig project, bool stopOwn, bool stopMulti,
            List<McpServerInfo> runningOwn, List<McpServerInfo> runningMulti)
        {
            if (isStarting || isStopping || project == null)
                return;

            isStopping = true;
            UpdateButtonStates();

            LogMessage("=== Остановка: проект " + project.Name + " ===", Color.DarkBlue);

            Thread stopThread = new Thread(delegate() { StopAsync(project, stopOwn, stopMulti, runningOwn, runningMulti); });
            stopThread.IsBackground = true;
            stopThread.Start();
        }

        /// <summary>
        /// «Остановить»: "docker stop" of the containers of the project's local docker servers.
        /// Stops project-level servers and optionally multi-project servers based on user choice.
        /// 1C:EDT is never closed (unsaved work); external servers are not touched.
        /// Containers are stopped, not removed (fast next start).
        /// </summary>
        private void StopAsync(ProjectConfig project, bool stopOwn, bool stopMulti,
            List<McpServerInfo> runningOwn, List<McpServerInfo> runningMulti)
        {
            try
            {
                bool hasEdt = false;
                foreach (McpServerInfo s in GetProjectServers(project))
                {
                    if (s.Launch == McpServerLaunch.Edt)
                        hasEdt = true;
                }

                if (!IsDockerRunning())
                {
                    LogMessage("Docker не запущен — останавливать нечего", Color.DimGray);
                }
                else
                {
                    if (stopOwn && runningOwn.Count > 0)
                    {
                        StopContainers(project, runningOwn, false);
                    }
                    if (stopMulti && runningMulti.Count > 0)
                    {
                        StopContainers(project, runningMulti, true);
                    }
                    
                    if (!stopOwn && runningOwn.Count > 0)
                    {
                        LogMessage("Собственные серверы проекта оставлены работать", Color.DimGray);
                    }
                    if (!stopMulti && runningMulti.Count > 0)
                    {
                        LogMessage("Многопроектные серверы оставлены работать (используются другими проектами)", Color.DimGray);
                    }
                }

                if (hasEdt)
                    LogMessage("1C:EDT не закрываю, чтобы не потерять несохранённую работу — закройте его сами, если нужно", Color.DimGray);

                if (activeDockerProject == project.Name)
                {
                    activeDockerProject = null;
                }
            }
            catch (Exception ex)
            {
                LogMessage("ОШИБКА: " + ex.Message, Color.DarkRed);
            }
            finally
            {
                isStopping = false;
                SafeInvoke(UpdateButtonStates);
                SafeInvoke(delegate { CheckAllProjectStatuses(); });
            }
        }

        /// <summary>
        /// Stops containers for the given servers. For project-level servers, checks ownership.
        /// For multi-project servers (isMultiProject=true), stops without ownership check
        /// (user already confirmed).
        /// </summary>
        private void StopContainers(ProjectConfig project, List<McpServerInfo> servers, bool isMultiProject)
        {
            StackProject sp = StackProject.Create(project);
            string error;
            List<DockerContainer> all = DockerCli.InspectAll(out error);
            if (all == null)
            {
                LogMessage("ОШИБКА: не удалось получить список контейнеров: " + error, Color.DarkRed);
                return;
            }

            List<string> names = new List<string>();
            foreach (McpServerInfo s in servers)
            {
                string how;
                List<string> resolved = StackContainers.Resolve(sp, s, all, out how);
                if (resolved.Count == 0)
                {
                    LogMessage(s.Name + ": " + how, Color.FromArgb(180, 100, 0));
                    continue;
                }
                foreach (string name in resolved)
                {
                    if (!names.Contains(name)) names.Add(name);
                    // Add dependencies (like neo4j) for project-level servers
                    if (!isMultiProject)
                    {
                        foreach (string dep in StackContainers.Dependencies(name))
                            if (!names.Contains(dep)) names.Add(dep);
                    }
                }
            }

            List<string> toStop = new List<string>();
            foreach (string name in names)
            {
                DockerContainer c = DockerCli.Find(all, name);
                if (c == null || !c.IsRunning)
                    continue;

                if (isMultiProject)
                {
                    // Multi-project: user confirmed, stop without ownership check
                    // but only if container is actually shared (safety check)
                    if (c.IsShared)
                    {
                        toStop.Add(name);
                    }
                    else
                    {
                        LogMessage("Контейнер " + name + " не является многопроектным — пропускаю", Color.FromArgb(180, 100, 0));
                    }
                }
                else
                {
                    // Project-level: check ownership
                    bool knownOwn = String.Equals(name, sp.CodeMetaName, StringComparison.OrdinalIgnoreCase) ||
                                    String.Equals(name, sp.GraphName, StringComparison.OrdinalIgnoreCase) ||
                                    String.Equals(name, sp.Neo4jName, StringComparison.OrdinalIgnoreCase);
                    bool ownSlug = c.Slug.Length > 0 && String.Equals(c.Slug, sp.Slug, StringComparison.OrdinalIgnoreCase);
                    if (c.IsShared || !(ownSlug || (knownOwn && c.Slug.Length == 0)))
                    {
                        LogMessage("Контейнер " + name + " не принадлежит проекту (" +
                            (c.IsShared ? "общий стек" : "проект «" + c.Slug + "»") + ") — не останавливаю", Color.FromArgb(180, 100, 0));
                        continue;
                    }
                    toStop.Add(name);
                }
            }

            if (toStop.Count == 0)
            {
                if (isMultiProject)
                    LogMessage("Многопроектные контейнеры уже остановлены", Color.DimGray);
                else
                    LogMessage("Контейнеры проекта уже остановлены", Color.DimGray);
                return;
            }

            List<string> args = new List<string>();
            args.Add("stop");
            args.AddRange(toStop);
            LogMessage(DockerCli.ForLog(args), Color.Black);
            DockerResult r = DockerCli.Run(DockerCli.JoinArgs(args), 180000);
            if (r.Ok)
            {
                string kind = isMultiProject ? "Многопроектные остановлены" : "Остановлены";
                LogMessage(kind + ": " + String.Join(", ", toStop.ToArray()), Color.DarkGreen);
            }
            else
            {
                LogMessage("docker stop: " + r.Message, Color.DarkRed);
            }
        }

        // --- Helper Methods ---

        private bool IsDockerRunning()
        {
            return DockerCli.IsDockerRunning();
        }

        private bool StartDockerDesktop()
        {
            string dockerDesktopPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Docker", "Docker", "Docker Desktop.exe");

            if (!File.Exists(dockerDesktopPath))
            {
                // Try alternate path
                dockerDesktopPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    "Docker", "Docker", "Docker Desktop.exe");
            }

            if (!File.Exists(dockerDesktopPath))
            {
                LogMessage("Docker Desktop не найден", Color.DarkRed);
                return false;
            }

            try
            {
                Process.Start(dockerDesktopPath);
                return true;
            }
            catch (Exception ex)
            {
                LogMessage("Не удалось запустить Docker Desktop: " + ex.Message, Color.DarkRed);
                return false;
            }
        }


        private void OpenInGrokBuild(string projectFolder)
        {
            string grokBuildPath = Environment.ExpandEnvironmentVariables(
                SettingsManager.Current.GrokBuildPath ?? "");

            if (!File.Exists(grokBuildPath))
            {
                LogMessage("ОШИБКА: Grok Build не найден: " + grokBuildPath, Color.DarkRed);
                return;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = grokBuildPath;
                psi.Arguments = String.Format("\"{0}\"", projectFolder);
                psi.UseShellExecute = true;
                Process.Start(psi);
                LogMessage("Grok Build открыт: " + projectFolder, Color.DarkGreen);
            }
            catch (Exception ex)
            {
                LogMessage("Ошибка запуска Grok Build: " + ex.Message, Color.DarkRed);
            }
        }

        private void LogMessage(string message, Color color)
        {
            if (this.IsDisposed) return;

            SafeInvoke(delegate
            {
                string timestamp = DateTime.Now.ToString("HH:mm:ss");
                string fullMessage = String.Format("[{0}] {1}", timestamp, message);
                
                int start = logTextBox.TextLength;
                logTextBox.AppendText(fullMessage + Environment.NewLine);
                
                logTextBox.Select(start, fullMessage.Length);
                logTextBox.SelectionColor = ReadableOnWhite(color);
                logTextBox.Select(logTextBox.TextLength, 0);
                logTextBox.ScrollToCaret();

                // Preview of the latest message in the collapsed log strip
                lastLogMessage = fullMessage;
                if (logPreviewLabel != null)
                {
                    logPreviewLabel.Text = fullMessage.Replace("\r", " ").Replace("\n", " ");
                }
            });
        }

        /// <summary>
        /// The log has a white background: light colors are replaced by dark ones.
        /// </summary>
        private static Color ReadableOnWhite(Color c)
        {
            if (c == Color.White || c == Color.LightGray || c == Color.Silver || c == Color.Gainsboro) return Color.Black;
            if (c == Color.LimeGreen || c == Color.LightGreen || c == Color.GreenYellow || c == Color.Lime) return Color.DarkGreen;
            if (c == Color.Yellow || c == Color.Gold || c == Color.Orange || c == Color.DarkOrange) return Color.FromArgb(180, 100, 0);
            if (c == Color.Red || c == Color.Salmon || c == Color.OrangeRed || c == Color.Tomato) return Color.DarkRed;
            if (c == Color.Cyan || c == Color.LightBlue || c == Color.SkyBlue || c == Color.LightSkyBlue) return Color.DarkBlue;
            if (c == Color.Gray || c == Color.DarkGray) return Color.DimGray;
            return c;
        }

        private void SafeInvoke(MethodInvoker action)
        {
            if (this.IsDisposed) return;
            
            try
            {
                if (this.InvokeRequired)
                {
                    this.BeginInvoke(action);
                }
                else
                {
                    action();
                }
            }
            catch (InvalidOperationException) { }
        }

        // --- Window Events ---

        private void MainForm_Resize(object sender, EventArgs e)
        {
            if (this.WindowState == FormWindowState.Minimized && 
                SettingsManager.Current.MinimizeToTray)
            {
                this.Hide();
            }
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && 
                SettingsManager.Current.MinimizeToTray)
            {
                SaveWindowLayout();
                e.Cancel = true;
                this.Hide();
            }
            else
            {
                SaveWindowLayout();
                statusTimer.Stop();
                trayIcon.Visible = false;
                trayIcon.Dispose();
            }
        }

        private void ShowFromTray()
        {
            this.Show();
            this.WindowState = FormWindowState.Normal;
            this.BringToFront();
        }

        /// <summary>
        /// «Show yourself» from a second launcher start (see SingleInstance): restore from the
        /// tray / minimized state (a maximized window stays maximized) and activate.
        /// </summary>
        protected override void WndProc(ref Message m)
        {
            int showMsg = SingleInstance.ShowMessage;
            if (showMsg != 0 && m.Msg == showMsg)
            {
                ActivateFromOtherInstance();
                return;
            }
            base.WndProc(ref m);
        }

        private void ActivateFromOtherInstance()
        {
            if (this.IsDisposed)
                return;
            if (!this.Visible)
                this.Show();
            if (this.WindowState == FormWindowState.Minimized)
                this.WindowState = FormWindowState.Normal;
            // TopMost flip brings the window over others even if Windows limits SetForegroundWindow
            bool top = this.TopMost;
            this.TopMost = true;
            this.TopMost = top;
            this.BringToFront();
            this.Activate();
        }

        private void ExitApplication()
        {
            SaveWindowLayout();
            statusTimer.Stop();
            trayIcon.Visible = false;
            trayIcon.Dispose();
            Application.Exit();
        }
    }
}

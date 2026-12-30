using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace MCPLauncher
{
    /// <summary>
    /// Add/Edit project dialog.
    /// </summary>
    public class ProjectForm : Form
    {
        private TextBox nameTextBox;
        private TextBox projectFolderTextBox;
        private TextBox stackFolderTextBox;
        private TextBox edtWorkspaceTextBox;
        private Button okButton;
        private Button cancelButton;
        private Label stackFolderHintLabel;
        private Label stackStatusLabel;
        private ComboBox presetComboBox;
        private CheckedListBox serversListBox;
        private Label portsLabel;
        private DataGridView paramsGrid;
        private bool fillingPresets;

        private ProjectConfig _project;
        private bool _isEdit;
        /// <summary>
        /// «Параметры» as they were when the dialog opened (after import from config.env).
        /// Used to detect which values the user actually changed in this session.
        /// </summary>
        private Dictionary<string, string> _baselineParams =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Returns the configured project.
        /// </summary>
        public ProjectConfig Project
        {
            get { return _project; }
        }

        /// <summary>
        /// Create form for new project.
        /// </summary>
        public ProjectForm()
        {
            _project = new ProjectConfig();
            _isEdit = false;
            EnsureInitialPreset();
            InitializeComponent();
            FillPresets(_project.ActivePreset);
            CaptureBaselineParams();
        }

        /// <summary>
        /// Create form for editing existing project.
        /// </summary>
        public ProjectForm(ProjectConfig existingProject)
        {
            // Create a copy to edit (presets included)
            _project = existingProject.Clone();
            _isEdit = true;
            InitializeComponent();
            LoadProjectData();
        }

        /// <summary>
        /// New project gets a «Полный» preset of local Docker / 1C:EDT servers (no external
        /// duplicates that would clash on the same mcp.json BaseKey). The user can tick
        /// remotes afterwards.
        /// </summary>
        private void EnsureInitialPreset()
        {
            if (_project.Presets.Count > 0)
                return;
            PresetConfig p = new PresetConfig();
            p.Name = PresetService.FullPresetName;
            p.ServerIds = PresetService.BuildInitialPresetServerIds(CatalogManager.Current);
            _project.Presets.Add(p);
            _project.ActivePreset = p.Name;
        }

        private void CaptureBaselineParams()
        {
            _baselineParams = SnapshotParams(_project);
        }

        private static Dictionary<string, string> SnapshotParams(ProjectConfig project)
        {
            Dictionary<string, string> map =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (project == null || project.Parameters == null)
                return map;
            foreach (ProjectParameter p in project.Parameters)
            {
                if (p == null || String.IsNullOrEmpty(p.Name) || map.ContainsKey(p.Name))
                    continue;
                map[p.Name] = p.Value ?? "";
            }
            return map;
        }

        /// <summary>
        /// Parameters whose value the user changed in this session (present in the baseline
        /// with a different value). Newly auto-filled keys are not treated as user edits.
        /// </summary>
        private HashSet<string> CollectChangedParamNames()
        {
            HashSet<string> changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (_project.Parameters == null)
                return changed;
            foreach (ProjectParameter p in _project.Parameters)
            {
                if (p == null || String.IsNullOrEmpty(p.Name))
                    continue;
                string old;
                if (!_baselineParams.TryGetValue(p.Name, out old))
                    continue;
                if (!String.Equals(old, p.Value ?? "", StringComparison.Ordinal))
                    changed.Add(p.Name);
            }
            return changed;
        }

        private void InitializeComponent()
        {
            this.Text = _isEdit ? "Изменить проект" : "Добавить проект";
            this.FormBorderStyle = FormBorderStyle.Sizable;
            this.MaximizeBox = true;
            this.MinimizeBox = false;
            this.ShowInTaskbar = false;
            this.StartPosition = FormStartPosition.CenterParent;
            this.ClientSize = new Size(640, 510);
            // The dialog can be enlarged, but never made smaller than its designed size
            this.MinimumSize = this.Size;

            // Three tabs (Dock = Fill) above the OK / Cancel bar (Dock = Bottom).
            // Docking (not Anchor) keeps the layout right whatever size is restored.
            this.Padding = new Padding(10, 10, 10, 0);

            TabControl tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;

            TabPage mainPage = new TabPage("Основные");
            TabPage presetsPage = new TabPage("Пресеты");
            TabPage paramsPage = new TabPage("Параметры");
            tabs.TabPages.Add(mainPage);
            tabs.TabPages.Add(presetsPage);
            tabs.TabPages.Add(paramsPage);

            BuildMainPage(mainPage);
            BuildPresetsPage(presetsPage);
            BuildParametersPage(paramsPage);

            // Buttons: right-aligned in the bottom bar
            Panel buttonBar = new Panel();
            buttonBar.Dock = DockStyle.Bottom;
            buttonBar.Height = 50;

            okButton = new Button();
            okButton.Text = "OK";
            okButton.Size = new Size(80, 28);
            okButton.DialogResult = DialogResult.None;
            okButton.Click += OkButton_Click;
            buttonBar.Controls.Add(okButton);

            cancelButton = new Button();
            cancelButton.Text = "Отмена";
            cancelButton.Size = new Size(80, 28);
            cancelButton.DialogResult = DialogResult.Cancel;
            buttonBar.Controls.Add(cancelButton);

            buttonBar.Resize += delegate
            {
                cancelButton.Location = new Point(buttonBar.ClientSize.Width - 80, 12);
                okButton.Location = new Point(buttonBar.ClientSize.Width - 170, 12);
            };
            cancelButton.Location = new Point(buttonBar.ClientSize.Width - 80, 12);
            okButton.Location = new Point(buttonBar.ClientSize.Width - 170, 12);

            // Docking order: Fill first, then Bottom
            this.Controls.Add(tabs);
            this.Controls.Add(buttonBar);

            this.AcceptButton = okButton;
            this.CancelButton = cancelButton;

            // Saved window size/position and the width of the «Параметры» columns
            WindowLayout saved = SettingsManager.Current.UiLayout.ProjectForm;
            UiLayoutHelper.ApplyBounds(this, saved);
            UiLayoutHelper.ApplyWidths(paramsGrid, saved.ParamColumnWidths);
            this.FormClosing += ProjectForm_FormClosing;
        }

        /// <summary>
        /// The layout is saved on any close (also «Отмена»); only the «UiLayout» part of the
        /// settings file is written, never the cancelled edits.
        /// </summary>
        private void ProjectForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            WindowLayout saved = SettingsManager.Current.UiLayout.ProjectForm;
            UiLayoutHelper.CaptureBounds(this, saved);
            saved.ParamColumnWidths = UiLayoutHelper.GetWidths(paramsGrid);
            SettingsManager.SaveUiLayout();
        }

        /// <summary>
        /// Tab «Основные»: name, project folder, stack folder, 1C:EDT workspace.
        /// </summary>
        private void BuildMainPage(TabPage page)
        {
            int y = 20;
            int labelLeft = 12;
            int labelWidth = 150;
            int inputLeft = labelLeft + labelWidth + 8;
            int inputWidth = 420;
            int rowHeight = 30;

            // Name
            Label nameLabel = new Label();
            nameLabel.Text = "Название:";
            nameLabel.Location = new Point(labelLeft, y + 3);
            nameLabel.Size = new Size(labelWidth, 20);
            page.Controls.Add(nameLabel);

            nameTextBox = new TextBox();
            nameTextBox.Location = new Point(inputLeft, y);
            nameTextBox.Size = new Size(inputWidth, 23);
            nameTextBox.TextChanged += NameTextBox_TextChanged;
            page.Controls.Add(nameTextBox);

            y += rowHeight + 5;

            // Project Folder
            Label projectFolderLabel = new Label();
            projectFolderLabel.Text = "Папка проекта:";
            projectFolderLabel.Location = new Point(labelLeft, y + 3);
            projectFolderLabel.Size = new Size(labelWidth, 20);
            page.Controls.Add(projectFolderLabel);

            projectFolderTextBox = new TextBox();
            projectFolderTextBox.Location = new Point(inputLeft, y);
            projectFolderTextBox.Size = new Size(inputWidth - 30, 23);
            projectFolderTextBox.TextChanged += delegate { UpdateStackStatus(); };
            page.Controls.Add(projectFolderTextBox);

            Button projectBrowseButton = new Button();
            projectBrowseButton.Text = "...";
            projectBrowseButton.Location = new Point(inputLeft + inputWidth - 25, y);
            projectBrowseButton.Size = new Size(25, 23);
            projectBrowseButton.Click += delegate { BrowseForFolder(projectFolderTextBox); };
            page.Controls.Add(projectBrowseButton);

            y += rowHeight + 5;

            // Stack Folder (optional)
            Label stackFolderLabel = new Label();
            stackFolderLabel.Text = "Папка стека (опц.):";
            stackFolderLabel.Location = new Point(labelLeft, y + 3);
            stackFolderLabel.Size = new Size(labelWidth, 20);
            page.Controls.Add(stackFolderLabel);

            stackFolderTextBox = new TextBox();
            stackFolderTextBox.Location = new Point(inputLeft, y);
            stackFolderTextBox.Size = new Size(inputWidth - 30, 23);
            stackFolderTextBox.TextChanged += delegate { UpdateStackStatus(); };
            page.Controls.Add(stackFolderTextBox);

            Button stackBrowseButton = new Button();
            stackBrowseButton.Text = "...";
            stackBrowseButton.Location = new Point(inputLeft + inputWidth - 25, y);
            stackBrowseButton.Size = new Size(25, 23);
            stackBrowseButton.Click += delegate { BrowseForFolder(stackFolderTextBox); };
            page.Controls.Add(stackBrowseButton);

            y += rowHeight - 5;

            // Stack folder hint
            stackFolderHintLabel = new Label();
            stackFolderHintLabel.Location = new Point(inputLeft, y);
            stackFolderHintLabel.Size = new Size(inputWidth, 18);
            stackFolderHintLabel.ForeColor = Color.Gray;
            stackFolderHintLabel.Font = new Font(this.Font.FontFamily, 8);
            page.Controls.Add(stackFolderHintLabel);
            UpdateStackFolderHint();

            y += 28;

            // 1C:EDT workspace (used to start EDT MCP servers of the project)
            Label edtLabel = new Label();
            edtLabel.Text = "Workspace 1C:EDT:";
            edtLabel.Location = new Point(labelLeft, y + 3);
            edtLabel.Size = new Size(labelWidth, 20);
            page.Controls.Add(edtLabel);

            edtWorkspaceTextBox = new TextBox();
            edtWorkspaceTextBox.Location = new Point(inputLeft, y);
            edtWorkspaceTextBox.Size = new Size(inputWidth - 30, 23);
            page.Controls.Add(edtWorkspaceTextBox);

            Button edtBrowseButton = new Button();
            edtBrowseButton.Text = "...";
            edtBrowseButton.Location = new Point(inputLeft + inputWidth - 25, y);
            edtBrowseButton.Size = new Size(25, 23);
            edtBrowseButton.Click += delegate { BrowseForFolder(edtWorkspaceTextBox); };
            page.Controls.Add(edtBrowseButton);

            Label edtHintLabel = new Label();
            edtHintLabel.Text = "Папка с .metadata, например D:\\EDT\\MyProject\\EDT. Нужна, чтобы «Запустить» открывал 1C:EDT.";
            edtHintLabel.Location = new Point(inputLeft, y + 25);
            edtHintLabel.Size = new Size(inputWidth, 32);
            edtHintLabel.ForeColor = Color.Gray;
            edtHintLabel.Font = new Font(this.Font.FontFamily, 8);
            page.Controls.Add(edtHintLabel);

            y += 60;

            stackStatusLabel = new Label();
            stackStatusLabel.Location = new Point(labelLeft, y);
            stackStatusLabel.Size = new Size(labelWidth + 8 + inputWidth, 48);
            stackStatusLabel.ForeColor = Color.DarkSlateGray;
            stackStatusLabel.Font = new Font(this.Font.FontFamily, 8);
            page.Controls.Add(stackStatusLabel);
            UpdateStackStatus();
        }

        /// <summary>
        /// Tab «Пресеты»: preset bar on top, the server list takes the rest of the height.
        /// </summary>
        private void BuildPresetsPage(TabPage page)
        {
            page.Padding = new Padding(8);

            // Top bar (Dock = Top)
            Panel bar = new Panel();
            bar.Dock = DockStyle.Top;
            bar.Height = 38;

            Label presetLabel = new Label();
            presetLabel.Text = "Пресет:";
            presetLabel.Location = new Point(0, 8);
            presetLabel.Size = new Size(60, 20);
            bar.Controls.Add(presetLabel);

            presetComboBox = new ComboBox();
            presetComboBox.DropDownStyle = ComboBoxStyle.DropDownList;
            presetComboBox.Location = new Point(65, 5);
            presetComboBox.Size = new Size(190, 23);
            presetComboBox.SelectedIndexChanged += delegate { FillServerChecks(); };
            bar.Controls.Add(presetComboBox);

            Button newPresetButton = new Button();
            newPresetButton.Text = "Новый";
            newPresetButton.Location = new Point(265, 4);
            newPresetButton.Size = new Size(90, 26);
            newPresetButton.Click += delegate { NewPreset(); };
            bar.Controls.Add(newPresetButton);

            Button renamePresetButton = new Button();
            renamePresetButton.Text = "Переименовать";
            renamePresetButton.Location = new Point(360, 4);
            renamePresetButton.Size = new Size(115, 26);
            renamePresetButton.Click += delegate { RenamePreset(); };
            bar.Controls.Add(renamePresetButton);

            Button deletePresetButton = new Button();
            deletePresetButton.Text = "Удалить";
            deletePresetButton.Location = new Point(480, 4);
            deletePresetButton.Size = new Size(90, 26);
            deletePresetButton.Click += delegate { DeletePreset(); };
            bar.Controls.Add(deletePresetButton);

            // Hint under the list (Dock = Bottom)
            portsLabel = new Label();
            portsLabel.Dock = DockStyle.Bottom;
            portsLabel.Height = 40;
            portsLabel.ForeColor = Color.Gray;
            portsLabel.Font = new Font(this.Font.FontFamily, 8);

            // Server list (Dock = Fill)
            serversListBox = new CheckedListBox();
            serversListBox.CheckOnClick = true;
            serversListBox.Dock = DockStyle.Fill;
            serversListBox.IntegralHeight = false;
            serversListBox.ItemCheck += ServersListBox_ItemCheck;

            // Docking order: Fill first, then Bottom, then Top
            page.Controls.Add(serversListBox);
            page.Controls.Add(portsLabel);
            page.Controls.Add(bar);
        }

        /// <summary>
        /// Tab «Параметры»: the table fills the page, buttons on the right, hint at the bottom.
        /// </summary>
        private void BuildParametersPage(TabPage page)
        {
            page.Padding = new Padding(8);

            // Buttons on the right (Dock = Right)
            Panel side = new Panel();
            side.Dock = DockStyle.Right;
            side.Width = 100;

            Button addParamButton = new Button();
            addParamButton.Text = "Добавить";
            addParamButton.Location = new Point(10, 0);
            addParamButton.Size = new Size(88, 26);
            addParamButton.Click += delegate { AddParameterRow(); };
            side.Controls.Add(addParamButton);

            Button deleteParamButton = new Button();
            deleteParamButton.Text = "Удалить";
            deleteParamButton.Location = new Point(10, 32);
            deleteParamButton.Size = new Size(88, 26);
            deleteParamButton.Click += delegate { DeleteParameterRow(); };
            side.Controls.Add(deleteParamButton);

            Button fillFromPresetsButton = new Button();
            fillFromPresetsButton.Text = "Из пресетов";
            fillFromPresetsButton.Location = new Point(10, 64);
            fillFromPresetsButton.Size = new Size(88, 26);
            fillFromPresetsButton.Click += delegate { FillMissingParametersFromPresets(true); };
            side.Controls.Add(fillFromPresetsButton);

            // Hint at the bottom (Dock = Bottom)
            Label paramsHint = new Label();
            paramsHint.Text = "Подставляются в шаблоны адресов и ключей серверов как {ИМЯ}. При сохранении лаунчер " +
                "создаёт недостающие файлы стека (config.env, graph, скрипты) и .cursor\\mcp.json. " +
                "PATH_CODE / PATH_EXTENSIONS / PATH_METADATA / PATH_BASES_PROJECT и порты (*_PORT) заполняются " +
                "из пресетов (кнопка «Из пресетов» или при сохранении). Значения не должны содержать ключей и паролей.";
            paramsHint.Dock = DockStyle.Bottom;
            paramsHint.Height = 72;
            paramsHint.ForeColor = Color.Gray;
            paramsHint.Font = new Font(this.Font.FontFamily, 8);

            // Table (Dock = Fill)
            paramsGrid = new DataGridView();
            paramsGrid.Dock = DockStyle.Fill;
            paramsGrid.AllowUserToAddRows = true;
            paramsGrid.AllowUserToDeleteRows = true;
            paramsGrid.AllowUserToResizeRows = false;
            paramsGrid.RowHeadersVisible = false;
            paramsGrid.MultiSelect = false;
            // CellSelect: Ctrl+C copies the current cell / selected text, not name+value of the row
            paramsGrid.SelectionMode = DataGridViewSelectionMode.CellSelect;
            paramsGrid.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
            paramsGrid.ClipboardCopyMode = DataGridViewClipboardCopyMode.Disable;
            paramsGrid.BackgroundColor = Color.White;
            paramsGrid.BorderStyle = BorderStyle.FixedSingle;
            paramsGrid.ScrollBars = ScrollBars.Vertical;
            paramsGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
            DataGridViewTextBoxColumn colName = new DataGridViewTextBoxColumn();
            colName.HeaderText = "Параметр";
            colName.Width = 220;
            colName.SortMode = DataGridViewColumnSortMode.NotSortable;
            DataGridViewTextBoxColumn colValue = new DataGridViewTextBoxColumn();
            colValue.HeaderText = "Значение";
            colValue.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            colValue.MinimumWidth = 120;
            colValue.SortMode = DataGridViewColumnSortMode.NotSortable;
            paramsGrid.Columns.Add(colName);
            paramsGrid.Columns.Add(colValue);
            paramsGrid.KeyDown += ParamsGrid_KeyDown;
            paramsGrid.EditingControlShowing += ParamsGrid_EditingControlShowing;

            // Docking order: Fill first, then Bottom, then Right
            page.Controls.Add(paramsGrid);
            page.Controls.Add(paramsHint);
            page.Controls.Add(side);
        }

        private void LoadProjectData()
        {
            nameTextBox.Text = _project.Name;
            projectFolderTextBox.Text = _project.ProjectFolder;
            stackFolderTextBox.Text = _project.StackFolder;
            edtWorkspaceTextBox.Text = _project.EdtWorkspacePath;
            // Show existing config.env paths/ports in «Параметры» without overwriting table rows
            ProjectScaffold.ImportConfigEnvIntoParameters(_project);
            FillParameters();
            // Editor combo shows ActivePreset first for convenience; changing the combo
            // does not rewrite ActivePreset on OK (see OkButton_Click).
            FillPresets(_project.ActivePreset);
            UpdateStackStatus();
            CaptureBaselineParams();
        }

        private void UpdateStackStatus()
        {
            if (stackStatusLabel == null)
                return;
            ProjectConfig probe = _project.Clone();
            probe.Name = nameTextBox != null ? nameTextBox.Text.Trim() : probe.Name;
            probe.ProjectFolder = projectFolderTextBox != null ? projectFolderTextBox.Text.Trim() : probe.ProjectFolder;
            probe.StackFolder = stackFolderTextBox != null ? stackFolderTextBox.Text.Trim() : probe.StackFolder;
            if (String.IsNullOrEmpty(probe.Name) || String.IsNullOrEmpty(probe.ProjectFolder))
            {
                stackStatusLabel.Text = "При сохранении лаунчер создаст файлы стека (config.env, graph, скрипты) и при наличии пресета — .cursor\\mcp.json.";
                return;
            }
            List<string> missing = ProjectScaffold.MissingPieces(probe);
            if (missing.Count == 0)
            {
                stackStatusLabel.Text = "Файлы стека на месте. Пути и порты — на вкладке «Параметры»; OK сохранит изменения в config.env (копия в %TEMP%).";
                stackStatusLabel.ForeColor = Color.DarkGreen;
            }
            else
            {
                stackStatusLabel.Text = "Не хватает: " + String.Join(", ", missing.ToArray()) +
                    ". Нажмите OK — лаунчер дополнит файлы (контейнеры не запускаются).";
                stackStatusLabel.ForeColor = Color.DarkOrange;
            }
        }

        // --- Parameters ---

        private void FillParameters()
        {
            paramsGrid.Rows.Clear();
            foreach (ProjectParameter p in _project.Parameters)
                paramsGrid.Rows.Add(p.Name, p.Value);
        }

        private void AddParameterRow()
        {
            paramsGrid.EndEdit();
            paramsGrid.Focus();
            paramsGrid.CurrentCell = paramsGrid.Rows[paramsGrid.NewRowIndex].Cells[0];
            paramsGrid.BeginEdit(true);
        }

        private void DeleteParameterRow()
        {
            paramsGrid.EndEdit();
            DataGridViewRow row = paramsGrid.CurrentRow;
            if (row == null || row.IsNewRow)
                return;
            paramsGrid.Rows.Remove(row);
        }

        /// <summary>
        /// Copies only the selected text (while editing) or the current cell value — never the whole row.
        /// </summary>
        private void ParamsGrid_KeyDown(object sender, KeyEventArgs e)
        {
            if (IsCopyShortcut(e))
            {
                if (CopyParamsSelectionToClipboard())
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            }
        }

        private void ParamsGrid_EditingControlShowing(object sender, DataGridViewEditingControlShowingEventArgs e)
        {
            TextBox tb = e.Control as TextBox;
            if (tb == null)
                return;
            tb.KeyDown -= ParamsEditingControl_KeyDown;
            tb.KeyDown += ParamsEditingControl_KeyDown;
        }

        private void ParamsEditingControl_KeyDown(object sender, KeyEventArgs e)
        {
            if (!IsCopyShortcut(e))
                return;
            TextBox tb = sender as TextBox;
            if (tb == null)
                return;
            string text = tb.SelectionLength > 0 ? tb.SelectedText : tb.Text;
            if (!String.IsNullOrEmpty(text))
                Clipboard.SetText(text);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        private static bool IsCopyShortcut(KeyEventArgs e)
        {
            return (e.Control && e.KeyCode == Keys.C) || (e.Control && e.KeyCode == Keys.Insert);
        }

        /// <summary>
        /// Puts the selected substring or the current cell value on the clipboard.
        /// </summary>
        private bool CopyParamsSelectionToClipboard()
        {
            if (paramsGrid.IsCurrentCellInEditMode)
            {
                TextBox tb = paramsGrid.EditingControl as TextBox;
                if (tb != null)
                {
                    string text = tb.SelectionLength > 0 ? tb.SelectedText : tb.Text;
                    if (!String.IsNullOrEmpty(text))
                        Clipboard.SetText(text);
                    return true;
                }
            }
            if (paramsGrid.CurrentCell != null && paramsGrid.CurrentCell.Value != null)
            {
                string text = Convert.ToString(paramsGrid.CurrentCell.Value);
                if (!String.IsNullOrEmpty(text))
                    Clipboard.SetText(text);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Reads the table into the project. Returns false (and tells the user) on a bad name.
        /// </summary>
        private bool CollectParameters()
        {
            return CollectParametersCore(true);
        }

        /// <summary>
        /// Soft read of the grid (no message boxes). Keeps every row the user entered,
        /// including invalid or duplicate names, so a later redraw does not drop input.
        /// </summary>
        private void CollectParametersQuiet()
        {
            CollectParametersCore(false);
        }

        private bool CollectParametersCore(bool showErrors)
        {
            paramsGrid.EndEdit();
            List<ProjectParameter> list = new List<ProjectParameter>();
            Dictionary<string, bool> seen = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (DataGridViewRow row in paramsGrid.Rows)
            {
                if (row.IsNewRow)
                    continue;
                string name = Convert.ToString(row.Cells[0].Value ?? "").Trim();
                string value = Convert.ToString(row.Cells[1].Value ?? "").Trim();
                if (name.Length == 0 && value.Length == 0)
                    continue;
                if (!Regex.IsMatch(name, @"^[A-Za-z0-9_]+$"))
                {
                    if (showErrors)
                    {
                        MessageBox.Show(this,
                            "Имя параметра «" + name + "» должно состоять из латинских букв, цифр и знака подчёркивания (например, CODE_METADATA_PORT).",
                            "Параметры", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        paramsGrid.CurrentCell = row.Cells[0];
                        return false;
                    }
                    // Quiet mode: preserve the row as typed (auto-fill must not erase it)
                    list.Add(new ProjectParameter(name, value));
                    continue;
                }
                if (seen.ContainsKey(name))
                {
                    if (showErrors)
                    {
                        MessageBox.Show(this, "Параметр «" + name + "» указан дважды.", "Параметры", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        paramsGrid.CurrentCell = row.Cells[0];
                        return false;
                    }
                    // Quiet mode: keep duplicates so redraw does not drop user input
                    list.Add(new ProjectParameter(name, value));
                    continue;
                }
                seen[name] = true;
                list.Add(new ProjectParameter(name, value));
            }
            _project.Parameters = list;
            return true;
        }

        /// <summary>
        /// Adds missing parameters required by the project's presets. Does not overwrite
        /// existing values. Ports avoid those used by other projects.
        /// </summary>
        private void FillMissingParametersFromPresets(bool showStatus)
        {
            CollectParametersQuiet();
            string name = nameTextBox.Text.Trim();
            if (name.Length > 0)
                _project.Name = name;
            string folder = projectFolderTextBox.Text.Trim();
            if (folder.Length > 0)
                _project.ProjectFolder = folder;

            bool added = ProjectScaffold.ImportConfigEnvIntoParameters(_project);
            if (ProjectEnv.EnsureParametersFromPresets(
                    _project, SettingsManager.Current.Projects, CatalogManager.Current))
                added = true;
            if (ProjectScaffold.EnsurePathParameters(_project, CatalogManager.Current))
                added = true;
            FillParameters();
            if (!showStatus)
                return;
            if (added)
            {
                MessageBox.Show(this,
                    "Добавлены недостающие параметры по шаблонам серверов пресетов " +
                    "(порты, PROJECT_KEY, пути PATH_* и т. п.).\n" +
                    "Уже заданные значения не изменялись. Порты выбраны с учётом других проектов.",
                    "Параметры", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else if (_project.Presets.Count == 0)
            {
                MessageBox.Show(this,
                    "У проекта ещё нет пресетов. Добавьте пресет на вкладке «Пресеты» " +
                    "и отметьте серверы — тогда появятся нужные параметры (порты, PATH_*, PROJECT_KEY и т. п.).",
                    "Параметры", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show(this,
                    "Все параметры, нужные пресетам, уже заполнены.",
                    "Параметры", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        // --- Presets ---

        private class ServerItem
        {
            public CatalogServer Server;
            public override string ToString()
            {
                string url = String.IsNullOrEmpty(Server.UrlTemplate) ? "stdio" : Server.UrlTemplate;
                return Server.Name + "  —  " + ServerKinds.LaunchModeText(Server.Kind) + "  —  " + url;
            }
        }

        private PresetConfig CurrentPreset()
        {
            string name = presetComboBox.SelectedItem as string;
            return name == null ? null : _project.FindPreset(name);
        }

        private void FillPresets(string select)
        {
            fillingPresets = true;
            presetComboBox.Items.Clear();
            foreach (PresetConfig p in _project.Presets)
                presetComboBox.Items.Add(p.Name);
            fillingPresets = false;

            int idx = -1;
            for (int i = 0; i < presetComboBox.Items.Count; i++)
            {
                if (String.Equals((string)presetComboBox.Items[i], select, StringComparison.OrdinalIgnoreCase))
                    idx = i;
            }
            if (idx < 0 && presetComboBox.Items.Count > 0)
                idx = 0;
            presetComboBox.SelectedIndex = idx;
            if (idx < 0)
                FillServerChecks();

            portsLabel.Text = _project.Presets.Count == 0
                ? "Создайте пресет («Новый») и отметьте серверы — тогда лаунчер создаст файлы стека и mcp.json."
                : "Просмотр пресета здесь не меняет активный пресет главного окна. «Применить пресет» — отдельная кнопка.";
        }

        private void FillServerChecks()
        {
            if (fillingPresets)
                return;
            fillingPresets = true;
            serversListBox.Items.Clear();
            PresetConfig preset = CurrentPreset();
            List<CatalogServer> list = new List<CatalogServer>(CatalogManager.Current.Servers);
            list.Sort(delegate(CatalogServer a, CatalogServer b)
            {
                int ka = ServerKinds.SortOrder(a.Kind);
                int kb = ServerKinds.SortOrder(b.Kind);
                if (ka != kb) return ka.CompareTo(kb);
                return String.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            foreach (CatalogServer s in list)
            {
                ServerItem item = new ServerItem();
                item.Server = s;
                bool on = preset != null && preset.ServerIds.Contains(s.Id);
                serversListBox.Items.Add(item, on);
            }
            serversListBox.Enabled = preset != null;
            fillingPresets = false;
        }

        private void ServersListBox_ItemCheck(object sender, ItemCheckEventArgs e)
        {
            if (fillingPresets)
                return;
            PresetConfig preset = CurrentPreset();
            if (preset == null)
                return;
            ServerItem item = serversListBox.Items[e.Index] as ServerItem;
            if (item == null)
                return;
            if (e.NewValue == CheckState.Checked)
            {
                if (!preset.ServerIds.Contains(item.Server.Id))
                    preset.ServerIds.Add(item.Server.Id);   // existing order is kept, new ones at the end
            }
            else
            {
                preset.ServerIds.Remove(item.Server.Id);
            }
            // After the check state is applied, add any new placeholders the server needs
            BeginInvoke(new Action(delegate { FillMissingParametersFromPresets(false); }));
        }

        private string AskName(string title, string initial)
        {
            using (Form f = new Form())
            {
                f.Text = title;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterParent;
                f.MaximizeBox = false;
                f.MinimizeBox = false;
                f.ShowInTaskbar = false;
                f.ClientSize = new Size(360, 90);
                TextBox box = new TextBox();
                box.Location = new Point(12, 14);
                box.Size = new Size(336, 23);
                box.Text = initial;
                Button ok = new Button();
                ok.Text = "OK";
                ok.DialogResult = DialogResult.OK;
                ok.Location = new Point(172, 50);
                ok.Size = new Size(85, 28);
                Button cancel = new Button();
                cancel.Text = "Отмена";
                cancel.DialogResult = DialogResult.Cancel;
                cancel.Location = new Point(263, 50);
                cancel.Size = new Size(85, 28);
                f.Controls.Add(box);
                f.Controls.Add(ok);
                f.Controls.Add(cancel);
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                if (f.ShowDialog(this) != DialogResult.OK)
                    return null;
                string name = box.Text.Trim();
                if (name.Length == 0)
                    return null;
                return name;
            }
        }

        private void NewPreset()
        {
            string name = AskName("Новый пресет", "");
            if (name == null)
                return;
            if (_project.FindPreset(name) != null)
            {
                MessageBox.Show(this, "Пресет с таким названием уже есть.", "Пресеты", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            PresetConfig p = new PresetConfig();
            p.Name = name;
            PresetConfig current = CurrentPreset();
            if (current != null)
                p.ServerIds = new List<string>(current.ServerIds);   // start from the current preset
            _project.Presets.Add(p);
            FillPresets(name);
        }

        private void RenamePreset()
        {
            PresetConfig p = CurrentPreset();
            if (p == null)
                return;
            string name = AskName("Переименовать пресет", p.Name);
            if (name == null || name == p.Name)
                return;
            PresetConfig other = _project.FindPreset(name);
            if (other != null && other != p)
            {
                MessageBox.Show(this, "Пресет с таким названием уже есть.", "Пресеты", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (String.Equals(_project.ActivePreset, p.Name, StringComparison.OrdinalIgnoreCase))
                _project.ActivePreset = name;
            p.Name = name;
            FillPresets(name);
        }

        private void DeletePreset()
        {
            PresetConfig p = CurrentPreset();
            if (p == null)
                return;
            if (_project.Presets.Count <= 1)
            {
                MessageBox.Show(this, "Должен остаться хотя бы один пресет.", "Пресеты", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (MessageBox.Show(this, "Удалить пресет «" + p.Name + "»?", "Пресеты", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            _project.Presets.Remove(p);
            if (String.Equals(_project.ActivePreset, p.Name, StringComparison.OrdinalIgnoreCase))
                _project.ActivePreset = _project.Presets[0].Name;
            FillPresets(_project.ActivePreset);
        }

        private void NameTextBox_TextChanged(object sender, EventArgs e)
        {
            UpdateStackFolderHint();
            UpdateStackStatus();
        }

        private void UpdateStackFolderHint()
        {
            string name = nameTextBox.Text.Trim();
            if (String.IsNullOrEmpty(name))
            {
                stackFolderHintLabel.Text = "По умолчанию: <MCP>\\stack\\projects\\<название>";
            }
            else
            {
                string defaultPath = Path.Combine(
                    SettingsManager.Current.McpRootPath, 
                    "stack", "projects", name);
                stackFolderHintLabel.Text = "По умолчанию: " + defaultPath;
            }
        }

        private void OkButton_Click(object sender, EventArgs e)
        {
            // Validate
            string name = nameTextBox.Text.Trim();
            string projectFolder = projectFolderTextBox.Text.Trim();

            if (String.IsNullOrEmpty(name))
            {
                MessageBox.Show(
                    "Введите название проекта.",
                    "Ошибка",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                nameTextBox.Focus();
                return;
            }

            if (String.IsNullOrEmpty(projectFolder))
            {
                MessageBox.Show(
                    "Укажите папку проекта.",
                    "Ошибка",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                projectFolderTextBox.Focus();
                return;
            }

            if (!Directory.Exists(projectFolder))
            {
                MessageBox.Show(
                    "Указанная папка проекта не существует.",
                    "Ошибка",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                projectFolderTextBox.Focus();
                return;
            }

            // Check for duplicate name (only if adding or renaming)
            foreach (ProjectConfig p in SettingsManager.Current.Projects)
            {
                if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    // If editing and name didn't change, it's ok
                    if (_isEdit && _project.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    {
                        // Same project, ok
                    }
                    else
                    {
                        MessageBox.Show(
                            "Проект с таким названием уже существует.",
                            "Ошибка",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                        nameTextBox.Focus();
                        return;
                    }
                }
            }

            if (!CollectParameters())
                return;

            // Prepare in-memory project fields (no disk writes yet)
            _project.Name = name;
            _project.ProjectFolder = projectFolder;
            _project.StackFolder = stackFolderTextBox.Text.Trim();
            string edtWs = edtWorkspaceTextBox.Text.Trim();
            if (edtWs.Length == 0)
                edtWs = EdtLauncher.GuessWorkspace(projectFolder);
            _project.EdtWorkspacePath = edtWs;
            if (edtWs.Length > 0 && edtWorkspaceTextBox.Text.Trim().Length == 0)
                edtWorkspaceTextBox.Text = edtWs;
            // Do NOT set ActivePreset from the editor combo — browsing a preset must not
            // change the active one used by the main window / «Применить пресет».

            // --- All confirmations before any file writes ---
            if (_project.Presets == null || _project.Presets.Count == 0)
            {
                DialogResult ask = MessageBox.Show(this,
                    "У проекта нет пресетов. Без пресета лаунчер не создаст mcp.json и " +
                    "файлы стека для docker-серверов проекта.\n\n" +
                    "Создать пресет «Полный» с локальными серверами (Docker / 1C:EDT) и продолжить?\n" +
                    "Внешние дубликаты с тем же ключом mcp.json не включаются — их можно отметить вручную.",
                    "Пресеты",
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Question);
                if (ask == DialogResult.Cancel)
                    return;
                if (ask == DialogResult.Yes)
                {
                    EnsureInitialPreset();
                    FillPresets(_project.ActivePreset);
                }
                else if (!_isEdit)
                {
                    // User declined the preset — confirm bare save
                    if (MessageBox.Show(this,
                            "Сохранить проект без пресета и без файлов стека?",
                            "Подтверждение",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Warning) != DialogResult.Yes)
                        return;
                }
            }

            // Fill missing parameters in memory only (does not count as a user edit)
            ProjectEnv.EnsureParametersFromPresets(
                _project, SettingsManager.Current.Projects, CatalogManager.Current);
            ProjectScaffold.EnsurePathParameters(_project, CatalogManager.Current);
            FillParameters();

            HashSet<string> changedParams = CollectChangedParamNames();

            // Create / complete stack files (mcp.json only if missing; URL refresh only for changed params)
            ProjectScaffold.Result scaffold = ProjectScaffold.Ensure(
                _project, CatalogManager.Current, _baselineParams, changedParams);
            LastScaffoldLog = scaffold.Log;

            if (!String.IsNullOrEmpty(scaffold.Error))
            {
                // Informational only — files may already be partially written; no Yes/No after writes
                MessageBox.Show(this,
                    "Не удалось полностью создать файлы проекта:\n" + scaffold.Error +
                    "\n\nНастройки проекта будут сохранены. Проверьте пути на вкладке «Параметры».",
                    "Файлы проекта",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
            else if (scaffold.Changed && ShouldAnnounceScaffold(scaffold))
            {
                StringBuilder msg = new StringBuilder();
                msg.AppendLine("Лаунчер подготовил файлы проекта:");
                int n = 0;
                foreach (string line in scaffold.Log)
                {
                    if (n >= 12)
                    {
                        msg.AppendLine("…");
                        break;
                    }
                    msg.Append("• ").AppendLine(line);
                    n++;
                }
                msg.AppendLine();
                msg.Append("Пути и порты можно изменить на вкладке «Параметры».");
                MessageBox.Show(this, msg.ToString(), "Файлы проекта",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            this.DialogResult = DialogResult.OK;
            this.Close();
        }

        /// <summary>
        /// Log lines from the last successful OK (stack / mcp.json creation).
        /// </summary>
        public List<string> LastScaffoldLog = new List<string>();

        /// <summary>
        /// Announce only substantial creation/repair (not a quiet port sync on an existing project).
        /// </summary>
        private static bool ShouldAnnounceScaffold(ProjectScaffold.Result scaffold)
        {
            if (scaffold == null)
                return false;
            if (scaffold.ConfigCreated || scaffold.McpJsonCreated)
                return true;
            foreach (string line in scaffold.Log)
            {
                if (line == null)
                    continue;
                if (line.IndexOf("создан", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("скопирован", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private void BrowseForFolder(TextBox target)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Выберите папку";
                if (Directory.Exists(target.Text))
                {
                    dialog.SelectedPath = target.Text;
                }

                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    target.Text = dialog.SelectedPath;
                    UpdateStackStatus();
                }
            }
        }
    }
}

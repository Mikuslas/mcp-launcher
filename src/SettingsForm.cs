using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MCPLauncher
{
    /// <summary>
    /// General settings dialog.
    /// </summary>
    public class SettingsForm : Form
    {
        private TextBox mcpRootTextBox;
        private TextBox grokBuildTextBox;
        private TextBox edtExeTextBox;
        private CheckBox runAtStartupCheckBox;
        private NumericUpDown pollIntervalNumeric;
        private NumericUpDown startTimeoutNumeric;
        private CheckBox minimizeToTrayCheckBox;
        private Button okButton;
        private Button cancelButton;

        // Registry key for autostart
        private const string AutostartRegistryKey = 
            @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutostartValueName = "MCPLauncher";

        public SettingsForm()
        {
            InitializeComponent();
            LoadCurrentSettings();
        }

        private void InitializeComponent()
        {
            this.Text = "Настройки";
            this.Size = new Size(520, 400);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.StartPosition = FormStartPosition.CenterParent;

            int y = 20;
            int labelWidth = 170;
            int inputLeft = 20 + labelWidth + 10;
            int inputWidth = 260;
            int rowHeight = 30;

            // MCP Root Path
            Label mcpRootLabel = new Label();
            mcpRootLabel.Text = "Корневой путь MCP:";
            mcpRootLabel.Location = new Point(20, y + 3);
            mcpRootLabel.Size = new Size(labelWidth, 20);
            this.Controls.Add(mcpRootLabel);

            mcpRootTextBox = new TextBox();
            mcpRootTextBox.Location = new Point(inputLeft, y);
            mcpRootTextBox.Size = new Size(inputWidth - 30, 23);
            this.Controls.Add(mcpRootTextBox);

            Button mcpBrowseButton = new Button();
            mcpBrowseButton.Text = "...";
            mcpBrowseButton.Location = new Point(inputLeft + inputWidth - 25, y);
            mcpBrowseButton.Size = new Size(25, 23);
            mcpBrowseButton.Click += delegate { BrowseForFolder(mcpRootTextBox); };
            this.Controls.Add(mcpBrowseButton);

            y += rowHeight + 5;

            // Grok Build Path
            Label grokBuildLabel = new Label();
            grokBuildLabel.Text = "Путь к Grok Build:";
            grokBuildLabel.Location = new Point(20, y + 3);
            grokBuildLabel.Size = new Size(labelWidth, 20);
            this.Controls.Add(grokBuildLabel);

            grokBuildTextBox = new TextBox();
            grokBuildTextBox.Location = new Point(inputLeft, y);
            grokBuildTextBox.Size = new Size(inputWidth - 30, 23);
            this.Controls.Add(grokBuildTextBox);

            Button grokBrowseButton = new Button();
            grokBrowseButton.Text = "...";
            grokBrowseButton.Location = new Point(inputLeft + inputWidth - 25, y);
            grokBrowseButton.Size = new Size(25, 23);
            grokBrowseButton.Click += delegate { BrowseForExe(grokBuildTextBox); };
            this.Controls.Add(grokBrowseButton);

            y += rowHeight + 5;

            // 1C:EDT executable (fallback for workspaces not registered in 1C:EDT Start)
            Label edtExeLabel = new Label();
            edtExeLabel.Text = "Путь к 1cedt.exe:";
            edtExeLabel.Location = new Point(20, y + 3);
            edtExeLabel.Size = new Size(labelWidth, 20);
            this.Controls.Add(edtExeLabel);

            edtExeTextBox = new TextBox();
            edtExeTextBox.Location = new Point(inputLeft, y);
            edtExeTextBox.Size = new Size(inputWidth - 30, 23);
            this.Controls.Add(edtExeTextBox);

            Button edtBrowseButton = new Button();
            edtBrowseButton.Text = "...";
            edtBrowseButton.Location = new Point(inputLeft + inputWidth - 25, y);
            edtBrowseButton.Size = new Size(25, 23);
            edtBrowseButton.Click += delegate { BrowseForExe(edtExeTextBox); };
            this.Controls.Add(edtBrowseButton);

            Label edtHintLabel = new Label();
            edtHintLabel.Text = "Если workspace есть в «1C:EDT Start», версия EDT и Java берутся оттуда.";
            edtHintLabel.Location = new Point(20, y + 25);
            edtHintLabel.Size = new Size(470, 18);
            edtHintLabel.ForeColor = Color.Gray;
            edtHintLabel.Font = new Font(this.Font.FontFamily, 8);
            this.Controls.Add(edtHintLabel);

            y += rowHeight + 30;

            // Poll Interval
            Label pollLabel = new Label();
            pollLabel.Text = "Интервал проверки (сек):";
            pollLabel.Location = new Point(20, y + 3);
            pollLabel.Size = new Size(labelWidth, 20);
            this.Controls.Add(pollLabel);

            pollIntervalNumeric = new NumericUpDown();
            pollIntervalNumeric.Location = new Point(inputLeft, y);
            pollIntervalNumeric.Size = new Size(80, 23);
            pollIntervalNumeric.Minimum = 1;
            pollIntervalNumeric.Maximum = 60;
            pollIntervalNumeric.Value = 5;
            this.Controls.Add(pollIntervalNumeric);

            y += rowHeight + 5;

            // Start Timeout
            Label timeoutLabel = new Label();
            timeoutLabel.Text = "Таймаут запуска (сек):";
            timeoutLabel.Location = new Point(20, y + 3);
            timeoutLabel.Size = new Size(labelWidth, 20);
            this.Controls.Add(timeoutLabel);

            startTimeoutNumeric = new NumericUpDown();
            startTimeoutNumeric.Location = new Point(inputLeft, y);
            startTimeoutNumeric.Size = new Size(80, 23);
            startTimeoutNumeric.Minimum = 30;
            startTimeoutNumeric.Maximum = 600;
            startTimeoutNumeric.Value = 180;
            this.Controls.Add(startTimeoutNumeric);

            y += rowHeight + 10;

            // Minimize to Tray
            minimizeToTrayCheckBox = new CheckBox();
            minimizeToTrayCheckBox.Text = "Сворачивать в системный трей";
            minimizeToTrayCheckBox.Location = new Point(20, y);
            minimizeToTrayCheckBox.Size = new Size(300, 24);
            this.Controls.Add(minimizeToTrayCheckBox);

            y += rowHeight;

            // Run at Startup
            runAtStartupCheckBox = new CheckBox();
            runAtStartupCheckBox.Text = "Запускать вместе с Windows";
            runAtStartupCheckBox.Location = new Point(20, y);
            runAtStartupCheckBox.Size = new Size(300, 24);
            this.Controls.Add(runAtStartupCheckBox);

            y += rowHeight + 20;

            // Buttons
            okButton = new Button();
            okButton.Text = "OK";
            okButton.Location = new Point(this.ClientSize.Width - 180, y);
            okButton.Size = new Size(80, 28);
            okButton.DialogResult = DialogResult.None;
            okButton.Click += OkButton_Click;
            this.Controls.Add(okButton);

            cancelButton = new Button();
            cancelButton.Text = "Отмена";
            cancelButton.Location = new Point(this.ClientSize.Width - 90, y);
            cancelButton.Size = new Size(80, 28);
            cancelButton.DialogResult = DialogResult.Cancel;
            this.Controls.Add(cancelButton);

            this.AcceptButton = okButton;
            this.CancelButton = cancelButton;
        }

        private void LoadCurrentSettings()
        {
            AppSettings settings = SettingsManager.Current;
            mcpRootTextBox.Text = settings.McpRootPath;
            grokBuildTextBox.Text = settings.GrokBuildPath;
            edtExeTextBox.Text = String.IsNullOrEmpty(settings.EdtExePath) ? EdtLauncher.DetectDefaultExe() : settings.EdtExePath;
            pollIntervalNumeric.Value = settings.PollIntervalSeconds;
            startTimeoutNumeric.Value = settings.StartTimeoutSeconds;
            minimizeToTrayCheckBox.Checked = settings.MinimizeToTray;
            runAtStartupCheckBox.Checked = IsAutostartEnabled();
        }

        private void OkButton_Click(object sender, EventArgs e)
        {
            // Validate paths
            if (!Directory.Exists(mcpRootTextBox.Text))
            {
                MessageBox.Show(
                    "Указанный путь MCP не существует.", 
                    "Ошибка", 
                    MessageBoxButtons.OK, 
                    MessageBoxIcon.Warning);
                mcpRootTextBox.Focus();
                return;
            }

            if (!File.Exists(grokBuildTextBox.Text))
            {
                DialogResult result = MessageBox.Show(
                    "Указанный путь к Grok Build не существует.\n" +
                    "Вы сможете изменить его позже.\n\nПродолжить?",
                    "Предупреждение",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);

                if (result != DialogResult.Yes)
                {
                    grokBuildTextBox.Focus();
                    return;
                }
            }

            string edtExe = edtExeTextBox.Text.Trim();
            if (edtExe.Length > 0 && !File.Exists(Environment.ExpandEnvironmentVariables(edtExe)))
            {
                DialogResult edtResult = MessageBox.Show(
                    "Указанный файл 1cedt.exe не найден.\n\nВсё равно сохранить?",
                    "Предупреждение",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (edtResult != DialogResult.Yes)
                {
                    edtExeTextBox.Focus();
                    return;
                }
            }

            // Save settings
            AppSettings settings = SettingsManager.Current;
            settings.EdtExePath = edtExe;
            settings.McpRootPath = mcpRootTextBox.Text;
            settings.GrokBuildPath = grokBuildTextBox.Text;
            settings.PollIntervalSeconds = (int)pollIntervalNumeric.Value;
            settings.StartTimeoutSeconds = (int)startTimeoutNumeric.Value;
            settings.MinimizeToTray = minimizeToTrayCheckBox.Checked;
            settings.RunAtStartup = runAtStartupCheckBox.Checked;
            SettingsManager.Save();

            // Update autostart registry
            SetAutostartEnabled(runAtStartupCheckBox.Checked);

            this.DialogResult = DialogResult.OK;
            this.Close();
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
                }
            }
        }

        private void BrowseForExe(TextBox target)
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Filter = "Исполняемые файлы (*.exe)|*.exe|Все файлы (*.*)|*.*";
                dialog.Title = "Выберите исполняемый файл";
                
                if (File.Exists(target.Text))
                {
                    dialog.InitialDirectory = Path.GetDirectoryName(target.Text);
                    dialog.FileName = Path.GetFileName(target.Text);
                }

                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    target.Text = dialog.FileName;
                }
            }
        }

        /// <summary>
        /// Checks if autostart is enabled in registry.
        /// </summary>
        private bool IsAutostartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutostartRegistryKey, false))
                {
                    if (key != null)
                    {
                        object value = key.GetValue(AutostartValueName);
                        return value != null;
                    }
                }
            }
            catch
            {
                // Registry access might fail
            }
            return false;
        }

        /// <summary>
        /// Enables or disables autostart in registry.
        /// </summary>
        private void SetAutostartEnabled(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutostartRegistryKey, true))
                {
                    if (key != null)
                    {
                        if (enabled)
                        {
                            string exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                            key.SetValue(AutostartValueName, String.Format("\"{0}\"", exePath));
                        }
                        else
                        {
                            key.DeleteValue(AutostartValueName, false);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Не удалось изменить настройку автозапуска:\n" + ex.Message,
                    "Ошибка",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
    }
}

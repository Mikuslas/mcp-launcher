using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace MCPLauncher
{
    /// <summary>
    /// «Справочник серверов»: view, add, edit and delete catalog entries.
    /// Works on a copy; changes are saved only by «Сохранить».
    /// </summary>
    public class CatalogForm : Form
    {
        private ListView listView;
        private List<CatalogServer> servers;

        public List<CatalogServer> Servers
        {
            get { return servers; }
        }

        public CatalogForm(ServerCatalog catalog)
        {
            servers = new List<CatalogServer>();
            foreach (CatalogServer s in catalog.Servers)
                servers.Add(s.Clone());

            this.Text = "Справочник MCP серверов";
            this.StartPosition = FormStartPosition.CenterParent;
            this.ClientSize = new Size(900, 460);
            this.MinimumSize = new Size(700, 360);
            this.ShowInTaskbar = false;

            listView = new ListView();
            listView.View = View.Details;
            listView.FullRowSelect = true;
            listView.GridLines = true;
            listView.HideSelection = false;
            listView.MultiSelect = false;
            listView.Dock = DockStyle.Fill;
            // The first three columns are the sort keys: Способ запуска, Многопроектный, Название
            listView.Columns.Add("Способ запуска", 130);
            listView.Columns.Add("Многопроектный", 110);
            listView.Columns.Add("Название", 190);
            listView.Columns.Add("Ключ в mcp.json (шаблон)", 190);
            listView.Columns.Add("Адрес (шаблон)", 300);
            listView.DoubleClick += delegate { EditSelected(); };

            // Buttons for the list: above the list
            FlowLayoutPanel listButtons = new FlowLayoutPanel();
            listButtons.Dock = DockStyle.Top;
            listButtons.AutoSize = true;
            listButtons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            listButtons.Padding = new Padding(4, 4, 4, 0);
            listButtons.Controls.Add(MakeButton("Добавить", delegate { AddNew(); }));
            listButtons.Controls.Add(MakeButton("Изменить", delegate { EditSelected(); }));
            listButtons.Controls.Add(MakeButton("Удалить", delegate { DeleteSelected(); }));

            // Save / Cancel: bottom right
            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.AutoSize = true;
            buttons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Padding = new Padding(4);

            Button save = MakeButton("Сохранить", null);
            save.DialogResult = DialogResult.OK;
            Button cancel = MakeButton("Отмена", null);
            cancel.DialogResult = DialogResult.Cancel;

            buttons.Controls.Add(cancel);   // right to left: «Отмена» is the rightmost
            buttons.Controls.Add(save);

            this.Controls.Add(listView);
            this.Controls.Add(listButtons);
            this.Controls.Add(buttons);
            this.AcceptButton = save;
            this.CancelButton = cancel;

            Fill();

            // Saved window size/position and column widths
            WindowLayout saved = SettingsManager.Current.UiLayout.CatalogForm;
            UiLayoutHelper.ApplyBounds(this, saved);
            UiLayoutHelper.ApplyWidths(listView, saved.ColumnWidths);
            this.FormClosing += CatalogForm_FormClosing;
        }

        /// <summary>
        /// The layout is saved on any close (also «Отмена»); only the «UiLayout» part of the
        /// settings file is written, never the cancelled edits.
        /// </summary>
        private void CatalogForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            WindowLayout saved = SettingsManager.Current.UiLayout.CatalogForm;
            UiLayoutHelper.CaptureBounds(this, saved);
            saved.ColumnWidths = UiLayoutHelper.GetWidths(listView);
            SettingsManager.SaveUiLayout();
        }

        private Button MakeButton(string text, EventHandler click)
        {
            Button b = new Button();
            b.Text = text;
            b.Size = new Size(110, 28);
            if (click != null)
                b.Click += click;
            return b;
        }

        private void Fill()
        {
            string selectedId = SelectedId();
            servers.Sort(delegate(CatalogServer a, CatalogServer b)
            {
                int ka = ServerKinds.SortOrder(a.Kind);
                int kb = ServerKinds.SortOrder(b.Kind);
                if (ka != kb) return ka.CompareTo(kb);
                if (a.IsMultiProject != b.IsMultiProject) return a.IsMultiProject ? 1 : -1;
                int byName = String.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                if (byName != 0) return byName;
                return String.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
            });

            listView.BeginUpdate();
            listView.Items.Clear();
            foreach (CatalogServer s in servers)
            {
                ListViewItem item = new ListViewItem(ServerKinds.LaunchModeText(s.Kind));
                item.SubItems.Add(s.IsMultiProject ? "Да" : "Нет");
                item.SubItems.Add(s.Name);
                item.SubItems.Add(s.BaseKey);
                item.SubItems.Add(String.IsNullOrEmpty(s.UrlTemplate) ? "(stdio / без адреса)" : s.UrlTemplate);
                item.Tag = s;
                if (s.Id == selectedId)
                    item.Selected = true;
                listView.Items.Add(item);
            }
            listView.EndUpdate();
        }

        private string SelectedId()
        {
            if (listView == null || listView.SelectedItems.Count == 0)
                return null;
            return ((CatalogServer)listView.SelectedItems[0].Tag).Id;
        }

        private CatalogServer Selected()
        {
            if (listView.SelectedItems.Count == 0)
                return null;
            return (CatalogServer)listView.SelectedItems[0].Tag;
        }

        private bool IdExists(string id, CatalogServer except)
        {
            foreach (CatalogServer s in servers)
            {
                if (s != except && String.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private void AddNew()
        {
            CatalogServer s = new CatalogServer();
            s.Kind = ServerKinds.SharedDocker;
            s.IsMultiProject = true;
            s.MultiProjectSet = true;
            s.UrlTemplate = "http://localhost:8000/mcp";
            List<string> ids = new List<string>();
            foreach (CatalogServer other in servers)
                ids.Add(other.Id);
            using (CatalogEntryForm f = new CatalogEntryForm(s, false, ids))
            {
                if (f.ShowDialog(this) == DialogResult.OK)
                {
                    servers.Add(f.Entry);
                    Fill();
                }
            }
        }

        private void EditSelected()
        {
            CatalogServer s = Selected();
            if (s == null)
                return;
            using (CatalogEntryForm f = new CatalogEntryForm(s.Clone(), true, null))
            {
                if (f.ShowDialog(this) == DialogResult.OK)
                {
                    s.Name = f.Entry.Name;
                    s.BaseKey = f.Entry.BaseKey;
                    s.Kind = f.Entry.Kind;
                    s.LaunchMode = f.Entry.LaunchMode;
                    s.IsMultiProject = f.Entry.IsMultiProject;
                    s.MultiProjectSet = true;
                    s.UrlTemplate = f.Entry.UrlTemplate;
                    s.ContainerName = f.Entry.ContainerName;
                    s.Headers = f.Entry.Headers;
                    Fill();
                }
            }
        }

        private void DeleteSelected()
        {
            CatalogServer s = Selected();
            if (s == null)
                return;

            List<string> users = new List<string>();
            foreach (ProjectConfig p in SettingsManager.Current.Projects)
            {
                foreach (PresetConfig preset in p.Presets)
                {
                    if (preset.ServerIds.Contains(s.Id))
                    {
                        users.Add(p.Name + " / " + preset.Name);
                    }
                }
            }

            string text = "Удалить сервер «" + s.Name + "» из справочника?";
            if (users.Count > 0)
                text += "\n\nОн используется в пресетах:\n" + String.Join("\n", users.ToArray()) +
                        "\n\nОн будет убран из этих пресетов после сохранения.";
            if (MessageBox.Show(this, text, "Справочник", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                servers.Remove(s);
                Fill();
            }
        }
    }

    /// <summary>
    /// Add/edit one catalog entry. Every field has a short gray hint under it.
    /// </summary>
    public class CatalogEntryForm : Form
    {
        private List<string> existingIds;
        private TextBox nameBox;
        private TextBox baseKeyBox;
        private ComboBox kindBox;
        private TextBox urlBox;
        private CheckBox multiBox;
        private Label multiHint;
        private Label containerLabel;
        private TextBox containerBox;
        private Label containerHint;
        private DataGridView headersGrid;
        private CatalogServer entry;

        public CatalogServer Entry
        {
            get { return entry; }
        }

        public CatalogEntryForm(CatalogServer server, bool isEdit, IEnumerable<string> usedIds)
        {
            entry = server;
            existingIds = new List<string>();
            if (usedIds != null)
                existingIds.AddRange(usedIds);
            this.Text = isEdit ? "Изменить сервер" : "Новый сервер";
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ShowInTaskbar = false;
            this.ClientSize = new Size(720, 610);

            int labelLeft = 12, labelWidth = 190, inputLeft = 210, inputWidth = 495, y = 14, step = 32;

            nameBox = AddRow("Название:", ref y, step, labelLeft, labelWidth, inputLeft, inputWidth);
            nameBox.Text = server.Name;

            baseKeyBox = AddRow("Ключ в mcp.json (шаблон):", ref y, 28, labelLeft, labelWidth, inputLeft, inputWidth);
            baseKeyBox.Text = server.BaseKey;
            AddHint("Можно использовать параметры проекта, например 1c-code-metadata-mcp-{PROJECT_KEY}. " +
                    "Без {…} ключ используется как есть.", inputLeft, inputWidth, ref y, 32);

            Label kindLabel = new Label();
            kindLabel.Text = "Способ запуска:";
            kindLabel.Location = new Point(labelLeft, y + 3);
            kindLabel.Size = new Size(labelWidth, 20);
            this.Controls.Add(kindLabel);
            kindBox = new ComboBox();
            kindBox.DropDownStyle = ComboBoxStyle.DropDownList;
            kindBox.Location = new Point(inputLeft, y);
            kindBox.Size = new Size(inputWidth, 23);
            foreach (string m in ServerKinds.LaunchModes)
                kindBox.Items.Add(ServerKinds.LaunchModeToRussian(m));
            kindBox.SelectedItem = ServerKinds.LaunchModeText(server.Kind);
            if (kindBox.SelectedIndex < 0) kindBox.SelectedIndex = kindBox.Items.Count - 1;
            this.Controls.Add(kindBox);
            y += 28;
            AddHint("Локальный Docker — запускает лаунчер; 1C:EDT — запускается вместе с проектом EDT; " +
                    "Внешний — удалённый сервер, лаунчер его только проверяет.", inputLeft, inputWidth, ref y, 32);

            urlBox = AddRow("Адрес (шаблон):", ref y, 28, labelLeft, labelWidth, inputLeft, inputWidth);
            urlBox.Text = server.UrlTemplate;
            AddHint("Вместо {ИМЯ} подставляется параметр проекта из его карточки (таблица «Параметры»), " +
                    "например {CODE_METADATA_PORT}, {GRAPH_PORT}, {EDT_MCP_PORT}, {PROJECT}. Ключи доступа здесь не хранятся.",
                    inputLeft, inputWidth, ref y, 32);

            multiBox = new CheckBox();
            multiBox.Text = "Многопроектный стек";
            multiBox.Location = new Point(inputLeft, y);
            multiBox.Size = new Size(inputWidth, 22);
            multiBox.Checked = server.IsMultiProject;
            this.Controls.Add(multiBox);
            y += 26;
            multiHint = AddHint("", inputLeft, inputWidth, ref y, 50);

            containerLabel = new Label();
            containerLabel.Text = "Контейнер Docker (опц.):";
            containerLabel.Location = new Point(labelLeft, y + 3);
            containerLabel.Size = new Size(labelWidth, 20);
            this.Controls.Add(containerLabel);
            containerBox = new TextBox();
            containerBox.Location = new Point(inputLeft, y);
            containerBox.Size = new Size(inputWidth, 23);
            containerBox.Text = server.ContainerName ?? "";
            this.Controls.Add(containerBox);
            y += 28;
            containerHint = AddHint("Имя контейнера, например 1c_kd20_mcp или 1c_code_metadata_mcp__{PROJECT_KEY}. " +
                    "Пусто — лаунчер сам найдёт контейнер, который публикует порт из адреса. " +
                    "Для GraphMetadata вместе с ним запускается neo4j проекта.", inputLeft, inputWidth, ref y, 46);

            Label headersLabel = new Label();
            headersLabel.Text = "Заголовки (опц.):";
            headersLabel.Location = new Point(labelLeft, y + 3);
            headersLabel.Size = new Size(labelWidth, 20);
            this.Controls.Add(headersLabel);
            headersGrid = new DataGridView();
            headersGrid.Location = new Point(inputLeft, y);
            headersGrid.Size = new Size(inputWidth, 84);
            headersGrid.AllowUserToAddRows = true;
            headersGrid.AllowUserToDeleteRows = true;
            headersGrid.RowHeadersVisible = false;
            headersGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            headersGrid.Columns.Add("hname", "Заголовок");
            headersGrid.Columns.Add("hvalue", "Значение");
            headersGrid.Columns[0].FillWeight = 35;
            headersGrid.Columns[1].FillWeight = 65;
            if (server.Headers != null)
            {
                foreach (KeyValuePair<string, string> kv in server.Headers)
                    headersGrid.Rows.Add(kv.Key, kv.Value);
            }
            this.Controls.Add(headersGrid);
            y += 90;
            AddHint("Пишутся в mcp.json (поле headers), например Authorization = Bearer ${env:MY_MCP_TOKEN}. " +
                    "Можно {ИМЯ} параметров проекта. Не храните здесь сами токены — только ссылки ${env:…}. " +
                    "Пусто — заголовки сохраняются из mcp.json проекта.", inputLeft, inputWidth, ref y, 46);

            kindBox.SelectedIndexChanged += delegate { UpdateMultiState(); };
            multiBox.CheckedChanged += delegate { UpdateMultiState(); };
            UpdateMultiState();

            Button ok = new Button();
            ok.Text = "OK";
            ok.Size = new Size(90, 28);
            ok.Location = new Point(this.ClientSize.Width - 200, this.ClientSize.Height - 40);
            ok.Click += Ok_Click;
            Button cancel = new Button();
            cancel.Text = "Отмена";
            cancel.Size = new Size(90, 28);
            cancel.Location = new Point(this.ClientSize.Width - 100, this.ClientSize.Height - 40);
            cancel.DialogResult = DialogResult.Cancel;
            this.Controls.Add(ok);
            this.Controls.Add(cancel);
            this.AcceptButton = ok;
            this.CancelButton = cancel;
        }

        private string CurrentMode()
        {
            return ServerKinds.LaunchModeFromRussian(kindBox.SelectedItem as string);
        }

        /// <summary>
        /// The text under «Многопроектный стек» depends on the launch mode;
        /// 1C:EDT is always started per project, so the flag is off and disabled.
        /// </summary>
        private void UpdateMultiState()
        {
            string mode = CurrentMode();
            if (containerBox != null)
            {
                bool docker = mode == ServerKinds.ModeLocalDocker;
                containerBox.Enabled = docker;
                containerLabel.Enabled = docker;
                containerHint.Enabled = docker;
            }
            if (mode == ServerKinds.ModeEdt)
            {
                multiBox.Checked = false;
                multiBox.Enabled = false;
                multiHint.Text = "Недоступно: 1C:EDT запускается отдельно для каждого проекта.";
            }
            else if (mode == ServerKinds.ModeLocalDocker)
            {
                multiBox.Enabled = true;
                multiHint.Text = multiBox.Checked
                    ? "Контейнер используется несколькими проектами: лаунчер запускает только его (docker start), " +
                      "кнопкой «Остановить» проекта он не останавливается."
                    : "Контейнер принадлежит самому проекту: запускается и останавливается вместе с проектом, " +
                      "порты берутся из «Параметров» проекта.";
            }
            else
            {
                multiBox.Enabled = true;
                multiHint.Text = multiBox.Checked
                    ? "Один и тот же удалённый сервер для всех проектов (адрес не зависит от проекта)."
                    : "Адрес зависит от проекта: в нём есть параметр проекта (например, {PROJECT}) или имя проекта.";
            }
        }

        private Label AddHint(string text, int left, int width, ref int y, int height)
        {
            Label hint = new Label();
            hint.Text = text;
            hint.ForeColor = Color.Gray;
            hint.Location = new Point(left, y);
            hint.Size = new Size(width, height);
            this.Controls.Add(hint);
            y += height + 6;
            return hint;
        }

        private TextBox AddRow(string label, ref int y, int step, int labelLeft, int labelWidth, int inputLeft, int inputWidth)
        {
            Label l = new Label();
            l.Text = label;
            l.Location = new Point(labelLeft, y + 3);
            l.Size = new Size(labelWidth, 20);
            this.Controls.Add(l);
            TextBox t = new TextBox();
            t.Location = new Point(inputLeft, y);
            t.Size = new Size(inputWidth, 23);
            this.Controls.Add(t);
            y += step;
            return t;
        }

        private static string Slug(string text)
        {
            StringBuilder sb = new StringBuilder();
            bool dash = false;
            foreach (char c in (text ?? "").ToLowerInvariant())
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                {
                    sb.Append(c);
                    dash = false;
                }
                else if (c == '{' || c == '}')
                {
                    // template brackets are dropped, the name inside stays
                }
                else if (!dash && sb.Length > 0)
                {
                    sb.Append('-');
                    dash = true;
                }
            }
            return sb.ToString().Trim('-');
        }

        /// <summary>
        /// Clean unique Id for a new server from its name (or key), without collisions.
        /// </summary>
        private string MakeUniqueId(string name, string key)
        {
            string slug = Slug(name);
            if (slug.Length == 0)
                slug = Slug(key);
            if (slug.Length == 0)
                slug = "server";
            string id = slug;
            int n = 2;
            while (IdTaken(id))
            {
                id = slug + "-" + n;
                n++;
            }
            return id;
        }

        private bool IdTaken(string id)
        {
            foreach (string used in existingIds)
            {
                if (String.Equals(used, id, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private void Ok_Click(object sender, EventArgs e)
        {
            string name = nameBox.Text.Trim();
            if (name.Length == 0)
            {
                MessageBox.Show(this, "Заполните название.", "Справочник", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string typedKey = baseKeyBox.Text.Trim();
            // The Id is hidden: an existing server keeps its Id, a new one gets a unique slug
            string id = entry.Id;
            if (String.IsNullOrEmpty(id))
                id = MakeUniqueId(name, typedKey);
            entry.Id = id;
            entry.Name = name;
            entry.BaseKey = typedKey.Length > 0 ? typedKey : id;
            entry.UrlTemplate = urlBox.Text.Trim();
            string mode = CurrentMode();
            entry.ContainerName = mode == ServerKinds.ModeLocalDocker ? containerBox.Text.Trim() : "";
            Dictionary<string, string> headers = new Dictionary<string, string>();
            foreach (DataGridViewRow row in headersGrid.Rows)
            {
                if (row.IsNewRow) continue;
                string hn = Convert.ToString(row.Cells[0].Value ?? "").Trim();
                string hv = Convert.ToString(row.Cells[1].Value ?? "").Trim();
                if (hn.Length > 0)
                    headers[hn] = hv;
            }
            entry.Headers = headers;
            entry.IsMultiProject = mode != ServerKinds.ModeEdt && multiBox.Checked;
            entry.MultiProjectSet = true;
            // An unchanged "Внешний" keeps its old kind (Remote/Other); otherwise the kind
            // follows the chosen mode and, for local docker, the «Многопроектный стек» flag.
            if (!(mode == ServerKinds.ModeExternal && ServerKinds.LaunchModeOf(entry.Kind) == ServerKinds.ModeExternal))
                entry.Kind = ServerKinds.KindFromLaunchMode(mode, entry.IsMultiProject);
            entry.NormalizeKind();
            this.DialogResult = DialogResult.OK;
            this.Close();
        }
    }
}

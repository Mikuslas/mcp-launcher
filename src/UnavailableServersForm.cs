using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace MCPLauncher
{
    /// <summary>
    /// Dialog shown by "Открыть в Grok Build" when some MCP servers are unavailable.
    /// Result: Yes = start servers and open, No = open anyway, Cancel = do nothing.
    /// </summary>
    public class UnavailableServersForm : Form
    {
        public UnavailableServersForm(string projectName, List<McpServerInfo> down, bool canStart)
        {
            this.Text = "Не все MCP серверы доступны";
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ShowInTaskbar = false;
            this.ClientSize = new Size(640, 360);

            Label info = new Label();
            info.Text = "У проекта «" + projectName + "» недоступны MCP серверы:";
            info.Location = new Point(12, 12);
            info.Size = new Size(616, 20);

            ListView list = new ListView();
            list.View = View.Details;
            list.FullRowSelect = true;
            list.GridLines = true;
            list.Location = new Point(12, 36);
            list.Size = new Size(616, 230);
            list.Columns.Add("Сервер", 150);
            list.Columns.Add("Запуск", 110);
            list.Columns.Add("Что можно сделать", 330);

            bool hasEdt = false;
            foreach (McpServerInfo s in down)
            {
                ListViewItem item = new ListViewItem(s.Name);
                item.SubItems.Add(s.LaunchText);

                string action;
                switch (s.Launch)
                {
                    case McpServerLaunch.Docker:
                        if (s.Status == McpServerStatus.Busy)
                            action = "порт занят проектом " + s.OwnerDisplay + "; проверьте порты в config.env (CODE_METADATA_PORT, GRAPH_PORT)";
                        else
                            action = "лаунчер запустит (локальный Docker)";
                        break;
                    case McpServerLaunch.Edt:
                        action = "лаунчер откроет 1C:EDT с workspace проекта (MCP поднимется через 20–60 с)";
                        hasEdt = true;
                        break;
                    case McpServerLaunch.Remote:
                        action = "внешний сервер, лаунчер его не запускает";
                        break;
                    default:
                        action = "лаунчер не может запустить";
                        break;
                }
                item.SubItems.Add(action);
                list.Items.Add(item);
            }

            Label hint = new Label();
            hint.Location = new Point(12, 272);
            hint.Size = new Size(616, 40);
            if (canStart)
            {
                hint.Text = "Запустить серверы, которые лаунчер умеет запускать (локальный Docker, 1C:EDT), и открыть проект?";
                if (hasEdt)
                    hint.Text += "\n1C:EDT грузится долго: лаунчер подождёт его MCP и откроет Grok Build.";
            }
            else
            {
                hint.Text = "Лаунчер не может запустить эти серверы сам. Можно открыть проект как есть.";
            }

            Button startAndOpen = new Button();
            startAndOpen.Text = "Запустить серверы и открыть";
            startAndOpen.Size = new Size(220, 30);
            startAndOpen.Location = new Point(12, 318);
            startAndOpen.DialogResult = DialogResult.Yes;
            startAndOpen.Enabled = canStart;

            Button openAnyway = new Button();
            openAnyway.Text = "Открыть всё равно";
            openAnyway.Size = new Size(160, 30);
            openAnyway.Location = new Point(240, 318);
            openAnyway.DialogResult = DialogResult.No;

            Button cancel = new Button();
            cancel.Text = "Отмена";
            cancel.Size = new Size(100, 30);
            cancel.Location = new Point(528, 318);
            cancel.DialogResult = DialogResult.Cancel;

            this.Controls.Add(info);
            this.Controls.Add(list);
            this.Controls.Add(hint);
            this.Controls.Add(startAndOpen);
            this.Controls.Add(openAnyway);
            this.Controls.Add(cancel);

            this.CancelButton = cancel;
            this.AcceptButton = canStart ? startAndOpen : openAnyway;
        }
    }
}

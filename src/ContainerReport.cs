using System;
using System.Collections.Generic;
using System.Text;

namespace MCPLauncher
{
    /// <summary>
    /// Read-only report: which containers serve the local docker servers of each project's
    /// active preset, and what «Запустить» / «Остановить» would run (see Program /containers).
    /// </summary>
    public static class ContainerReport
    {
        public static string Build(string projectFilter)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("MCP Launcher — контейнеры (").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append(")\r\n");
            string error;
            List<DockerContainer> all = DockerCli.InspectAll(out error);
            if (all == null)
            {
                sb.Append("Docker недоступен: ").Append(error).Append("\r\n");
                return sb.ToString();
            }
            sb.Append("Контейнеров в docker: ").Append(all.Count).Append("\r\n");
            foreach (DockerContainer c in all)
            {
                sb.Append("  ").Append(c.Name).Append(" [").Append(c.State).Append("] restart=").Append(c.RestartPolicy)
                  .Append(" ports=").Append(JoinInts(c.HostPorts)).Append(" slug=").Append(c.IsShared ? "(shared)" : c.Slug).Append("\r\n");
            }

            foreach (ProjectConfig project in SettingsManager.Current.Projects)
            {
                if (!String.IsNullOrEmpty(projectFilter) && !String.Equals(project.Name, projectFilter, StringComparison.OrdinalIgnoreCase))
                    continue;
                StackProject sp = StackProject.Create(project);
                sb.Append("\r\n=== ").Append(project.Name).Append(" (slug ").Append(sp.Slug).Append(", пресет ")
                  .Append(project.ActivePreset).Append(") ===\r\n");
                List<string> start = new List<string>();
                List<string> create = new List<string>();
                List<string> stop = new List<string>();
                foreach (McpServerInfo s in PresetService.BuildServers(project, CatalogManager.Current))
                {
                    if (s.Launch != McpServerLaunch.Docker)
                        continue;
                    string how;
                    List<string> names = StackContainers.Resolve(sp, s, all, out how);
                    sb.Append("  ").Append(s.Name).Append(" :").Append(s.Port).Append(s.IsMultiProject ? " (многопроектный)" : " (проекта)")
                      .Append(" → ").Append(names.Count > 0 ? String.Join(", ", names.ToArray()) : "—").Append(" (").Append(how).Append(")\r\n");
                    foreach (string name in names)
                    {
                        List<string> chain = StackContainers.Dependencies(name);
                        chain.Add(name);
                        foreach (string n in chain)
                        {
                            DockerContainer c = DockerCli.Find(all, n);
                            string state = c == null ? (StackContainers.CanCreate(sp, n) ? "нет, будет создан" : "нет") : c.State;
                            sb.Append("      ").Append(n).Append(": ").Append(state).Append("\r\n");
                            if (c == null)
                            {
                                if (StackContainers.CanCreate(sp, n) && !create.Contains(n))
                                    create.Add(n);
                            }
                            else if (!c.IsRunning && !start.Contains(n))
                                start.Add(n);
                            if (s.Scope == McpServerScope.Project && c != null && c.IsRunning && !c.IsShared && !stop.Contains(n))
                                stop.Add(n);
                        }
                    }
                }
                sb.Append("  «Запустить» (если серверы недоступны): ")
                  .Append(start.Count > 0 ? "docker start " + String.Join(" ", start.ToArray()) : "нечего запускать").Append("\r\n");
                if (create.Count > 0)
                    sb.Append("  Будут созданы (docker run / docker compose up): ").Append(String.Join(", ", create.ToArray())).Append("\r\n");
                sb.Append("  «Остановить»: ")
                  .Append(stop.Count > 0 ? "docker stop " + String.Join(" ", stop.ToArray()) : "нечего останавливать").Append("\r\n");
            }
            return sb.ToString();
        }

        private static string JoinInts(List<int> list)
        {
            List<string> s = new List<string>();
            foreach (int i in list) s.Add(i.ToString());
            return s.Count > 0 ? String.Join(",", s.ToArray()) : "-";
        }
    }
}

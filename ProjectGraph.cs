using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace RevPacker
{
    /// <summary>
    /// 從 csproj 往上找出它所屬的 .sln，給「開啟方案」用。
    /// 一個 repo 底下同時擺十幾個 .sln 很常見，光取「最近的那個」會開錯，
    /// 所以優先挑內容真的有引用這個 csproj 的；都對不上才退而求其次取最近的。
    /// </summary>
    internal static class SolutionFinder
    {
        public static string FindFor(string csprojPath, string repoRoot)
        {
            if (string.IsNullOrEmpty(csprojPath)) return null;

            DirectoryInfo dir;
            try { dir = new DirectoryInfo(Path.GetDirectoryName(csprojPath)); }
            catch { return null; }

            string csprojName = Path.GetFileName(csprojPath);
            string root = (repoRoot ?? "").TrimEnd('\\');
            string fallback = null;

            while (dir != null)
            {
                string[] slns;
                try { slns = Directory.GetFiles(dir.FullName, "*.sln"); }
                catch { slns = new string[0]; }

                foreach (string sln in slns)
                {
                    if (References(sln, csprojName)) return sln;
                    if (fallback == null) fallback = sln;
                }

                // 走到 repo 根就停，別爬到 repo 外面去翻別人的方案
                if (string.Equals(dir.FullName.TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase)) break;
                dir = dir.Parent;
            }
            return fallback;
        }

        private static bool References(string slnPath, string csprojFileName)
        {
            try
            {
                // .sln 的專案路徑以本機編碼(cp950)存放，用本機編碼讀就足夠比對檔名
                return File.ReadAllText(slnPath, AnsiEncoding.Current)
                           .IndexOf(csprojFileName, StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }
    }

    /// <summary>一個 .csproj。</summary>
    internal class ProjectInfo
    {
        public string Name;          // csproj 檔名（不含副檔名）
        public string AssemblyName;  // 產出的 DLL 名（無 .dll）
        public string CsprojPath;
        public string Dir;           // 專案目錄絕對路徑
        public readonly List<string> DirectRefs = new List<string>();   // 直接 ProjectReference 的專案名
        public HashSet<string> CompileItems;                            // 專案內 <Compile Include>
        public bool IsExecutable;                                       // OutputType = Exe / WinExe
        public bool HasWebConfig;                                       // 目錄下有 Web.config

        /// <summary>
        /// 是不是「可以上機的站台」。純類別庫不算 ——
        /// 它們的 DLL 是靠相依關係塞進各站台的 bin，本身沒有部署目標。
        /// </summary>
        public bool IsSite { get { return IsExecutable || HasWebConfig; } }
    }

    /// <summary>
    /// 掃描整個 repo 的 .csproj，建立「誰引用誰」的相依圖。
    /// 相依關係一律從 csproj 解析，不寫死 —— 網站專案彼此互相參考的情況比想像中多，寫死很容易漏站。
    /// </summary>
    internal class ProjectGraph
    {
        private static readonly HashSet<string> SkipDirNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".hg", ".git", ".vs", "node_modules", "packages", "bin", "obj", "temp_img", "temp_sql"
        };

        private readonly string _repo;
        private readonly Dictionary<string, ProjectInfo> _byName =
            new Dictionary<string, ProjectInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<ProjectInfo>> _byDir =
            new Dictionary<string, List<ProjectInfo>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, HashSet<string>> _dependents =
            new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        private string[] _dirsByDepth; // 由深到淺，用來找「最深層的專案目錄」

        public ProjectGraph(string repo)
        {
            _repo = repo.TrimEnd('\\');
            Scan();
            BuildDependents();
        }

        public string RepoRoot { get { return _repo; } }

        public IEnumerable<ProjectInfo> Projects { get { return _byName.Values; } }

        public ProjectInfo Find(string name)
        {
            ProjectInfo p;
            return _byName.TryGetValue(name, out p) ? p : null;
        }

        /// <summary>
        /// 手動遞迴而不是 SearchOption.AllDirectories —— 後者遇到沒權限的目錄會整個炸掉，
        /// 而且會硬走進 node_modules / packages 這種上萬個檔案的目錄。
        /// </summary>
        private IEnumerable<string> EnumerateCsproj()
        {
            var stack = new Stack<string>();
            stack.Push(_repo);

            while (stack.Count > 0)
            {
                string dir = stack.Pop();

                string[] files;
                try { files = Directory.GetFiles(dir, "*.csproj"); }
                catch { continue; }
                foreach (string f in files) yield return f;

                string[] subs;
                try { subs = Directory.GetDirectories(dir); }
                catch { continue; }
                foreach (string sub in subs)
                {
                    string name = Path.GetFileName(sub).ToLowerInvariant();
                    if (SkipDirNames.Contains(name)) continue;
                    stack.Push(sub);
                }
            }
        }

        private void Scan()
        {
            foreach (string path in EnumerateCsproj())
            {
                ProjectInfo info;
                try { info = Parse(path); }
                catch { continue; }   // 壞掉的 csproj 直接跳過，不要害整個工具掛掉

                _byName[info.Name] = info;

                List<ProjectInfo> list;
                if (!_byDir.TryGetValue(info.Dir, out list))
                {
                    list = new List<ProjectInfo>();
                    _byDir[info.Dir] = list;
                }
                list.Add(info);
            }

            _dirsByDepth = _byDir.Keys.OrderByDescending(d => d.Length).ToArray();
        }

        private static ProjectInfo Parse(string csprojPath)
        {
            var doc = XDocument.Load(csprojPath);
            var info = new ProjectInfo
            {
                Name = Path.GetFileNameWithoutExtension(csprojPath),
                CsprojPath = csprojPath,
                Dir = Path.GetDirectoryName(csprojPath).TrimEnd('\\'),
                CompileItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            };

            // 舊式 csproj 有 xmlns，新式沒有 —— 一律用 LocalName 比對
            var elements = doc.Descendants().ToList();

            var asm = elements.FirstOrDefault(e => e.Name.LocalName == "AssemblyName");
            info.AssemblyName = asm != null && !string.IsNullOrWhiteSpace(asm.Value)
                ? asm.Value.Trim()
                : info.Name;

            var outType = elements.FirstOrDefault(e => e.Name.LocalName == "OutputType");
            info.IsExecutable = outType != null &&
                                outType.Value.Trim().IndexOf("exe", StringComparison.OrdinalIgnoreCase) >= 0;
            info.HasWebConfig = File.Exists(Path.Combine(info.Dir, "Web.config"));

            foreach (var e in elements)
            {
                if (e.Name.LocalName == "ProjectReference")
                {
                    var inc = e.Attribute("Include");
                    if (inc == null) continue;
                    string refName = Path.GetFileNameWithoutExtension(inc.Value.Replace('/', '\\'));
                    if (!info.DirectRefs.Contains(refName)) info.DirectRefs.Add(refName);
                }
                else if (e.Name.LocalName == "Compile" || e.Name.LocalName == "EntityDeploy")
                {
                    var inc = e.Attribute("Include");
                    if (inc == null) continue;
                    info.CompileItems.Add(inc.Value.Replace('/', '\\').Trim());
                }
            }
            return info;
        }

        /// <summary>反向展開：專案名 → 所有（遞迴）引用它的專案名。</summary>
        private void BuildDependents()
        {
            var direct = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in _byName.Values)
            {
                foreach (string r in p.DirectRefs)
                {
                    HashSet<string> set;
                    if (!direct.TryGetValue(r, out set))
                    {
                        set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        direct[r] = set;
                    }
                    set.Add(p.Name);
                }
            }

            foreach (var name in _byName.Keys)
            {
                var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var queue = new Queue<string>();
                queue.Enqueue(name);
                while (queue.Count > 0)
                {
                    string cur = queue.Dequeue();
                    EnqueueDependents(direct, cur, all, queue);
                }
                all.Remove(name);
                _dependents[name] = all;
            }
        }

        private static void EnqueueDependents(Dictionary<string, HashSet<string>> direct, string cur,
                                              HashSet<string> all, Queue<string> queue)
        {
            HashSet<string> ups;
            if (!direct.TryGetValue(cur, out ups)) return;
            foreach (string up in ups)
            {
                if (all.Add(up)) queue.Enqueue(up);
            }
        }

        /// <summary>projectName 及所有遞迴引用它的專案。</summary>
        public IEnumerable<string> SelfAndDependents(string projectName)
        {
            yield return projectName;
            HashSet<string> set;
            if (_dependents.TryGetValue(projectName, out set))
            {
                foreach (string s in set) yield return s;
            }
        }

        /// <summary>site 是否（遞迴）引用 target。</summary>
        public bool DependsOn(string siteProject, string target)
        {
            if (string.Equals(siteProject, target, StringComparison.OrdinalIgnoreCase)) return true;
            HashSet<string> set;
            return _dependents.TryGetValue(target, out set) && set.Contains(siteProject);
        }

        /// <summary>
        /// 依 repo 相對路徑找出所屬專案目錄。取最深層匹配 —— 專案資料夾底下
        /// 再放一個測試專案的巢狀 csproj 很常見，取最淺層會歸錯站台。
        /// 找不到回傳 null。
        /// </summary>
        public string FindProjectDir(string repoRelativePath)
        {
            string full = Path.Combine(_repo, repoRelativePath);
            foreach (string dir in _dirsByDepth)
            {
                if (full.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) return dir;
            }
            return null;
        }

        public List<ProjectInfo> ProjectsInDir(string dir)
        {
            List<ProjectInfo> list;
            return _byDir.TryGetValue(dir, out list) ? list : new List<ProjectInfo>();
        }

        /// <summary>
        /// 一個目錄下可能有兩個 csproj（同一個資料夾同時放了主專案和附屬專案的情況），
        /// 用 &lt;Compile Include&gt; 判斷這個檔到底屬於哪一個；判斷不出來就全都算。
        /// </summary>
        public List<ProjectInfo> OwningProjects(string dir, string repoRelativePath)
        {
            var candidates = ProjectsInDir(dir);
            if (candidates.Count <= 1) return candidates;

            string full = Path.Combine(_repo, repoRelativePath);
            string rel = full.Substring(dir.Length).TrimStart('\\');

            var matched = candidates.Where(p => p.CompileItems.Contains(rel)).ToList();
            return matched.Count > 0 ? matched : candidates;
        }
    }
}

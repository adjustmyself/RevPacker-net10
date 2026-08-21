using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RevPacker
{
    /// <summary>一個候選站台（= 一個含 csproj、且可上機的目錄）。</summary>
    internal class SiteCandidate
    {
        public string Name;
        public string Dir;
        public readonly List<string> ProjectNames = new List<string>();
        public bool HasOwnChanges;
        public bool IsWebSite;
        public int FileCount;
        public bool Selected;
        public readonly List<string> TriggeredBy = new List<string>();

        public override string ToString()
        {
            string s = Name;
            if (FileCount > 0) s += "　靜態檔 " + FileCount;
            if (!HasOwnChanges) s += "　（牽連）";
            if (Unbuilt) s += "　⚠未建置";
            return s;
        }

        /// <summary>站台 bin 找不到需要的 DLL，通常代表這台從沒在本機 build 過。</summary>
        public bool Unbuilt;
    }

    /// <summary>加上「屬於哪個受影響專案」的 key，方便回頭查該專案的原始碼時間。</summary>
    internal class DllPlan : DllPlanItem
    {
        public string AssemblyKey;
    }

    /// <summary>
    /// 一次打包作業的分析結果。與介面無關，Console 或 WinForms 都可以驅動。
    /// </summary>
    internal class PackSession
    {
        public string Repo;
        public int RevA, RevB;

        public List<HgChangeset> Changesets = new List<HgChangeset>();
        public List<ClassifiedFile> Files = new List<ClassifiedFile>();
        public List<ClassifiedFile> Deployables = new List<ClassifiedFile>();
        public List<SiteCandidate> Candidates = new List<SiteCandidate>();

        /// <summary>受影響專案名 → 該專案本次異動的原始碼完整路徑。</summary>
        public Dictionary<string, List<string>> Affected =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        private ProjectGraph _graph;

        public string RepoName { get { return Path.GetFileName(Repo.TrimEnd('\\')); } }

        public string RevLabel
        {
            get { return RevA == RevB ? "r" + RevA : "r" + RevA + " ~ r" + RevB; }
        }

        public string RevFolderLabel
        {
            get { return RevA == RevB ? "r" + RevA : "r" + RevA + "-" + RevB; }
        }

        // ------------------------------------------------------------------

        /// <summary>把 "234" 或 "230:234" 解析成起迄版控號。</summary>
        public static void ParseRevSpec(string spec, out int revA, out int revB)
        {
            if (string.IsNullOrWhiteSpace(spec)) throw new Exception("請輸入版控號");

            string[] parts = spec.Trim().Split(new[] { ':', '-', '~' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1)
            {
                revA = revB = ParseRev(parts[0]);
            }
            else if (parts.Length == 2)
            {
                revA = ParseRev(parts[0]);
                revB = ParseRev(parts[1]);
                if (revA > revB) { int t = revA; revA = revB; revB = t; }
            }
            else
            {
                throw new Exception("版控號格式錯誤：" + spec + "（例：234 或 230:234）");
            }
        }

        private static int ParseRev(string s)
        {
            int v;
            if (!int.TryParse(s.Trim(), out v) || v < 0)
                throw new Exception("版控號必須是非負整數：" + s);
            return v;
        }

        public static PackSession Analyze(string repo, string hgExe, int revA, int revB)
        {
            if (!File.Exists(hgExe))
                throw new Exception("找不到 hg.exe：" + hgExe);
            if (!Directory.Exists(Path.Combine(repo, ".hg")))
                throw new Exception("這不是 Mercurial repo（找不到 .hg 目錄）：" + repo);

            var s = new PackSession { Repo = repo.TrimEnd('\\'), RevA = revA, RevB = revB };
            var hg = new HgClient(hgExe, s.Repo);

            s.Changesets = hg.Log(revA, revB);
            if (s.Changesets.Count == 0)
                throw new Exception("版控區間 " + s.RevLabel + " 內沒有任何 changeset");

            var changes = hg.Status(revA, revB);

            s._graph = new ProjectGraph(s.Repo);
            var siteNamer = BuildSiteNamer(s._graph);

            s.Files = changes.Select(c => FileClassifier.Classify(c, s._graph, siteNamer)).ToList();
            s.Deployables = s.Files.Where(f => f.Kind == FileKind.Deployable).ToList();

            foreach (var f in s.Files.Where(f => f.Kind == FileKind.Compiled))
            {
                foreach (var p in s._graph.OwningProjects(f.ProjectDir, f.Change.RepoPath))
                {
                    List<string> list;
                    if (!s.Affected.TryGetValue(p.Name, out list))
                        s.Affected[p.Name] = list = new List<string>();
                    list.Add(Path.Combine(s.Repo, f.Change.RepoPath));
                }
            }

            s.Candidates = s.BuildCandidates(siteNamer);
            s.MarkUnbuiltSites();
            return s;
        }

        /// <summary>
        /// bin 裡找不到需要的 DLL = 這個站台從沒在本機 build 過，預設不勾。
        /// 不這樣做的話，每次都要手動取消那幾台沒建置的，很煩。
        /// </summary>
        private void MarkUnbuiltSites()
        {
            foreach (var c in Candidates)
            {
                c.Unbuilt = IsUnbuilt(c);
                if (c.Unbuilt) c.Selected = false;
            }
        }

        /// <summary>
        /// 重新判斷「未建置」—— 使用者在 VS build 完之後按「重新檢查」會走這裡。
        /// 只更新旗標、不動勾選：這時候的勾選是使用者自己決定的，不該被蓋掉。
        /// </summary>
        public void RefreshUnbuilt()
        {
            foreach (var c in Candidates) c.Unbuilt = IsUnbuilt(c);
        }

        private bool IsUnbuilt(SiteCandidate c)
        {
            foreach (string target in Affected.Keys)
            {
                if (!c.ProjectNames.Any(pn => _graph.DependsOn(pn, target))) continue;

                var proj = _graph.Find(target);
                if (proj == null) continue;
                if (Packager.ResolveDll(c.Dir, proj.AssemblyName) == null) return true;
            }
            return false;
        }

        public int UnbuiltCount { get { return Candidates.Count(c => c.Unbuilt); } }

        /// <summary>受影響專案名 → 它的 .csproj 路徑，給「開啟方案」往上找 .sln 用。</summary>
        public string FindCsproj(string projectName)
        {
            var p = _graph.Find(projectName);
            return p != null ? p.CsprojPath : null;
        }

        // ------------------------------------------------------------------

        private static Func<string, string> BuildSiteNamer(ProjectGraph graph)
        {
            var dirs = graph.Projects.Select(p => p.Dir)
                           .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var leafCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string d in dirs)
            {
                string n = Path.GetFileName(d);
                leafCount[n] = leafCount.ContainsKey(n) ? leafCount[n] + 1 : 1;
            }

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string d in dirs)
            {
                string n = Path.GetFileName(d);
                if (leafCount[n] > 1)
                {
                    // 撞名（例如兩個 test 目錄）就前面加一層目錄名
                    string parent = Path.GetFileName(Path.GetDirectoryName(d));
                    n = parent + "_" + n;
                }
                map[d] = n;
            }

            return dir =>
            {
                string v;
                return map.TryGetValue(dir, out v) ? v : Path.GetFileName(dir);
            };
        }

        private List<SiteCandidate> BuildCandidates(Func<string, string> siteNamer)
        {
            var byDir = new Dictionary<string, SiteCandidate>(StringComparer.OrdinalIgnoreCase);

            foreach (var kv in Affected)
            {
                foreach (string projName in _graph.SelfAndDependents(kv.Key))
                {
                    var p = _graph.Find(projName);
                    if (p == null || !p.IsSite) continue;   // 純類別庫不是上機目標

                    SiteCandidate c;
                    if (!byDir.TryGetValue(p.Dir, out c))
                        byDir[p.Dir] = c = new SiteCandidate { Dir = p.Dir, Name = siteNamer(p.Dir) };

                    if (!c.ProjectNames.Contains(p.Name)) c.ProjectNames.Add(p.Name);
                    if (!c.TriggeredBy.Contains(kv.Key)) c.TriggeredBy.Add(kv.Key);
                }
            }

            // 只有靜態檔異動的站台也列出來（不勾也會複製靜態檔，列出來讓人心裡有底）
            foreach (var f in Deployables.Where(f => f.SiteName != null))
            {
                if (byDir.Values.Any(c => string.Equals(c.Name, f.SiteName, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!byDir.ContainsKey(f.ProjectDir))
                    byDir[f.ProjectDir] = new SiteCandidate { Dir = f.ProjectDir, Name = f.SiteName };
            }

            foreach (var c in byDir.Values)
            {
                c.FileCount = Deployables.Count(f => string.Equals(f.SiteName, c.Name,
                                                        StringComparison.OrdinalIgnoreCase));
                c.HasOwnChanges = c.FileCount > 0 || c.ProjectNames.Any(n => Affected.ContainsKey(n));

                // 有 Web.config 的是網站，沒有的是主控台排程程式
                c.IsWebSite = c.ProjectNames.Select(n => _graph.Find(n))
                                            .Any(p => p != null && p.HasWebConfig);

                // 本身有異動的一定勾；純被牽連的排程程式預設不勾（這類通常另外更新）
                c.Selected = c.HasOwnChanges || c.IsWebSite;
            }

            return byDir.Values
                        .OrderByDescending(c => c.HasOwnChanges)
                        .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                        .ToList();
        }

        // ------------------------------------------------------------------

        /// <summary>依目前勾選狀態算出要帶哪些 DLL，並填好新鮮度資訊。</summary>
        public List<DllPlan> BuildDllPlan()
        {
            var list = new List<DllPlan>();

            foreach (var site in Candidates.Where(c => c.Selected))
            {
                foreach (string target in Affected.Keys)
                {
                    if (!site.ProjectNames.Any(pn => _graph.DependsOn(pn, target))) continue;

                    var proj = _graph.Find(target);
                    if (proj == null) continue;

                    var item = new DllPlan
                    {
                        SiteName = site.Name,
                        SiteDir = site.Dir,
                        AssemblyName = proj.AssemblyName,
                        AssemblyKey = target,
                        SourcePath = Packager.ResolveDll(site.Dir, proj.AssemblyName)
                    };
                    Packager.FillFreshness(Repo, item, Affected[target]);
                    list.Add(item);
                }
            }

            return list.OrderBy(d => d.SiteName, StringComparer.OrdinalIgnoreCase)
                       .ThenBy(d => d.AssemblyName, StringComparer.OrdinalIgnoreCase)
                       .ToList();
        }

        /// <summary>執行複製並寫報告。</summary>
        public PackResult Pack(string outDir, bool includePdb, List<DllPlan> dlls)
        {
            var packager = new Packager(Repo, outDir, includePdb);
            var result = packager.Execute(Deployables, dlls, null);

            result.ReportPath = packager.WriteReport(new ReportData
            {
                RevLabel = RevLabel,
                Changesets = Changesets,
                All = Files,
                Deployables = Deployables,
                Dlls = dlls.Cast<DllPlanItem>().ToList()
            });
            return result;
        }
    }
}

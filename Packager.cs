using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RevPacker
{
    /// <summary>一顆要帶上機的 DLL。</summary>
    internal class DllPlanItem
    {
        public string SiteName;
        public string SiteDir;
        public string AssemblyName;
        public string SourcePath;         // 找不到時為 null
        public DateTime BuildTime;
        public DateTime NewestSourceTime; // 本次異動原始碼中最新的一個
        public string NewestSourceFile;

        public bool Missing { get { return SourcePath == null; } }
        public bool Stale { get { return SourcePath != null && BuildTime < NewestSourceTime; } }
    }

    internal class PackResult
    {
        public int CopiedFiles;
        public int CopiedDlls;
        public string ReportPath;
    }

    internal class Packager
    {
        private readonly string _repo;
        private readonly string _outDir;
        private readonly bool _includePdb;

        public Packager(string repo, string outDir, bool includePdb)
        {
            _repo = repo.TrimEnd('\\');
            _outDir = outDir.TrimEnd('\\');
            _includePdb = includePdb;
        }

        /// <summary>
        /// 找出站台 bin 底下的 DLL。Web 專案輸出在 bin\，主控台專案在 bin\Debug\ 或 bin\Release\，
        /// 所以先看 bin\ 再往下遞迴找最新的一顆。
        /// </summary>
        public static string ResolveDll(string siteDir, string assemblyName)
        {
            string binDir = Path.Combine(siteDir, "bin");
            if (!Directory.Exists(binDir)) return null;

            string direct = Path.Combine(binDir, assemblyName + ".dll");
            if (File.Exists(direct)) return direct;

            string[] found;
            try { found = Directory.GetFiles(binDir, assemblyName + ".dll", SearchOption.AllDirectories); }
            catch { return null; }

            return found.Length == 0
                ? null
                : found.OrderByDescending(f => File.GetLastWriteTimeUtc(f)).First();
        }

        /// <summary>
        /// DLL 新鮮度檢查：比對 DLL 檔案時間與「本次異動原始碼的檔案時間」。
        /// 用檔案時間而不是 commit 時間 —— 開發者常常是先 build 再 commit，
        /// 拿 commit 時間比會誤判成過舊。
        /// </summary>
        public static void FillFreshness(string repoRoot, DllPlanItem item,
                                         IEnumerable<string> changedSourceFullPaths)
        {
            if (item.SourcePath != null)
                item.BuildTime = File.GetLastWriteTime(item.SourcePath);

            foreach (string src in changedSourceFullPaths)
            {
                if (!File.Exists(src)) continue;
                DateTime t = File.GetLastWriteTime(src);
                if (t > item.NewestSourceTime)
                {
                    item.NewestSourceTime = t;
                    item.NewestSourceFile = src.Length > repoRoot.Length
                        ? src.Substring(repoRoot.Length).TrimStart('\\')
                        : src;
                }
            }
        }

        public PackResult Execute(
            IEnumerable<ClassifiedFile> deployables,
            IEnumerable<DllPlanItem> dlls,
            Action<string> log)
        {
            var result = new PackResult();

            // 先把整份複製計畫排好
            var files = new List<CopyItem>();
            foreach (var cf in deployables)
            {
                files.Add(new CopyItem
                {
                    Source = Path.Combine(_repo, cf.Change.RepoPath),
                    Target = Path.Combine(_outDir, cf.SiteName, cf.SiteRelative),
                    Label = cf.SiteName + "\\" + cf.SiteRelative
                });
            }

            var dllItems = new List<CopyItem>();
            foreach (var d in dlls)
            {
                if (d.Missing) continue;
                dllItems.Add(new CopyItem
                {
                    Source = d.SourcePath,
                    Target = Path.Combine(_outDir, d.SiteName, "bin", d.AssemblyName + ".dll"),
                    Label = d.SiteName + "\\bin\\" + d.AssemblyName + ".dll"
                });
            }

            // 全部驗過才開始複製 —— 否則失敗時會留下打包到一半的資料夾，
            // 上機的人分不出哪些檔案是齊的。
            Validate(files.Concat(dllItems).ToList());

            Directory.CreateDirectory(_outDir);

            foreach (var item in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(item.Target));
                File.Copy(item.Source, item.Target, true);
                result.CopiedFiles++;
                if (log != null) log("  + " + item.Label);
            }

            foreach (var item in dllItems)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(item.Target));
                File.Copy(item.Source, item.Target, true);
                result.CopiedDlls++;
                if (log != null) log("  + " + item.Label);

                if (_includePdb)
                {
                    string pdb = Path.ChangeExtension(item.Source, ".pdb");
                    if (File.Exists(pdb))
                        File.Copy(pdb, Path.ChangeExtension(item.Target, ".pdb"), true);
                }
            }

            return result;
        }

        private class CopyItem
        {
            public string Source;
            public string Target;
            public string Label;
        }

        // ------------------------------------------------------------------
        // 清空輸出資料夾
        // ------------------------------------------------------------------

        /// <summary>
        /// 檢查這個資料夾能不能安全清空。可以就回傳 null，不行就回傳理由。
        /// 「清空」是不可逆的，所以寧可擋錯也不要刪錯 —— 使用者只要在輸出欄位
        /// 隨手貼上一個站台根目錄或工作目錄，按下去就是災難。
        /// </summary>
        public static string ValidateClearTarget(string dir, string repoRoot)
        {
            string full;
            try { full = Path.GetFullPath(dir).TrimEnd('\\'); }
            catch { return "路徑無效：" + dir; }

            string root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) &&
                string.Equals(full + "\\", root, StringComparison.OrdinalIgnoreCase))
                return "這是磁碟根目錄，不允許清空：" + full;

            if (full.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).Length < 3)
                return "路徑層數太少，為安全起見不允許清空：" + full;

            // 版控工作目錄，以及和它重疊的任何路徑
            if (!string.IsNullOrEmpty(repoRoot))
            {
                string r = Path.GetFullPath(repoRoot).TrimEnd('\\');
                if (IsSameOrUnder(full, r) || IsSameOrUnder(r, full))
                    return "這個路徑和版控工作目錄重疊，不允許清空：" + full;
            }
            if (Directory.Exists(Path.Combine(full, ".hg")) || Directory.Exists(Path.Combine(full, ".git")))
                return "這是版控工作目錄，不允許清空：" + full;

            // 系統與使用者的重要資料夾，本身或它的上層都不能清
            var guarded = new[]
            {
                Environment.SpecialFolder.Windows,
                Environment.SpecialFolder.System,
                Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolder.DesktopDirectory,
                Environment.SpecialFolder.MyDocuments
            };
            foreach (var sf in guarded)
            {
                string s;
                try { s = Environment.GetFolderPath(sf); }
                catch { continue; }
                if (string.IsNullOrEmpty(s)) continue;

                // s 就是 full、或 s 在 full 底下（代表 full 是它的上層）
                if (IsSameOrUnder(s.TrimEnd('\\'), full))
                    return "這是系統或使用者的重要資料夾，不允許清空：" + full;
            }

            return null;
        }

        private static bool IsSameOrUnder(string child, string parent)
        {
            if (string.IsNullOrEmpty(child) || string.IsNullOrEmpty(parent)) return false;
            if (string.Equals(child, parent, StringComparison.OrdinalIgnoreCase)) return true;
            return child.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>清掉資料夾內容，資料夾本身保留。</summary>
        public static void ClearDirectory(string dir)
        {
            if (!Directory.Exists(dir)) return;

            // 唯讀屬性會讓刪除失敗，先全部拿掉
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            }
            foreach (string f in Directory.GetFiles(dir)) File.Delete(f);
            foreach (string d in Directory.GetDirectories(dir)) Directory.Delete(d, true);
        }

        public static int CountFiles(string dir)
        {
            try { return Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length; }
            catch { return 0; }
        }

        /// <summary>Windows 的完整路徑上限。</summary>
        private const int MaxPath = 259;

        private void Validate(List<CopyItem> items)
        {
            var missing = items.Where(i => !File.Exists(i.Source)).ToList();
            if (missing.Count > 0)
            {
                var sb = new StringBuilder();
                sb.AppendLine("以下來源檔在工作目錄裡找不到，沒有東西可以複製：");
                foreach (var m in missing.Take(10))
                    sb.AppendLine("  - " + m.Source.Replace(_repo + "\\", ""));
                if (missing.Count > 10) sb.AppendLine("  …共 " + missing.Count + " 個");
                sb.AppendLine();
                sb.Append("工作目錄可能不在這個版本，請先 hg update 到對應版本再打包。");
                throw new Exception(sb.ToString());
            }

            var tooLong = items.Where(i => i.Target.Length > MaxPath).ToList();
            if (tooLong.Count > 0)
            {
                int longest = tooLong.Max(i => i.Target.Length);
                var sb = new StringBuilder();
                sb.AppendLine("輸出路徑超過 Windows 的 " + (MaxPath + 1) + " 字元上限，共 " +
                              tooLong.Count + " 個檔案（最長 " + longest + " 字元）：");
                foreach (var t in tooLong.Take(5)) sb.AppendLine("  - " + t.Label);
                if (tooLong.Count > 5) sb.AppendLine("  …");
                sb.AppendLine();
                sb.AppendLine("目前輸出位置：" + _outDir);
                sb.Append("請把輸出位置改到路徑較短的資料夾（例如 D:\\out），至少要再短 " +
                          (longest - MaxPath) + " 個字元。");
                throw new Exception(sb.ToString());
            }
        }

        public string WriteReport(ReportData data)
        {
            var sb = new StringBuilder();
            const string bar = "============================================================";
            const string thin = "------------------------------------------------------------";

            sb.AppendLine(bar);
            sb.AppendLine(" RevPacker 打包報告");
            sb.AppendLine(bar);
            sb.AppendLine(" Repo     ：" + _repo);
            sb.AppendLine(" 版控區間 ：" + data.RevLabel + "（共 " + data.Changesets.Count + " 個 changeset）");
            sb.AppendLine(" 產生時間 ：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine(" 輸出位置 ：" + _outDir);
            sb.AppendLine();

            // ---- 置頂警告區 ----
            var configs = data.All.Where(f => f.Kind == FileKind.Config).ToList();
            var removed = data.All.Where(f => f.Kind == FileKind.Removed).ToList();
            var sqls = data.All.Where(f => f.Kind == FileKind.SqlScript).ToList();
            var missingDlls = data.Dlls.Where(d => d.Missing).ToList();
            var staleDlls = data.Dlls.Where(d => d.Stale).ToList();
            var unknown = data.All.Where(f => f.UnknownExtension).ToList();

            int warnCount = configs.Count + removed.Count + sqls.Count + missingDlls.Count + staleDlls.Count;

            sb.AppendLine(thin);
            sb.AppendLine(" ⚠ 需人工處理（共 " + warnCount + " 項）");
            sb.AppendLine(thin);
            if (warnCount == 0)
            {
                sb.AppendLine("   無。");
            }
            else
            {
                if (configs.Count > 0)
                {
                    sb.AppendLine("【設定檔】以下 config 有異動，請手動比對後上機，切勿直接覆蓋：");
                    foreach (var f in configs) sb.AppendLine("   - " + Label(f));
                    sb.AppendLine();
                }
                if (removed.Count > 0)
                {
                    sb.AppendLine("【刪除檔】以下檔案已從版控刪除，上機後請至站台手動刪除：");
                    foreach (var f in removed) sb.AppendLine("   - " + Label(f));
                    sb.AppendLine();
                }
                if (sqls.Count > 0)
                {
                    sb.AppendLine("【SQL】以下腳本需先在資料庫執行：");
                    foreach (var f in sqls) sb.AppendLine("   - " + f.Change.RepoPath);
                    sb.AppendLine();
                }
                if (staleDlls.Count > 0)
                {
                    sb.AppendLine("【DLL 過舊】（已用 --force 略過檢查）：");
                    foreach (var d in staleDlls)
                        sb.AppendLine("   - " + d.SiteName + "\\bin\\" + d.AssemblyName + ".dll 建置於 " +
                                      d.BuildTime.ToString("MM/dd HH:mm") + "，原始碼 " +
                                      d.NewestSourceTime.ToString("MM/dd HH:mm"));
                    sb.AppendLine();
                }
                if (missingDlls.Count > 0)
                {
                    sb.AppendLine("【DLL 缺檔】以下 DLL 在站台 bin 找不到，未納入：");
                    foreach (var d in missingDlls)
                        sb.AppendLine("   - " + d.SiteName + "\\bin\\" + d.AssemblyName + ".dll");
                    sb.AppendLine();
                }
            }
            sb.AppendLine();

            // ---- 打包內容 ----
            sb.AppendLine(thin);
            sb.AppendLine(" 打包內容");
            sb.AppendLine(thin);

            var siteNames = data.Deployables.Select(f => f.SiteName)
                                .Concat(data.Dlls.Where(d => !d.Missing).Select(d => d.SiteName))
                                .Distinct().OrderBy(s => s, StringComparer.OrdinalIgnoreCase);

            foreach (string site in siteNames)
            {
                var files = data.Deployables.Where(f => f.SiteName == site)
                                .OrderBy(f => f.SiteRelative, StringComparer.OrdinalIgnoreCase).ToList();
                var sdlls = data.Dlls.Where(d => d.SiteName == site && !d.Missing)
                                .OrderBy(d => d.AssemblyName, StringComparer.OrdinalIgnoreCase).ToList();

                sb.AppendLine();
                sb.AppendLine("● " + site + "　（靜態檔 " + files.Count + " 個，DLL " + sdlls.Count + " 個）");
                foreach (var d in sdlls)
                    sb.AppendLine("   [DLL] bin\\" + d.AssemblyName + ".dll　建置於 " +
                                  d.BuildTime.ToString("yyyy-MM-dd HH:mm"));
                foreach (var f in files)
                    sb.AppendLine("   [檔 ] " + f.SiteRelative + (f.UnknownExtension ? "　← 未知副檔名，請確認" : ""));
            }
            sb.AppendLine();

            // ---- 已排除 ----
            var excluded = data.All.Where(f => f.Kind == FileKind.ProjectFile ||
                                               f.Kind == FileKind.NonSite ||
                                               f.Kind == FileKind.Config ||
                                               f.Kind == FileKind.RuntimeData ||
                                               f.Kind == FileKind.SqlScript)
                                   .OrderBy(f => f.Change.RepoPath, StringComparer.OrdinalIgnoreCase).ToList();
            var compiled = data.All.Where(f => f.Kind == FileKind.Compiled)
                                   .OrderBy(f => f.Change.RepoPath, StringComparer.OrdinalIgnoreCase).ToList();

            sb.AppendLine(thin);
            sb.AppendLine(" 未直接複製的檔案");
            sb.AppendLine(thin);
            if (compiled.Count > 0)
            {
                sb.AppendLine("【原始碼】已改以 DLL 形式納入：");
                foreach (var f in compiled) sb.AppendLine("   - " + f.Change.RepoPath);
                sb.AppendLine();
            }
            if (excluded.Count > 0)
            {
                sb.AppendLine("【排除】");
                foreach (var f in excluded)
                    sb.AppendLine("   - " + f.Change.RepoPath + "　（" + f.Reason + "）");
                sb.AppendLine();
            }
            if (compiled.Count == 0 && excluded.Count == 0) sb.AppendLine("   無。");
            sb.AppendLine();

            // ---- changeset ----
            sb.AppendLine(thin);
            sb.AppendLine(" 涵蓋的 changeset");
            sb.AppendLine(thin);
            foreach (var c in data.Changesets)
            {
                sb.AppendLine("   r" + c.Rev + "　" + c.Node + "　" +
                              c.Date.ToString("yyyy-MM-dd HH:mm") + "　" + c.Author + "　" + c.Desc);
            }

            string path = Path.Combine(_outDir, "_打包報告.txt");
            Directory.CreateDirectory(_outDir);
            // 中文報告一律 UTF-8 with BOM，否則在 Big5 環境用記事本開會亂碼
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            return path;
        }

        private static string Label(ClassifiedFile f)
        {
            return f.SiteName != null
                ? f.SiteName + "\\" + f.SiteRelative
                : f.Change.RepoPath;
        }
    }

    internal class ReportData
    {
        public string RevLabel;
        public List<HgChangeset> Changesets = new List<HgChangeset>();
        public List<ClassifiedFile> All = new List<ClassifiedFile>();
        public List<ClassifiedFile> Deployables = new List<ClassifiedFile>();
        public List<DllPlanItem> Dlls = new List<DllPlanItem>();
    }
}

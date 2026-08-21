using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RevPacker
{
    /// <summary>一個記住的專案，連帶它自己的操作習慣。</summary>
    internal class ProjectEntry
    {
        public string Name;
        public string RepoPath;
        public string LastRev = "";
        public string OutRoot;                 // 輸出的「上層」資料夾，實際輸出會再接 <日期>_r<區間>
        public bool IncludePdb;
        public bool SkipDllCheck;

        /// <summary>上次打勾的站台。</summary>
        public List<string> CheckedSites = new List<string>();

        /// <summary>上次出現過的所有候選站台 —— 用來分辨「使用者刻意不勾」和「這次才新出現」。</summary>
        public List<string> KnownSites = new List<string>();

        public override string ToString() { return Name; }
    }

    /// <summary>
    /// 存在 %APPDATA%\RevPacker\settings.ini，重建 bin 也不會弄丟。
    /// 格式是分區 INI：全域設定在最上面，每個專案一段 [project]。
    /// </summary>
    internal class Settings
    {
        private const string DefaultHgExe = @"C:\Program Files\TortoiseHg\hg.exe";

        public string HgExe = DefaultHgExe;
        public string OutputRoot;
        public string LastProject;
        public readonly List<ProjectEntry> Projects = new List<ProjectEntry>();

        private static string FilePath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevPacker");
                return Path.Combine(dir, "settings.ini");
            }
        }

        /// <summary>設定檔位置，「關於」視窗要顯示（協助別人排除問題時會用到）。</summary>
        public static string SettingsPath { get { return FilePath; } }

        // ------------------------------------------------------------------

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (File.Exists(FilePath)) s.Parse(File.ReadAllLines(FilePath, Encoding.UTF8));
            }
            catch { /* 設定檔壞掉就用預設值，不要擋住工具 */ }

            if (!File.Exists(s.HgExe)) s.HgExe = FindHg() ?? DefaultHgExe;
            if (string.IsNullOrEmpty(s.OutputRoot)) s.OutputRoot = DefaultOutputRoot();

            return s;
        }

        private void Parse(string[] lines)
        {
            ProjectEntry cur = null;

            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;

                if (line.Equals("[project]", StringComparison.OrdinalIgnoreCase))
                {
                    cur = new ProjectEntry();
                    Projects.Add(cur);
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();

                if (cur == null)
                {
                    if (key.Equals("hg", StringComparison.OrdinalIgnoreCase)) HgExe = val;
                    else if (key.Equals("outroot", StringComparison.OrdinalIgnoreCase)) OutputRoot = val;
                    else if (key.Equals("last", StringComparison.OrdinalIgnoreCase)) LastProject = val;
                    // 舊版格式：全域的 repo= 清單，轉成專案
                    else if (key.Equals("repo", StringComparison.OrdinalIgnoreCase) && val.Length > 0)
                        AddProject(MakeName(val), val);
                }
                else
                {
                    switch (key.ToLowerInvariant())
                    {
                        case "name": cur.Name = val; break;
                        case "repo": cur.RepoPath = val.TrimEnd('\\'); break;
                        case "rev": cur.LastRev = val; break;
                        case "outroot": cur.OutRoot = val; break;
                        case "pdb": cur.IncludePdb = val == "1"; break;
                        case "force": cur.SkipDllCheck = val == "1"; break;
                        case "sites": cur.CheckedSites = SplitList(val); break;
                        case "knownsites": cur.KnownSites = SplitList(val); break;
                    }
                }
            }

            // 名稱或路徑空的視為壞資料
            Projects.RemoveAll(p => string.IsNullOrWhiteSpace(p.RepoPath));
            foreach (var p in Projects.Where(p => string.IsNullOrWhiteSpace(p.Name)))
                p.Name = MakeName(p.RepoPath);
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));

                var sb = new StringBuilder();
                sb.AppendLine("hg=" + HgExe);
                sb.AppendLine("outroot=" + OutputRoot);
                if (!string.IsNullOrEmpty(LastProject)) sb.AppendLine("last=" + LastProject);

                foreach (var p in Projects)
                {
                    sb.AppendLine();
                    sb.AppendLine("[project]");
                    sb.AppendLine("name=" + p.Name);
                    sb.AppendLine("repo=" + p.RepoPath);
                    sb.AppendLine("rev=" + (p.LastRev ?? ""));
                    if (!string.IsNullOrEmpty(p.OutRoot)) sb.AppendLine("outroot=" + p.OutRoot);
                    sb.AppendLine("pdb=" + (p.IncludePdb ? "1" : "0"));
                    sb.AppendLine("force=" + (p.SkipDllCheck ? "1" : "0"));
                    sb.AppendLine("sites=" + string.Join("|", p.CheckedSites));
                    sb.AppendLine("knownsites=" + string.Join("|", p.KnownSites));
                }

                File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(true));
            }
            catch { /* 存不起來不是大事，下次重設就好 */ }
        }

        // ------------------------------------------------------------------

        public ProjectEntry AddProject(string name, string repoPath)
        {
            var p = new ProjectEntry { Name = UniqueName(name), RepoPath = repoPath.TrimEnd('\\') };
            Projects.Add(p);
            return p;
        }

        public ProjectEntry FindByPath(string repoPath)
        {
            string norm = (repoPath ?? "").TrimEnd('\\');
            return Projects.FirstOrDefault(p => string.Equals(p.RepoPath, norm, StringComparison.OrdinalIgnoreCase));
        }

        public ProjectEntry FindByName(string name)
        {
            return Projects.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>名稱不能重複，重複就加 (2)(3)。</summary>
        public string UniqueName(string wanted, ProjectEntry ignore = null)
        {
            string baseName = string.IsNullOrWhiteSpace(wanted) ? "新專案" : wanted.Trim();
            string name = baseName;

            for (int i = 2; Projects.Any(p => p != ignore &&
                     string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)); i++)
            {
                name = baseName + " (" + i + ")";
            }
            return name;
        }

        public static string MakeName(string repoPath)
        {
            return Path.GetFileName((repoPath ?? "").TrimEnd('\\'));
        }

        /// <summary>從指定資料夾往上找 .hg，讓使用者選到子目錄也能用。找不到回傳 null。</summary>
        public static string FindRepoRoot(string start)
        {
            if (string.IsNullOrWhiteSpace(start)) return null;

            DirectoryInfo dir;
            try { dir = new DirectoryInfo(start); }
            catch { return null; }

            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, ".hg"))) return dir.FullName.TrimEnd('\\');
                dir = dir.Parent;
            }
            return null;
        }

        private static List<string> SplitList(string v)
        {
            return v.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        }

        /// <summary>
        /// 預設輸出在 exe 旁邊，使用者可以在畫面上改，改過就記在設定檔裡。
        /// exe 所在位置不可寫（放在 Program Files 或唯讀共用資料夾）時退到「我的文件」——
        /// 否則第一次打包才會爆存取被拒，而且看起來像是輸出路徑打錯。
        /// </summary>
        private static string DefaultOutputRoot()
        {
            string beside = AppDomain.CurrentDomain.BaseDirectory;
            if (CanWrite(beside)) return Path.Combine(beside, "output");

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RevPacker", "output");
        }

        private static bool CanWrite(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, "revpacker_" + Guid.NewGuid().ToString("N") + ".tmp");
                using (File.Create(probe)) { }
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 找 hg.exe。裝在非預設位置也很常見，所以除了猜路徑還會掃 PATH；
        /// 都找不到時由畫面上的「設定 → Mercurial（hg.exe）路徑」讓使用者自己指定。
        /// </summary>
        public static string FindHg()
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            var guesses = new List<string>
            {
                Path.Combine(pf, @"TortoiseHg\hg.exe"),
                Path.Combine(pf86, @"TortoiseHg\hg.exe"),
                Path.Combine(pf, @"Mercurial\hg.exe"),
                Path.Combine(pf86, @"Mercurial\hg.exe"),
            };

            string found = guesses.FirstOrDefault(SafeExists);
            if (found != null) return found;

            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                string d = dir.Trim().Trim('"');
                if (d.Length == 0) continue;

                string candidate;
                try { candidate = Path.Combine(d, "hg.exe"); }
                catch { continue; }   // PATH 裡混進非法字元的項目

                if (SafeExists(candidate)) return candidate;
            }
            return null;
        }

        private static bool SafeExists(string path)
        {
            try { return File.Exists(path); }
            catch { return false; }
        }
    }
}

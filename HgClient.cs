using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace RevPacker
{
    /// <summary>一筆版控異動。</summary>
    internal class HgChange
    {
        public char Status;        // M=修改 A=新增 R=刪除
        public string RepoPath;    // repo 相對路徑，一律用 '\'
        public string CopySource;  // 改名/複製的來源（-C 才會有）
    }

    /// <summary>一筆 changeset 摘要。</summary>
    internal class HgChangeset
    {
        public int Rev;
        public string Node;
        public DateTime Date;
        public string Author;
        public string Desc;
    }

    /// <summary>包一層 hg.exe。全程強制 UTF-8，否則 repo 內的中文路徑會變亂碼。</summary>
    internal class HgClient
    {
        private readonly string _hgExe;
        private readonly string _repo;

        public HgClient(string hgExe, string repo)
        {
            _hgExe = hgExe;
            _repo = repo;
        }

        private static string Q(string s)
        {
            return "\"" + s + "\"";
        }

        /// <summary>
        /// 確認這個 exe 真的是 Mercurial，順便回傳版本字串（失敗回 null）。
        /// 使用者手動指定路徑時很容易選到 thg.exe 或別的東西，選完當下就要擋掉，
        /// 不然錯誤會延到「讀取異動」才冒出來，看起來像是版控號的問題。
        /// </summary>
        public static string ProbeVersion(string hgExe)
        {
            if (string.IsNullOrEmpty(hgExe) || !File.Exists(hgExe)) return null;

            var psi = new ProcessStartInfo(hgExe, "version -q")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false)
            };
            psi.EnvironmentVariables["HGENCODING"] = "utf-8";
            psi.EnvironmentVariables["HGPLAIN"] = "1";

            try
            {
                using (var p = Process.Start(psi))
                {
                    var stdoutTask = p.StandardOutput.ReadToEndAsync();
                    var stderrTask = p.StandardError.ReadToEndAsync();

                    if (!p.WaitForExit(10000)) { try { p.Kill(); } catch { } return null; }
                    if (p.ExitCode != 0) return null;

                    string first = (stdoutTask.Result ?? "").Split('\n')[0].Trim();
                    stderrTask.Wait(1000);

                    return first.IndexOf("Mercurial", StringComparison.OrdinalIgnoreCase) >= 0 ? first : null;
                }
            }
            catch { return null; }
        }

        /// <summary>
        /// 取 hg 的原始輸出位元組。
        /// 不能直接指定 StandardOutputEncoding —— Mercurial 的「檔名」是以本機編碼(cp950)的
        /// 原始位元組存放並原樣印出，不受 HGENCODING 影響；而 commit 訊息/作者則會依 HGENCODING
        /// 轉成 UTF-8。同一份輸出兩種編碼，只能拿到 bytes 之後自己分開解。
        /// </summary>
        private byte[] RunRaw(string arguments)
        {
            var psi = new ProcessStartInfo(_hgExe, arguments)
            {
                WorkingDirectory = _repo,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardErrorEncoding = new UTF8Encoding(false)
            };
            // HGENCODING 讓文字類輸出用 UTF-8；HGPLAIN 關掉使用者自訂設定，確保輸出格式固定
            psi.EnvironmentVariables["HGENCODING"] = "utf-8";
            psi.EnvironmentVariables["HGPLAIN"] = "1";

            using (var p = Process.Start(psi))
            {
                var stderrTask = p.StandardError.ReadToEndAsync();
                byte[] stdout;
                using (var ms = new MemoryStream())
                {
                    p.StandardOutput.BaseStream.CopyTo(ms);
                    stdout = ms.ToArray();
                }
                string stderr = stderrTask.Result;
                p.WaitForExit();

                if (p.ExitCode != 0)
                {
                    throw new Exception(
                        "hg 執行失敗 (exit " + p.ExitCode + ")：hg " + arguments +
                        Environment.NewLine + stderr.Trim());
                }
                return stdout;
            }
        }

        /// <summary>文字類輸出（log 等），依 HGENCODING 解成 UTF-8。</summary>
        private string Run(string arguments)
        {
            return new UTF8Encoding(false).GetString(RunRaw(arguments));
        }

        private string Global()
        {
            return "-R " + Q(_repo) + " --encoding utf-8 ";
        }

        /// <summary>
        /// 取得版控區間的異動清單。單一版本用 --change；
        /// 區間用 p1(A)..B，語意是「含頭含尾」，與口語的「230 到 234」一致。
        /// </summary>
        public List<HgChange> Status(int revA, int revB)
        {
            string args = revA == revB
                ? Global() + "status -C --change " + revA
                : Global() + "status -C --rev " + Q("p1(" + revA + ")") + " --rev " + revB;

            byte[] raw = RunRaw(args);
            // Big5 的第二位元組不會是 0x0A，所以兩種解碼切出來的行數必定一致
            string[] localLines = AnsiEncoding.Current.GetString(raw).Split('\n');
            string[] utf8Lines = new UTF8Encoding(false).GetString(raw).Split('\n');

            var result = new List<HgChange>();
            HgChange last = null;

            for (int i = 0; i < localLines.Length; i++)
            {
                string line = localLines[i].TrimEnd('\r');
                if (line.Length == 0) continue;

                string utf8Line = i < utf8Lines.Length ? utf8Lines[i].TrimEnd('\r') : line;

                // 以兩個空白開頭 = 上一筆的複製/改名來源
                if (line.StartsWith("  "))
                {
                    if (last != null) last.CopySource = PickPath(line.Trim(), utf8Line.Trim());
                    continue;
                }
                if (line.Length < 3) continue;

                char st = line[0];
                if (st != 'M' && st != 'A' && st != 'R' && st != '!') continue;

                last = new HgChange
                {
                    Status = st == '!' ? 'R' : st,
                    RepoPath = PickPath(line.Substring(2),
                                        utf8Line.Length > 2 ? utf8Line.Substring(2) : line.Substring(2))
                };
                result.Add(last);
            }
            return result;
        }

        /// <summary>
        /// 檔名預設用本機編碼解；若解出來的路徑在磁碟上找不到、而 UTF-8 版本找得到，就改用 UTF-8。
        /// （repo 若曾用 win32mbcs 之類的設定，路徑可能是 UTF-8。）
        /// </summary>
        private string PickPath(string localPath, string utf8Path)
        {
            string local = Normalize(localPath);
            if (local == Normalize(utf8Path)) return local;

            if (Exists(local)) return local;

            string utf8 = Normalize(utf8Path);
            return Exists(utf8) ? utf8 : local;
        }

        private bool Exists(string repoRelative)
        {
            string full = Path.Combine(_repo, repoRelative);
            return File.Exists(full) || Directory.Exists(full);
        }

        /// <summary>取得區間內所有 changeset 摘要（新到舊）。</summary>
        public List<HgChangeset> Log(int revA, int revB)
        {
            const string sep = "|@|";
            string template = "{rev}" + sep + "{node|short}" + sep + "{date|rfc3339date}" + sep +
                              "{author}" + sep + "{desc|firstline}\\n";
            string args = Global() + "log -r " + Q(revA + ":" + revB) + " --template " + Q(template);

            var list = new List<HgChangeset>();
            foreach (string raw in Run(args).Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length == 0) continue;

                string[] parts = line.Split(new[] { sep }, StringSplitOptions.None);
                if (parts.Length < 5) continue;

                int rev;
                if (!int.TryParse(parts[0], out rev)) continue;

                DateTimeOffset dto;
                DateTime date = DateTimeOffset.TryParse(parts[2], CultureInfo.InvariantCulture,
                                    DateTimeStyles.None, out dto)
                                ? dto.LocalDateTime
                                : DateTime.MinValue;

                list.Add(new HgChangeset
                {
                    Rev = rev,
                    Node = parts[1],
                    Date = date,
                    Author = parts[3],
                    Desc = parts[4]
                });
            }
            list.Sort((a, b) => b.Rev.CompareTo(a.Rev));
            return list;
        }

        /// <summary>確認版本存在，順便回傳它的摘要。</summary>
        public HgChangeset Identify(int rev)
        {
            var one = Log(rev, rev);
            if (one.Count == 0) throw new Exception("找不到版控號 " + rev);
            return one[0];
        }

        private static string Normalize(string p)
        {
            return p.Replace('/', '\\').Trim();
        }
    }
}

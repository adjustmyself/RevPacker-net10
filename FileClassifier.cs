using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RevPacker
{
    internal enum FileKind
    {
        Deployable,   // 直接複製到站台
        Compiled,     // 原始碼，不上機，改帶 DLL
        Config,       // 連線字串等環境相關，絕不自動覆蓋
        RuntimeData,  // App_Data 記錄檔等執行期資料，覆蓋會蓋掉正式機的紀錄
        SqlScript,    // 要先在資料庫執行
        ProjectFile,  // csproj/sln 等，不上機
        NonSite,      // 不在任何專案目錄下
        Removed       // 版控刪除，上機後要人工刪
    }

    internal class ClassifiedFile
    {
        public HgChange Change;
        public FileKind Kind;
        public string ProjectDir;      // 所屬專案目錄絕對路徑（可能為 null）
        public string SiteName;        // 輸出資料夾名
        public string SiteRelative;    // 站台根目錄起算的相對路徑
        public string Reason;          // 排除原因 / 提醒
        public bool UnknownExtension;
    }

    internal static class FileClassifier
    {
        // 可直接上機的靜態檔
        private static readonly HashSet<string> DeployExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cshtml", ".vbhtml", ".aspx", ".ascx", ".ashx", ".asmx", ".asax", ".master",
            ".html", ".htm", ".js", ".css", ".map", ".json", ".xml", ".xsl", ".xslt",
            ".png", ".jpg", ".jpeg", ".gif", ".svg", ".ico", ".bmp", ".webp",
            ".woff", ".woff2", ".ttf", ".eot", ".otf",
            ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx",
            ".zip", ".swf", ".mp4", ".txt", ".csv", ".dll", ".exe", ".licx", ".lic"
        };

        // 會被編進 DLL 的原始碼
        private static readonly HashSet<string> CompileExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".vb", ".edmx", ".tt", ".resx"
        };

        private static readonly HashSet<string> ProjectExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".csproj", ".vbproj", ".sln", ".user", ".suo", ".njsproj", ".pubxml"
        };

        // 確認是「程式在執行期寫出去」的目錄，整個目錄的內容都不該上機。
        // 要加新的請先在原始碼裡追到那段 Server.MapPath / 寫檔程式，確認它真的是執行期產物，
        // 不要憑資料夾名字猜。
        private static readonly string[] RuntimeDirs =
        {
            "app_data\\logs",
            "smtperrorlogs"
        };

        // 開發用檔案，出現在站台裡也不該上機
        private static readonly HashSet<string> DevOnlyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "package.json", "package-lock.json", "bower.json", ".bowerrc", "tsconfig.json",
            "gulpfile.js", "gruntfile.js", ".eslintrc", ".eslintrc.json", ".editorconfig",
            ".hgignore", ".gitignore", "yarn.lock", "webpack.config.js"
        };

        public static ClassifiedFile Classify(HgChange change, ProjectGraph graph, Func<string, string> siteNameOf)
        {
            var cf = new ClassifiedFile { Change = change };

            cf.ProjectDir = graph.FindProjectDir(change.RepoPath);
            if (cf.ProjectDir != null)
            {
                cf.SiteName = siteNameOf(cf.ProjectDir);
                cf.SiteRelative = SiteRelativeOf(change.RepoPath, cf.ProjectDir, graph);
            }

            if (change.Status == 'R')
            {
                cf.Kind = FileKind.Removed;
                cf.Reason = "版控已刪除";
                return cf;
            }

            string fileName = Path.GetFileName(change.RepoPath);
            string ext = Path.GetExtension(change.RepoPath);
            string lowerPath = change.RepoPath.ToLowerInvariant();

            if (ext.Equals(".sql", StringComparison.OrdinalIgnoreCase))
            {
                cf.Kind = FileKind.SqlScript;
                cf.Reason = "SQL 腳本，需先在資料庫執行";
                return cf;
            }

            if (ext.Equals(".config", StringComparison.OrdinalIgnoreCase))
            {
                cf.Kind = FileKind.Config;
                cf.Reason = "設定檔，正式機內容與本機不同";
                return cf;
            }

            // 執行期產生的記錄檔。這個 repo 裡有 5 個這種檔被誤 commit 進版控，
            // 照著複製上機會把正式機的紀錄蓋掉。
            //
            // 注意：不能用「資料夾名稱含 log」這種萬用比對 —— Views\SystemLog、
            // Views\SystemLog\LoginLog、Scripts\custom\SystemLog、Views\Login、Logics\
            // 這類名字帶 log 卻必須上機的東西非常多，會整批誤殺。
            // 只能明確列出確認是執行期輸出的目錄。
            string runtimeDir = RuntimeDirs.FirstOrDefault(d => lowerPath.Contains("\\" + d + "\\"));
            bool inAppData = lowerPath.Contains("\\app_data\\");

            if (ext.Equals(".log", StringComparison.OrdinalIgnoreCase) ||
                runtimeDir != null ||
                // App_Data 底下只有 XML 文件檔要上機（Swagger 靠它顯示 API 說明，是 build 產物）
                (inAppData && !ext.Equals(".xml", StringComparison.OrdinalIgnoreCase)))
            {
                cf.Kind = FileKind.RuntimeData;
                cf.Reason = inAppData ? "App_Data 執行期資料，不可覆蓋正式機"
                          : runtimeDir != null ? "執行期記錄目錄，不可覆蓋正式機"
                          : "記錄檔，不可覆蓋正式機";
                return cf;
            }

            if (ProjectExts.Contains(ext))
            {
                cf.Kind = FileKind.ProjectFile;
                cf.Reason = "專案/方案檔，不需上機";
                return cf;
            }

            if (DevOnlyNames.Contains(fileName))
            {
                cf.Kind = FileKind.ProjectFile;
                cf.Reason = "開發用設定檔，不需上機";
                return cf;
            }

            if (lowerPath.Contains("\\node_modules\\") || lowerPath.Contains("\\obj\\"))
            {
                cf.Kind = FileKind.ProjectFile;
                cf.Reason = "建置產物 / 套件目錄";
                return cf;
            }

            if (cf.ProjectDir == null)
            {
                cf.Kind = FileKind.NonSite;
                cf.Reason = "不屬於任何專案目錄";
                return cf;
            }

            // App_GlobalResources / App_LocalResources 的 .resx 是 ASP.NET 執行期編譯，要當靜態檔上機
            bool runtimeResx = ext.Equals(".resx", StringComparison.OrdinalIgnoreCase) &&
                               (lowerPath.Contains("app_globalresources") || lowerPath.Contains("app_localresources"));

            if (!runtimeResx && CompileExts.Contains(ext))
            {
                cf.Kind = FileKind.Compiled;
                return cf;
            }

            cf.Kind = FileKind.Deployable;
            cf.UnknownExtension = !runtimeResx && !DeployExts.Contains(ext);
            if (cf.UnknownExtension) cf.Reason = "未知副檔名，已納入請自行確認";
            return cf;
        }

        /// <summary>把 repo 相對路徑轉成「站台根目錄起算」的相對路徑。</summary>
        private static string SiteRelativeOf(string repoRelativePath, string projectDir, ProjectGraph graph)
        {
            string full = Path.Combine(graph.RepoRoot, repoRelativePath);
            return full.Substring(projectDir.Length).TrimStart('\\');
        }
    }
}

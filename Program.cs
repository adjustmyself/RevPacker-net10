using System;
using System.Reflection;
using System.Windows.Forms;

namespace RevPacker
{
    /// <summary>
    /// 版本字串。工具是複製 exe 散佈的，別人手上那份是哪一版只能靠這個問出來，
    /// 所以標題列和「關於」都要顯示。版本號在 RevPacker.csproj 的 &lt;Version&gt;。
    /// </summary>
    internal static class AppInfo
    {
        public static string Version
        {
            get
            {
                var asm = Assembly.GetExecutingAssembly();
                var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
                if (info != null && !string.IsNullOrWhiteSpace(info.InformationalVersion))
                {
                    // SDK 專案在 InformationalVersion 後面可能接 "+<commit hash>"
                    string v = info.InformationalVersion;
                    int plus = v.IndexOf('+');
                    return plus > 0 ? v.Substring(0, plus) : v;
                }
                return asm.GetName().Version.ToString(3);
            }
        }

        /// <summary>
        /// exe 的完整路徑，「關於」要顯示（協助別人排除問題時，第一件事就是問他跑的是哪一支）。
        /// 單一檔案發行時組件是打包在 exe 裡的，Assembly.Location 會是空字串，只能問行程。
        /// </summary>
        public static string ExePath
        {
            get { return Environment.ProcessPath ?? "(不明)"; }
        }
    }

    internal static class Program
    {
        /// <summary>
        /// 可帶參數啟動（做桌面捷徑用）：版控號和 repo 路徑都可以，順序不拘，
        /// 帶了版控號就會自動按下「讀取異動」。
        /// </summary>
        [STAThread]
        private static void Main(string[] args)
        {
            // 視覺樣式、文字繪製、DPI 模式三件事都由 csproj 的 Application* 屬性決定，
            // 這行是編譯期產生的，把設定套進去。DPI 設 DpiUnaware 的理由寫在 csproj。
            ApplicationConfiguration.Initialize();

            try
            {
                Application.Run(new MainForm(Settings.Load(), args));
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.ToString(), "RevPacker 發生未預期錯誤",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}

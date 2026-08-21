using System;
using System.Runtime.InteropServices;
using System.Text;

namespace RevPacker
{
    /// <summary>
    /// 本機（ANSI）編碼，在繁中 Windows 上就是 cp950。
    ///
    /// net48 時代這件事寫 <c>Encoding.Default</c> 就結束了。.NET Core 之後
    /// <c>Encoding.Default</c> 一律是 UTF-8，而且舊碼頁預設整組不帶，
    /// <c>Encoding.GetEncoding(950)</c> 會直接丟例外 —— 要先註冊
    /// <see cref="CodePagesEncodingProvider"/>。
    ///
    /// 這裡有兩個地方非用本機編碼不可，都不是可以改成 UTF-8 就算了的：
    ///   * hg status 印出來的「檔名」是本機編碼的原始位元組，不受 HGENCODING 影響
    ///   * .sln 裡的專案路徑也是本機編碼
    /// 中文檔名的專案很多，解錯就是整份清單變亂碼。
    /// </summary>
    internal static class AnsiEncoding
    {
        [DllImport("kernel32.dll")]
        private static extern uint GetACP();

        private static readonly Lazy<Encoding> _current = new Lazy<Encoding>(Resolve);

        /// <summary>系統 ANSI 碼頁的 Encoding。取不到時退回 UTF-8（至少不會整個爆掉）。</summary>
        public static Encoding Current { get { return _current.Value; } }

        private static Encoding Resolve()
        {
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding((int)GetACP());
            }
            catch
            {
                // 碼頁真的拿不到（例如 InvariantGlobalization 之類的怪環境）就認賠用 UTF-8
                return new UTF8Encoding(false);
            }
        }
    }
}

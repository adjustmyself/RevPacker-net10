using System;
using System.Drawing;
using System.Windows.Forms;

namespace RevPacker
{
    internal enum ExistingFolderAction
    {
        Cancel,
        Overwrite,   // 逐檔覆蓋同名檔案，其他既有檔案保留
        Clean,       // 清空資料夾後重建
        NewFolder    // 另建 _2 _3 …
    }

    /// <summary>
    /// 輸出資料夾已經有東西時問使用者怎麼處理。
    /// 用自訂視窗而不是 MessageBox —— 三個選項各自的後果差很多，
    /// 光靠「是／否／取消」講不清楚，尤其「清空」會刪東西。
    /// </summary>
    internal class OutputExistsDialog : Form
    {
        public ExistingFolderAction Action { get; private set; }

        public OutputExistsDialog(string dir, int fileCount, bool looksLikeOurs)
        {
            Action = ExistingFolderAction.Cancel;

            Text = "輸出資料夾已存在";
            ClientSize = new Size(560, 372);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            try { Font = new Font("Microsoft JhengHei UI", 9.75F); } catch { }

            var head = new Label
            {
                Dock = DockStyle.Top,
                Height = 74,
                Padding = new Padding(14, 12, 14, 4),
                Text = dir + Environment.NewLine +
                       "裡面已經有 " + fileCount + " 個檔案" +
                       (looksLikeOurs ? "（看起來是上次打包的結果）" : "（沒有 _打包報告.txt，不像是 RevPacker 產生的）")
            };

            var panel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Padding = new Padding(14, 0, 14, 8)
            };

            panel.Controls.Add(MakeChoice(
                "覆蓋同名檔案",
                "只蓋掉這次要打包的檔案，資料夾裡原有的其他檔案保留不動。",
                ExistingFolderAction.Overwrite, false));

            panel.Controls.Add(MakeChoice(
                "⚠ 清空後重建",
                "先刪掉資料夾裡全部 " + fileCount + " 個檔案，再重新打包。內容會完全對應這次的版控範圍。",
                ExistingFolderAction.Clean, true));

            panel.Controls.Add(MakeChoice(
                "另建新資料夾",
                "原資料夾完全不動，自動改用 _2、_3… 的新資料夾。",
                ExistingFolderAction.NewFolder, false));

            var btnCancel = new Button
            {
                Text = "取消",
                Width = 90,
                Height = 28,
                DialogResult = DialogResult.Cancel,
                Margin = new Padding(0, 6, 0, 0)
            };
            var cancelRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 44,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(14, 6, 14, 6)
            };
            cancelRow.Controls.Add(btnCancel);

            Controls.Add(panel);
            Controls.Add(head);
            Controls.Add(cancelRow);

            CancelButton = btnCancel;
        }

        private Control MakeChoice(string title, string detail, ExistingFolderAction action, bool destructive)
        {
            var btn = new Button
            {
                Text = title,
                Width = 500,
                Height = 30,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(10, 0, 0, 0),
                Margin = new Padding(0, 8, 0, 0)
            };
            if (destructive) btn.ForeColor = Color.Firebrick;

            btn.Click += (s, e) =>
            {
                Action = action;
                DialogResult = DialogResult.OK;
            };

            var lbl = new Label
            {
                Text = detail,
                Width = 500,
                Height = 34,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(12, 2, 0, 0)
            };

            var host = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                Margin = new Padding(0)
            };
            host.Controls.Add(btn);
            host.Controls.Add(lbl);
            return host;
        }
    }
}

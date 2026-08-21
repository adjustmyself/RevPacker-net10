using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace RevPacker
{
    /// <summary>新增／編輯專案的小視窗。</summary>
    internal class ProjectDialog : Form
    {
        private readonly TextBox _txtName = new TextBox();
        private readonly TextBox _txtPath = new TextBox();

        public string ProjectName { get { return _txtName.Text.Trim(); } }
        public string RepoPath { get { return _txtPath.Text.Trim().TrimEnd('\\'); } }

        public ProjectDialog(string title, string name, string path)
        {
            Text = title;
            ClientSize = new Size(560, 132);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            try { Font = new Font("Microsoft JhengHei UI", 9.75F); } catch { }

            _txtName.Text = name ?? "";
            _txtPath.Text = path ?? "";

            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 80,
                ColumnCount = 3,
                RowCount = 2,
                Padding = new Padding(12, 10, 12, 4)
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

            _txtName.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _txtName.Margin = new Padding(0, 6, 6, 6);
            _txtPath.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            _txtPath.Margin = new Padding(0, 6, 6, 6);

            var btnBrowse = new Button { Text = "瀏覽…", Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3) };
            btnBrowse.Click += BtnBrowse_Click;

            table.Controls.Add(MakeLabel("顯示名稱"), 0, 0);
            table.Controls.Add(_txtName, 1, 0);
            table.Controls.Add(MakeLabel("專案路徑"), 0, 1);
            table.Controls.Add(_txtPath, 1, 1);
            table.Controls.Add(btnBrowse, 2, 1);

            var btnOk = new Button { Text = "確定", Width = 86, Height = 28, DialogResult = DialogResult.OK };
            var btnCancel = new Button { Text = "取消", Width = 86, Height = 28, DialogResult = DialogResult.Cancel };
            btnOk.Click += BtnOk_Click;

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 44,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(12, 6, 12, 6)
            };
            buttons.Controls.Add(btnOk);
            buttons.Controls.Add(btnCancel);

            Controls.Add(table);
            Controls.Add(buttons);

            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }

        private static Label MakeLabel(string text)
        {
            return new Label
            {
                Text = text,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoSize = false,
                Margin = new Padding(0)
            };
        }

        private void BtnBrowse_Click(object sender, EventArgs e)
        {
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "選擇 Mercurial 專案資料夾（含 .hg 的那一層）";
                dlg.ShowNewFolderButton = false;
                if (Directory.Exists(RepoPath)) dlg.SelectedPath = RepoPath;

                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                string picked = dlg.SelectedPath.TrimEnd('\\');
                string root = Settings.FindRepoRoot(picked);

                if (root == null)
                {
                    MessageBox.Show(this,
                        "這個資料夾和它的上層都找不到 .hg，不是 Mercurial 專案：" +
                        Environment.NewLine + picked,
                        "RevPacker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                _txtPath.Text = root;
                if (_txtName.Text.Trim().Length == 0) _txtName.Text = Settings.MakeName(root);
            }
        }

        private void BtnOk_Click(object sender, EventArgs e)
        {
            string root = Settings.FindRepoRoot(RepoPath);
            if (root == null)
            {
                MessageBox.Show(this, "找不到 .hg，請確認這是 Mercurial 專案資料夾。", "RevPacker",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
                _txtPath.Focus();
                return;
            }

            _txtPath.Text = root;
            if (_txtName.Text.Trim().Length == 0) _txtName.Text = Settings.MakeName(root);
        }
    }
}

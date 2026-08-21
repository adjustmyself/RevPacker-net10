using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace RevPacker
{
    internal class MainForm : Form
    {
        private readonly Settings _settings;
        private ProjectEntry _current;
        private PackSession _session;
        private List<DllPlan> _dlls = new List<DllPlan>();
        private string _lastOutDir;
        private bool _loading;

        private ListBox lstProjects;
        private TextBox txtRepoPath, txtRev, txtOut, txtWarn;
        private Button btnAddProject, btnEditProject, btnDelProject;
        private Button btnLoad, btnBrowseOut, btnPack, btnOpen;
        private Button btnOpenSln, btnRecheck;
        private CheckedListBox lstSites;
        private ListView lvFiles;
        private CheckBox chkPdb, chkForce;
        private Label lblSummary;
        private ToolStripStatusLabel lblStatus;

        public MainForm(Settings settings, string[] args = null)
        {
            _settings = settings;
            BuildUi();
            FillProjectList(_settings.LastProject);
            ApplyStartupArgs(args);
            FormClosing += (s, e) => { SaveCurrentProjectState(); _settings.Save(); };
        }

        // ==================================================================
        // 介面
        // ==================================================================

        /// <summary>
        /// 視窗標題列／工作列的圖示。exe 本身的圖示是 csproj 的 ApplicationIcon 決定，
        /// 這裡另外從嵌入資源載入同一個 .ico，才有完整的多尺寸可用。
        /// 換圖示只要替換 RevPacker.ico 再重新建置即可，程式碼不用動。
        /// </summary>
        private void LoadAppIcon()
        {
            try
            {
                var asm = System.Reflection.Assembly.GetExecutingAssembly();
                using (var s = asm.GetManifestResourceStream("RevPacker.RevPacker.ico"))
                {
                    if (s != null) Icon = new Icon(s);
                }
            }
            catch { /* 沒圖示就用預設的，不值得為這個中斷 */ }
        }

        private static TableLayoutPanel MakeRowTable(int rows, int height)
        {
            var t = new TableLayoutPanel
            {
                Height = height,
                ColumnCount = 3,
                RowCount = rows,
                Padding = new Padding(12, 6, 12, 6)
            };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));
            for (int i = 0; i < rows; i++) t.RowStyles.Add(new RowStyle(SizeType.Percent, 100F / rows));
            return t;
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

        private static Button MakeSmallButton(string text, Action onClick)
        {
            var b = new Button { Text = text, AutoSize = true, Height = 24, Margin = new Padding(0, 0, 5, 0) };
            b.Click += (s, e) => onClick();
            return b;
        }

        private void BuildUi()
        {
            Text = "RevPacker " + AppInfo.Version + " — 依版控號打包上機更新檔";
            ClientSize = new Size(1300, 760);
            MinimumSize = new Size(1080, 640);
            StartPosition = FormStartPosition.CenterScreen;
            try { Font = new Font("Microsoft JhengHei UI", 9.75F); } catch { /* 沒這個字型就用預設 */ }
            LoadAppIcon();

            // ---- 左側：專案清單 ----
            lstProjects = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
            lstProjects.SelectedIndexChanged += LstProjects_SelectedIndexChanged;
            lstProjects.DoubleClick += (s, e) => EditProject();

            btnAddProject = MakeSmallButton("新增", AddProject);
            btnEditProject = MakeSmallButton("編輯", EditProject);
            btnDelProject = MakeSmallButton("刪除", DeleteProject);

            var projButtons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 32,
                WrapContents = false,
                Padding = new Padding(0, 4, 0, 0)
            };
            projButtons.Controls.Add(btnAddProject);
            projButtons.Controls.Add(btnEditProject);
            projButtons.Controls.Add(btnDelProject);

            var grpProjects = new GroupBox
            {
                Text = "專案",
                Dock = DockStyle.Left,
                Width = 258,
                Padding = new Padding(8, 4, 8, 8)
            };
            grpProjects.Controls.Add(lstProjects);
            grpProjects.Controls.Add(projButtons);

            var leftHost = new Panel { Dock = DockStyle.Left, Width = 270, Padding = new Padding(12, 0, 0, 4) };
            leftHost.Controls.Add(grpProjects);

            // ---- 上方：專案路徑 + 版控號 ----
            // 一律用 TableLayoutPanel：絕對座標配 Anchor 會在父容器還沒定尺寸時算錯基準，
            // 結果就是右側按鈕被推到視窗外。
            var panelTop = MakeRowTable(2, 86);
            panelTop.Dock = DockStyle.Top;

            txtRepoPath = new TextBox
            {
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                ReadOnly = true,
                BackColor = SystemColors.Control,
                BorderStyle = BorderStyle.None,
                Margin = new Padding(0, 9, 6, 6)
            };

            var revRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            txtRev = new TextBox { Width = 150, Margin = new Padding(0, 7, 12, 0) };
            txtRev.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; BtnLoad_Click(s, e); } };
            var lblHint = new Label
            {
                Text = "單一版本填 234；區間填 230:234（含頭含尾）",
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(0, 10, 0, 0)
            };
            revRow.Controls.Add(txtRev);
            revRow.Controls.Add(lblHint);

            btnLoad = new Button { Text = "讀取異動", Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };
            btnLoad.Click += BtnLoad_Click;

            panelTop.Controls.Add(MakeLabel("專案路徑"), 0, 0);
            panelTop.Controls.Add(txtRepoPath, 1, 0);
            panelTop.Controls.Add(MakeLabel("版控號"), 0, 1);
            panelTop.Controls.Add(revRow, 1, 1);
            panelTop.Controls.Add(btnLoad, 2, 1);

            // ---- 下方：輸出 + 動作 ----
            var panelBottom = MakeRowTable(2, 88);
            panelBottom.Dock = DockStyle.Bottom;

            txtOut = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 7, 6, 6) };
            btnBrowseOut = new Button { Text = "瀏覽…", Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };
            btnBrowseOut.Click += BtnBrowseOut_Click;

            chkPdb = new CheckBox { Text = "一併帶 .pdb", AutoSize = true, Margin = new Padding(0, 9, 20, 0) };
            chkForce = new CheckBox { Text = "略過「DLL 比原始碼舊」檢查", AutoSize = true, Margin = new Padding(0, 9, 0, 0) };

            var flowLeft = new FlowLayoutPanel { Dock = DockStyle.Left, WrapContents = false, AutoSize = true, Margin = new Padding(0) };
            flowLeft.Controls.Add(chkPdb);
            flowLeft.Controls.Add(chkForce);

            btnPack = new Button { Text = "開始打包", Width = 110, Height = 30, Enabled = false, Margin = new Padding(8, 2, 0, 2) };
            btnPack.Click += BtnPack_Click;

            btnOpen = new Button { Text = "開啟輸出資料夾", Width = 130, Height = 30, Enabled = false, Margin = new Padding(8, 2, 0, 2) };
            btnOpen.Click += (s, e) =>
            {
                if (!string.IsNullOrEmpty(_lastOutDir) && Directory.Exists(_lastOutDir))
                    Process.Start("explorer.exe", "\"" + _lastOutDir + "\"");
            };

            var flowRight = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                AutoSize = true,
                Margin = new Padding(0)
            };
            flowRight.Controls.Add(btnPack);   // RightToLeft：先加的在最右邊
            flowRight.Controls.Add(btnOpen);

            var actionRow = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
            actionRow.Controls.Add(flowLeft);
            actionRow.Controls.Add(flowRight);

            panelBottom.Controls.Add(MakeLabel("輸出到"), 0, 0);
            panelBottom.Controls.Add(txtOut, 1, 0);
            panelBottom.Controls.Add(btnBrowseOut, 2, 0);
            panelBottom.Controls.Add(actionRow, 0, 1);
            panelBottom.SetColumnSpan(actionRow, 3);

            // ---- 狀態列 ----
            lblStatus = new ToolStripStatusLabel("請選擇專案並輸入版控號");
            var status = new StatusStrip();
            status.Items.Add(lblStatus);

            // ---- 中間 ----
            lblSummary = new Label { Dock = DockStyle.Top, Height = 26, Padding = new Padding(12, 5, 12, 0) };

            lstSites = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false };
            lstSites.ItemCheck += LstSites_ItemCheck;

            var siteButtons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 32,
                WrapContents = false,
                Padding = new Padding(0, 4, 0, 0)
            };
            siteButtons.Controls.Add(MakeSmallButton("全選", () => SetAllSites(c => true)));
            siteButtons.Controls.Add(MakeSmallButton("全不選", () => SetAllSites(c => false)));
            siteButtons.Controls.Add(MakeSmallButton("只選有異動的", () => SetAllSites(c => c.HasOwnChanges && !c.Unbuilt)));

            var grpSites = new GroupBox
            {
                Text = "站台（打勾的才會帶 DLL）",
                Dock = DockStyle.Fill,
                Padding = new Padding(8, 4, 8, 8)
            };
            grpSites.Controls.Add(lstSites);
            grpSites.Controls.Add(siteButtons);

            new ToolTip().SetToolTip(lstSites,
                "打勾只決定 DLL 要放進哪些站台的 bin。" + Environment.NewLine +
                "靜態檔一律照所屬站台複製，不受打勾影響。");

            lvFiles = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                HideSelection = false
            };
            lvFiles.Columns.Add("類別", 80);
            lvFiles.Columns.Add("站台", 120);
            lvFiles.Columns.Add("路徑", 400);
            lvFiles.Columns.Add("備註", 180);

            var grpFiles = new GroupBox { Text = "打包內容", Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 8) };
            grpFiles.Controls.Add(lvFiles);

            txtWarn = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(255, 251, 235),
                ForeColor = Color.FromArgb(146, 64, 14),
                Font = new Font(FontFamily.GenericMonospace, 9F)
            };
            btnOpenSln = MakeSmallButton("開啟方案…", OpenSolution);
            btnRecheck = MakeSmallButton("重新檢查", RecheckDlls);
            btnOpenSln.Enabled = false;
            btnRecheck.Enabled = false;

            var warnButtons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 32,
                WrapContents = false,
                Padding = new Padding(0, 4, 0, 0)
            };
            warnButtons.Controls.Add(btnOpenSln);
            warnButtons.Controls.Add(btnRecheck);
            warnButtons.Controls.Add(new Label
            {
                Text = "在 VS 建置完之後按「重新檢查」，不用重讀版控",
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(6, 5, 0, 0)
            });

            var grpWarn = new GroupBox { Text = "需人工處理", Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 8) };
            grpWarn.Controls.Add(txtWarn);
            grpWarn.Controls.Add(warnButtons);

            var splitRight = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            splitRight.Panel1.Controls.Add(grpFiles);
            splitRight.Panel2.Controls.Add(grpWarn);

            var splitMain = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
            splitMain.Panel1.Controls.Add(grpSites);
            splitMain.Panel2.Controls.Add(splitRight);

            var center = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 4) };
            center.Controls.Add(splitMain);
            center.Controls.Add(lblSummary);

            // 先加 Fill，再往外加 —— 索引 0 的控制項最後才配置，會拿到剩下的空間
            Controls.Add(center);
            Controls.Add(leftHost);
            Controls.Add(panelTop);
            Controls.Add(panelBottom);
            Controls.Add(status);
            Controls.Add(BuildMenu());   // 最後加才會停在最上緣

            // SplitterDistance 要在控制項有實際大小之後設才吃得到
            Shown += (s, e) =>
            {
                try
                {
                    splitMain.SplitterDistance = 290;
                    splitRight.SplitterDistance = (int)(splitRight.Height * 0.62);
                }
                catch { }
            };
        }

        private MenuStrip BuildMenu()
        {
            var mnuHg = new ToolStripMenuItem("Mercurial（hg.exe）路徑…");
            mnuHg.Click += (s, e) => ChangeHgPath();

            var mnuSettings = new ToolStripMenuItem("設定(&S)");
            mnuSettings.DropDownItems.Add(mnuHg);

            var mnuGuide = new ToolStripMenuItem("使用說明");
            mnuGuide.Click += (s, e) => OpenGuide();

            var mnuAbout = new ToolStripMenuItem("關於 RevPacker");
            mnuAbout.Click += (s, e) => ShowAbout();

            var mnuHelp = new ToolStripMenuItem("說明(&H)");
            mnuHelp.DropDownItems.Add(mnuGuide);
            mnuHelp.DropDownItems.Add(new ToolStripSeparator());
            mnuHelp.DropDownItems.Add(mnuAbout);

            var menu = new MenuStrip();
            menu.Items.Add(mnuSettings);
            menu.Items.Add(mnuHelp);
            MainMenuStrip = menu;
            return menu;
        }

        // ==================================================================
        // hg.exe 位置
        // ==================================================================

        /// <summary>
        /// 開始讀取前確認 hg.exe 在。別人的機器上 TortoiseHg 未必裝在 Program Files，
        /// 找不到時直接讓他當場指定，不要只丟一句「找不到 hg.exe」。
        /// </summary>
        private bool EnsureHg()
        {
            if (File.Exists(_settings.HgExe)) return true;

            string found = Settings.FindHg();
            if (found != null)
            {
                _settings.HgExe = found;
                _settings.Save();
                return true;
            }

            var answer = MessageBox.Show(this,
                "找不到 hg.exe：" + Environment.NewLine +
                "  " + _settings.HgExe + Environment.NewLine + Environment.NewLine +
                "RevPacker 需要 TortoiseHg（或 Mercurial 命令列）才能讀取版控。" + Environment.NewLine + Environment.NewLine +
                "已經裝好的話，按「確定」手動指定 hg.exe 的位置；" + Environment.NewLine +
                "還沒裝請先安裝 TortoiseHg。",
                "找不到 hg.exe", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);

            if (answer != DialogResult.OK) return false;
            return ChangeHgPath();
        }

        /// <summary>讓使用者挑 hg.exe，挑完當場驗證真的是 Mercurial。成功才寫回設定。</summary>
        private bool ChangeHgPath()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "選擇 hg.exe（TortoiseHg 或 Mercurial 命令列程式）";
                dlg.Filter = "hg.exe|hg.exe|執行檔 (*.exe)|*.exe";
                dlg.CheckFileExists = true;

                try
                {
                    string dir = Path.GetDirectoryName(_settings.HgExe ?? "");
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
                }
                catch { /* 舊路徑壞掉就用系統預設起點 */ }

                if (dlg.ShowDialog(this) != DialogResult.OK) return false;

                string version = HgClient.ProbeVersion(dlg.FileName);
                if (version == null)
                {
                    MessageBox.Show(this,
                        dlg.FileName + Environment.NewLine + Environment.NewLine +
                        "這個檔案不是可以執行的 Mercurial 命令列程式。" + Environment.NewLine +
                        "要選的是 hg.exe（TortoiseHg 安裝目錄下），不是 thg.exe。",
                        "不是 hg.exe", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }

                _settings.HgExe = dlg.FileName;
                _settings.Save();
                lblStatus.Text = "hg 已設定：" + version;
                return true;
            }
        }

        /// <summary>
        /// 說明檔是嵌在 exe 裡的（散佈時只有一個檔案），要開的時候先解到 %TEMP% 再交給 explorer。
        /// 每次都覆蓋，免得換版之後開到的是舊的那份。
        /// </summary>
        private void OpenGuide()
        {
            string path = Path.Combine(Path.GetTempPath(), "RevPacker", "使用說明.md");

            try
            {
                var asm = System.Reflection.Assembly.GetExecutingAssembly();
                using (var s = asm.GetManifestResourceStream("RevPacker.使用說明.md"))
                {
                    if (s == null) throw new FileNotFoundException("exe 裡沒有嵌入說明檔");

                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var f = File.Create(path)) s.CopyTo(f);
                }

                Process.Start("explorer.exe", "\"" + path + "\"");
                return;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "開不了說明檔：" + ex.Message + Environment.NewLine + Environment.NewLine +
                    "說明檔內容也放在原始碼旁的 使用說明.md。",
                    "使用說明", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void ShowAbout()
        {
            string hg = File.Exists(_settings.HgExe)
                ? _settings.HgExe
                : _settings.HgExe + "（找不到）";

            MessageBox.Show(this,
                "RevPacker " + AppInfo.Version + Environment.NewLine +
                "依 Mercurial 版控號打包上機更新檔" + Environment.NewLine + Environment.NewLine +
                "程式：" + AppInfo.ExePath + Environment.NewLine +
                "hg：" + hg + Environment.NewLine +
                "設定檔：" + Settings.SettingsPath,
                "關於 RevPacker", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ==================================================================
        // 專案清單
        // ==================================================================

        private void FillProjectList(string selectName)
        {
            _loading = true;
            try
            {
                lstProjects.Items.Clear();
                foreach (var p in _settings.Projects) lstProjects.Items.Add(p);

                int idx = -1;
                if (!string.IsNullOrEmpty(selectName))
                    idx = _settings.Projects.FindIndex(p =>
                        string.Equals(p.Name, selectName, StringComparison.OrdinalIgnoreCase));
                if (idx < 0 && lstProjects.Items.Count > 0) idx = 0;

                lstProjects.SelectedIndex = idx;
                _current = idx >= 0 ? _settings.Projects[idx] : null;
            }
            finally { _loading = false; }

            LoadProjectIntoUi(_current);
            UpdateProjectButtons();
        }

        private void UpdateProjectButtons()
        {
            btnEditProject.Enabled = _current != null;
            btnDelProject.Enabled = _current != null;
        }

        private void LstProjects_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_loading) return;

            SaveCurrentProjectState();

            _current = lstProjects.SelectedItem as ProjectEntry;
            LoadProjectIntoUi(_current);
            UpdateProjectButtons();

            // 換專案後舊的分析結果就作廢了
            _session = null;
            _dlls = new List<DllPlan>();
            ClearResults();
            btnPack.Enabled = false;
            btnOpen.Enabled = false;

            lblStatus.Text = _current == null
                ? "請先按「新增」建立專案"
                : "已切換到「" + _current.Name + "」，按「讀取異動」";
        }

        private void LoadProjectIntoUi(ProjectEntry p)
        {
            _loading = true;
            try
            {
                txtRepoPath.Text = p != null ? p.RepoPath : "";
                txtRev.Text = p != null ? (p.LastRev ?? "") : "";
                chkPdb.Checked = p != null && p.IncludePdb;
                chkForce.Checked = p != null && p.SkipDllCheck;
                txtOut.Text = "";
            }
            finally { _loading = false; }
        }

        /// <summary>把目前畫面上的操作習慣寫回專案，切換／關閉／打包時都會呼叫。</summary>
        private void SaveCurrentProjectState()
        {
            if (_current == null || _loading) return;

            _current.LastRev = txtRev.Text.Trim();
            _current.IncludePdb = chkPdb.Checked;
            _current.SkipDllCheck = chkForce.Checked;

            string outText = txtOut.Text.Trim();
            if (outText.Length > 0)
            {
                try
                {
                    string parent = Path.GetDirectoryName(outText);
                    if (!string.IsNullOrEmpty(parent)) _current.OutRoot = parent;
                }
                catch { /* 路徑打壞了就不記 */ }
            }

            if (_session != null)
            {
                _current.CheckedSites = _session.Candidates.Where(c => c.Selected).Select(c => c.Name).ToList();
                _current.KnownSites = _session.Candidates.Select(c => c.Name).ToList();
            }

            _settings.LastProject = _current.Name;
        }

        private void AddProject()
        {
            using (var dlg = new ProjectDialog("新增專案", "", ""))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                var existing = _settings.FindByPath(dlg.RepoPath);
                if (existing != null)
                {
                    MessageBox.Show(this, "這個路徑已經在清單裡了：「" + existing.Name + "」", "RevPacker",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    FillProjectList(existing.Name);
                    return;
                }

                SaveCurrentProjectState();
                var p = _settings.AddProject(dlg.ProjectName, dlg.RepoPath);
                _settings.Save();
                FillProjectList(p.Name);
            }
        }

        private void EditProject()
        {
            if (_current == null) return;

            using (var dlg = new ProjectDialog("編輯專案", _current.Name, _current.RepoPath))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                bool pathChanged = !string.Equals(_current.RepoPath, dlg.RepoPath, StringComparison.OrdinalIgnoreCase);

                _current.Name = _settings.UniqueName(dlg.ProjectName, _current);
                _current.RepoPath = dlg.RepoPath;

                if (pathChanged)
                {
                    // 換了路徑，站台記憶就不能沿用了
                    _current.CheckedSites.Clear();
                    _current.KnownSites.Clear();
                }

                _settings.Save();
                FillProjectList(_current.Name);
            }
        }

        private void DeleteProject()
        {
            if (_current == null) return;

            if (MessageBox.Show(this, "確定要從清單移除「" + _current.Name + "」嗎？" + Environment.NewLine +
                    "（只會移除這裡的記錄，不會動到硬碟上的資料夾）",
                    "刪除專案", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            _settings.Projects.Remove(_current);
            _current = null;
            _settings.Save();
            FillProjectList(null);
        }

        private void ApplyStartupArgs(string[] args)
        {
            if (args == null || args.Length == 0) return;

            string repo = null, rev = null;
            foreach (string a in args)
            {
                string root = Directory.Exists(a) ? Settings.FindRepoRoot(a) : null;
                if (root != null) { repo = root; continue; }

                try
                {
                    int x, y;
                    PackSession.ParseRevSpec(a, out x, out y);
                    rev = a;
                }
                catch { /* 不是版控號也不是資料夾就忽略 */ }
            }

            if (repo != null)
            {
                var p = _settings.FindByPath(repo) ?? _settings.AddProject(Settings.MakeName(repo), repo);
                FillProjectList(p.Name);
            }

            if (rev == null) return;

            // 一定要等 Shown：清單控制項在 handle 建立前的選取狀態不可靠
            Shown += (s, e) =>
            {
                txtRev.Text = rev;
                BtnLoad_Click(this, EventArgs.Empty);
            };
        }

        // ==================================================================
        // 讀取與打包
        // ==================================================================

        private void BtnBrowseOut_Click(object sender, EventArgs e)
        {
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "選擇打包輸出位置";
                dlg.ShowNewFolderButton = true;

                string cur = txtOut.Text.Trim();
                string seed = Directory.Exists(cur) ? cur : SafeParent(cur);
                if (!string.IsNullOrEmpty(seed) && Directory.Exists(seed)) dlg.SelectedPath = seed;

                if (dlg.ShowDialog(this) == DialogResult.OK) txtOut.Text = dlg.SelectedPath;
            }
        }

        private static string SafeParent(string path)
        {
            try { return Path.GetDirectoryName(path); }
            catch { return null; }
        }

        private async void BtnLoad_Click(object sender, EventArgs e)
        {
            if (_current == null)
            {
                MessageBox.Show(this, "請先在左邊新增並選擇一個專案", "RevPacker",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            int revA, revB;
            try
            {
                PackSession.ParseRevSpec(txtRev.Text, out revA, out revB);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "RevPacker", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtRev.Focus();
                return;
            }

            if (!EnsureHg()) return;

            string repo = _current.RepoPath;
            string hgExe = _settings.HgExe;

            SetBusy(true, "讀取版控與解析專案相依關係…");
            try
            {
                // 掃整個 repo 的 csproj 要一兩秒，丟到背景執行緒，視窗才不會看起來像當掉
                _session = await Task.Run(() => PackSession.Analyze(repo, hgExe, revA, revB));

                ApplySavedSelection(_current);

                txtOut.Text = Path.Combine(OutRootFor(_current),
                                           DateTime.Now.ToString("yyyyMMdd") + "_" + _session.RevFolderLabel);

                FillSites();
                RefreshPlan();
                btnPack.Enabled = true;

                SaveCurrentProjectState();
                _settings.Save();
            }
            catch (Exception ex)
            {
                _session = null;
                btnPack.Enabled = false;
                ClearResults();
                MessageBox.Show(this, ex.Message, "讀取失敗", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                SetBusy(false, _session == null ? "讀取失敗" : "讀取完成");
            }
        }

        private string OutRootFor(ProjectEntry p)
        {
            if (p != null && !string.IsNullOrEmpty(p.OutRoot)) return p.OutRoot;
            return Path.Combine(_settings.OutputRoot, _session.RepoName);
        }

        /// <summary>
        /// 套用上次的站台勾選。只還原「上次見過而且被取消勾選」的站台，
        /// 這次才新出現的站台維持預設值，免得舊記憶把新站台悄悄吃掉。
        /// </summary>
        private void ApplySavedSelection(ProjectEntry p)
        {
            if (p == null || p.KnownSites.Count == 0) return;

            var cmp = StringComparer.OrdinalIgnoreCase;
            foreach (var c in _session.Candidates)
            {
                if (c.Unbuilt) { c.Selected = false; continue; }
                if (p.KnownSites.Contains(c.Name, cmp)) c.Selected = p.CheckedSites.Contains(c.Name, cmp);
            }
        }

        private void LstSites_ItemCheck(object sender, ItemCheckEventArgs e)
        {
            var c = lstSites.Items[e.Index] as SiteCandidate;
            if (c == null) return;

            c.Selected = e.NewValue == CheckState.Checked;
            // ItemCheck 在狀態真正改變之前觸發，排到訊息迴圈後面再重算
            BeginInvoke(new Action(RefreshPlan));
        }

        private async void BtnPack_Click(object sender, EventArgs e)
        {
            if (_session == null) return;

            string outDir = txtOut.Text.Trim();
            if (outDir.Length == 0)
            {
                MessageBox.Show(this, "請指定輸出位置", "RevPacker",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var bad = _dlls.Where(d => d.Missing || d.Stale).ToList();
            if (bad.Count > 0 && !chkForce.Checked)
            {
                MessageBox.Show(this,
                    "有 " + bad.Count + " 顆 DLL 缺檔或比原始碼舊，請先 rebuild。" + Environment.NewLine +
                    "詳細內容見右下角「需人工處理」。" + Environment.NewLine + Environment.NewLine +
                    "確定要照舊打包的話，請勾選「略過 DLL 檢查」。",
                    "DLL 檢查沒過", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any())
            {
                if (!HandleExistingFolder(ref outDir)) return;
            }

            SetBusy(true, "打包中…");
            try
            {
                var session = _session;
                var dlls = _dlls;
                bool pdb = chkPdb.Checked;
                string target = outDir;

                var result = await Task.Run(() => session.Pack(target, pdb, dlls));
                _lastOutDir = outDir;
                btnOpen.Enabled = true;

                SaveCurrentProjectState();
                _settings.Save();

                int warn = _session.Files.Count(f => f.Kind == FileKind.Config ||
                                                     f.Kind == FileKind.Removed ||
                                                     f.Kind == FileKind.SqlScript)
                         + _dlls.Count(d => d.Missing || d.Stale);

                string msg = "完成：靜態檔 " + result.CopiedFiles + " 個、DLL " + result.CopiedDlls + " 個" +
                             Environment.NewLine + outDir;
                if (warn > 0)
                    msg += Environment.NewLine + Environment.NewLine +
                           "⚠ 有 " + warn + " 項需人工處理，上機前請先看 _打包報告.txt";

                SetBusy(false, "打包完成");
                if (MessageBox.Show(this, msg + Environment.NewLine + Environment.NewLine + "要開啟輸出資料夾嗎？",
                        "打包完成", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                {
                    Process.Start("explorer.exe", "\"" + outDir + "\"");
                }
            }
            catch (Exception ex)
            {
                SetBusy(false, "打包失敗");
                MessageBox.Show(this, ex.Message, "打包失敗", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// 輸出資料夾已經有東西時的處理。回傳 false 代表使用者取消或動作失敗。
        /// outDir 可能會被換成新的資料夾。
        /// </summary>
        private bool HandleExistingFolder(ref string outDir)
        {
            int count = Packager.CountFiles(outDir);
            bool looksLikeOurs = File.Exists(Path.Combine(outDir, "_打包報告.txt"));

            using (var dlg = new OutputExistsDialog(outDir, count, looksLikeOurs))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return false;

                switch (dlg.Action)
                {
                    case ExistingFolderAction.Overwrite:
                        return true;

                    case ExistingFolderAction.NewFolder:
                        for (int i = 2; ; i++)
                        {
                            string alt = outDir + "_" + i;
                            if (!Directory.Exists(alt)) { outDir = alt; break; }
                        }
                        txtOut.Text = outDir;
                        return true;

                    case ExistingFolderAction.Clean:
                        return ClearOutputFolder(outDir, count, looksLikeOurs);

                    default:
                        return false;
                }
            }
        }

        private bool ClearOutputFolder(string outDir, int count, bool looksLikeOurs)
        {
            string blocked = Packager.ValidateClearTarget(outDir, _session != null ? _session.Repo : null);
            if (blocked != null)
            {
                MessageBox.Show(this, blocked, "不能清空這個資料夾",
                    MessageBoxButtons.OK, MessageBoxIcon.Stop);
                return false;
            }

            // 沒有 _打包報告.txt 代表這多半不是我們產生的資料夾，再問一次
            if (!looksLikeOurs)
            {
                if (MessageBox.Show(this,
                        outDir + Environment.NewLine + Environment.NewLine +
                        "這個資料夾裡沒有 _打包報告.txt，不像是 RevPacker 產生的。" + Environment.NewLine +
                        "裡面的 " + count + " 個檔案會被全部刪除，而且無法復原。" + Environment.NewLine + Environment.NewLine +
                        "確定要清空嗎？",
                        "再確認一次", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    return false;
                }
            }

            try
            {
                Packager.ClearDirectory(outDir);
                lblStatus.Text = "已清空 " + count + " 個檔案";
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "清空失敗，資料夾可能有檔案正被開啟中：" + Environment.NewLine + ex.Message,
                    "清空失敗", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        // ==================================================================
        // 重新檢查 / 開啟方案
        // ==================================================================

        /// <summary>
        /// 在 VS 建置完之後重新確認 DLL 狀態。只重讀檔案時間，不重跑 hg ——
        /// 版控區間又沒變，重讀一次要好幾秒，而且會把畫面上的勾選重置掉。
        /// </summary>
        private void RecheckDlls()
        {
            if (_session == null) return;

            int before = _dlls.Count(d => d.Missing || d.Stale);

            _session.RefreshUnbuilt();
            FillSites();        // 「⚠未建置」的標記可能已經消失了
            RefreshPlan();

            int after = _dlls.Count(d => d.Missing || d.Stale);

            if (after > 0)
                lblStatus.Text = "重新檢查完成，還有 " + after + " 顆 DLL 缺檔或比原始碼舊";
            else
                lblStatus.Text = before > 0 ? "重新檢查完成，DLL 都更新了" : "重新檢查完成，沒有問題";
        }

        /// <summary>
        /// 開啟要重新建置的那個方案。repo 底下常常擺著十幾個 .sln，
        /// 讓使用者自己找很費事；有多個對得上時列出來讓他挑，不要猜。
        /// </summary>
        private void OpenSolution()
        {
            if (_session == null) return;

            // 有問題的優先；都沒問題就列出這次異動碰到的專案
            var bad = _dlls.Where(d => d.Missing || d.Stale).Select(d => d.AssemblyKey).ToList();
            var projects = (bad.Count > 0 ? bad : _session.Affected.Keys.ToList())
                           .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var slns = new List<string>();
            foreach (string name in projects)
            {
                string sln = SolutionFinder.FindFor(_session.FindCsproj(name), _session.Repo);
                if (sln != null && !slns.Contains(sln, StringComparer.OrdinalIgnoreCase)) slns.Add(sln);
            }

            if (slns.Count == 0)
            {
                MessageBox.Show(this,
                    "在 repo 裡找不到對應的 .sln，請自己開啟方案建置。",
                    "開啟方案", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (slns.Count == 1) { OpenWithShell(slns[0]); return; }

            var menu = new ContextMenuStrip();
            foreach (string sln in slns)
            {
                string path = sln;
                var item = new ToolStripMenuItem(RepoRelative(path));
                item.ToolTipText = path;
                item.Click += (s, e) => OpenWithShell(path);
                menu.Items.Add(item);
            }
            menu.Show(btnOpenSln, new Point(0, btnOpenSln.Height));
        }

        private string RepoRelative(string path)
        {
            string repo = _session != null ? _session.Repo : null;
            return !string.IsNullOrEmpty(repo) && path.Length > repo.Length &&
                   path.StartsWith(repo, StringComparison.OrdinalIgnoreCase)
                ? path.Substring(repo.Length).TrimStart('\\')
                : path;
        }

        private void OpenWithShell(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                lblStatus.Text = "已開啟 " + Path.GetFileName(path) + "，建置完回來按「重新檢查」";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "開不起來：" + Environment.NewLine + path + Environment.NewLine + Environment.NewLine + ex.Message,
                    "開啟方案", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // ==================================================================
        // 畫面更新
        // ==================================================================

        private void SetAllSites(Func<SiteCandidate, bool> selector)
        {
            if (_session == null) return;

            lstSites.ItemCheck -= LstSites_ItemCheck;
            for (int i = 0; i < lstSites.Items.Count; i++)
            {
                var c = (SiteCandidate)lstSites.Items[i];
                c.Selected = selector(c);
                lstSites.SetItemChecked(i, c.Selected);
            }
            lstSites.ItemCheck += LstSites_ItemCheck;

            RefreshPlan();
        }

        private void FillSites()
        {
            lstSites.ItemCheck -= LstSites_ItemCheck;
            lstSites.Items.Clear();
            foreach (var c in _session.Candidates) lstSites.Items.Add(c, c.Selected);
            lstSites.ItemCheck += LstSites_ItemCheck;
        }

        private void ClearResults()
        {
            lstSites.Items.Clear();
            lvFiles.Items.Clear();
            txtWarn.Clear();
            lblSummary.Text = "";
            _dlls = new List<DllPlan>();
            btnRecheck.Enabled = false;
            btnOpenSln.Enabled = false;
        }

        private void RefreshPlan()
        {
            if (_session == null) return;

            _dlls = _session.BuildDllPlan();
            btnRecheck.Enabled = true;
            btnOpenSln.Enabled = true;

            lblSummary.Text = string.Format("{0}　{1}　｜　{2} 個 changeset、{3} 個檔案異動　｜　本次會複製 {4} 個靜態檔 + {5} 顆 DLL",
                _session.RepoName, _session.RevLabel, _session.Changesets.Count, _session.Files.Count,
                _session.Deployables.Count, _dlls.Count(d => !d.Missing));

            if (_session.UnbuiltCount > 0)
                lblSummary.Text += string.Format("　｜　{0} 個站台本機沒建置產物，已預設不勾", _session.UnbuiltCount);

            FillFileList();
            FillWarnings();
        }

        private void FillFileList()
        {
            lvFiles.BeginUpdate();
            try
            {
                lvFiles.Items.Clear();

                foreach (var d in _dlls.Where(d => !d.Missing))
                {
                    Add("DLL", d.SiteName, "bin\\" + d.AssemblyName + ".dll",
                        "建置於 " + d.BuildTime.ToString("MM/dd HH:mm"),
                        d.Stale ? Color.Firebrick : Color.FromArgb(21, 101, 192));
                }

                foreach (var f in _session.Deployables.OrderBy(f => f.SiteName).ThenBy(f => f.SiteRelative))
                {
                    Add("靜態檔", f.SiteName, f.SiteRelative,
                        f.UnknownExtension ? "未知副檔名，請確認" : "",
                        f.UnknownExtension ? Color.DarkOrange : SystemColors.ControlText);
                }

                foreach (var f in _session.Files.Where(f => f.Kind != FileKind.Deployable)
                                                .OrderBy(f => f.Kind.ToString())
                                                .ThenBy(f => f.Change.RepoPath))
                {
                    Color color;
                    string kind;
                    switch (f.Kind)
                    {
                        case FileKind.Compiled: kind = "原始碼"; color = SystemColors.GrayText; break;
                        case FileKind.Config: kind = "設定檔"; color = Color.Firebrick; break;
                        case FileKind.Removed: kind = "已刪除"; color = Color.Firebrick; break;
                        case FileKind.RuntimeData: kind = "執行期資料"; color = Color.DarkOrange; break;
                        case FileKind.SqlScript: kind = "SQL"; color = Color.DarkOrange; break;
                        default: kind = "排除"; color = SystemColors.GrayText; break;
                    }
                    string note = f.Kind == FileKind.Compiled ? "已改以 DLL 形式納入" : (f.Reason ?? "");
                    Add(kind, f.SiteName ?? "", f.Change.RepoPath, note, color);
                }

                foreach (var d in _dlls.Where(d => d.Missing))
                    Add("DLL 缺檔", d.SiteName, "bin\\" + d.AssemblyName + ".dll", "站台 bin 找不到，未納入", Color.Firebrick);
            }
            finally
            {
                lvFiles.EndUpdate();
            }
        }

        private void Add(string kind, string site, string path, string note, Color color)
        {
            lvFiles.Items.Add(new ListViewItem(new[] { kind, site, path, note }) { ForeColor = color });
        }

        private void FillWarnings()
        {
            var sb = new StringBuilder();

            var configs = _session.Files.Where(f => f.Kind == FileKind.Config).ToList();
            var removed = _session.Files.Where(f => f.Kind == FileKind.Removed).ToList();
            var sqls = _session.Files.Where(f => f.Kind == FileKind.SqlScript).ToList();
            var stale = _dlls.Where(d => d.Stale).ToList();
            var missing = _dlls.Where(d => d.Missing).ToList();

            if (stale.Count > 0)
            {
                sb.AppendLine("【DLL 過舊】請先 rebuild：");
                foreach (var d in stale)
                    sb.AppendLine("  - " + d.SiteName + "\\bin\\" + d.AssemblyName + ".dll 建置於 " +
                                  d.BuildTime.ToString("MM/dd HH:mm") + "，但 " + d.NewestSourceFile +
                                  " 是 " + d.NewestSourceTime.ToString("MM/dd HH:mm"));
                sb.AppendLine();
            }
            if (missing.Count > 0)
            {
                sb.AppendLine("【DLL 缺檔】站台 bin 找不到，不會納入：");
                foreach (var d in missing)
                    sb.AppendLine("  - " + Path.Combine(d.SiteDir, "bin", d.AssemblyName + ".dll"));
                sb.AppendLine();
            }
            if (configs.Count > 0)
            {
                sb.AppendLine("【設定檔】不會進包，請手動比對後上機，切勿直接覆蓋：");
                foreach (var f in configs) sb.AppendLine("  - " + Label(f));
                sb.AppendLine();
            }
            if (removed.Count > 0)
            {
                sb.AppendLine("【刪除檔】上機後請至站台手動刪除：");
                foreach (var f in removed) sb.AppendLine("  - " + Label(f));
                sb.AppendLine();
            }
            if (sqls.Count > 0)
            {
                sb.AppendLine("【SQL】需先在資料庫執行：");
                foreach (var f in sqls) sb.AppendLine("  - " + f.Change.RepoPath);
                sb.AppendLine();
            }

            txtWarn.Text = sb.Length == 0 ? "沒有需要人工處理的項目。" : sb.ToString();
        }

        private static string Label(ClassifiedFile f)
        {
            return f.SiteName != null ? f.SiteName + "\\" + f.SiteRelative : f.Change.RepoPath;
        }

        private void SetBusy(bool busy, string status)
        {
            UseWaitCursor = busy;
            btnLoad.Enabled = !busy;
            btnPack.Enabled = !busy && _session != null;
            lstProjects.Enabled = !busy;
            btnAddProject.Enabled = !busy;
            btnEditProject.Enabled = !busy && _current != null;
            btnDelProject.Enabled = !busy && _current != null;
            btnRecheck.Enabled = !busy && _session != null;
            btnOpenSln.Enabled = !busy && _session != null;
            lblStatus.Text = status;
        }
    }
}

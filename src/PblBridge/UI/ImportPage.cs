using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using PblBridge.Import;
using PblBridge.Orca;

namespace PblBridge.UI
{
    /// <summary>“导入”页：把源码目录中的 .srw/.srd/... 导入（并编译）到 PBL。</summary>
    internal sealed class ImportPage : UserControl, IPage
    {
        private readonly IPageHost _host;
        private readonly Workspace _ws;
        private readonly List<SourceFile> _files = new List<SourceFile>();
        private readonly Dictionary<SourceFile, string> _status = new Dictionary<SourceFile, string>();
        private ImportTargetResolver _resolver;
        private bool _suppressCheckEvent;
        private string _scannedDirectory; // 当前列表来自哪个目录

        private TextBox _txtSourceDir;
        private CheckBox _chkRecursive;
        private ComboBox _cboDefaultLib;
        private Label _lblNewLib;
        private ListView _lvFiles;
        private Label _lblCount;
        private CheckBox _chkBackup;
        private RadioButton _rbBatch;
        private RadioButton _rbOneByOne;
        private CheckBox _chkRebuild;
        private Button _btnScan;
        private Button _btnImport;
        private TextBox _txtLog;

        public ImportPage(IPageHost host)
        {
            _host = host;
            _ws = host.Workspace;
            Dock = DockStyle.Fill;
            AllowDrop = true;
            BuildUi();
            _ws.Changed += (s, e) => OnLibrariesChanged();
            _ws.DirectoriesChanged += (s, e) => OnDirectoriesChanged();
            _host.BusyChanged += (s, e) => UpdateBusy();
        }

        #region 界面

        private void BuildUi()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(6) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 140));

            // 源码目录（公共设置）
            _txtSourceDir = Ui.ReadOnlyPath();
            _chkRecursive = new CheckBox { Text = "包含子目录", AutoSize = true, Anchor = AnchorStyles.Left };
            _btnScan = Ui.Button("扫描", async (s, e) => await ScanAsync());
            root.Controls.Add(Ui.Row("源码目录：", _txtSourceDir,
                Ui.Button("更改...", (s, e) => _host.ShowSettings()), _chkRecursive, _btnScan), 0, 0);

            // 默认目标、新建 PBL 目录（公共设置，只显示）
            var targetRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true };
            _cboDefaultLib = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
            _cboDefaultLib.SelectedIndexChanged += (s, e) => { ResolveTargets(false); RefreshList(); };
            _lblNewLib = new Label { AutoSize = true, Margin = new Padding(16, 7, 0, 0), ForeColor = SystemColors.GrayText };
            targetRow.Controls.Add(Ui.FlowLabel("新对象默认导入到："));
            targetRow.Controls.Add(_cboDefaultLib);
            targetRow.Controls.Add(_lblNewLib);
            root.Controls.Add(targetRow, 0, 1);

            // 文件列表
            var grp = new GroupBox { Text = "源码文件（目标 PBL：xxx_pbl 目录 → xxx.pbl，未加载则在“新建 PBL 目录”中新建；其他目录 → 同名对象所在 PBL / 默认 PBL。右键可手工指定）", Dock = DockStyle.Fill };
            var listLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            listLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            listLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var listTools = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
            _lblCount = new Label { AutoSize = true, Margin = new Padding(12, 8, 3, 0) };
            listTools.Controls.Add(Ui.Button("全选", (s, e) => SetAllChecked(f => true)));
            listTools.Controls.Add(Ui.Button("全不选", (s, e) => SetAllChecked(f => false)));
            listTools.Controls.Add(Ui.Button("只选失败的", (s, e) => SetAllChecked(f => StatusOf(f).StartsWith("失败") || StatusOf(f).StartsWith("整批"))));
            listTools.Controls.Add(_lblCount);
            _lvFiles = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                CheckBoxes = true,
                FullRowSelect = true,
                HideSelection = false,
                ShowItemToolTips = true,
            };
            _lvFiles.Columns.Add("文件", 260);
            _lvFiles.Columns.Add("对象名", 180);
            _lvFiles.Columns.Add("类型", 90);
            _lvFiles.Columns.Add("编码", 80);
            _lvFiles.Columns.Add("目标 PBL", 320);
            _lvFiles.Columns.Add("状态", 180);
            _lvFiles.ItemChecked += (s, e) =>
            {
                if (_suppressCheckEvent) return;
                ((SourceFile)e.Item.Tag).Checked = e.Item.Checked;
                UpdateCount();
            };
            _lvFiles.ContextMenuStrip = BuildTargetMenu();
            listLayout.Controls.Add(listTools, 0, 0);
            listLayout.Controls.Add(_lvFiles, 0, 1);
            grp.Controls.Add(listLayout);
            root.Controls.Add(grp, 0, 2);

            // 选项与按钮
            var opt = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true };
            _chkBackup = Ui.Check("导入前备份 PBL");
            var modePanel = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0) };
            _rbBatch = new RadioButton { Text = "整批导入（自动处理对象间依赖）", AutoSize = true, Margin = new Padding(3, 7, 6, 0) };
            _rbOneByOne = new RadioButton { Text = "逐个导入（逐个显示结果，多轮重试）", AutoSize = true, Margin = new Padding(3, 7, 12, 0) };
            modePanel.Controls.Add(_rbBatch);
            modePanel.Controls.Add(_rbOneByOne);
            _chkRebuild = Ui.Check("导入后全量重建");
            _btnImport = new Button { Text = "开始导入", AutoSize = true, Margin = new Padding(12, 3, 3, 3) };
            _btnImport.Click += async (s, e) => await ImportAsync();
            opt.Controls.Add(_chkBackup);
            opt.Controls.Add(modePanel);
            opt.Controls.Add(_chkRebuild);
            opt.Controls.Add(_btnImport);
            root.Controls.Add(opt, 0, 3);

            _txtLog = Ui.LogBox();
            root.Controls.Add(_txtLog, 0, 4);
            Controls.Add(root);

            // 拖入目录：设为源码目录并扫描
            DragEnter += (s, e) =>
            {
                if (!_host.IsBusy() && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
            };
            DragDrop += async (s, e) =>
            {
                var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
                var dir = paths == null ? null : paths.FirstOrDefault(Directory.Exists);
                if (dir == null) return;
                _ws.SourceDirectory = dir;
                _host.SaveSettings();
                await ScanAsync();
            };
        }

        private ContextMenuStrip BuildTargetMenu()
        {
            var menu = new ContextMenuStrip();
            var setTarget = new ToolStripMenuItem("设置所选文件的目标 PBL");
            menu.Items.Add(setTarget);
            menu.Items.Add("恢复自动匹配", null, (s, e) =>
            {
                foreach (var f in SelectedFiles()) f.TargetSource = TargetSource.None;
                ResolveTargets(false);
                RefreshList();
            });
            menu.Opening += (s, e) =>
            {
                e.Cancel = _host.IsBusy() || _lvFiles.SelectedItems.Count == 0;
                setTarget.DropDownItems.Clear(); // 库列表可能已在“设置”页修改
                foreach (var lib in _ws.Libraries)
                {
                    string path = lib;
                    setTarget.DropDownItems.Add(Path.GetFileName(path), null, (s2, e2) => SetSelectedTarget(path));
                }
            };
            return menu;
        }

        public void LoadSettings(AppSettings settings)
        {
            _chkRecursive.Checked = settings.ImportRecursive;
            _chkBackup.Checked = settings.ImportBackup;
            _rbOneByOne.Checked = settings.ImportOneByOne;
            _rbBatch.Checked = !settings.ImportOneByOne;
            _chkRebuild.Checked = settings.ImportRebuild;
            OnLibrariesChanged();
            OnDirectoriesChanged();
        }

        public void SaveSettings(AppSettings settings)
        {
            settings.ImportRecursive = _chkRecursive.Checked;
            settings.ImportBackup = _chkBackup.Checked;
            settings.ImportOneByOne = _rbOneByOne.Checked;
            settings.ImportRebuild = _chkRebuild.Checked;
        }

        /// <summary>库列表 / 对象目录 / 当前应用变化：更新默认 PBL 下拉框，重新匹配目标。</summary>
        private void OnLibrariesChanged()
        {
            _resolver = new ImportTargetResolver(_ws.Libraries.ToList(), _ws.FindLibraryOf);
            var selected = _cboDefaultLib.SelectedItem as LibItem;
            _cboDefaultLib.Items.Clear();
            _cboDefaultLib.Items.Add(new LibItem(null));
            foreach (var lib in _ws.Libraries)
            {
                int i = _cboDefaultLib.Items.Add(new LibItem(lib));
                if (selected != null && string.Equals(selected.Path, lib, StringComparison.OrdinalIgnoreCase)) _cboDefaultLib.SelectedIndex = i;
            }
            if (_cboDefaultLib.SelectedIndex < 0) _cboDefaultLib.SelectedIndex = 0; // 会触发重新匹配
            UpdateNewLibLabel();
            ResolveTargets(true);
            RefreshList();
        }

        private void OnDirectoriesChanged()
        {
            _txtSourceDir.Text = _ws.SourceDirectory;
            UpdateNewLibLabel();
            if (_files.Count > 0 && !string.Equals(_scannedDirectory, _ws.SourceDirectory, StringComparison.OrdinalIgnoreCase))
            {
                _files.Clear();
                _status.Clear();
                Log("源码目录已更改为 " + _ws.SourceDirectory + "，请重新扫描。");
            }
            ResolveTargets(false);
            RefreshList();
        }

        private void UpdateNewLibLabel()
        {
            string dir = _ws.EffectiveNewLibraryDirectory;
            _lblNewLib.Text = string.Format("新建 PBL 目录：{0}    写回 PBT：{1}（在“设置”页修改）",
                string.IsNullOrEmpty(dir) ? "（无）" : dir,
                _ws.PbtPath == null ? "无 PBT" : _ws.UpdatePbt ? Path.GetFileName(_ws.PbtPath) : "否");
        }

        private void UpdateBusy()
        {
            bool busy = _host.IsBusy();
            foreach (var c in new Control[] { _btnScan, _btnImport, _cboDefaultLib, _chkRecursive, _chkBackup, _rbBatch, _rbOneByOne, _chkRebuild })
                c.Enabled = !busy;
        }

        #endregion

        #region 扫描与目标匹配

        public async Task<bool> ScanAsync(bool preserveSelection = false)
        {
            if (_host.IsBusy()) return false;
            string dir = _ws.SourceDirectory;
            if (!Directory.Exists(dir))
            {
                MessageBox.Show(this, string.IsNullOrEmpty(dir) ? "请先在“设置”页选择源码目录。" : "源码目录不存在：" + dir,
                    Ui.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            CancellationToken token;
            if (!_host.TryBeginTask("扫描源码", false, out token)) return false;
            _host.SetStatus("正在扫描...");
            string status = null;
            try
            {
                bool recursive = _chkRecursive.Checked;
                var scan = await Task.Run(() => ImportPipeline.Scan(dir, recursive));
                var previous = _files.ToList();
                _files.Clear();
                _status.Clear();
                _files.AddRange(scan.Files);
                _scannedDirectory = dir;
                if (preserveSelection) ImportPipeline.CarryOverSelection(_files, previous);
                ResolveTargets(true);
                RefreshList();
                foreach (var err in scan.Errors) Log("读取失败：" + err);
                foreach (var w in scan.Warnings) Log(w);
                Log(string.Format("扫描 {0}：找到 {1} 个源码文件，目录与 PBL 对应关系：", dir, _files.Count));
                foreach (var line in Resolver.DescribeFolders(dir, _files)) Log(line);
                status = string.Format("找到 {0} 个源码文件", _files.Count);
                return scan.Errors.Count == 0;
            }
            catch (Exception ex)
            {
                Log("错误：" + ex.Message);
                return false;
            }
            finally
            {
                _host.EndTask(status);
            }
        }

        /// <summary>目标匹配规则（与公共设置中的新建 PBL 目录、界面上的默认 PBL 保持同步）。</summary>
        private ImportTargetResolver Resolver
        {
            get
            {
                _resolver.NewLibraryDirectory = _ws.EffectiveNewLibraryDirectory;
                var defaultLib = _cboDefaultLib.SelectedItem as LibItem;
                _resolver.DefaultLibrary = defaultLib != null ? defaultLib.Path : null;
                return _resolver;
            }
        }

        private void ResolveTargets(bool all)
        {
            if (_resolver != null) Resolver.Resolve(_files, all);
        }

        private void SetSelectedTarget(string lib)
        {
            foreach (var f in SelectedFiles())
            {
                f.TargetLibrary = lib;
                f.TargetSource = TargetSource.Manual;
            }
            RefreshList();
        }

        private IEnumerable<SourceFile> SelectedFiles()
        {
            return _lvFiles.SelectedItems.Cast<ListViewItem>().Select(i => (SourceFile)i.Tag).ToList();
        }

        #endregion

        #region 列表

        private string StatusOf(SourceFile f)
        {
            string s;
            return _status.TryGetValue(f, out s) ? s : string.Empty;
        }

        private void RefreshList()
        {
            if (_resolver == null) return;
            var items = _files.Select(f => new ListViewItem(new[]
            {
                f.RelativePath,
                f.Name,
                PbObjectTypes.GetDisplayName(f.Type) + (f.BinarySection != null ? " + OLE" : string.Empty),
                f.EncodingName,
                TargetText(f),
                StatusOf(f),
            })
            {
                Tag = f,
                Checked = f.Checked,
                ToolTipText = f.FilePath,
                ForeColor = f.TargetLibrary == null ? Color.Firebrick
                    : _resolver.IsDuplicateElsewhere(f) ? Color.DarkOrange
                    : SystemColors.WindowText,
            }).ToArray();

            _suppressCheckEvent = true;
            _lvFiles.BeginUpdate();
            try
            {
                _lvFiles.Items.Clear();
                _lvFiles.Items.AddRange(items);
            }
            finally
            {
                _lvFiles.EndUpdate();
                _suppressCheckEvent = false;
            }
            UpdateCount();
        }

        private string TargetText(SourceFile f)
        {
            if (f.TargetLibrary == null) return "（未找到对应 PBL）";
            string name = Path.GetFileName(f.TargetLibrary);
            string how = f.TargetSource == TargetSource.Manual ? "手工，" : string.Empty;
            if (f.TargetSource == TargetSource.NewLibrary)
            {
                how = File.Exists(f.TargetLibrary) ? "未加载的 PBL，" : "将新建 PBL，";
                if (_resolver.IsDuplicateElsewhere(f))
                    return name + "（" + how + "⚠ " + Path.GetFileName(_resolver.ExistingLibrary(f)) + " 中已有同名对象）";
                return name + "（" + how.TrimEnd('，') + "）";
            }
            if (_resolver.IsOverwrite(f)) return name + "（" + how + "覆盖）";
            if (_resolver.IsDuplicateElsewhere(f))
                return name + "（" + how + "新建，⚠ " + Path.GetFileName(_resolver.ExistingLibrary(f)) + " 中已有同名对象）";
            return name + "（" + how + "新建）";
        }

        private void UpdateFileStatus(SourceFile f, string status)
        {
            _status[f] = status;
            foreach (ListViewItem item in _lvFiles.Items)
            {
                if (item.Tag == f)
                {
                    item.SubItems[5].Text = status;
                    item.ForeColor = status.StartsWith("成功") ? Color.ForestGreen
                        : status.StartsWith("失败") || status.StartsWith("整批") ? Color.Firebrick
                        : SystemColors.WindowText;
                    if (!status.StartsWith("成功")) item.EnsureVisible();
                    break;
                }
            }
        }

        private void SetAllChecked(Func<SourceFile, bool> getValue)
        {
            foreach (var f in _files) f.Checked = getValue(f);
            RefreshList();
        }

        private void UpdateCount()
        {
            _lblCount.Text = string.Format("共 {0} 个文件，已勾选 {1}", _files.Count, _files.Count(f => f.Checked));
        }

        #endregion

        #region 导入

        public async Task ImportAsync()
        {
            if (_host.IsBusy()) return;
            if (_ws.Libraries.Count == 0)
            {
                MessageBox.Show(this, "请先在“设置”页添加应用的全部 PBL（建议“从 PBT 添加”）。\r\n导入需要完整的库列表和 Application 对象才能编译。",
                    Ui.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (_files.Count == 0 && !await ScanAsync()) return;

            var app = _ws.Application;
            var plan = ImportPipeline.Plan(_files.Where(f => f.Checked).ToList(), Resolver,
                app != null ? app.LibraryPath : null, app != null ? app.Name : null,
                new ImportPlanSettings
                {
                    Backup = _chkBackup.Checked,
                    OneByOne = _rbOneByOne.Checked,
                    RebuildAfter = _chkRebuild.Checked,
                });
            if (plan.Error != null)
            {
                MessageBox.Show(this, plan.Error, Ui.Title, MessageBoxButtons.OK,
                    plan.Files.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                return;
            }

            bool updatePbt = _ws.UpdatePbt && _ws.PbtPath != null;
            string confirm = string.Format(
                "将导入 {0} 个对象，其中 {1} 个会覆盖 PBL 中已有的同名对象：\r\n{2}\r\n\r\n{3}" +
                "请先在 PowerBuilder 中关闭这些 PBL。{4}\r\n\r\n是否继续？",
                plan.Files.Count, plan.OverwriteCount, string.Join("\r\n", plan.PerLibrary),
                (plan.DuplicateElsewhereCount > 0
                    ? string.Format("⚠ 有 {0} 个对象在另一个 PBL 中已有同名对象（橙色显示），导入后库列表中会出现重名对象。\r\n\r\n", plan.DuplicateElsewhereCount)
                    : string.Empty)
                + (plan.NewLibraries.Count > 0
                    ? string.Format("将新建 {0} 个 PBL，{1}。\r\n\r\n", plan.LibrariesToCreate.Count,
                        updatePbt ? "并加入 " + Path.GetFileName(_ws.PbtPath) + " 的库列表（会先备份 PBT）"
                                  : "不写回 PBT，需在 IDE 中手工加入库列表")
                    : string.Empty),
                _chkBackup.Checked ? "导入前会自动备份 PBL。" : "注意：未勾选备份，覆盖后无法恢复。");
            if (MessageBox.Show(this, confirm, Ui.Title, MessageBoxButtons.YesNo,
                    _chkBackup.Checked ? MessageBoxIcon.Question : MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            if (!_host.EnsureOrca(Log)) return;

            CancellationToken token;
            if (!_host.TryBeginTask("导入", true, out token)) return;
            _host.SaveSettings();
            foreach (var f in plan.Files) UpdateFileStatus(f, "等待");
            _host.SetProgress(0, plan.Files.Count);
            _host.SetStatus(string.Format("正在导入 {0} 个对象...", plan.Files.Count));
            Log(string.Format("开始导入 {0} 个对象（应用 {1}，{2}）", plan.Files.Count, app.Name, plan.Options.OneByOne ? "逐个导入" : "整批导入"));

            var progress = new Progress<ImportProgress>(p =>
            {
                _host.SetProgress(p.Done, p.Total);
                if (p.Current != null) _host.SetStatus(string.Format("导入中 {0}/{1}：{2}", p.Done, p.Total, p.Current));
                if (p.File != null && p.Status != null) UpdateFileStatus(p.File, p.Status);
                if (p.Message != null) Log(p.Message);
            });

            string result = null;
            Exception error = null;
            ImportSummary summary = null;
            var watch = Stopwatch.StartNew();
            try
            {
                summary = await Task.Run(() => ImportPipeline.Execute(plan, progress, token));
                result = string.Format("{0}：成功 {1}，失败 {2}，用时 {3:F1} 秒",
                    summary.Cancelled ? "已取消" : "导入完成", summary.Succeeded, summary.Failed, watch.Elapsed.TotalSeconds);
                Log(result);
            }
            catch (Exception ex)
            {
                error = ex;
                Log("错误：" + ex.Message);
            }
            finally
            {
                // 出错前可能已新建了 PBL，同样要登记；导入后对象目录已变，重新读取
                try
                {
                    var added = ImportPipeline.ExistingNewLibraries(plan, null);
                    foreach (var m in ImportPipeline.RegisterInPbt(added, _ws.PbtPath, _ws.UpdatePbt)) Log(m);
                    foreach (var lib in added) Log("加入新 PBL：" + lib);
                    if ((summary != null && summary.Succeeded > 0) || added.Count > 0)
                    {
                        Log("重新读取 PBL 目录");
                        await _host.ReloadLibrariesAsync(added, Log);
                    }
                }
                catch (Exception ex)
                {
                    Log("错误：重新读取 PBL 失败：" + ex.Message);
                }
                ImportPipeline.SaveLog(_ws.SourceDirectory, _txtLog.Text);
                _host.EndTask(result ?? "导入出错");
            }

            if (error != null)
                MessageBox.Show(this, error.Message, Ui.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            else
                MessageBox.Show(this, result, Ui.Title, MessageBoxButtons.OK,
                    summary.Failed > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        #endregion

        private void Log(string message)
        {
            Ui.Append(_txtLog, message);
        }

        private sealed class LibItem
        {
            public string Path { get; private set; }

            public LibItem(string path)
            {
                Path = path;
            }

            public override string ToString()
            {
                return Path == null ? "（不指定）" : System.IO.Path.GetFileName(Path);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using PblBridge.Export;
using PblBridge.Orca;

namespace PblBridge.UI
{
    /// <summary>“设置”页：导出、导入、运行共用的 ORCA 目录、PBL 库列表、当前应用和目录。</summary>
    internal sealed class SettingsPage : UserControl, IPage
    {
        private readonly IPageHost _host;
        private readonly Workspace _ws;
        private bool _suppress;

        private TextBox _txtOrcaDir;
        private ListBox _lstLibraries;
        private Label _lblPbt;
        private ComboBox _cboApp;
        private TextBox _txtSourceDir;
        private TextBox _txtNewLibDir;
        private CheckBox _chkUpdatePbt;
        private TextBox _txtLog;
        private Control[] _busyDisabled;

        public SettingsPage(IPageHost host)
        {
            _host = host;
            _ws = host.Workspace;
            Dock = DockStyle.Fill;
            BuildUi();
            _ws.Changed += (s, e) => RefreshFromWorkspace();
            _ws.DirectoriesChanged += (s, e) => RefreshDirectories();
            _host.BusyChanged += (s, e) => UpdateBusy();
        }

        #region 界面

        private void BuildUi()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(6) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 130));

            // ---- 环境 ----
            var grpEnv = new GroupBox { Text = "环境", Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            _txtOrcaDir = new TextBox();
            _txtOrcaDir.TextChanged += (s, e) => _ws.OrcaDirectory = _txtOrcaDir.Text.Trim();
            var orcaRow = Ui.Row("PB7 ORCA 目录：", _txtOrcaDir,
                Ui.Button("浏览...", (s, e) => Ui.BrowseFolder(this, _txtOrcaDir, "选择包含 pborc70.dll 的 PB7 目录", false)),
                Ui.Button("自动查找", (s, e) => DetectOrcaDirectory(true)));
            orcaRow.Dock = DockStyle.Top;
            grpEnv.Controls.Add(orcaRow);
            root.Controls.Add(grpEnv, 0, 0);

            // ---- 工程：库列表、当前应用 ----
            var grpLib = new GroupBox { Text = "工程（库列表顺序即 PB 的查找顺序）", Dock = DockStyle.Fill };
            var libLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            libLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            libLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            libLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            libLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var libTools = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true };
            var btnAddPbl = Ui.Button("添加 PBL...", async (s, e) => await OnAddPblAsync());
            var btnAddPbt = Ui.Button("从 PBT 添加...", async (s, e) => await OnAddPbtAsync());
            var btnRemove = Ui.Button("移除所选", (s, e) => RemoveSelected());
            var btnUp = Ui.Button("上移", (s, e) => MoveSelected(-1));
            var btnDown = Ui.Button("下移", (s, e) => MoveSelected(1));
            var btnClear = Ui.Button("清空", (s, e) => { if (!_host.IsBusy()) _ws.ClearLibraries(); _host.SaveSettings(); });
            var btnReload = Ui.Button("重新读取", async (s, e) => await ReloadAsync());
            libTools.Controls.AddRange(new Control[] { btnAddPbl, btnAddPbt, btnRemove, btnUp, btnDown, btnClear, btnReload });
            _lstLibraries = new ListBox
            {
                Dock = DockStyle.Fill,
                SelectionMode = SelectionMode.MultiExtended,
                HorizontalScrollbar = true,
                IntegralHeight = false,
            };
            _lblPbt = new Label { AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
            _cboApp = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360 };
            _cboApp.SelectedIndexChanged += (s, e) =>
            {
                if (_suppress) return;
                var app = _cboApp.SelectedItem as AppItem;
                if (app != null) _ws.SetApplication(app.Entry);
            };
            var appRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
            appRow.Controls.Add(Ui.FlowLabel("当前应用："));
            appRow.Controls.Add(_cboApp);
            appRow.Controls.Add(Ui.FlowLabel("导入编译和运行都用它", 12));
            libLayout.Controls.Add(libTools, 0, 0);
            libLayout.Controls.Add(_lstLibraries, 0, 1);
            libLayout.Controls.Add(_lblPbt, 0, 2);
            libLayout.Controls.Add(appRow, 0, 3);
            grpLib.Controls.Add(libLayout);
            root.Controls.Add(grpLib, 0, 1);

            // ---- 目录 ----
            var grpDir = new GroupBox { Text = "目录", Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var dirLayout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 3 };
            _txtSourceDir = new TextBox();
            _txtSourceDir.TextChanged += (s, e) => { if (!_suppress) _ws.SourceDirectory = _txtSourceDir.Text; };
            _txtNewLibDir = new TextBox();
            _txtNewLibDir.TextChanged += (s, e) => { if (!_suppress) _ws.NewLibraryDirectory = _txtNewLibDir.Text; };
            _chkUpdatePbt = Ui.Check("导入时新建的 PBL 写回 PBT 的库列表（修改前自动备份 PBT）");
            _chkUpdatePbt.CheckedChanged += (s, e) => { if (!_suppress) _ws.UpdatePbt = _chkUpdatePbt.Checked; };
            dirLayout.Controls.Add(Ui.Row("源码目录：", _txtSourceDir,
                Ui.Button("浏览...", (s, e) => Ui.BrowseFolder(this, _txtSourceDir, "选择源码目录（导出到这里，也从这里导入；其下是 xxx_pbl 子目录）")),
                Ui.Button("打开", (s, e) => Ui.OpenFolder(_ws.SourceDirectory))), 0, 0);
            dirLayout.Controls.Add(Ui.Row("新建 PBL 目录：", _txtNewLibDir,
                Ui.Button("浏览...", (s, e) => Ui.BrowseFolder(this, _txtNewLibDir, "选择导入时新建 PBL 的存放目录")),
                Ui.FlowLabel("留空 = 当前应用 PBL 所在目录", 6)), 0, 1);
            dirLayout.Controls.Add(_chkUpdatePbt, 0, 2);
            grpDir.Controls.Add(dirLayout);
            root.Controls.Add(grpDir, 0, 2);

            var checkRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            checkRow.Controls.Add(Ui.Button("检查设置", (s, e) => RunCheck()));
            checkRow.Controls.Add(Ui.FlowLabel("确认 ORCA、PBL、当前应用和目录是否可用", 6));
            root.Controls.Add(checkRow, 0, 3);

            _txtLog = Ui.LogBox();
            root.Controls.Add(_txtLog, 0, 4);
            Controls.Add(root);

            _busyDisabled = new Control[] { orcaRow, btnAddPbl, btnAddPbt, btnRemove, btnUp, btnDown, btnClear, btnReload, _cboApp };
        }

        public void LoadSettings(AppSettings settings)
        {
            _suppress = true;
            try
            {
                _txtOrcaDir.Text = _ws.OrcaDirectory;
                if (string.IsNullOrWhiteSpace(_txtOrcaDir.Text)) DetectOrcaDirectory(false);
            }
            finally
            {
                _suppress = false;
            }
            RefreshFromWorkspace();
            RefreshDirectories();
        }

        public void SaveSettings(AppSettings settings)
        {
            // 公共设置都在 Workspace 中，由主窗口统一保存
        }

        private void RefreshFromWorkspace()
        {
            var selected = new HashSet<string>(_lstLibraries.SelectedItems.Cast<LibraryItem>().Select(l => l.Path), StringComparer.OrdinalIgnoreCase);
            _lstLibraries.BeginUpdate();
            try
            {
                _lstLibraries.Items.Clear();
                foreach (var lib in _ws.Libraries)
                {
                    int i = _lstLibraries.Items.Add(new LibraryItem(lib, _ws.EntryCount(lib)));
                    if (selected.Contains(lib)) _lstLibraries.SetSelected(i, true);
                }
            }
            finally
            {
                _lstLibraries.EndUpdate();
            }
            _lblPbt.Text = _ws.PbtPath != null ? "PBT：" + _ws.PbtPath : "PBT：（未从 PBT 添加，导入新建的 PBL 需在 IDE 中手工加入库列表）";

            _suppress = true;
            try
            {
                _cboApp.Items.Clear();
                var current = _ws.ApplicationOrDefault;
                foreach (var app in _ws.Applications)
                {
                    int i = _cboApp.Items.Add(new AppItem(app));
                    if (app == current) _cboApp.SelectedIndex = i;
                }
            }
            finally
            {
                _suppress = false;
            }
            // 保存的应用已不在库列表中时，改用第一个
            if (_ws.Application == null && _ws.ApplicationOrDefault != null) _ws.SetApplication(_ws.ApplicationOrDefault);
        }

        private void RefreshDirectories()
        {
            _suppress = true;
            try
            {
                if (_txtSourceDir.Text.Trim() != _ws.SourceDirectory) _txtSourceDir.Text = _ws.SourceDirectory;
                if (_txtNewLibDir.Text.Trim() != _ws.NewLibraryDirectory) _txtNewLibDir.Text = _ws.NewLibraryDirectory;
                _chkUpdatePbt.Checked = _ws.UpdatePbt;
            }
            finally
            {
                _suppress = false;
            }
        }

        private void UpdateBusy()
        {
            bool busy = _host.IsBusy();
            foreach (var c in _busyDisabled) c.Enabled = !busy;
        }

        #endregion

        #region ORCA

        private void DetectOrcaDirectory(bool interactive)
        {
            string dir = OrcaLoader.DetectPbDirectory();
            if (dir != null)
            {
                _txtOrcaDir.Text = dir;
                Log("找到 pborc70.dll：" + dir);
            }
            else if (interactive)
            {
                MessageBox.Show(this, "没有在常见位置和 PATH 中找到 pborc70.dll，请手动选择 PB7 安装目录（通常是 Sybase\\Shared\\PowerBuilder）。",
                    Ui.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        #endregion

        #region 库列表

        private async Task OnAddPblAsync()
        {
            using (var dlg = new OpenFileDialog
            {
                Title = "选择 PBL 文件",
                Filter = "PowerBuilder 库 (*.pbl)|*.pbl|所有文件 (*.*)|*.*",
                Multiselect = true,
            })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    await AddLibrariesAsync(dlg.FileNames);
            }
        }

        private async Task OnAddPbtAsync()
        {
            using (var dlg = new OpenFileDialog
            {
                Title = "选择 PB7 目标文件",
                Filter = "PowerBuilder 目标 (*.pbt)|*.pbt|所有文件 (*.*)|*.*",
            })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    await AddFromPbtAsync(dlg.FileName);
            }
        }

        public async Task AddFromPbtAsync(string pbtPath)
        {
            if (_host.IsBusy()) return;
            IList<string> libs, missing;
            try
            {
                libs = _ws.UsePbt(pbtPath, out missing); // 导入时新建的 PBL 可写回这个 PBT
            }
            catch (Exception ex)
            {
                Log("错误：" + ex.Message);
                MessageBox.Show(this, ex.Message, Ui.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            foreach (var m in missing) Log("警告：PBT 中的库不存在：" + m);
            Log(string.Format("从 {0} 读取到 {1} 个库", Path.GetFileName(pbtPath), libs.Count + missing.Count));
            await AddLibrariesAsync(libs);
        }

        public async Task AddLibrariesAsync(IEnumerable<string> paths)
        {
            var newPaths = paths.Select(Path.GetFullPath).Where(p => !_ws.ContainsLibrary(p)).ToList();
            if (newPaths.Count == 0) return;
            if (!_host.EnsureOrca(Log)) return;
            CancellationToken token;
            if (!_host.TryBeginTask("读取 PBL", false, out token)) return;
            string status = null;
            try
            {
                await LoadInTaskAsync(newPaths);
                status = string.Format("已加载 {0} 个 PBL，{1} 个对象", _ws.Libraries.Count, _ws.Entries.Count);
            }
            catch (Exception ex)
            {
                ReportError(ex);
            }
            finally
            {
                _host.EndTask(status);
                _host.SaveSettings();
            }
        }

        /// <summary>重新读取全部 PBL 目录，可追加新 PBL。调用方已开始任务。</summary>
        public async Task ReloadInTaskAsync(IEnumerable<string> extraLibraries, Action<string> log)
        {
            var paths = _ws.Libraries.ToList();
            if (extraLibraries != null) paths.AddRange(extraLibraries);
            _ws.ClearLibraries(false);
            await LoadInTaskAsync(paths.Where(File.Exists), log);
            _host.SaveSettings();
        }

        private async Task LoadInTaskAsync(IEnumerable<string> paths, Action<string> log = null)
        {
            log = log ?? Log;
            _host.SetStatus("正在读取 PBL 目录...");
            var result = await _ws.AddLibrariesAsync(paths);
            foreach (var kv in result.Loaded) log(string.Format("已读取 {0}：{1} 个对象", kv.Key, kv.Value));
            foreach (var err in result.Errors) log("错误：" + err);
        }

        private async Task ReloadAsync()
        {
            if (_ws.Libraries.Count == 0 || !_host.EnsureOrca(Log)) return;
            CancellationToken token;
            if (!_host.TryBeginTask("重新读取 PBL", false, out token)) return;
            string status = null;
            try
            {
                await ReloadInTaskAsync(null, Log);
                status = string.Format("已加载 {0} 个 PBL，{1} 个对象", _ws.Libraries.Count, _ws.Entries.Count);
            }
            catch (Exception ex)
            {
                ReportError(ex);
            }
            finally
            {
                _host.EndTask(status);
            }
        }

        private void RemoveSelected()
        {
            if (_host.IsBusy()) return;
            var selected = _lstLibraries.SelectedItems.Cast<LibraryItem>().Select(l => l.Path).ToList();
            if (selected.Count == 0) return;
            _ws.RemoveLibraries(selected);
            _host.SaveSettings();
        }

        private void MoveSelected(int delta)
        {
            if (_host.IsBusy()) return;
            var selected = _lstLibraries.SelectedItems.Cast<LibraryItem>().Select(l => l.Path).ToList();
            if (selected.Count != 1) return;
            _ws.MoveLibrary(selected[0], delta);
            _host.SaveSettings();
        }

        #endregion

        #region 检查

        private void RunCheck()
        {
            Log("---- 检查设置 ----");
            int problems = 0;
            Action<bool, string> item = (ok, text) =>
            {
                Log((ok ? "  ✓ " : "  ✗ ") + text);
                if (!ok) problems++;
            };

            string error, notice;
            bool orca = _host.IsBusy() ? OrcaLoader.IsLoaded : _ws.EnsureOrca(out error, out notice);
            item(orca, orca ? "ORCA：" + OrcaLoader.LoadedPath : "ORCA：无法加载 pborc70.dll（" + _ws.OrcaDirectory + "）");

            var missing = _ws.Libraries.Where(l => !File.Exists(l)).ToList();
            item(_ws.Libraries.Count > 0 && missing.Count == 0,
                _ws.Libraries.Count == 0 ? "库列表为空：请添加 PBL 或从 PBT 添加"
                : missing.Count > 0 ? "库列表中有文件不存在：" + string.Join("；", missing)
                : string.Format("库列表：{0} 个 PBL，{1} 个对象", _ws.Libraries.Count, _ws.Entries.Count));
            var dupNames = _ws.Libraries.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (dupNames.Count > 0) item(false, "库列表中有同名 PBL（运行时无法生成）：" + string.Join("，", dupNames));
            if (_ws.PbtPath != null) item(File.Exists(_ws.PbtPath), "PBT：" + _ws.PbtPath);

            var app = _ws.Application;
            item(app != null, app != null ? string.Format("当前应用：{0}（{1}）", app.Name, app.LibraryPath)
                : "当前应用：库列表中没有 Application 对象，导入和运行都需要它");

            string src = _ws.SourceDirectory;
            if (string.IsNullOrEmpty(src))
                item(false, "源码目录：未设置（导出、导入、运行前导入都需要它）");
            else if (!Directory.Exists(src))
                item(false, "源码目录不存在：" + src + "（导出时会自动创建）");
            else
            {
                int libDirs = Directory.GetDirectories(src).Count(d => Path.GetFileName(d).EndsWith(LibraryFolder.Suffix, StringComparison.OrdinalIgnoreCase));
                item(true, string.Format("源码目录：{0}（{1} 个 xxx_pbl 子目录）", src, libDirs));
            }
            string newDir = _ws.EffectiveNewLibraryDirectory;
            item(!string.IsNullOrEmpty(newDir) && Directory.Exists(newDir), "新建 PBL 目录：" + (string.IsNullOrEmpty(newDir) ? "（无）" : newDir));
            Log(problems == 0 ? "检查完成：全部正常" : "检查完成：" + problems + " 项需要处理");
            _host.SetStatus(problems == 0 ? "设置检查通过" : "设置检查：" + problems + " 项需要处理");
        }

        #endregion

        private void Log(string message)
        {
            Ui.Append(_txtLog, message);
        }

        private void ReportError(Exception ex)
        {
            string msg = ex is DllNotFoundException || ex is BadImageFormatException || ex is EntryPointNotFoundException
                ? "无法调用 pborc70.dll：" + ex.Message
                : ex.Message;
            Log("错误：" + msg);
            MessageBox.Show(this, msg, Ui.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private sealed class LibraryItem
        {
            public string Path { get; private set; }
            public int Count { get; private set; }

            public LibraryItem(string path, int count)
            {
                Path = path;
                Count = count;
            }

            public override string ToString()
            {
                return string.Format("{0}  ({1})    {2}", System.IO.Path.GetFileName(Path), Count, System.IO.Path.GetDirectoryName(Path));
            }
        }

        internal sealed class AppItem
        {
            public LibraryEntry Entry { get; private set; }

            public AppItem(LibraryEntry entry)
            {
                Entry = entry;
            }

            public override string ToString()
            {
                return string.Format("{0}（{1}）", Entry.Name, System.IO.Path.GetFileName(Entry.LibraryPath));
            }
        }
    }

    internal static class PageHostExtensions
    {
        public static bool IsBusy(this IPageHost host)
        {
            return host.RunningTask != null;
        }
    }
}

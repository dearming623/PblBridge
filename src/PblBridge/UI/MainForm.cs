using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PblBridge.UI
{
    /// <summary>
    /// 主窗口：导出 / 导入 / 运行 / 设置 四个页签。各页签的选项和日志互相独立，
    /// 公共部分（ORCA、库列表、当前应用、目录）只在“设置”页修改。
    /// 同一时间只执行一个任务，执行中可以切换页签查看、修改参数。
    /// </summary>
    internal sealed class MainForm : Form, IPageHost
    {
        private readonly AppSettings _settings;
        private readonly Workspace _workspace = new Workspace();
        private CancellationTokenSource _cts;
        private string _runningTask;

        private Label _lblHeader;
        private TabControl _tabs;
        private TabPage _tabRun, _tabSettings;
        private ExportPage _exportPage;
        private ImportPage _importPage;
        private RunPage _runPage;
        private SettingsPage _settingsPage;
        private ToolStripStatusLabel _lblTask;
        private ToolStripStatusLabel _lblStatus;
        private ToolStripProgressBar _progress;
        private ToolStripButton _btnCancel;

        public event EventHandler BusyChanged;

        public MainForm()
        {
            _settings = AppSettings.Load();
            _workspace.Load(_settings);

            Text = "PblBridge — PB7 源码导出 / 导入 / 运行";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1150, 800);
            MinimumSize = new Size(860, 600);
            Font = new Font("Microsoft YaHei UI", 9F);
            AllowDrop = true;
            KeyPreview = true;

            BuildUi();
            foreach (var page in Pages) page.LoadSettings(_settings);
            _workspace.Changed += (s, e) => UpdateHeader();
            _workspace.DirectoriesChanged += (s, e) => UpdateHeader();
            UpdateHeader();

            var previous = _settings.Libraries.Where(File.Exists).ToList();
            Shown += async (s, e) =>
            {
                if (previous.Count > 0) await _settingsPage.AddLibrariesAsync(previous);
                if (_workspace.Libraries.Count == 0) ShowSettings(); // 首次使用先设置
            };
        }

        private IEnumerable<IPage> Pages
        {
            get { return new IPage[] { _settingsPage, _exportPage, _importPage, _runPage }; }
        }

        #region 界面

        private void BuildUi()
        {
            var statusStrip = new StatusStrip();
            _lblTask = new ToolStripStatusLabel { Font = new Font(Font, FontStyle.Bold), Visible = false };
            _lblStatus = new ToolStripStatusLabel("就绪") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            _progress = new ToolStripProgressBar { Size = new Size(240, 16), Visible = false };
            _btnCancel = new ToolStripButton("取消") { Enabled = false, Visible = false };
            _btnCancel.Click += (s, e) =>
            {
                if (_cts == null) return;
                _cts.Cancel();
                _btnCancel.Enabled = false;
                SetStatus("正在取消，等待当前对象完成...");
            };
            statusStrip.Items.AddRange(new ToolStripItem[] { _lblTask, _lblStatus, _progress, _btnCancel });

            _lblHeader = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 26, Padding = new Padding(8, 6, 8, 0), AutoEllipsis = true, Cursor = Cursors.Hand };
            _lblHeader.Click += (s, e) => ShowSettings();

            _exportPage = new ExportPage(this);
            _importPage = new ImportPage(this);
            _runPage = new RunPage(this);
            _settingsPage = new SettingsPage(this);
            _tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 4) };
            AddTab("导出", _exportPage);
            AddTab("导入", _importPage);
            _tabRun = AddTab("运行", _runPage);
            _tabSettings = AddTab("设置", _settingsPage);

            // Dock 顺序：后添加的先停靠，所以 Fill 控件最先添加
            Controls.Add(_tabs);
            Controls.Add(_lblHeader);
            Controls.Add(statusStrip);

            KeyDown += async (s, e) =>
            {
                if (e.KeyCode != Keys.F5) return;
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (_runningTask != null) return;
                _tabs.SelectedTab = _tabRun;
                await _runPage.RunAsync();
            };
            DragEnter += OnDragEnter;
            DragDrop += async (s, e) => await OnDragDropAsync(e);
            FormClosing += OnFormClosing;
        }

        private TabPage AddTab(string text, Control page)
        {
            var tab = new TabPage(text) { Padding = new Padding(2) };
            tab.Controls.Add(page);
            _tabs.TabPages.Add(tab);
            return tab;
        }

        private void UpdateHeader()
        {
            var app = _workspace.Application;
            _lblHeader.Text = string.Format("当前应用：{0}　｜　库列表：{1} 个 PBL，{2} 个对象{3}　｜　源码目录：{4}",
                app != null ? app.Name + "（" + Path.GetFileName(app.LibraryPath) + "）" : "未设置",
                _workspace.Libraries.Count, _workspace.Entries.Count,
                _workspace.PbtPath != null ? "（" + Path.GetFileName(_workspace.PbtPath) + "）" : string.Empty,
                string.IsNullOrEmpty(_workspace.SourceDirectory) ? "未设置" : _workspace.SourceDirectory);
            _lblHeader.ForeColor = app == null || _workspace.SourceDirectory.Length == 0 ? Color.Firebrick : SystemColors.ControlText;
        }

        #endregion

        #region IPageHost

        Workspace IPageHost.Workspace
        {
            get { return _workspace; }
        }

        AppSettings IPageHost.Settings
        {
            get { return _settings; }
        }

        public string RunningTask
        {
            get { return _runningTask; }
        }

        bool IPageHost.TryBeginTask(string name, bool cancellable, out CancellationToken token)
        {
            token = CancellationToken.None;
            if (_runningTask != null)
            {
                MessageBox.Show(this, string.Format("“{0}”正在进行，请等它完成或先在状态栏点“取消”。", _runningTask),
                    Ui.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            _runningTask = name;
            if (cancellable)
            {
                _cts = new CancellationTokenSource();
                token = _cts.Token;
            }
            _lblTask.Text = "正在" + name + "：";
            _lblTask.Visible = true;
            _btnCancel.Visible = cancellable;
            _btnCancel.Enabled = cancellable;
            UseWaitCursor = !cancellable;
            OnBusyChanged();
            return true;
        }

        void IPageHost.EndTask(string status)
        {
            _runningTask = null;
            if (_cts != null)
            {
                _cts.Dispose();
                _cts = null;
            }
            _lblTask.Visible = false;
            _btnCancel.Visible = false;
            _btnCancel.Enabled = false;
            _progress.Visible = false;
            UseWaitCursor = false;
            SetStatus(status ?? "就绪");
            OnBusyChanged();
        }

        public void SetStatus(string text)
        {
            _lblStatus.Text = text;
        }

        void IPageHost.SetProgress(int value, int max)
        {
            if (max <= 0)
            {
                _progress.Visible = false;
                return;
            }
            _progress.Visible = true;
            _progress.Maximum = max;
            _progress.Value = Math.Max(0, Math.Min(value, max));
        }

        bool IPageHost.EnsureOrca(Action<string> log)
        {
            string error, notice;
            bool ok = _workspace.EnsureOrca(out error, out notice);
            if (notice != null && log != null) log(notice);
            if (ok) return true;
            if (log != null) log("错误：" + error);
            MessageBox.Show(this, error + "\r\n\r\n请在“设置”页检查 PB7 ORCA 目录。", Ui.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            ShowSettings();
            return false;
        }

        Task IPageHost.ReloadLibrariesAsync(IEnumerable<string> extraLibraries, Action<string> log)
        {
            return _settingsPage.ReloadInTaskAsync(extraLibraries, log);
        }

        public void ShowSettings()
        {
            _tabs.SelectedTab = _tabSettings;
        }

        public void SaveSettings()
        {
            _workspace.Save(_settings);
            foreach (var page in Pages) page.SaveSettings(_settings);
            _settings.Save();
        }

        private void OnBusyChanged()
        {
            var handler = BusyChanged;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        #endregion

        #region 拖放、关闭

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            if (_runningTask != null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files.Any(IsPblOrPbt)) e.Effect = DragDropEffects.Copy;
        }

        private async Task OnDragDropAsync(DragEventArgs e)
        {
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files == null) return;
            ShowSettings();
            foreach (var pbt in files.Where(f => f.EndsWith(".pbt", StringComparison.OrdinalIgnoreCase)))
                await _settingsPage.AddFromPbtAsync(pbt);
            await _settingsPage.AddLibrariesAsync(files.Where(f => f.EndsWith(".pbl", StringComparison.OrdinalIgnoreCase)));
        }

        private static bool IsPblOrPbt(string file)
        {
            return file.EndsWith(".pbl", StringComparison.OrdinalIgnoreCase)
                   || file.EndsWith(".pbt", StringComparison.OrdinalIgnoreCase);
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (_runningTask != null)
            {
                // 导入进行中关闭会让 PBL 处于不确定状态，只允许先取消
                MessageBox.Show(this, string.Format("“{0}”正在进行，请先在状态栏点“取消”并等待当前对象完成。", _runningTask),
                    Ui.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                e.Cancel = true;
                return;
            }
            SaveSettings();
        }

        #endregion
    }
}

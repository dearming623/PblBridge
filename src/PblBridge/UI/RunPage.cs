using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using PblBridge.Import;
using PblBridge.Run;

namespace PblBridge.UI
{
    /// <summary>“运行”页：（可选）导入源码 → 在副本中全量重建、生成 EXE → 启动。不覆盖现有发布文件。</summary>
    internal sealed class RunPage : UserControl, IPage
    {
        private readonly IPageHost _host;
        private readonly Workspace _ws;

        private Label _lblCommon;
        private TextBox _txtWorkingDir;
        private TextBox _txtArguments;
        private CheckBox _chkImportFirst;
        private CheckBox _chkBackup;
        private NumericUpDown _numKeep;
        private Button _btnRun;
        private TextBox _txtLog;
        private string _lastBuildDir;

        public RunPage(IPageHost host)
        {
            _host = host;
            _ws = host.Workspace;
            Dock = DockStyle.Fill;
            BuildUi();
            _ws.Changed += (s, e) => UpdateCommon();
            _ws.DirectoriesChanged += (s, e) => UpdateCommon();
            _host.BusyChanged += (s, e) => _btnRun.Enabled = !_host.IsBusy();
        }

        private void BuildUi()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(6) };
            for (int i = 0; i < 5; i++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            _lblCommon = new Label { AutoSize = true, Margin = new Padding(3, 4, 3, 8), ForeColor = SystemColors.GrayText };
            root.Controls.Add(_lblCommon, 0, 0);

            _txtWorkingDir = new TextBox();
            root.Controls.Add(Ui.Row("运行目录：", _txtWorkingDir,
                Ui.Button("浏览...", (s, e) => Ui.BrowseFolder(this, _txtWorkingDir, "选择程序运行目录（配置文件及外部 DLL 所在目录）", false)),
                Ui.Button("打开", (s, e) => Ui.OpenFolder(_txtWorkingDir.Text.Trim()))), 0, 1);
            _txtArguments = new TextBox();
            root.Controls.Add(Ui.Row("启动参数：", _txtArguments), 0, 2);

            var opt = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true };
            _chkImportFirst = Ui.Check("运行前先导入源码目录（全部文件，按 xxx_pbl 目录匹配 PBL）");
            _chkBackup = Ui.Check("导入前备份 PBL");
            _chkImportFirst.CheckedChanged += (s, e) => _chkBackup.Enabled = _chkImportFirst.Checked;
            _numKeep = new NumericUpDown { Minimum = 0, Maximum = 100, Width = 50, Margin = new Padding(3, 4, 3, 0) };
            opt.Controls.Add(_chkImportFirst);
            opt.Controls.Add(_chkBackup);
            opt.Controls.Add(Ui.FlowLabel("只保留最近", 12));
            opt.Controls.Add(_numKeep);
            opt.Controls.Add(Ui.FlowLabel("份运行文件（0 = 全部保留）", 0));
            root.Controls.Add(opt, 0, 3);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            _btnRun = new Button { Text = "运行（F5）", AutoSize = true, Font = new Font(Font, FontStyle.Bold) };
            _btnRun.Click += async (s, e) => await RunAsync();
            buttons.Controls.Add(_btnRun);
            buttons.Controls.Add(Ui.Button("打开运行文件目录", (s, e) => Ui.OpenFolder(_lastBuildDir ?? RunRoot())));
            buttons.Controls.Add(Ui.FlowLabel("在 PBL 副本中全量重建并生成 EXE/PBD，放在应用 PBL 目录下的 .pb7-run\\ 中，不覆盖现有发布文件", 12));
            root.Controls.Add(buttons, 0, 4);

            _txtLog = Ui.LogBox();
            root.Controls.Add(_txtLog, 0, 5);
            Controls.Add(root);
        }

        public void LoadSettings(AppSettings settings)
        {
            _txtWorkingDir.Text = settings.RunWorkingDirectory;
            _txtArguments.Text = settings.RunArguments;
            _chkImportFirst.Checked = settings.RunImportFirst;
            _chkBackup.Checked = settings.RunBackup;
            _chkBackup.Enabled = settings.RunImportFirst;
            _numKeep.Value = Math.Min(_numKeep.Maximum, settings.RunKeepBuilds);
            UpdateCommon();
        }

        public void SaveSettings(AppSettings settings)
        {
            settings.RunWorkingDirectory = _txtWorkingDir.Text.Trim();
            settings.RunArguments = _txtArguments.Text;
            settings.RunImportFirst = _chkImportFirst.Checked;
            settings.RunBackup = _chkBackup.Checked;
            settings.RunKeepBuilds = (int)_numKeep.Value;
        }

        private void UpdateCommon()
        {
            var app = _ws.Application;
            _lblCommon.Text = string.Format("当前应用：{0}    库列表：{1} 个 PBL    源码目录：{2}    （在“设置”页修改）",
                app != null ? app.Name + "（" + Path.GetFileName(app.LibraryPath) + "）" : "未设置",
                _ws.Libraries.Count,
                string.IsNullOrEmpty(_ws.SourceDirectory) ? "未设置" : _ws.SourceDirectory);
            // 运行目录未设置时默认取应用 PBL 所在目录
            if (_txtWorkingDir.Text.Trim().Length == 0 && app != null) _txtWorkingDir.Text = Path.GetDirectoryName(app.LibraryPath);
        }

        private string RunRoot()
        {
            var app = _ws.Application;
            return app == null ? null : Path.Combine(Path.GetDirectoryName(app.LibraryPath), ".pb7-run");
        }

        public async Task RunAsync()
        {
            if (_host.IsBusy()) return;
            var app = _ws.Application;
            string problem =
                _ws.Libraries.Count == 0 ? "请先在“设置”页添加应用的全部 PBL（建议“从 PBT 添加”）。"
                : app == null ? "请先在“设置”页选择当前应用。"
                : !Directory.Exists(_txtWorkingDir.Text.Trim()) ? "请先选择有效的运行目录（程序配置文件及外部 DLL 所在目录）。"
                : _chkImportFirst.Checked && !Directory.Exists(_ws.SourceDirectory) ? "运行前要导入源码，请先在“设置”页选择源码目录，或取消勾选“运行前先导入源码目录”。"
                : null;
            if (problem != null)
            {
                MessageBox.Show(this, problem, Ui.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!_host.EnsureOrca(Log)) return;

            var request = new RunRequest
            {
                ImportFirst = _chkImportFirst.Checked,
                SourceDirectory = _ws.SourceDirectory,
                Recursive = _host.Settings.ImportRecursive,
                Libraries = _ws.Libraries.ToList(),
                FindExisting = _ws.FindLibraryOf,
                NewLibraryDirectory = _ws.EffectiveNewLibraryDirectory,
                PbtPath = _ws.PbtPath,
                UpdatePbt = _ws.UpdatePbt,
                ApplicationLibrary = app.LibraryPath,
                ApplicationName = app.Name,
                Backup = _chkBackup.Checked,
                WorkingDirectory = _txtWorkingDir.Text.Trim(),
                Arguments = _txtArguments.Text,
                KeepBuilds = (int)_numKeep.Value,
            };

            CancellationToken token;
            if (!_host.TryBeginTask("运行", true, out token)) return;
            _host.SaveSettings();
            Log(request.ImportFirst ? "---- 运行：导入源码 → 全量重建 → 生成 EXE → 启动 ----" : "---- 运行：全量重建 → 生成 EXE → 启动 ----");
            _host.SetStatus(request.ImportFirst ? "正在导入源码..." : "正在生成运行文件...");
            var log = new Progress<string>(message => { Log(message); _host.SetStatus(message.Split('\r')[0]); });
            var importProgress = new Progress<ImportProgress>(p =>
            {
                _host.SetProgress(p.Done, p.Total);
                if (p.Current != null) _host.SetStatus(string.Format("导入中 {0}/{1}：{2}", p.Done, p.Total, p.Current));
                if (p.Message != null) Log(p.Message);
            });

            var result = new RunResult();
            Exception error = null;
            var watch = Stopwatch.StartNew();
            try
            {
                await Task.Run(() => RunPipeline.Run(request, result, log, importProgress, token));
                _lastBuildDir = Path.GetDirectoryName(result.Started.Executable);
            }
            catch (OperationCanceledException)
            {
                Log("已取消，程序未启动。");
            }
            catch (Exception ex)
            {
                error = ex;
                Log("错误：" + ex.Message);
            }
            finally
            {
                // 导入过（哪怕没全部成功）对象目录就可能变了；新建的 PBL 要加入库列表
                try
                {
                    if ((result.Import != null && result.Import.Succeeded > 0) || result.NewLibraries.Count > 0)
                    {
                        foreach (var lib in result.NewLibraries) Log("加入新 PBL：" + lib);
                        await _host.ReloadLibrariesAsync(result.NewLibraries, Log);
                    }
                }
                catch (Exception ex)
                {
                    Log("错误：重新读取 PBL 失败：" + ex.Message);
                }
                _host.EndTask(result.Started != null
                    ? string.Format("程序已启动（PID {0}），用时 {1:F1} 秒", result.Started.ProcessId, watch.Elapsed.TotalSeconds)
                    : error != null ? "运行失败" : "已取消");
            }
            if (error != null)
                MessageBox.Show(this, error.Message, Ui.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void Log(string message)
        {
            Ui.Append(_txtLog, message);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    /// <summary>“导出”页：浏览对象，把勾选的对象导出到源码目录。</summary>
    internal sealed class ExportPage : UserControl, IPage
    {
        private readonly IPageHost _host;
        private readonly Workspace _ws;
        private bool _suppressCheckEvent;

        private ListBox _lstLibraries;
        private ComboBox _cboType;
        private TextBox _txtFilter;
        private Label _lblCount;
        private ListView _lvEntries;
        private TextBox _txtOutDir;
        private CheckBox _chkSubfolder;
        private CheckBox _chkHeader;
        private ComboBox _cboEncoding;
        private Button _btnExport;
        private TextBox _txtLog;

        public ExportPage(IPageHost host)
        {
            _host = host;
            _ws = host.Workspace;
            Dock = DockStyle.Fill;
            BuildUi();
            _ws.Changed += (s, e) => RefreshLibraryList();
            _ws.DirectoriesChanged += (s, e) => _txtOutDir.Text = _ws.SourceDirectory;
            _host.BusyChanged += (s, e) => _btnExport.Enabled = !_host.IsBusy();
        }

        #region 界面

        private void BuildUi()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(6) };
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 120));
            root.Controls.Add(BuildBrowser(), 0, 0);
            root.Controls.Add(BuildOptions(), 0, 1);
            _txtLog = Ui.LogBox();
            root.Controls.Add(_txtLog, 0, 2);
            Controls.Add(root);
        }

        private Control BuildBrowser()
        {
            var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
            // 控件有实际尺寸后再设置分隔位置，否则会越界抛异常
            bool splitSet = false;
            Layout += (s, e) =>
            {
                if (splitSet || split.Width < 400) return;
                split.SplitterDistance = 240;
                splitSet = true;
            };

            var grpLib = new GroupBox { Text = "PBL（选中可筛选，未选则显示全部）", Dock = DockStyle.Fill };
            _lstLibraries = new ListBox
            {
                Dock = DockStyle.Fill,
                SelectionMode = SelectionMode.MultiExtended,
                HorizontalScrollbar = true,
                IntegralHeight = false,
            };
            _lstLibraries.SelectedIndexChanged += (s, e) => RefreshEntryList();
            grpLib.Controls.Add(_lstLibraries);
            split.Panel1.Controls.Add(grpLib);

            var grpObj = new GroupBox { Text = "对象", Dock = DockStyle.Fill };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var filter = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            _cboType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
            _cboType.Items.Add(new TypeFilterItem(null));
            foreach (PbObjectType t in Enum.GetValues(typeof(PbObjectType)))
                if (PbObjectTypes.IsExportable(t)) _cboType.Items.Add(new TypeFilterItem(t));
            _cboType.SelectedIndex = 0;
            _cboType.SelectedIndexChanged += (s, e) => RefreshEntryList();
            _txtFilter = new TextBox { Width = 180 };
            _txtFilter.TextChanged += (s, e) => RefreshEntryList();
            _lblCount = new Label { AutoSize = true, Margin = new Padding(12, 8, 3, 0) };
            filter.Controls.Add(Ui.FlowLabel("类型："));
            filter.Controls.Add(_cboType);
            filter.Controls.Add(Ui.FlowLabel("名称包含：", 9));
            filter.Controls.Add(_txtFilter);
            filter.Controls.Add(Ui.Button("全选", (s, e) => SetVisibleChecked(item => true)));
            filter.Controls.Add(Ui.Button("全不选", (s, e) => SetVisibleChecked(item => false)));
            filter.Controls.Add(Ui.Button("反选", (s, e) => SetVisibleChecked(item => !item.Checked)));
            filter.Controls.Add(_lblCount);

            _lvEntries = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                CheckBoxes = true,
                FullRowSelect = true,
                HideSelection = false,
                ShowItemToolTips = true,
            };
            _lvEntries.Columns.Add("对象名", 220);
            _lvEntries.Columns.Add("类型", 95);
            _lvEntries.Columns.Add("PBL", 150);
            _lvEntries.Columns.Add("修改时间", 140);
            _lvEntries.Columns.Add("大小", 70, HorizontalAlignment.Right);
            _lvEntries.Columns.Add("注释", 300);
            _lvEntries.ItemChecked += OnItemChecked;
            _lvEntries.KeyDown += OnEntriesKeyDown;

            var menu = new ContextMenuStrip();
            menu.Items.Add("诊断导出（与 IDE 导出对比）...", null, async (s, e) => await OnDiagnoseAsync());
            menu.Opening += (s, e) => e.Cancel = _host.IsBusy() || _lvEntries.SelectedItems.Count != 1;
            _lvEntries.ContextMenuStrip = menu;

            layout.Controls.Add(filter, 0, 0);
            layout.Controls.Add(_lvEntries, 0, 1);
            grpObj.Controls.Add(layout);
            split.Panel2.Controls.Add(grpObj);
            return split;
        }

        private Control BuildOptions()
        {
            var grp = new GroupBox { Text = "导出设置", Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 2 };

            _txtOutDir = Ui.ReadOnlyPath();
            layout.Controls.Add(Ui.Row("导出到（源码目录）：", _txtOutDir,
                Ui.Button("更改...", (s, e) => _host.ShowSettings()),
                Ui.Button("打开目录", (s, e) => Ui.OpenFolder(_ws.SourceDirectory))), 0, 0);

            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true };
            _chkSubfolder = Ui.Check("每个 PBL 一个子目录（xxx_pbl）");
            _chkHeader = Ui.Check("补充 $PBExportHeader$ 头（可再导入 PB）");
            _cboEncoding = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250 };
            _cboEncoding.Items.AddRange(EncodingOption.All.Cast<object>().ToArray());
            _btnExport = new Button { Text = "导出已勾选对象", AutoSize = true, Margin = new Padding(20, 3, 3, 3) };
            _btnExport.Click += async (s, e) => await ExportAsync();
            flow.Controls.Add(_chkSubfolder);
            flow.Controls.Add(_chkHeader);
            flow.Controls.Add(Ui.FlowLabel("输出编码："));
            flow.Controls.Add(_cboEncoding);
            flow.Controls.Add(_btnExport);
            layout.Controls.Add(flow, 0, 1);
            grp.Controls.Add(layout);
            return grp;
        }

        public void LoadSettings(AppSettings settings)
        {
            _txtOutDir.Text = _ws.SourceDirectory;
            _chkSubfolder.Checked = settings.SubfolderPerLibrary;
            _chkHeader.Checked = settings.AddExportHeader;
            _cboEncoding.SelectedItem = EncodingOption.All.FirstOrDefault(o => o.Key == settings.OutputEncoding) ?? EncodingOption.All[0];
            RefreshLibraryList();
        }

        public void SaveSettings(AppSettings settings)
        {
            settings.SubfolderPerLibrary = _chkSubfolder.Checked;
            settings.AddExportHeader = _chkHeader.Checked;
            var enc = _cboEncoding.SelectedItem as EncodingOption;
            settings.OutputEncoding = enc != null ? enc.Key : EncodingOption.Ansi;
        }

        #endregion

        #region 对象列表

        private void RefreshLibraryList()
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
            RefreshEntryList();
        }

        private void RefreshEntryList()
        {
            var selectedLibs = new HashSet<string>(
                _lstLibraries.SelectedItems.Cast<LibraryItem>().Select(l => l.Path), StringComparer.OrdinalIgnoreCase);
            var typeItem = _cboType.SelectedItem as TypeFilterItem;
            PbObjectType? type = typeItem != null ? typeItem.Type : null;
            string text = _txtFilter.Text.Trim();

            var items = new List<ListViewItem>();
            foreach (var e in _ws.Entries)
            {
                if (selectedLibs.Count > 0 && !selectedLibs.Contains(e.LibraryPath)) continue;
                if (type.HasValue && e.Type != type.Value) continue;
                if (text.Length > 0 && e.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0) continue;
                items.Add(new ListViewItem(new[]
                {
                    e.Name,
                    PbObjectTypes.GetDisplayName(e.Type) + (e.HasBinary ? " + OLE" : string.Empty),
                    Path.GetFileName(e.LibraryPath),
                    e.Modified == DateTime.MinValue ? string.Empty : e.Modified.ToString("yyyy-MM-dd HH:mm:ss"),
                    e.Size.ToString("N0"),
                    e.Comments,
                })
                {
                    Tag = e,
                    Checked = e.Checked,
                    ToolTipText = e.LibraryPath,
                });
            }

            _suppressCheckEvent = true;
            _lvEntries.BeginUpdate();
            try
            {
                _lvEntries.Items.Clear();
                _lvEntries.Items.AddRange(items.ToArray());
            }
            finally
            {
                _lvEntries.EndUpdate();
                _suppressCheckEvent = false;
            }
            UpdateCount();
        }

        private void SetVisibleChecked(Func<ListViewItem, bool> getValue)
        {
            _suppressCheckEvent = true;
            _lvEntries.BeginUpdate();
            try
            {
                foreach (ListViewItem item in _lvEntries.Items)
                {
                    bool value = getValue(item);
                    item.Checked = value;
                    ((LibraryEntry)item.Tag).Checked = value;
                }
            }
            finally
            {
                _lvEntries.EndUpdate();
                _suppressCheckEvent = false;
            }
            UpdateCount();
        }

        private void OnItemChecked(object sender, ItemCheckedEventArgs e)
        {
            if (_suppressCheckEvent) return;
            ((LibraryEntry)e.Item.Tag).Checked = e.Item.Checked;
            UpdateCount();
        }

        private void OnEntriesKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.A)
            {
                foreach (ListViewItem item in _lvEntries.Items) item.Selected = true;
                e.Handled = true;
            }
        }

        private void UpdateCount()
        {
            _lblCount.Text = string.Format("显示 {0} / 共 {1}，已勾选 {2}",
                _lvEntries.Items.Count, _ws.Entries.Count, _ws.Entries.Count(e => e.Checked));
        }

        #endregion

        #region 导出

        /// <summary>源码目录未设置时让用户选择，并写入公共设置。</summary>
        private string EnsureOutputDirectory(string description)
        {
            if (_ws.SourceDirectory.Length > 0) return _ws.SourceDirectory;
            var box = new TextBox();
            if (!Ui.BrowseFolder(this, box, description)) return null;
            _ws.SourceDirectory = box.Text;
            _host.SaveSettings();
            return _ws.SourceDirectory;
        }

        public async Task ExportAsync()
        {
            if (_host.IsBusy()) return;
            var targets = _ws.Entries.Where(e => e.Checked).ToList();
            if (targets.Count == 0)
            {
                MessageBox.Show(this, "没有勾选任何对象。", Ui.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string outDir = EnsureOutputDirectory("选择源码目录（导出到这里，也从这里导入）");
            if (outDir == null) return;
            if (!_host.EnsureOrca(Log)) return;
            _host.SaveSettings();

            var encoding = (EncodingOption)_cboEncoding.SelectedItem;
            var options = BuildExportOptions(outDir);
            CancellationToken token;
            if (!_host.TryBeginTask("导出", true, out token)) return;
            _host.SetProgress(0, targets.Count);
            _host.SetStatus(string.Format("正在导出 {0} 个对象...", targets.Count));
            Log(string.Format("开始导出 {0} 个对象到 {1}（编码：{2}）", targets.Count, outDir, encoding.Text));

            var progress = new Progress<ExportProgress>(p =>
            {
                _host.SetProgress(p.Done, p.Total);
                _host.SetStatus(string.Format("导出中 {0}/{1}：{2}", p.Done, p.Total, p.Current));
                if (p.Message != null) Log(p.Message);
            });

            string status = null;
            var watch = Stopwatch.StartNew();
            try
            {
                var summary = await Task.Run(() => ExportService.Export(targets, options, progress, token));
                string result = string.Format("{0}：成功 {1}（其中含 OLE/二进制数据 {2}{3}），失败 {4}，跳过 {5}，用时 {6:F1} 秒",
                    summary.Cancelled ? "已取消" : "导出完成",
                    summary.Succeeded, summary.WithBinary,
                    summary.BinaryWarnings > 0 ? "，读取 OLE 出错 " + summary.BinaryWarnings : string.Empty,
                    summary.Failed, summary.Skipped, watch.Elapsed.TotalSeconds);
                if (summary.LogFile != null) result += "\r\n完整日志：" + summary.LogFile;
                Log(result);
                status = result.Split('\r')[0];
                _host.EndTask(status);
                MessageBox.Show(this, result, Ui.Title, MessageBoxButtons.OK,
                    summary.Failed > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                _host.EndTask("导出出错");
                ReportError(ex);
            }
        }

        private ExportOptions BuildExportOptions(string outDir)
        {
            return new ExportOptions
            {
                OutputDirectory = outDir,
                SubfolderPerLibrary = _chkSubfolder.Checked,
                AddExportHeader = _chkHeader.Checked,
                OutputEncoding = ((EncodingOption)_cboEncoding.SelectedItem).GetEncoding(),
            };
        }

        /// <summary>对选中的一个对象做诊断导出，可选与 IDE 导出的文件对比。</summary>
        private async Task OnDiagnoseAsync()
        {
            if (_host.IsBusy() || _lvEntries.SelectedItems.Count != 1) return;
            var entry = (LibraryEntry)_lvEntries.SelectedItems[0].Tag;
            string outDir = EnsureOutputDirectory("选择源码目录（诊断文件保存在其下）");
            if (outDir == null) return;
            if (!_host.EnsureOrca(Log)) return;

            string ideFile = null;
            using (var dlg = new OpenFileDialog
            {
                Title = "选择 PB IDE 导出的 " + entry.FileName + " 用于对比（取消则只做诊断导出）",
                Filter = "PB 源码 (*.sr?)|*.sr?|所有文件 (*.*)|*.*",
                FileName = entry.FileName,
            })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK) ideFile = dlg.FileName;
            }

            var options = BuildExportOptions(outDir);
            CancellationToken token;
            if (!_host.TryBeginTask("诊断导出", false, out token)) return;
            _host.SetStatus("正在诊断 " + entry.FileName + "...");
            try
            {
                string dir = null;
                string report = await Task.Run(() =>
                {
                    string d;
                    string rep = ExportDiagnostics.Run(entry, options, outDir, ideFile, out d);
                    dir = d;
                    return rep;
                });
                Log(report.TrimEnd());
                Log("诊断文件已保存到：" + dir + "（请把其中的 report.txt 发给开发人员）");
                Ui.OpenFolder(dir);
            }
            catch (Exception ex)
            {
                ReportError(ex);
            }
            finally
            {
                _host.EndTask("诊断完成");
            }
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
                return string.Format("{0}  ({1})", System.IO.Path.GetFileName(Path), Count);
            }
        }

        private sealed class TypeFilterItem
        {
            public PbObjectType? Type { get; private set; }

            public TypeFilterItem(PbObjectType? type)
            {
                Type = type;
            }

            public override string ToString()
            {
                return Type.HasValue ? PbObjectTypes.GetDisplayName(Type.Value) : "（全部类型）";
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PblBridge.UI
{
    /// <summary>
    /// 主窗口提供给各页签的公共服务：公共状态、全局任务锁、状态栏。
    /// ORCA 是进程内单个 DLL，同一时间只能执行一个任务（导出 / 导入 / 运行 / 读取 PBL）；
    /// 执行中其他页签仍可查看和修改参数，但执行按钮不可用。
    /// </summary>
    internal interface IPageHost
    {
        Workspace Workspace { get; }
        AppSettings Settings { get; }

        /// <summary>正在执行的任务名；空闲时为 null。</summary>
        string RunningTask { get; }

        /// <summary>任务开始或结束时触发。</summary>
        event EventHandler BusyChanged;

        /// <summary>
        /// 开始一个任务。已有任务在执行时提示并返回 false。
        /// cancellable 为 true 时状态栏的“取消”按钮可用，取消信号通过 token 传递。
        /// </summary>
        bool TryBeginTask(string name, bool cancellable, out CancellationToken token);

        void EndTask(string status);

        void SetStatus(string text);

        /// <summary>设置状态栏进度条；max 为 0 时隐藏。</summary>
        void SetProgress(int value, int max);

        /// <summary>确保 pborc70.dll 已加载；失败时提示，返回 false。</summary>
        bool EnsureOrca(Action<string> log);

        /// <summary>重新读取全部 PBL 目录（可追加新 PBL）。在已开始的任务中调用，不再检查任务锁。</summary>
        Task ReloadLibrariesAsync(IEnumerable<string> extraLibraries, Action<string> log);

        /// <summary>切换到“设置”页。</summary>
        void ShowSettings();

        /// <summary>保存全部页签的设置到 settings.ini。</summary>
        void SaveSettings();
    }

    /// <summary>页签：从设置读取、写回设置。</summary>
    internal interface IPage
    {
        void LoadSettings(AppSettings settings);
        void SaveSettings(AppSettings settings);
    }

    internal static class Ui
    {
        public const string Title = "PblBridge";

        public static TextBox LogBox()
        {
            return new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                BackColor = SystemColors.Window,
            };
        }

        public static void Append(TextBox log, string message)
        {
            log.AppendText(string.Format("[{0:HH:mm:ss}] {1}\r\n", DateTime.Now, message));
        }

        public static Label Label(string text)
        {
            return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };
        }

        /// <summary>FlowLayoutPanel 中与输入框对齐的标签。</summary>
        public static Label FlowLabel(string text, int left = 3)
        {
            return new Label { Text = text, AutoSize = true, Margin = new Padding(left, 7, 0, 0) };
        }

        public static CheckBox Check(string text)
        {
            return new CheckBox { Text = text, AutoSize = true, Margin = new Padding(3, 7, 12, 0) };
        }

        public static Button Button(string text, EventHandler click)
        {
            var b = new Button { Text = text, AutoSize = true };
            if (click != null) b.Click += click;
            return b;
        }

        /// <summary>“标签 + 拉伸的输入框 + 若干按钮”一行。</summary>
        public static TableLayoutPanel Row(string label, Control fill, params Control[] buttons)
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 + buttons.Length, Margin = new Padding(0, 0, 0, 2) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var b in buttons) row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fill.Dock = DockStyle.Fill;
            row.Controls.Add(Label(label), 0, 0);
            row.Controls.Add(fill, 1, 0);
            for (int i = 0; i < buttons.Length; i++) row.Controls.Add(buttons[i], 2 + i, 0);
            return row;
        }

        public static bool BrowseFolder(IWin32Window owner, TextBox target, string description, bool showNewFolder = true)
        {
            using (var dlg = new FolderBrowserDialog { Description = description, ShowNewFolderButton = showNewFolder })
            {
                if (Directory.Exists(target.Text)) dlg.SelectedPath = target.Text;
                if (dlg.ShowDialog(owner) != DialogResult.OK) return false;
                target.Text = dlg.SelectedPath;
                return true;
            }
        }

        public static void OpenFolder(string dir)
        {
            if (Directory.Exists(dir)) System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
        }

        /// <summary>只读路径框（公共设置在页签中的显示）。</summary>
        public static TextBox ReadOnlyPath()
        {
            return new TextBox { ReadOnly = true, TabStop = false, BackColor = SystemColors.Control, Dock = DockStyle.Fill };
        }
    }
}

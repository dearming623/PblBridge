using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PblBridge.Cli
{
    internal sealed class CommandContext
    {
        private CliConfig _config;

        public CommandContext(string name, CliArgs args, Output output, CancellationToken token)
        {
            Name = name;
            Args = args;
            Output = output;
            Token = token;
        }

        public string Name { get; private set; }
        public CliArgs Args { get; private set; }
        public Output Output { get; private set; }
        public CancellationToken Token { get; private set; }

        /// <summary>配置文件 + 命令行覆盖（第一次用到时读取）。</summary>
        public CliConfig Config
        {
            get
            {
                if (_config == null)
                {
                    _config = CliConfig.Load(Args);
                    foreach (var w in _config.Warnings) Output.Log("警告：" + w);
                }
                return _config;
            }
        }
    }

    internal sealed class CommandSpec
    {
        public string Name { get; set; }
        public string Summary { get; set; }

        /// <summary>“用法”一行之后的说明。</summary>
        public string Usage { get; set; }

        /// <summary>允许的选项（公共选项之外）。</summary>
        public string[] Options { get; set; } = new string[0];

        /// <summary>最多几个位置参数；-1 不限。</summary>
        public int MaxPositionals { get; set; }

        /// <summary>需要先加载 ORCA（必须在 32 位进程中运行）。</summary>
        public bool NeedsOrca { get; set; } = true;

        public Func<CommandContext, CommandResult> Run { get; set; }
    }

    internal static class Commands
    {
        public static readonly string[] CommonOptions = { "config", "pbt", "orca", "source", "app", "json", "utf8", "quiet", "verbose", "help" };

        private static readonly string[] ImportOptions = { "one-by-one", "no-backup", "no-recursive", "no-update-pbt", "new-lib-dir" };

        public static readonly CommandSpec[] All =
        {
            new CommandSpec
            {
                Name = "version", Summary = "显示版本号和功能列表（不读配置、不加载 ORCA）", NeedsOrca = false,
                Usage = "version\n  也可用 --version。--json 时输出 {ok, command, exitCode, version, features}；\n"
                        + "  所有命令的 --json 结果都带 version 字段。",
                Run = VersionCommand.Run,
            },
            new CommandSpec
            {
                Name = "init", Summary = "在当前目录生成 pblbridge.json 配置文件", NeedsOrca = false,
                Usage = "init [--pbt <文件> | --libraries <PBL,...>] [--source <目录>] [--orca <目录>] [--app <名称>] [--workdir <目录>]\n"
                        + "     [--from-gui] [--force]\n"
                        + "  --libraries  没有 PBT 时（PB7）按 PB 的库搜索顺序列出全部 PBL，逗号分隔或重复使用；\n"
                        + "               应用 PBL 和祖先对象所在的 PBL 都要列出。与 --pbt 不能同时使用\n"
                        + "  --from-gui   没有用选项指定的项，取界面程序（PblBridge.exe）保存的设置\n"
                        + "  --force      覆盖已有的配置文件\n"
                        + "  没有 --pbt 和 --libraries 时，若当前目录只有一个 .pbt 文件则使用它。--config 指定要生成的文件路径。",
                Options = new[] { "from-gui", "force", "new-lib-dir", "workdir", "args", "encoding", "libraries" },
                Run = InitCommand.Run,
            },
            new CommandSpec
            {
                Name = "check", Summary = "检查配置、ORCA、库列表、当前应用和目录",
                Usage = "check\n  有问题时退出码为 2（配置）或 3（环境）。",
                Run = CheckCommand.Run,
            },
            new CommandSpec
            {
                Name = "list", Summary = "列出 PBL 中的对象",
                Usage = "list [对象名...] [--lib <PBL>] [--type <类型>] [--name <对象名>]\n"
                        + "  对象名可带扩展名（w_main.srw）、可用 * ? 通配；--lib/--type/--name 可重复或用逗号分隔。\n"
                        + "  类型：Window/srw DataWindow/srd UserObject/sru Menu/srm Function/srf Structure/srs\n"
                        + "        Query/srq Pipeline/srp Project/srj Application/sra Proxy/srx",
                Options = new[] { "lib", "type", "name" }, MaxPositionals = -1,
                Run = ListCommand.Run,
            },
            new CommandSpec
            {
                Name = "export", Summary = "把对象导出为源码文件",
                Usage = "export [对象名...] [--lib <PBL>] [--type <类型>] [--name <对象名>] [--out <目录>]\n"
                        + "       [--encoding ansi|gbk|utf8|utf8bom] [--flat] [--no-header]\n"
                        + "  不给对象名时导出库列表中的全部对象。默认导出到源码目录，每个 PBL 一个 xxx_pbl 子目录。\n"
                        + "  --flat       不按 PBL 分子目录\n"
                        + "  --no-header  不补 $PBExportHeader$ 头\n"
                        + "  utf8/utf8bom 只供阅读和版本管理；导入能自动识别编码。",
                Options = new[] { "lib", "type", "name", "out", "encoding", "flat", "no-header" }, MaxPositionals = -1,
                Run = ExportCommand.Run,
            },
            new CommandSpec
            {
                Name = "plan", Summary = "预览导入：每个文件导入到哪个 PBL、覆盖还是新建（不修改任何文件）",
                Usage = "plan [文件或目录...] [--default-lib <PBL>] [--new-lib-dir <目录>] [--no-recursive]\n"
                        + "  不给文件时扫描整个源码目录。文件名可用 * ? 通配。\n"
                        + "  目标 PBL：xxx_pbl 目录 → 已加载的 xxx.pbl（没有则在新建 PBL 目录中新建）；\n"
                        + "  其他目录 → 同名对象所在 PBL → --default-lib。",
                Options = new[] { "default-lib", "new-lib-dir", "no-recursive" }, MaxPositionals = -1,
                Run = ctx => ImportCommand.Run(ctx, false),
            },
            new CommandSpec
            {
                Name = "import", Summary = "把源码导入并编译到 PBL（会覆盖同名对象，默认先备份）",
                Usage = "import [文件或目录...] [--default-lib <PBL>] [--one-by-one] [--rebuild] [--no-backup]\n"
                        + "       [--new-lib-dir <目录>] [--no-update-pbt] [--no-recursive]\n"
                        + "  不给文件时导入整个源码目录。先用 plan 确认目标。执行前请在 PB IDE 中关闭相关 PBL。\n"
                        + "  --one-by-one     逐个导入（按依赖顺序多轮重试，每个文件单独给出编译错误）；默认整批导入\n"
                        + "  --rebuild        导入后全量重建应用\n"
                        + "  --no-backup      不备份 PBL（默认导入前复制为 xxx.pbl.bak_时间）\n"
                        + "  --no-update-pbt  新建的 PBL 不写回 PBT 的库列表\n"
                        + "  编译信息中的行号是相对于该事件/函数脚本的行号。",
                Options = new[] { "default-lib", "rebuild" }.Concat(ImportOptions).ToArray(), MaxPositionals = -1,
                Run = ctx => ImportCommand.Run(ctx, true),
            },
            new CommandSpec
            {
                Name = "build", Summary = "（先导入源码）在副本中全量重建并生成 EXE，不启动：用于编译检查",
                Usage = "build [--no-import] [--keep <n>] [导入选项]\n"
                        + "  默认先把整个源码目录导入 PBL（同 import），再把 PBL 复制到应用目录下的 .pb7-run\\时间\\ 中\n"
                        + "  全量重建并生成 PBD/EXE，不修改原 PBL 之外的发布文件。\n"
                        + "  --no-import  不导入，直接用现有 PBL\n"
                        + "  --keep <n>   只保留最近 n 份运行文件（0 全部保留，默认取配置 run.keepBuilds）",
                Options = new[] { "no-import", "workdir", "keep" }.Concat(ImportOptions).ToArray(),
                Run = ctx => RunCommand.Run(ctx, false),
            },
            new CommandSpec
            {
                Name = "run", Summary = "（先导入源码）在副本中全量重建、生成 EXE 并启动",
                Usage = "run [--no-import] [--workdir <目录>] [--args <参数>] [--keep <n>] [导入选项]\n"
                        + "  与 build 相同，生成后在运行目录中启动程序（不等待其退出）。\n"
                        + "  --workdir  运行目录（程序配置文件及外部 DLL 所在目录），默认取配置 run.workingDir\n"
                        + "  --args     启动参数，默认取配置 run.arguments",
                Options = new[] { "no-import", "workdir", "args", "keep" }.Concat(ImportOptions).ToArray(),
                Run = ctx => RunCommand.Run(ctx, true),
            },
            new CommandSpec
            {
                Name = "diag", Summary = "诊断导出一个对象（可与 IDE 导出的文件对比）",
                Usage = "diag <对象名> [--lib <PBL>] [--type <类型>] [--ide <IDE 导出的文件>] [--out <目录>]\n"
                        + "  在输出目录（默认源码目录）下生成 diag_对象名_时间\\，其中 report.txt 是诊断报告。",
                Options = new[] { "lib", "type", "ide", "out", "encoding" }, MaxPositionals = 1,
                Run = DiagCommand.Run,
            },
            new CommandSpec
            {
                Name = "view", Summary = "按文件原来的编码显示源码文件（带行号），不修改文件", NeedsOrca = false,
                Usage = "view <文件> [--offset <起始行>] [--limit <行数>]\n"
                        + "  ANSI 文件按系统代码页解码；无法解码的字节和造字区（私用区）字符按原字节写成 ~{XX}，\n"
                        + "  用 edit 修改时照抄即可，写回时还原为原字节。\n"
                        + "  默认从第 1 行起显示 2000 行。",
                Options = new[] { "offset", "limit" }, MaxPositionals = 1,
                Run = ViewCommand.Run,
            },
            new CommandSpec
            {
                Name = "edit", Summary = "按文件原来的编码修改源码文件（文本替换），未修改的字节保持不变", NeedsOrca = false,
                Usage = "edit <文件> --edits <JSON 文件>\n"
                        + "  JSON（UTF-8）：[{\"old\": \"原文\", \"new\": \"新文\"}, ...]，可加 \"all\": true 替换全部。\n"
                        + "  old 必须在文件中唯一出现（all 时至少出现一次）；按顺序执行，任何一处失败都不修改文件。\n"
                        + "  换行写 \\n 即可，自动改为文件使用的换行；~{XX} 还原为原字节。\n"
                        + "  新文字必须能用文件原来的编码表示，否则报错、不修改文件。",
                Options = new[] { "edits" }, MaxPositionals = 1,
                Run = EditCommand.Run,
            },
        };

        public static CommandSpec Find(string name)
        {
            return All.FirstOrDefault(c => c.Name == name);
        }

        /// <summary>检查选项和位置参数是否适用于该命令。</summary>
        public static void Validate(CommandSpec spec, CliArgs args)
        {
            var allowed = new HashSet<string>(CommonOptions.Concat(spec.Options), StringComparer.OrdinalIgnoreCase);
            var bad = args.UsedOptions.Where(o => !allowed.Contains(o)).ToList();
            if (bad.Count > 0)
                throw new CliException(ExitCodes.Usage, spec.Name + " 命令不支持选项：" + string.Join("，", bad.Select(b => "--" + b)));
            if (spec.MaxPositionals >= 0 && args.Positionals.Count > spec.MaxPositionals)
                throw new CliException(ExitCodes.Usage, spec.MaxPositionals == 0
                    ? spec.Name + " 命令不接受参数：" + string.Join(" ", args.Positionals)
                    : spec.Name + " 命令最多接受 " + spec.MaxPositionals + " 个参数。");
        }

        public static string Help(string command)
        {
            var spec = command != null ? Find(command) : null;
            var sb = new System.Text.StringBuilder();
            if (spec != null)
            {
                sb.AppendLine(spec.Summary);
                sb.AppendLine();
                sb.AppendLine("用法：pblbridge-cli " + spec.Usage.Replace("\n", Environment.NewLine));
                sb.AppendLine();
                sb.AppendLine("公共选项见 pblbridge-cli help。");
                return sb.ToString();
            }

            sb.AppendLine("pblbridge-cli — PB7 PBL 与源码双向工具（命令行版）");
            sb.AppendLine();
            sb.AppendLine("用法：pblbridge-cli <命令> [参数] [选项]");
            sb.AppendLine();
            sb.AppendLine("命令：");
            foreach (var c in All) sb.AppendLine(string.Format("  {0,-8}{1}", c.Name, c.Summary));
            sb.AppendLine("  help    显示帮助；help <命令> 显示该命令的用法");
            sb.AppendLine();
            sb.AppendLine("公共选项：");
            sb.AppendLine("  --config <文件>  配置文件；默认从当前目录向上查找 pblbridge.json（也可用环境变量 PBLBRIDGE_CONFIG）");
            sb.AppendLine("  --pbt <文件>     PBT 文件，读取其中的 LibList 作为库列表（覆盖配置）");
            sb.AppendLine("  --orca <目录>    pborc70.dll 所在目录（覆盖配置；都没有时自动查找）");
            sb.AppendLine("  --source <目录>  源码目录：导出目标、导入来源（覆盖配置）");
            sb.AppendLine("  --app <名称>     当前应用（Application 对象名）；默认取库列表中的第一个");
            sb.AppendLine("  --json           结果以一个 JSON 对象输出到 stdout；过程日志仍输出到 stderr");
            sb.AppendLine("  --utf8           stdout/stderr 用 UTF-8 编码（默认用控制台编码）；也可设环境变量 PBLBRIDGE_UTF8=1");
            sb.AppendLine("  --quiet          不输出过程日志");
            sb.AppendLine("  --verbose        日志中还输出每个对象的状态变化（ORCA 崩溃时可看出最后处理的对象）");
            sb.AppendLine();
            sb.AppendLine("退出码：0 成功；1 有对象失败（导出/导入/编译/生成）；2 用法或配置错误（未做任何修改）；");
            sb.AppendLine("        3 环境错误（加载 ORCA、读取 PBL）；130 已取消（Ctrl+C）");
            return sb.ToString();
        }
    }
}

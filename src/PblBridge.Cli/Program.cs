using System;
using System.IO;
using System.Text;
using System.Threading;
using PblBridge.Orca;

namespace PblBridge.Cli
{
    /// <summary>
    /// PblBridge 命令行入口：导出 / 导入 / 生成 / 运行，供脚本、CI 和 AI 助手调用。
    /// 复用 PblBridge.exe 中不依赖界面的服务（ExportService、ImportPipeline、RunPipeline 等）。
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] argv)
        {
            // 在解析参数之前决定输出编码，参数错误的提示也要用同一编码
            if (Array.IndexOf(argv, "--utf8") >= 0 || Environment.GetEnvironmentVariable("PBLBRIDGE_UTF8") == "1") UseUtf8();

            // --version 等同于 version 命令
            if (argv.Length > 0 && argv[0] == "--version") argv[0] = "version";

            CliArgs args;
            try
            {
                args = CliArgs.Parse(argv);
            }
            catch (CliException ex)
            {
                Console.Error.WriteLine("错误：" + ex.Message);
                Console.Error.WriteLine("运行 pblbridge-cli help 查看用法。");
                return ex.ExitCode;
            }

            if (args.Command == null || args.Command == "help")
            {
                Console.Out.Write(Commands.Help(args.Positionals.Count > 0 ? args.Positionals[0].ToLowerInvariant() : null));
                return args.Command == null && !args.Has("help") ? ExitCodes.Usage : ExitCodes.Ok;
            }

            var spec = Commands.Find(args.Command);
            if (spec == null)
            {
                Console.Error.WriteLine("错误：未知命令：" + args.Command);
                Console.Error.WriteLine("运行 pblbridge-cli help 查看用法。");
                return ExitCodes.Usage;
            }
            if (args.Has("help"))
            {
                Console.Out.Write(Commands.Help(spec.Name));
                return ExitCodes.Ok;
            }

            var output = new Output(args.Has("json"), args.Has("quiet"), args.Has("verbose"));
            CommandResult result;
            if (spec.NeedsOrca && Environment.Is64BitProcess)
            {
                result = new CommandResult().Fail(ExitCodes.Environment,
                    "本程序必须以 32 位 (x86) 运行，否则无法加载 pborc70.dll。");
                output.Write(spec.Name, result);
                return result.ExitCode;
            }

            using (var cts = new CancellationTokenSource())
            {
                // 第一次 Ctrl+C 请求取消（逐个导入、导出会在对象之间停下）；第二次直接结束进程
                Console.CancelKeyPress += (s, e) =>
                {
                    if (cts.IsCancellationRequested) return;
                    e.Cancel = true;
                    cts.Cancel();
                    Console.Error.WriteLine("正在取消（再按一次 Ctrl+C 强制结束）...");
                };

                result = Execute(spec, new CommandContext(spec.Name, args, output, cts.Token));
            }

            output.Write(spec.Name, result);
            return result.ExitCode;
        }

        /// <summary>CLI 版本号（主.次.修订）。行为有变化时升级两个 csproj 中的 Version，并在 VersionCommand.Features 中登记。</summary>
        public static string Version
        {
            get { return typeof(Program).Assembly.GetName().Version.ToString(3); }
        }

        private static CommandResult Execute(CommandSpec spec, CommandContext ctx)
        {
            try
            {
                Commands.Validate(spec, ctx.Args);
                return spec.Run(ctx);
            }
            catch (CliException ex)
            {
                return new CommandResult().Fail(ex.ExitCode, ex.Message);
            }
            catch (OperationCanceledException)
            {
                return new CommandResult().Fail(ExitCodes.Cancelled, "已取消");
            }
            catch (OrcaException ex)
            {
                return new CommandResult().Fail(ExitCodes.Environment, ex.Message);
            }
            catch (Exception ex)
            {
                return new CommandResult().Fail(ExitCodes.Failed, ex.GetType().Name + "：" + ex.Message);
            }
        }

        /// <summary>
        /// stdout/stderr 改用 UTF-8（不带 BOM）。只替换写出器，不改控制台代码页，进程退出后不影响所在的控制台。
        /// </summary>
        private static void UseUtf8()
        {
            var utf8 = new UTF8Encoding(false);
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
        }
    }
}

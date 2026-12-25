using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using PblBridge.Import;
using PblBridge.Orca;

namespace PblBridge.Run
{
    /// <summary>一次“运行”需要的全部输入，不依赖界面。</summary>
    public sealed class RunRequest
    {
        /// <summary>运行前先把源码目录导入到 PBL（导入全部源码文件）；false 时直接用现有 PBL 生成运行文件。</summary>
        public bool ImportFirst { get; set; } = true;

        public string SourceDirectory { get; set; }
        public bool Recursive { get; set; } = true;

        /// <summary>当前库列表（PB 查找顺序）。</summary>
        public IList<string> Libraries { get; set; }

        /// <summary>同名同类型对象所在的 PBL（库列表中靠前者），没有返回 null。</summary>
        public Func<string, PbObjectType, string> FindExisting { get; set; }

        public string NewLibraryDirectory { get; set; }
        public string DefaultLibrary { get; set; }

        /// <summary>库列表来自的 PBT；为 null 时新建的 PBL 只提示手工加入。</summary>
        public string PbtPath { get; set; }
        public bool UpdatePbt { get; set; } = true;

        public string ApplicationLibrary { get; set; }
        public string ApplicationName { get; set; }
        public bool Backup { get; set; } = true;
        public bool OneByOne { get; set; }

        public string WorkingDirectory { get; set; }
        public string Arguments { get; set; }

        /// <summary>只保留最近几份运行文件；0 表示全部保留。</summary>
        public int KeepBuilds { get; set; }

        /// <summary>生成后启动程序；false 时只生成运行文件（编译检查），EXE 路径在 <see cref="RunResult.Executable"/>。</summary>
        public bool Start { get; set; } = true;
    }

    public sealed class RunResult
    {
        /// <summary>导入结果；未导入时为 null。</summary>
        public ImportSummary Import { get; set; }

        /// <summary>导入时新加入库列表的 PBL（需重新读取库列表）。出错时也可能有值。</summary>
        public IList<string> NewLibraries { get; set; } = new List<string>();

        /// <summary>生成的 EXE；生成失败时为 null。</summary>
        public string Executable { get; set; }

        /// <summary>已启动的程序；<see cref="RunRequest.Start"/> 为 false 或启动前失败时为 null。</summary>
        public RunStarted Started { get; set; }
    }

    /// <summary>
    /// 运行的完整流程：（可选）扫描并导入源码 → 在副本中全量重建并生成 EXE/PBD → 启动。
    /// 不依赖任何窗口，在后台线程调用。任何一步失败都抛出异常并且不启动程序；
    /// 结果写入调用方传入的 <paramref name="result"/>，抛出异常时也能从中拿到已新建的 PBL。
    /// </summary>
    public static class RunPipeline
    {
        public static void Run(RunRequest request, RunResult result, IProgress<string> log,
            IProgress<ImportProgress> importProgress, CancellationToken token)
        {
            if (request.Libraries == null || request.Libraries.Count == 0)
                throw new InvalidOperationException("运行需要完整的 PBL 库列表。");
            if (string.IsNullOrEmpty(request.WorkingDirectory) || !Directory.Exists(request.WorkingDirectory))
                throw new DirectoryNotFoundException("请先选择有效的运行目录（程序配置文件及外部 DLL 所在目录）。");

            IList<string> libraryList = request.Libraries;
            if (request.ImportFirst)
                libraryList = ImportSources(request, log, importProgress, token, result);

            token.ThrowIfCancellationRequested();
            Report(log, "正在生成运行文件...");
            var runOptions = new RunOptions
            {
                LibraryList = libraryList,
                ApplicationLibrary = request.ApplicationLibrary,
                ApplicationName = request.ApplicationName,
                WorkingDirectory = Path.GetFullPath(request.WorkingDirectory),
                Arguments = request.Arguments,
                KeepBuilds = request.KeepBuilds,
            };
            if (request.Start)
            {
                result.Started = RunService.BuildAndStart(runOptions, log, token);
                result.Executable = result.Started.Executable;
            }
            else
            {
                result.Executable = RunService.Build(runOptions, log, token);
                Report(log, "已生成：" + result.Executable);
            }
        }

        /// <summary>扫描并导入全部源码，返回导入后的库列表（含新 PBL）。未全部成功时抛出异常。</summary>
        private static IList<string> ImportSources(RunRequest request, IProgress<string> log,
            IProgress<ImportProgress> importProgress, CancellationToken token, RunResult result)
        {
            // 每次运行重新读取磁盘，确保导入的是最新修改的源码。
            var scan = ImportPipeline.Scan(request.SourceDirectory, request.Recursive);
            foreach (var err in scan.Errors) Report(log, "读取失败：" + err);
            foreach (var w in scan.Warnings) Report(log, w);
            if (scan.Errors.Count > 0) throw new InvalidOperationException("源码扫描失败，已停止运行。");

            var resolver = new ImportTargetResolver(request.Libraries, request.FindExisting)
            {
                NewLibraryDirectory = request.NewLibraryDirectory,
                DefaultLibrary = request.DefaultLibrary,
            };
            resolver.Resolve(scan.Files, true);
            Report(log, string.Format("扫描 {0}：找到 {1} 个源码文件，目录与 PBL 对应关系：", request.SourceDirectory, scan.Files.Count));
            foreach (var line in resolver.DescribeFolders(request.SourceDirectory, scan.Files)) Report(log, line);

            var plan = ImportPipeline.Plan(scan.Files.Where(f => f.Checked).ToList(), resolver,
                request.ApplicationLibrary, request.ApplicationName, new ImportPlanSettings
                {
                    Backup = request.Backup,
                    OneByOne = request.OneByOne,
                    RebuildAfter = false, // 运行时在副本上强制重建，并检查返回值，失败绝不启动。
                    RejectDuplicateFiles = true,
                });
            if (plan.Error != null) throw new InvalidOperationException(plan.Error);

            Report(log, string.Format("开始导入 {0} 个对象（应用 {1}，{2}）", plan.Files.Count, request.ApplicationName,
                request.OneByOne ? "逐个导入" : "整批导入"));
            try
            {
                result.Import = ImportPipeline.Execute(plan, importProgress, token);
            }
            finally
            {
                // 出错前可能已新建了 PBL，同样要登记
                result.NewLibraries = ImportPipeline.ExistingNewLibraries(plan, null);
                foreach (var m in ImportPipeline.RegisterInPbt(result.NewLibraries, request.PbtPath, request.UpdatePbt))
                    Report(log, m);
            }
            Report(log, string.Format("{0}：成功 {1}，失败 {2}",
                result.Import.Cancelled ? "已取消" : "导入完成", result.Import.Succeeded, result.Import.Failed));
            token.ThrowIfCancellationRequested();
            if (!plan.IsComplete(result.Import)) throw new InvalidOperationException("导入未全部成功，已停止运行。");
            return plan.Options.LibraryList;
        }

        private static void Report(IProgress<string> log, string message)
        {
            if (log != null) log.Report(message);
        }
    }
}

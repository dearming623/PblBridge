using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PblBridge.Import;
using PblBridge.Orca;
using PblBridge.Run;

namespace PblBridge.Cli
{
    /// <summary>plan / import：预览或执行导入。</summary>
    internal static class ImportCommand
    {
        public static CommandResult Run(CommandContext ctx, bool execute)
        {
            var r = new CommandResult();
            var cfg = ctx.Config;
            var a = ctx.Args;
            var o = ctx.Output;
            var project = Project.Load(cfg, o);
            var app = project.RequireApplication();

            bool recursive = cfg.ImportRecursive && !a.Has("no-recursive");
            var scan = SourceCollector.Collect(cfg, a.Positionals, recursive);
            foreach (var w in scan.Warnings) o.Log(w);
            if (scan.Errors.Count > 0)
            {
                r.Data["readErrors"] = scan.Errors;
                foreach (var e in scan.Errors) r.Line("读取失败：" + e);
                return r.Fail(ExitCodes.Usage, scan.Errors.Count + " 个源码文件读取失败，没有导入。");
            }
            if (scan.Files.Count == 0) return r.Fail(ExitCodes.Usage, "没有找到源码文件（.sr?）。");

            var resolver = new ImportTargetResolver(project.Libraries, project.FindLibraryOf)
            {
                NewLibraryDirectory = project.NewLibraryDirectory,
                DefaultLibrary = a.Get("default-lib") != null ? project.ResolveLibrary(a.Get("default-lib")) : null,
            };
            resolver.Resolve(scan.Files, true);

            var noTarget = scan.Files.Where(f => f.TargetLibrary == null).ToList();
            if (noTarget.Count > 0)
            {
                r.Data["noTarget"] = noTarget.Select(f => f.RelativePath).ToList();
                foreach (var f in noTarget) r.Line("无法确定目标 PBL：" + f.RelativePath);
                return r.Fail(ExitCodes.Usage, string.Format(
                    "{0} 个文件无法确定目标 PBL（不在 xxx_pbl 目录中，库列表里也没有同名对象）。"
                    + "请用 --default-lib 指定，或把文件放到对应的 xxx_pbl 目录。", noTarget.Count));
            }

            var settings = new ImportPlanSettings
            {
                Backup = cfg.ImportBackup && !a.Has("no-backup"),
                OneByOne = cfg.ImportOneByOne || a.Has("one-by-one"),
                RebuildAfter = a.Has("rebuild"),
                RejectDuplicateFiles = true,
            };
            var plan = ImportPipeline.Plan(scan.Files, resolver, app.LibraryPath, app.Name, settings);
            if (plan.Error != null) return r.Fail(ExitCodes.Usage, plan.Error);

            bool updatePbt = cfg.UpdatePbt && !a.Has("no-update-pbt");
            DescribePlan(r, plan, resolver, project, updatePbt, execute);
            if (!execute) return r;

            o.Log(string.Format("开始导入 {0} 个对象（应用 {1}，{2}）", plan.Files.Count, app.Name, settings.OneByOne ? "逐个导入" : "整批导入"));
            var collector = new ImportCollector(o);
            ImportSummary summary = null;
            try
            {
                summary = ImportPipeline.Execute(plan, collector, ctx.Token);
            }
            catch (Exception ex)
            {
                collector.Log("错误：" + ex.Message);
                r.Fail(ex is OrcaException ? ExitCodes.Environment : ExitCodes.Failed, ex.Message);
            }
            finally
            {
                // 出错前可能已新建了 PBL，同样要登记
                var added = ImportPipeline.ExistingNewLibraries(plan, null);
                foreach (var m in ImportPipeline.RegisterInPbt(added, project.PbtPath, updatePbt)) collector.Log(m);
                r.Data["newLibraries"] = added;
                ImportPipeline.SaveLog(cfg.SourceDirectory, string.Join(Environment.NewLine, collector.AllLines));
            }

            ImportResults.Describe(r, collector, summary);
            if (!string.IsNullOrEmpty(cfg.SourceDirectory) && Directory.Exists(cfg.SourceDirectory))
            {
                string log = Path.Combine(cfg.SourceDirectory, ImportPipeline.LogFileName);
                r.Data["logFile"] = log;
                r.Line("日志：" + log);
            }

            bool rebuildOk = true;
            if (settings.RebuildAfter && summary != null && !summary.Cancelled)
                r.Data["rebuild"] = ImportResults.Rebuild(collector, out rebuildOk);

            if (r.Error != null) return r;
            if (summary.Cancelled) return r.Fail(ExitCodes.Cancelled, "已取消");
            if (!plan.IsComplete(summary))
                return r.Fail(ExitCodes.Failed, string.Format("导入未全部成功：成功 {0}，失败 {1}。", summary.Succeeded, summary.Failed));
            if (!rebuildOk)
                return r.Fail(ExitCodes.Failed, "导入成功，但全量重建有错误。");
            return r;
        }

        private static void DescribePlan(CommandResult r, ImportPlan plan, ImportTargetResolver resolver, Project project,
            bool updatePbt, bool execute)
        {
            var files = plan.Files.Select(f => new JsonObject
            {
                { "file", f.RelativePath },
                { "path", f.FilePath },
                { "object", f.Name },
                { "type", PbObjectTypes.GetDisplayName(f.Type) },
                { "library", f.TargetLibrary },
                { "target", TargetName(f.TargetSource) },
                { "action", resolver.IsOverwrite(f) ? "overwrite" : "new" },
                { "duplicateElsewhere", resolver.IsDuplicateElsewhere(f) ? resolver.ExistingLibrary(f) : null },
                { "encoding", f.EncodingName },
                { "hasBinary", f.BinarySection != null },
            }).ToList();

            r.Data["application"] = new JsonObject { { "name", plan.Options.ApplicationName }, { "library", plan.Options.ApplicationLibrary } };
            r.Data["count"] = plan.Files.Count;
            r.Data["overwrite"] = plan.OverwriteCount;
            r.Data["duplicateElsewhere"] = plan.DuplicateElsewhereCount;
            r.Data["librariesToCreate"] = plan.LibrariesToCreate;
            r.Data["librariesToAdd"] = plan.NewLibraries.Except(plan.LibrariesToCreate, StringComparer.OrdinalIgnoreCase).ToList();
            r.Data["backup"] = plan.Options.Backup;
            r.Data["mode"] = plan.Options.OneByOne ? "oneByOne" : "batch";
            r.Data["updatePbt"] = updatePbt && project.PbtPath != null;
            if (!execute) r.Data["files"] = files;

            r.Line(string.Format("{0} {1} 个对象（应用 {2}），其中 {3} 个覆盖已有对象：",
                execute ? "导入" : "计划导入", plan.Files.Count, plan.Options.ApplicationName, plan.OverwriteCount));
            foreach (var line in plan.PerLibrary) r.Line(line);
            if (plan.DuplicateElsewhereCount > 0)
                r.Line(string.Format("警告：{0} 个对象在另一个 PBL 中已有同名对象，导入后库列表中会出现重名对象。", plan.DuplicateElsewhereCount));
            if (plan.NewLibraries.Count > 0)
                r.Line(updatePbt && project.PbtPath != null
                    ? "新 PBL 会加入 " + Path.GetFileName(project.PbtPath) + " 的库列表（会先备份 PBT）。"
                    : project.PbtPath == null
                        ? "库列表来自 pblbridge.json 的 libraries：导入后请把新 PBL 加入其中（IDE 的库列表也要加）。"
                        : "新 PBL 不会写回 PBT，需在 IDE 中手工加入库列表。");
            r.Line(plan.Options.Backup ? "导入前会备份 PBL。" : "注意：不备份 PBL，覆盖后无法恢复。");

            if (!execute)
            {
                // 文件不多时逐个列出；多时只列出新建和重名的
                bool all = plan.Files.Count <= 50;
                foreach (var f in plan.Files)
                {
                    bool overwrite = resolver.IsOverwrite(f);
                    bool dup = resolver.IsDuplicateElsewhere(f);
                    if (!all && overwrite && !dup) continue;
                    r.Line(string.Format("  {0} {1,-16} {2}{3}", overwrite ? "覆盖" : "新建", Path.GetFileName(f.TargetLibrary), f.RelativePath,
                        dup ? "（" + Path.GetFileName(resolver.ExistingLibrary(f)) + " 中已有同名对象）" : string.Empty));
                }
                if (!all) r.Line(string.Format("  （另有 {0} 个覆盖已有对象的文件未列出，用 --json 查看全部）",
                    plan.Files.Count(f => resolver.IsOverwrite(f) && !resolver.IsDuplicateElsewhere(f))));
                r.Line("没有修改任何文件。执行导入：pblbridge-cli import（参数同上）");
            }
        }

        private static string TargetName(TargetSource s)
        {
            switch (s)
            {
                case TargetSource.Folder: return "folder";
                case TargetSource.NewLibrary: return "newLibrary";
                case TargetSource.Existing: return "existing";
                case TargetSource.Default: return "default";
                case TargetSource.Manual: return "manual";
                default: return "none";
            }
        }
    }

    /// <summary>导入结果写入 CommandResult（import / build / run 共用）。</summary>
    internal static class ImportResults
    {
        public static void Describe(CommandResult r, ImportCollector collector, ImportSummary summary)
        {
            var failed = collector.Files.Where(f => !f.Succeeded).ToList();
            var noted = collector.Files.Where(f => f.Succeeded && f.Messages.Count > 0).ToList();
            r.Data["import"] = new JsonObject
            {
                { "succeeded", summary != null ? summary.Succeeded : collector.Files.Count(f => f.Succeeded) },
                { "failed", summary != null ? summary.Failed : failed.Count },
                { "cancelled", summary != null && summary.Cancelled },
                { "createdLibraries", summary != null ? summary.CreatedLibraries : new List<string>() },
                // 失败的文件，以及成功但有提示的文件（如实现顺序被 PB 调整）
                { "files", failed.Concat(noted).Select(FileJson).ToList() },
                { "messages", TextLines.Split(collector.General) },
            };

            if (summary != null)
                r.Line(string.Format("{0}：成功 {1}，失败 {2}", summary.Cancelled ? "已取消" : "导入完成", summary.Succeeded, summary.Failed));
            foreach (var f in failed)
            {
                r.Line("失败：" + f.File.RelativePath + "（" + (f.Status ?? "未处理") + "）");
                foreach (var line in TextLines.Split(f.Messages).Where(l => !l.StartsWith("失败：", StringComparison.Ordinal)))
                    r.Line("  " + line);
            }
        }

        private static JsonObject FileJson(FileReport f)
        {
            var lines = TextLines.Split(f.Messages);
            return new JsonObject
            {
                { "file", f.File.RelativePath },
                { "path", f.File.FilePath },
                { "object", f.File.Name },
                { "type", PbObjectTypes.GetDisplayName(f.File.Type) },
                { "library", f.File.TargetLibrary },
                { "ok", f.Succeeded },
                { "status", f.Status },
                { "compileMessages", CompileMessages.Parse(lines) },
                { "messages", lines },
            };
        }

        /// <summary>导入后全量重建的结果（ImportService 以普通消息报告）。</summary>
        public static JsonObject Rebuild(ImportCollector collector, out bool ok)
        {
            var msg = collector.General.LastOrDefault(m => m.StartsWith("全量重建", StringComparison.Ordinal)
                                                         || m.Contains("PBORCA_ApplicationRebuild"));
            ok = msg != null && msg.StartsWith("全量重建完成", StringComparison.Ordinal);
            var lines = msg != null ? TextLines.Split(new[] { msg }) : new List<string>();
            return new JsonObject
            {
                { "ok", ok },
                { "compileMessages", CompileMessages.Parse(lines) },
                { "messages", lines },
            };
        }
    }

    /// <summary>build / run：（可选先导入）在副本中全量重建、生成 EXE，run 再启动。</summary>
    internal static class RunCommand
    {
        public static CommandResult Run(CommandContext ctx, bool start)
        {
            var r = new CommandResult();
            var cfg = ctx.Config;
            var a = ctx.Args;
            var o = ctx.Output;
            var project = Project.Load(cfg, o);
            var app = project.RequireApplication();
            bool importFirst = !a.Has("no-import");

            string workdir = cfg.RunWorkingDirectory;
            if (string.IsNullOrEmpty(workdir))
            {
                if (start) return r.Fail(ExitCodes.Usage, "没有配置运行目录：请在 pblbridge.json 中设置 run.workingDir，或使用 --workdir。");
                workdir = Path.GetDirectoryName(app.LibraryPath);
            }
            if (!Directory.Exists(workdir)) return r.Fail(ExitCodes.Usage, "运行目录不存在：" + workdir);
            if (importFirst && (string.IsNullOrEmpty(cfg.SourceDirectory) || !Directory.Exists(cfg.SourceDirectory)))
                return r.Fail(ExitCodes.Usage, "要先导入源码，但源码目录未设置或不存在：" + cfg.SourceDirectory + "（或加 --no-import）");

            var request = new RunRequest
            {
                ImportFirst = importFirst,
                SourceDirectory = cfg.SourceDirectory,
                Recursive = cfg.ImportRecursive && !a.Has("no-recursive"),
                Libraries = project.Libraries,
                FindExisting = project.FindLibraryOf,
                NewLibraryDirectory = project.NewLibraryDirectory,
                PbtPath = project.PbtPath,
                UpdatePbt = cfg.UpdatePbt && !a.Has("no-update-pbt"),
                ApplicationLibrary = app.LibraryPath,
                ApplicationName = app.Name,
                Backup = cfg.ImportBackup && !a.Has("no-backup"),
                OneByOne = cfg.ImportOneByOne || a.Has("one-by-one"),
                WorkingDirectory = workdir,
                Arguments = cfg.RunArguments,
                KeepBuilds = cfg.RunKeepBuilds,
                Start = start,
            };

            var collector = new ImportCollector(o);
            var pipelineLines = new List<string>();
            var log = new SyncProgress<string>(m =>
            {
                pipelineLines.Add(m);
                collector.Log(m);
            });
            var result = new RunResult();
            // 启动的程序不能继承调用方读取本程序输出的管道，否则调用方要等该程序退出才返回
            if (start) StdHandles.DisableInheritance();
            o.Log(importFirst ? "---- 导入源码 → 全量重建 → 生成 EXE" + (start ? " → 启动" : string.Empty) + " ----"
                              : "---- 全量重建 → 生成 EXE" + (start ? " → 启动" : string.Empty) + " ----");
            try
            {
                RunPipeline.Run(request, result, log, collector, ctx.Token);
            }
            catch (OperationCanceledException)
            {
                r.Fail(ExitCodes.Cancelled, "已取消" + (start ? "，程序未启动" : string.Empty));
            }
            catch (Exception ex)
            {
                r.Fail(ex is OrcaException ? ExitCodes.Environment : ExitCodes.Failed, ex.Message);
            }

            if (result.Import != null || collector.Files.Count > 0) ImportResults.Describe(r, collector, result.Import);
            r.Data["newLibraries"] = result.NewLibraries;
            r.Data["executable"] = result.Executable;
            r.Data["buildDirectory"] = result.Executable != null ? Path.GetDirectoryName(result.Executable) : null;
            r.Data["processId"] = result.Started != null ? (object)result.Started.ProcessId : null;
            r.Data["workingDirectory"] = workdir;
            // 扫描、全量重建、生成 EXE 的日志和编译信息（导入阶段各文件的在 import.files 中）
            var buildLines = TextLines.Split(pipelineLines);
            r.Data["compileMessages"] = CompileMessages.Parse(buildLines);
            r.Data["log"] = buildLines;

            if (result.Executable != null) r.Line("已生成：" + result.Executable);
            if (result.Started != null) r.Line(string.Format("已启动（PID {0}），运行目录：{1}", result.Started.ProcessId, workdir));
            return r;
        }
    }
}

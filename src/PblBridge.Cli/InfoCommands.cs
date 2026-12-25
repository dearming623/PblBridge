using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PblBridge.Export;
using PblBridge.Import;
using PblBridge.Orca;

namespace PblBridge.Cli
{
    /// <summary>init：生成 pblbridge.json。</summary>
    internal static class InitCommand
    {
        public static CommandResult Run(CommandContext ctx)
        {
            var a = ctx.Args;
            var r = new CommandResult();
            string path = a.Get("config") != null
                ? CliConfig.FullPathFromCommandLine(a.Get("config"))
                : Path.Combine(Environment.CurrentDirectory, CliConfig.FileName);
            if (File.Exists(path) && !a.Has("force"))
                return r.Fail(ExitCodes.Usage, "配置文件已存在：" + path + "（加 --force 覆盖）");
            string baseDir = Path.GetDirectoryName(path);

            AppSettings gui = null;
            if (a.Has("from-gui"))
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                bool exists = File.Exists(Path.Combine(appData, "PblBridge", "settings.ini"))
                              || File.Exists(Path.Combine(appData, "Pb7Exporter", "settings.ini"));
                if (!exists) return r.Fail(ExitCodes.Usage, "没有找到界面程序的设置（%APPDATA%\\PblBridge\\settings.ini）。");
                gui = AppSettings.Load();
            }
            Func<string, string> fromGui = s => gui != null && !string.IsNullOrEmpty(s) ? s : null;

            List<string> libraryOption;
            string libraryError = ParseLibraries(a, out libraryOption);
            if (libraryError != null) return r.Fail(ExitCodes.Usage, libraryError);

            string orca = Option(a, "orca") ?? fromGui(gui != null ? gui.PbDirectory : null) ?? OrcaLoader.DetectPbDirectory() ?? string.Empty;
            // --libraries 明确给出库列表时，不再取界面设置或目录中的 PBT
            string pbt = Option(a, "pbt") ?? (libraryOption != null ? null : fromGui(gui != null ? gui.PbtPath : null));
            var notes = new List<string>();
            if (pbt == null && libraryOption == null)
            {
                var found = Directory.GetFiles(baseDir, "*.pbt");
                if (found.Length == 1)
                {
                    pbt = found[0];
                    notes.Add("使用目录中的 PBT：" + Path.GetFileName(pbt));
                }
                else if (found.Length > 1)
                {
                    notes.Add("目录中有多个 PBT，请用 --pbt 指定：" + string.Join("，", found.Select(Path.GetFileName)));
                }
            }
            var libraries = libraryOption
                            ?? (pbt == null && gui != null ? gui.Libraries.Where(l => l.Length > 0).ToList() : new List<string>());
            if (pbt == null && libraries.Count == 0) notes.Add("没有设置 pbt 或 libraries，请编辑配置文件补上。");

            string source = Option(a, "source") ?? fromGui(gui != null ? gui.SourceDirectory : null) ?? string.Empty;
            string workdir = Option(a, "workdir") ?? fromGui(gui != null ? gui.RunWorkingDirectory : null) ?? string.Empty;
            string encoding = a.Get("encoding") != null ? CliConfig.ParseEncodingKey(a.Get("encoding"), "--encoding")
                : gui != null ? gui.OutputEncoding : EncodingOption.Ansi;

            var config = new JsonObject
            {
                { "orcaDir", Relative(baseDir, orca) },
                { "pbt", Relative(baseDir, pbt ?? string.Empty) },
                { "libraries", libraries.Select(l => Relative(baseDir, l)).ToList() },
                { "application", a.Get("app") ?? (gui != null ? gui.RunApplicationName : null) ?? string.Empty },
                { "sourceDir", Relative(baseDir, source) },
                { "newLibraryDir", Relative(baseDir, Option(a, "new-lib-dir") ?? fromGui(gui != null ? gui.NewLibraryDirectory : null) ?? string.Empty) },
                { "updatePbt", gui == null || gui.UpdatePbt },
                {
                    "export", new JsonObject
                    {
                        { "encoding", encoding },
                        { "subfolderPerLibrary", gui == null || gui.SubfolderPerLibrary },
                        { "addHeader", gui == null || gui.AddExportHeader },
                    }
                },
                {
                    "import", new JsonObject
                    {
                        { "backup", gui == null || gui.ImportBackup },
                        { "oneByOne", gui != null && gui.ImportOneByOne },
                        { "recursive", gui == null || gui.ImportRecursive },
                    }
                },
                {
                    "run", new JsonObject
                    {
                        { "workingDir", Relative(baseDir, workdir) },
                        { "arguments", a.Get("args") ?? (gui != null ? gui.RunArguments : null) ?? string.Empty },
                        { "keepBuilds", gui != null ? gui.RunKeepBuilds : 5 },
                    }
                },
            };

            string text = Json.Write(config) + Environment.NewLine;
            Directory.CreateDirectory(baseDir);
            File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));

            r.Data["configFile"] = path;
            r.Data["config"] = config;
            r.Data["notes"] = notes;
            r.Line("已生成 " + path + "：");
            r.Text.Append(text);
            foreach (var n in notes) r.Line("提示：" + n);
            r.Line("下一步：pblbridge-cli check");
            return r;
        }

        private static string Option(CliArgs a, string name)
        {
            string v = a.Get(name);
            return v == null ? null : CliConfig.FullPathFromCommandLine(v);
        }

        /// <summary>
        /// 解析 --libraries：按给出的顺序（即 PB 的库搜索顺序）返回完整路径；没有该选项时 libraries 为 null。
        /// 有问题时返回错误信息，不生成配置文件。
        /// </summary>
        private static string ParseLibraries(CliArgs a, out List<string> libraries)
        {
            libraries = null;
            var items = a.GetList("libraries");
            if (a.Get("libraries") == null) return null;
            if (a.Get("pbt") != null) return "--pbt 和 --libraries 不能同时使用：有 PBT 时库列表取自 PBT 的 LibList。";
            if (items.Count == 0) return "--libraries 没有给出 PBL。";

            var result = new List<string>();
            var missing = new List<string>();
            foreach (string item in items)
            {
                string full = CliConfig.FullPathFromCommandLine(item);
                if (!string.Equals(Path.GetExtension(full), ".pbl", StringComparison.OrdinalIgnoreCase))
                    return "--libraries 只能列出 .pbl 文件：" + item;
                if (!File.Exists(full)) missing.Add(item);
                if (result.Contains(full, StringComparer.OrdinalIgnoreCase))
                    return "--libraries 中有重复的 PBL：" + item;
                if (result.Any(l => string.Equals(Path.GetFileName(l), Path.GetFileName(full), StringComparison.OrdinalIgnoreCase)))
                    return "--libraries 中有同名的 PBL（不同目录）：" + Path.GetFileName(full) + "，生成 EXE 时无法区分。";
                result.Add(full);
            }
            if (missing.Count > 0) return "PBL 不存在：" + string.Join("，", missing);
            libraries = result;
            return null;
        }

        /// <summary>配置文件目录下的路径写成相对路径，便于整个工程目录搬移或提交到版本库。</summary>
        private static string Relative(string baseDir, string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            string full = Path.GetFullPath(path);
            string b = baseDir.TrimEnd('\\') + "\\";
            if (string.Equals(full.TrimEnd('\\'), baseDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return ".";
            return full.StartsWith(b, StringComparison.OrdinalIgnoreCase) ? full.Substring(b.Length) : full;
        }
    }

    /// <summary>check：检查配置和环境。</summary>
    internal static class CheckCommand
    {
        public static CommandResult Run(CommandContext ctx)
        {
            var r = new CommandResult();
            var cfg = ctx.Config;
            var problems = new List<string>();
            int code = ExitCodes.Ok;
            Action<int, string> problem = (c, msg) =>
            {
                problems.Add(msg);
                code = Math.Max(code, c);
            };

            r.Line("pblbridge-cli " + Program.Version);
            r.Data["configFile"] = cfg.FilePath;
            r.Line("配置文件：" + (cfg.FilePath ?? "（没有找到 " + CliConfig.FileName + "，只用命令行选项）"));
            r.Data["warnings"] = cfg.Warnings;
            foreach (var w in cfg.Warnings) r.Line("警告：" + w);

            Project project = null;
            try
            {
                project = Project.Load(cfg, ctx.Output);
            }
            catch (CliException ex)
            {
                problem(ex.ExitCode, ex.Message);
            }

            r.Data["orca"] = OrcaLoader.LoadedPath;
            r.Line("ORCA：" + (OrcaLoader.LoadedPath ?? "（未加载）"));
            r.Data["pbt"] = string.IsNullOrEmpty(cfg.Pbt) ? null : cfg.Pbt;
            r.Line("PBT：" + (string.IsNullOrEmpty(cfg.Pbt) ? "（无）" : cfg.Pbt));

            if (project != null)
            {
                var libs = project.Libraries.Select(l => new JsonObject
                {
                    { "path", l },
                    { "objects", project.Entries.Count(e => string.Equals(e.LibraryPath, l, StringComparison.OrdinalIgnoreCase)) },
                }).ToList();
                r.Data["libraries"] = libs;
                r.Data["missingLibraries"] = project.MissingLibraries;
                r.Line(string.Format("库列表：{0} 个 PBL，{1} 个对象", project.Libraries.Count, project.Entries.Count));
                foreach (var l in project.Libraries)
                    r.Line(string.Format("  {0}（{1} 个对象）", l,
                        project.Entries.Count(e => string.Equals(e.LibraryPath, l, StringComparison.OrdinalIgnoreCase))));
                foreach (var m in project.MissingLibraries)
                {
                    r.Line("  " + m + "（不存在）");
                    problem(ExitCodes.Usage, "库列表中的 PBL 不存在：" + m);
                }

                var apps = project.Entries.Where(e => e.Type == PbObjectType.Application).ToList();
                r.Data["applications"] = apps.Select(e => new JsonObject { { "name", e.Name }, { "library", e.LibraryPath } }).ToList();
                if (project.Application != null)
                {
                    r.Data["application"] = new JsonObject { { "name", project.Application.Name }, { "library", project.Application.LibraryPath } };
                    r.Line("当前应用：" + project.Application.Name + "（" + project.Application.LibraryPath + "）");
                }
                else
                {
                    r.Data["application"] = null;
                    problem(ExitCodes.Usage, project.ApplicationProblem);
                }
                r.Data["newLibraryDir"] = project.NewLibraryDirectory;
            }

            r.Data["sourceDir"] = DirInfo(cfg.SourceDirectory, true);
            if (string.IsNullOrEmpty(cfg.SourceDirectory))
            {
                r.Line("源码目录：（未设置）");
            }
            else if (!Directory.Exists(cfg.SourceDirectory))
            {
                r.Line("源码目录：" + cfg.SourceDirectory + "（不存在，导出时会创建）");
            }
            else
            {
                r.Line(string.Format("源码目录：{0}（{1} 个源码文件）", cfg.SourceDirectory, CountSources(cfg.SourceDirectory)));
            }

            r.Data["runWorkingDir"] = DirInfo(cfg.RunWorkingDirectory, false);
            r.Line("运行目录：" + (string.IsNullOrEmpty(cfg.RunWorkingDirectory) ? "（未设置，run 命令需要）"
                       : cfg.RunWorkingDirectory + (Directory.Exists(cfg.RunWorkingDirectory) ? string.Empty : "（不存在）")));
            if (!string.IsNullOrEmpty(cfg.RunWorkingDirectory) && !Directory.Exists(cfg.RunWorkingDirectory))
                problem(ExitCodes.Usage, "运行目录不存在：" + cfg.RunWorkingDirectory);

            r.Data["problems"] = problems;
            if (problems.Count > 0)
            {
                r.Line();
                r.Line("问题：");
                foreach (var p in problems) r.Line("  " + p);
            }
            else
            {
                r.Line();
                r.Line("检查通过。");
            }
            r.ExitCode = code;
            return r;
        }

        private static JsonObject DirInfo(string dir, bool countSources)
        {
            if (string.IsNullOrEmpty(dir)) return null;
            bool exists = Directory.Exists(dir);
            var o = new JsonObject { { "path", dir }, { "exists", exists } };
            if (countSources && exists) o.Add("sourceFiles", CountSources(dir));
            return o;
        }

        private static int CountSources(string dir)
        {
            return Directory.EnumerateFiles(dir, "*.sr?", SearchOption.AllDirectories).Count(SourceFileReader.IsSourceFile);
        }
    }

    /// <summary>list：列出对象。</summary>
    internal static class ListCommand
    {
        public static CommandResult Run(CommandContext ctx)
        {
            var r = new CommandResult();
            var project = Project.Load(ctx.Config, ctx.Output);
            var entries = EntryFilter.Apply(project, ctx.Args, ctx.Args.Positionals);
            r.Data["count"] = entries.Count;
            r.Data["objects"] = entries.Select(e => new JsonObject
            {
                { "library", e.LibraryPath },
                { "name", e.Name },
                { "type", PbObjectTypes.GetDisplayName(e.Type) },
                { "file", e.FileName },
                { "modified", e.Modified },
                { "size", e.Size },
                { "comments", e.Comments ?? string.Empty },
            }).ToList();
            foreach (var e in entries)
                r.Line(string.Format("{0,-16} {1,-11} {2,-40} {3:yyyy-MM-dd HH:mm}  {4}",
                    Path.GetFileName(e.LibraryPath), PbObjectTypes.GetDisplayName(e.Type), e.FileName, e.Modified, e.Comments).TrimEnd());
            r.Line(string.Format("共 {0} 个对象", entries.Count));
            return r;
        }
    }

    /// <summary>export：导出源码。</summary>
    internal static class ExportCommand
    {
        public static CommandResult Run(CommandContext ctx)
        {
            var r = new CommandResult();
            var cfg = ctx.Config;
            var a = ctx.Args;
            var project = Project.Load(cfg, ctx.Output);
            var entries = EntryFilter.Apply(project, a, a.Positionals).Where(e => PbObjectTypes.IsExportable(e.Type)).ToList();
            if (entries.Count == 0) return r.Fail(ExitCodes.Usage, "没有匹配的对象。");

            var options = BuildOptions(ctx, a.Get("out"), "导出");
            var messages = new List<string>();
            var progress = new SyncProgress<ExportProgress>(p =>
            {
                if (p.Message == null) return;
                messages.Add(p.Message);
                ctx.Output.Log(p.Message);
            });
            ctx.Output.Log(string.Format("导出 {0} 个对象到 {1}", entries.Count, options.OutputDirectory));
            var s = ExportService.Export(entries, options, progress, ctx.Token);

            var files = entries.Select(e => Path.Combine(
                options.SubfolderPerLibrary ? Path.Combine(options.OutputDirectory, LibraryFolder.GetFolderName(e.LibraryPath)) : options.OutputDirectory,
                e.FileName)).ToList();
            r.Data["outputDirectory"] = options.OutputDirectory;
            r.Data["encoding"] = cfg.ExportEncoding;
            r.Data["objects"] = entries.Count;
            r.Data["succeeded"] = s.Succeeded;
            r.Data["failed"] = s.Failed;
            r.Data["skipped"] = s.Skipped;
            r.Data["withBinary"] = s.WithBinary;
            r.Data["binaryWarnings"] = s.BinaryWarnings;
            r.Data["cancelled"] = s.Cancelled;
            r.Data["logFile"] = s.LogFile;
            r.Data["messages"] = TextLines.Split(messages);
            if (files.Count <= 100) r.Data["files"] = files;

            r.Line(string.Format("{0}：成功 {1}，失败 {2}，跳过 {3}，含 OLE {4}{5}",
                s.Cancelled ? "已取消" : "导出完成", s.Succeeded, s.Failed, s.Skipped, s.WithBinary,
                s.BinaryWarnings > 0 ? "，OLE 读取出错 " + s.BinaryWarnings : string.Empty));
            r.Line("输出目录：" + options.OutputDirectory);
            if (s.LogFile != null) r.Line("日志：" + s.LogFile);
            if (files.Count <= 20) foreach (var f in files) r.Line("  " + f);

            if (s.Cancelled) return r.Fail(ExitCodes.Cancelled, "已取消");
            if (s.Failed > 0) return r.Fail(ExitCodes.Failed, s.Failed + " 个对象导出失败，详见日志。");
            return r;
        }

        /// <summary>导出选项：配置 + --encoding/--flat/--no-header；输出目录为 --out 或源码目录。</summary>
        public static ExportOptions BuildOptions(CommandContext ctx, string outOption, string what)
        {
            var cfg = ctx.Config;
            string outDir = outOption != null ? CliConfig.FullPathFromCommandLine(outOption) : cfg.SourceDirectory;
            if (string.IsNullOrEmpty(outDir))
                throw new CliException(ExitCodes.Usage, "没有指定" + what + "目录：请在 pblbridge.json 中设置 sourceDir，或使用 --out。");
            return new ExportOptions
            {
                OutputDirectory = outDir,
                SubfolderPerLibrary = cfg.SubfolderPerLibrary && !ctx.Args.Has("flat"),
                AddExportHeader = cfg.AddExportHeader && !ctx.Args.Has("no-header"),
                OutputEncoding = cfg.GetExportEncoding(),
            };
        }
    }

    /// <summary>diag：诊断导出一个对象。</summary>
    internal static class DiagCommand
    {
        public static CommandResult Run(CommandContext ctx)
        {
            var r = new CommandResult();
            var a = ctx.Args;
            if (a.Positionals.Count != 1) return r.Fail(ExitCodes.Usage, "用法：diag <对象名> [--lib <PBL>] [--type <类型>] [--ide <文件>]");
            var project = Project.Load(ctx.Config, ctx.Output);
            var matches = EntryFilter.Apply(project, a, a.Positionals).Where(e => PbObjectTypes.IsExportable(e.Type)).ToList();
            if (matches.Count == 0) return r.Fail(ExitCodes.Usage, "找不到对象：" + a.Positionals[0]);
            if (matches.Count > 1)
                return r.Fail(ExitCodes.Usage, string.Format("匹配到 {0} 个对象，请用 --lib 或 --type 区分：{1}{2}", matches.Count,
                    string.Join("，", matches.Take(10).Select(e => Path.GetFileName(e.LibraryPath) + "\\" + e.FileName)),
                    matches.Count > 10 ? "…" : string.Empty));

            string ide = a.Get("ide");
            if (ide != null)
            {
                ide = CliConfig.FullPathFromCommandLine(ide);
                if (!File.Exists(ide)) return r.Fail(ExitCodes.Usage, "文件不存在：" + ide);
            }
            var options = ExportCommand.BuildOptions(ctx, a.Get("out"), "输出");
            string dir;
            string report = ExportDiagnostics.Run(matches[0], options, options.OutputDirectory, ide, out dir);
            r.Data["object"] = matches[0].FileName;
            r.Data["library"] = matches[0].LibraryPath;
            r.Data["diagDirectory"] = dir;
            r.Data["reportFile"] = Path.Combine(dir, "report.txt");
            r.Data["report"] = report;
            r.Text.Append(report);
            r.Line("诊断文件：" + dir);
            return r;
        }
    }
}

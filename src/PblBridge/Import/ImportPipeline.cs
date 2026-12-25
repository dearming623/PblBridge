using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using PblBridge.Export;

namespace PblBridge.Import
{
    /// <summary>扫描源码目录的结果。</summary>
    public sealed class ScanResult
    {
        public List<SourceFile> Files { get; } = new List<SourceFile>();

        /// <summary>读取失败的文件（“路径：原因”）。</summary>
        public List<string> Errors { get; } = new List<string>();

        /// <summary>同一对象有多个源码文件时的提示。</summary>
        public List<string> Warnings { get; } = new List<string>();
    }

    /// <summary>导入前的检查与计算结果。<see cref="Error"/> 不为 null 时不能导入。</summary>
    public sealed class ImportPlan
    {
        public string Error { get; internal set; }
        public IList<SourceFile> Files { get; internal set; } = new List<SourceFile>();
        public ImportOptions Options { get; internal set; }

        /// <summary>不在当前库列表中的目标 PBL（追加在库列表末尾）：不存在的要新建，已存在的直接加入。</summary>
        public IList<string> NewLibraries { get; internal set; } = new List<string>();

        /// <summary>需要新建的 PBL（<see cref="NewLibraries"/> 中文件不存在的）。</summary>
        public IList<string> LibrariesToCreate { get; internal set; } = new List<string>();

        /// <summary>会覆盖 PBL 中已有同名对象的文件数。</summary>
        public int OverwriteCount { get; internal set; }

        /// <summary>同名对象已在另一个 PBL 中的文件数（导入后会出现重名对象）。</summary>
        public int DuplicateElsewhereCount { get; internal set; }

        /// <summary>每个目标 PBL 一行：“  xxx.pbl：n 个（新建 …）”。</summary>
        public IList<string> PerLibrary { get; internal set; } = new List<string>();

        /// <summary>导入结果是否“全部成功”：没有取消、没有失败、成功数等于文件数。</summary>
        public bool IsComplete(ImportSummary summary)
        {
            return summary != null && !summary.Cancelled && summary.Failed == 0 && summary.Succeeded == Files.Count;
        }
    }

    /// <summary>导入时的选项（库列表和应用之外的部分）。</summary>
    public sealed class ImportPlanSettings
    {
        public bool Backup { get; set; } = true;
        public bool OneByOne { get; set; }
        public bool RebuildAfter { get; set; }

        /// <summary>同一目标 PBL 的同一对象选中了多个源码文件时拒绝导入（运行时要求每个对象只有一份）。</summary>
        public bool RejectDuplicateFiles { get; set; }
    }

    /// <summary>
    /// 批量导入的完整流程，不依赖界面：扫描 → 确定目标 PBL（<see cref="ImportTargetResolver"/>）→ 检查并生成计划 →
    /// 导入（<see cref="ImportService"/>）→ 登记新 PBL（可写回 PBT）。导入窗口和运行功能共用。
    /// </summary>
    public static class ImportPipeline
    {
        public const string LogFileName = "_pblbridge_import.log";

        /// <summary>扫描目录中的源码文件（.sr?），按相对路径排序。在后台线程调用。</summary>
        public static ScanResult Scan(string directory, bool recursive)
        {
            if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("源码目录不存在：" + directory);
            var result = new ScanResult();
            var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            var list = new List<SourceFile>();
            foreach (var path in Directory.EnumerateFiles(directory, "*.sr?", option).Where(SourceFileReader.IsSourceFile))
            {
                try
                {
                    list.Add(SourceFileReader.Read(path, directory));
                }
                catch (Exception ex)
                {
                    result.Errors.Add(path + "：" + ex.Message);
                }
            }
            result.Files.AddRange(list.OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase));

            foreach (var g in result.Files.GroupBy(f => Key(f), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                result.Warnings.Add("警告：同一对象有多个源码文件：" + string.Join("，", g.Select(f => f.RelativePath)));
            return result;
        }

        /// <summary>重新扫描后沿用上次的勾选状态和手工指定的目标。</summary>
        public static void CarryOverSelection(IEnumerable<SourceFile> files, IEnumerable<SourceFile> previous)
        {
            var old = previous.ToDictionary(f => f.FilePath, StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                SourceFile o;
                if (!old.TryGetValue(file.FilePath, out o)) continue;
                file.Checked = o.Checked;
                if (o.TargetSource != TargetSource.Manual) continue;
                file.TargetLibrary = o.TargetLibrary;
                file.TargetSource = TargetSource.Manual;
            }
        }

        /// <summary>检查待导入的文件并生成导入计划。目标 PBL 需已确定（<see cref="ImportTargetResolver.Resolve"/>）。</summary>
        public static ImportPlan Plan(IList<SourceFile> targets, ImportTargetResolver resolver,
            string applicationLibrary, string applicationName, ImportPlanSettings settings)
        {
            var plan = new ImportPlan { Files = targets };
            if (targets.Count == 0)
            {
                plan.Error = "没有勾选任何文件。";
                return plan;
            }
            if (string.IsNullOrEmpty(applicationLibrary) || string.IsNullOrEmpty(applicationName))
            {
                plan.Error = "导入需要设置当前应用，但已加载的 PBL 中没有 Application 对象。\r\n请在“设置”页添加应用的全部 PBL（建议从 PBT 添加）。";
                return plan;
            }
            int noTarget = targets.Count(f => f.TargetLibrary == null);
            if (noTarget > 0)
            {
                plan.Error = string.Format("有 {0} 个文件没有目标 PBL（红色显示）。\r\n请选择“新对象默认导入到”，或右键手工指定。", noTarget);
                return plan;
            }
            if (settings.RejectDuplicateFiles && targets.GroupBy(f => f.TargetLibrary + "|" + Key(f),
                    StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            {
                plan.Error = "同一目标 PBL 的同一对象选中了多个源码文件，请每个对象只保留一份。";
                return plan;
            }

            var libraries = resolver.Libraries;
            plan.NewLibraries = targets
                .Where(f => !libraries.Contains(f.TargetLibrary, StringComparer.OrdinalIgnoreCase))
                .Select(f => f.TargetLibrary)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            plan.LibrariesToCreate = plan.NewLibraries.Where(l => !File.Exists(l)).ToList();
            plan.OverwriteCount = targets.Count(resolver.IsOverwrite);
            plan.DuplicateElsewhereCount = targets.Count(resolver.IsDuplicateElsewhere);
            plan.PerLibrary = targets
                .GroupBy(f => f.TargetLibrary, StringComparer.OrdinalIgnoreCase)
                .Select(g => string.Format("  {0}：{1} 个{2}", Path.GetFileName(g.Key), g.Count(),
                    plan.LibrariesToCreate.Contains(g.Key, StringComparer.OrdinalIgnoreCase) ? "（新建 " + g.Key + "）"
                    : plan.NewLibraries.Contains(g.Key, StringComparer.OrdinalIgnoreCase) ? "（加入库列表）" : string.Empty))
                .ToList();
            plan.Options = new ImportOptions
            {
                // 新 PBL 追加在库列表末尾
                LibraryList = libraries.Concat(plan.NewLibraries).ToList(),
                LibrariesToCreate = plan.LibrariesToCreate,
                ApplicationLibrary = applicationLibrary,
                ApplicationName = applicationName,
                Backup = settings.Backup,
                OneByOne = settings.OneByOne,
                RebuildAfter = settings.RebuildAfter,
            };
            return plan;
        }

        /// <summary>按计划导入。在后台线程调用。</summary>
        public static ImportSummary Execute(ImportPlan plan, IProgress<ImportProgress> progress, CancellationToken token)
        {
            if (plan.Error != null) throw new InvalidOperationException(plan.Error);
            return ImportService.Import(plan.Files, plan.Options, progress, token);
        }

        /// <summary>
        /// 计划中已经存在于磁盘上的新 PBL（新建成功的 + 原本存在但未加载的），去掉 <paramref name="alreadyRegistered"/> 中已登记的。
        /// 导入成功或中途出错都应调用，出错前可能已新建了 PBL。
        /// </summary>
        public static IList<string> ExistingNewLibraries(ImportPlan plan, IEnumerable<string> alreadyRegistered)
        {
            var done = new HashSet<string>(alreadyRegistered ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            return plan.NewLibraries.Where(File.Exists).Where(l => !done.Contains(l)).ToList();
        }

        /// <summary>
        /// 把新 PBL 写入 PBT 的库列表。返回给用户的说明（成功、失败或需手工处理），每项一行。
        /// <paramref name="pbtPath"/> 为 null 或 updatePbt 为 false 时只提示手工加入。
        /// </summary>
        public static IList<string> RegisterInPbt(IList<string> libraries, string pbtPath, bool updatePbt)
        {
            var messages = new List<string>();
            if (libraries.Count == 0) return messages;
            if (updatePbt && pbtPath != null)
            {
                try
                {
                    string bak = PbtParser.AddLibraries(pbtPath, libraries);
                    if (bak != null)
                        messages.Add(string.Format("已把 {0} 个 PBL 加入 {1} 的库列表（原文件备份为 {2}）",
                            libraries.Count, pbtPath, Path.GetFileName(bak)));
                }
                catch (Exception ex)
                {
                    messages.Add("错误：更新 PBT 失败，请在 IDE 中手工把新 PBL 加入库列表：" + ex.Message);
                }
            }
            else
            {
                messages.Add("提示：请在 PB IDE 中把以下 PBL 加入目标的库列表：" + string.Join("；", libraries));
            }
            return messages;
        }

        /// <summary>把导入日志保存到源码目录（失败不抛出，不能掩盖导入结果）。</summary>
        public static void SaveLog(string sourceDirectory, string text)
        {
            try
            {
                if (Directory.Exists(sourceDirectory))
                    File.WriteAllText(Path.Combine(sourceDirectory, LogFileName), text, new UTF8Encoding(true));
            }
            catch (Exception)
            {
                // 日志保存失败不能掩盖原始导入结果。
            }
        }

        private static string Key(SourceFile f)
        {
            return f.Name + "|" + (int)f.Type;
        }
    }
}

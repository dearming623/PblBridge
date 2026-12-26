using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using PblBridge.Orca;

namespace PblBridge.Import
{
    public sealed class ImportOptions
    {
        /// <summary>应用的完整库列表（顺序同 PBT），目标 PBL 必须在其中。</summary>
        public IList<string> LibraryList { get; set; }

        public string ApplicationLibrary { get; set; }
        public string ApplicationName { get; set; }

        /// <summary>导入前把涉及的 PBL 复制一份 .bak_时间戳（同一秒内重名时加 _2、_3 ...，见 BackupFile）。</summary>
        public bool Backup { get; set; } = true;

        /// <summary>true：逐个导入并多轮重试；false：PBORCA_CompileEntryImportList 整批导入。</summary>
        public bool OneByOne { get; set; }

        /// <summary>导入后全量重建应用。</summary>
        public bool RebuildAfter { get; set; }

        /// <summary>导入前需要新建的 PBL（完整路径，应同时包含在 LibraryList 中）。</summary>
        public IList<string> LibrariesToCreate { get; set; } = new List<string>();
    }

    public sealed class ImportProgress
    {
        public int Done { get; set; }
        public int Total { get; set; }
        public string Current { get; set; }

        /// <summary>状态有变化的文件（可能为 null）及其新状态。</summary>
        public SourceFile File { get; set; }
        public string Status { get; set; }

        /// <summary>写入日志的内容（可能为 null，可能多行）。</summary>
        public string Message { get; set; }
    }

    public sealed class ImportSummary
    {
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public bool Cancelled { get; set; }

        /// <summary>本次新建成功的 PBL。</summary>
        public List<string> CreatedLibraries { get; } = new List<string>();
    }

    public static class ImportService
    {
        private const int MaxPasses = 5;
        // PB7 的 ImportList 对同一目标 PBL 最多可靠持久化 200 个 ORCA 条目；
        // 源码和 PBORCA_BINARY 各算一个。超过后，同一进程可见但退出会丢失尾部条目。
        private const int MaxBatchEntriesPerLibrary = 200;
        private static readonly Regex LineBreak = new Regex("\r\n|\r|\n", RegexOptions.Compiled);

        public static ImportSummary Import(
            IList<SourceFile> files,
            ImportOptions options,
            IProgress<ImportProgress> progress,
            CancellationToken cancellationToken)
        {
            var summary = new ImportSummary();
            int total = files.Count;
            Action<SourceFile, string, string> report = (f, status, msg) =>
            {
                if (progress != null)
                    progress.Report(new ImportProgress
                    {
                        Done = summary.Succeeded + summary.Failed,
                        Total = total,
                        Current = f != null ? f.Name : null,
                        File = f,
                        Status = status,
                        Message = msg,
                    });
            };

            // 1. 检查源码能否无损转换为系统 ANSI 代码页（PB7 只认 ANSI）
            var ansi = Encoding.GetEncoding(Encoding.Default.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            var pending = new List<PreparedFile>();
            foreach (var f in files)
            {
                string body = LineBreak.Replace(f.Body, "\r\n");
                string binary = f.BinarySection == null ? null : LineBreak.Replace(f.BinarySection.TrimEnd('\r', '\n', '\0'), "\r\n") + "\r\n";
                // 旧版本导出的文件带有 ORCA 重复写出的最后一行，原样导入会被当成数据收进 PBL（见 BinarySection.Normalize）
                if (binary != null)
                {
                    int removedLines, paddedLines;
                    binary = BinarySection.Normalize(binary, out removedLines, out paddedLines);
                    if (removedLines > 0)
                        report(f, null, string.Format("提示：{0} 的 OLE 数据段有 {1} 行是旧版本导出时重复写出的，导入前已去掉",
                            f.RelativePath, removedLines));
                }
                try
                {
                    ansi.GetBytes(body);
                    if (binary != null) ansi.GetBytes(binary);
                    pending.Add(new PreparedFile { File = f, Body = body, Binary = binary });
                }
                catch (EncoderFallbackException)
                {
                    summary.Failed++;
                    report(f, "失败：含无法转换为 ANSI 的字符",
                        string.Format("失败：{0} 含系统代码页 {1} 无法表示的字符", f.RelativePath, Encoding.Default.CodePage));
                }
            }
            if (pending.Count == 0) return summary;

            // 2. 备份
            if (options.Backup)
            {
                var libs = options.RebuildAfter
                    ? options.LibraryList
                    : pending.Select(p => p.File.TargetLibrary).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var now = DateTime.Now;
                foreach (var lib in libs)
                {
                    if (!File.Exists(lib)) continue; // 将要新建的 PBL 不需要备份
                    string bak = BackupFile.Create(lib, now);
                    report(null, null, "已备份：" + bak);
                }
            }

            using (var session = new OrcaSession())
            {
                // 3. 新建缺少的 PBL（必须在设置库列表之前，库列表中的文件都要存在）
                foreach (var lib in options.LibrariesToCreate ?? new List<string>())
                {
                    if (File.Exists(lib)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(lib));
                    session.CreateLibrary(lib, "由 PblBridge 导入时创建");
                    summary.CreatedLibraries.Add(lib);
                    report(null, null, "已新建 PBL：" + lib);
                }

                session.SetLibraryList(options.LibraryList);
                session.SetCurrentApplication(options.ApplicationLibrary, options.ApplicationName);

                if (options.OneByOne)
                    ImportOneByOne(session, pending, summary, report, cancellationToken);
                else
                    ImportAsBatch(session, pending, summary, report, cancellationToken);
            }

            // 重建必须放在持久化校验和补导之后，并使用新会话读取最终落盘结果。
            if (options.RebuildAfter && !summary.Cancelled)
                RebuildAfterImport(options, report);

            return summary;
        }

        /// <summary>逐个导入；失败的对象在下一轮重试（被依赖的对象可能在后面才导入成功）。</summary>
        private static void ImportOneByOne(OrcaSession session, List<PreparedFile> pending, ImportSummary summary,
            Action<SourceFile, string, string> report, CancellationToken ct)
        {
            pending = pending
                .OrderBy(p => PbObjectTypes.GetImportOrder(p.File.Type))
                // 带 ProxyName 的对象放在同类型最后：先让它的祖先（通常也是用户对象）重新编译好，见 ProxyNamePattern
                .ThenBy(p => ProxyNamePattern.IsMatch(p.Body) ? 1 : 0)
                .ThenBy(p => p.File.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            for (int pass = 1; pending.Count > 0; pass++)
            {
                if (pass > 1)
                    report(null, null, string.Format("第 {0} 轮：重试 {1} 个失败的对象", pass, pending.Count));

                var failed = new List<PreparedFile>();
                foreach (var p in pending)
                {
                    if (ct.IsCancellationRequested)
                    {
                        summary.Cancelled = true;
                        return;
                    }

                    report(p.File, "导入中（第 " + pass + " 轮）", null);
                    var messages = new List<string>();
                    int rc = session.ImportEntry(p.File.TargetLibrary, p.File.Name, p.File.Type, p.File.Comments, p.Body, messages);
                    if (rc == 0 && p.Binary != null)
                    {
                        // 第二次调用：以 PBORCA_BINARY 导入二进制段（从开始标记行起），必须紧跟源码导入
                        var binMessages = new List<string>();
                        int rcBin = session.ImportEntry(p.File.TargetLibrary, p.File.Name, PbObjectType.Binary, null, p.Binary, binMessages);
                        if (rcBin != 0)
                        {
                            // 源码已经导入，重试也只会重复同样的二进制段，直接判定失败
                            summary.Failed++;
                            report(p.File, "失败：OLE/二进制数据未导入",
                                "失败：" + p.File.RelativePath + " 源码已导入，但 OLE/二进制数据导入失败，该对象中的 OLE 控件会丢失\r\n"
                                + string.Join("\r\n", binMessages));
                            continue;
                        }
                        messages.AddRange(binMessages);
                    }

                    if (rc == 0)
                    {
                        // 导入返回成功也要导出核对：ORCA 可能静默截断源码（见 OrcaSession.PadForDbcs）
                        string verifyNote;
                        string verifyError = Verify(session, p, out verifyNote);
                        if (verifyError != null)
                        {
                            summary.Failed++;
                            report(p.File, "失败：导入后校验不一致", "失败：" + p.File.RelativePath + " " + verifyError
                                + (messages.Count > 0 ? "\r\n" + string.Join("\r\n", messages) : string.Empty));
                            continue;
                        }
                        summary.Succeeded++;
                        if (verifyNote != null) messages.Insert(0, verifyNote);
                        report(p.File, p.Binary != null ? "成功（含 OLE，已校验）" : "成功（已校验）",
                            messages.Count > 0 ? p.File.RelativePath + "\r\n" + string.Join("\r\n", messages) : null);
                    }
                    else
                    {
                        p.Messages = messages;
                        failed.Add(p);
                    }
                }

                // 本轮没有任何进展，或达到最大轮数：剩下的判定为失败
                if (failed.Count == pending.Count || pass >= MaxPasses)
                {
                    foreach (var p in failed)
                    {
                        summary.Failed++;
                        report(p.File, "失败", "失败：" + p.File.RelativePath + "\r\n" + string.Join("\r\n", p.Messages));
                    }
                    return;
                }
                pending = failed;
            }
        }

        private static void ImportAsBatch(OrcaSession session, List<PreparedFile> pending, ImportSummary summary,
            Action<SourceFile, string, string> report, CancellationToken ct)
        {
            // 带 ProxyName 的对象（远程对象）不放入整批，整批完成后逐个导入，见 ProxyNamePattern
            var deferred = pending.Where(p => ProxyNamePattern.IsMatch(p.Body)).ToList();
            var batch = pending.Except(deferred).ToList();
            foreach (var p in batch) report(p.File, "整批导入中", null);
            foreach (var p in deferred) report(p.File, "带 ProxyName，待整批之后逐个导入", null);
            if (deferred.Count > 0)
                report(null, null, string.Format("{0} 个带 ProxyName 的对象不参与整批导入（PB7 ORCA 整批导入这类对象可能崩溃），整批之后逐个导入：{1}",
                    deferred.Count, string.Join("，", deferred.Select(p => p.File.Name))));

            // 带二进制段的对象：紧跟一个同名、类型为 PBORCA_BINARY 的元素。
            // 保持一个完整列表，使 ORCA 能同时处理跨库和循环依赖。
            var libs = new List<string>();
            var names = new List<string>();
            var types = new List<PbObjectType>();
            var comments = new List<string>();
            var syntaxes = new List<string>();
            foreach (var p in batch)
            {
                AddToImportList(p, libs, names, types, comments, syntaxes);
            }

            var messages = new List<string>();
            int rc = 0;
            if (batch.Count > 0)
            {
                rc = session.ImportEntries(libs, names, types, comments, syntaxes, messages);
                string header = rc == 0
                    ? string.Format("整批导入返回成功：{0} 个对象", batch.Count)
                    : string.Format("整批导入返回错误（{0}）", rc);
                if (messages.Count > 0) header += "\r\n" + string.Join("\r\n", messages);
                report(null, null, header);
            }

            var oversizedLibraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in batch.GroupBy(p => p.File.TargetLibrary, StringComparer.OrdinalIgnoreCase))
            {
                int entryCount = group.Sum(p => p.Binary == null ? 1 : 2);
                if (entryCount > MaxBatchEntriesPerLibrary)
                {
                    oversizedLibraries.Add(group.Key);
                    report(null, null, string.Format(
                        "{0} 有 {1} 个 ORCA 条目，超过 PB7 批量持久化上限 {2}，将逐个写入该库",
                        Path.GetFileName(group.Key), entryCount, MaxBatchEntriesPerLibrary));
                }
            }

            // 整批导入返回错误时，整批的对象全部逐个重新导入：
            // 1. 编译失败的对象 ORCA 仍会把源码写入 PBL，导出校验会通过，只有逐个导入才能得到准确的结果和各自的编译信息；
            // 2. 声明部分的错误还会让同批其他对象的编译结果不完整，且源码校验看不出来。实测（PB7 示例）：
            //    w_dw_expressions（控件声明中字符串未闭合）与 nvo_database 同批导入后，再编译 nvo_database 带 ProxyName 的后代，
            //    pborc70.dll 访问违例、进程崩溃；把 nvo_database 重新单独导入一次即恢复。
            bool batchFailed = rc != 0;
            if (batchFailed && batch.Count > 0)
                report(null, null, string.Format("整批导入有错误，{0} 个对象全部改为逐个重新导入", batch.Count));

            // 小库保留整批导入结果（可处理复杂/循环依赖）；超限库、整批出错或校验失败的对象
            // 再用可靠的单对象 API 持久化，避免进程退出后条目丢失。
            var retry = new List<PreparedFile>(deferred);
            foreach (var p in batch)
            {
                if (oversizedLibraries.Contains(p.File.TargetLibrary))
                {
                    report(p.File, "超过 PB7 批量上限，待逐个持久化", null);
                    retry.Add(p);
                    continue;
                }
                if (batchFailed)
                {
                    report(p.File, "整批导入有错误，待逐个重新导入", null);
                    retry.Add(p);
                    continue;
                }

                string verifyNote;
                string verifyError = Verify(session, p, out verifyNote);
                if (verifyError == null)
                {
                    summary.Succeeded++;
                    report(p.File, p.Binary != null ? "成功（含 OLE，已校验）" : "成功（已校验）",
                        verifyNote != null ? p.File.RelativePath + "\r\n" + verifyNote : null);
                }
                else
                {
                    report(p.File, "整批导入未通过校验，待逐个重试", p.File.RelativePath + " " + verifyError);
                    retry.Add(p);
                }
            }

            if (retry.Count > 0)
            {
                report(null, null, string.Format("开始逐个持久化/重试 {0} 个对象", retry.Count));
                ImportOneByOne(session, retry, summary, report, ct);
            }
        }

        /// <summary>
        /// PB7 ORCA 的缺陷（实测 PB7 示例 pbexamuo.pbl 的 uo_sales_order）：用户对象带 ProxyName（远程对象）、源码含原型段，
        /// 并且与它的祖先在同一次 PBORCA_CompileEntryImportList 中导入时，pborc70.dll 内部访问违例，整个进程崩溃。
        /// 单独导入或与其他对象一起整批导入都正常，所以这类对象一律改为逐个导入。
        /// </summary>
        private static readonly Regex ProxyNamePattern = new Regex(@"^\s*string\s+ProxyName\s*=", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);

        private static void AddToImportList(PreparedFile p, List<string> libs, List<string> names,
            List<PbObjectType> types, List<string> comments, List<string> syntaxes)
        {
            libs.Add(p.File.TargetLibrary);
            names.Add(p.File.Name);
            types.Add(p.File.Type);
            comments.Add(p.File.Comments);
            syntaxes.Add(p.Body);
            if (p.Binary != null)
            {
                libs.Add(p.File.TargetLibrary);
                names.Add(p.File.Name);
                types.Add(PbObjectType.Binary);
                comments.Add(null);
                syntaxes.Add(p.Binary);
            }
        }

        private static void RebuildAfterImport(ImportOptions options,
            Action<SourceFile, string, string> report)
        {
            report(null, null, "开始全量重建应用...");
            var messages = new List<string>();
            using (var session = new OrcaSession())
            {
                session.SetLibraryList(options.LibraryList);
                session.SetCurrentApplication(options.ApplicationLibrary, options.ApplicationName);
                try
                {
                    int rc = session.RebuildApplication(messages);
                    messages.Insert(0, rc == 0 ? "全量重建完成" : "全量重建有错误：");
                }
                catch (EntryPointNotFoundException)
                {
                    messages.Add("当前 pborc70.dll 不支持 PBORCA_ApplicationRebuild，请在 PB IDE 中手工 Full Rebuild。");
                }
            }
            report(null, null, string.Join("\r\n", messages));
        }

        /// <summary>
        /// 导入后从 PBL 导出该对象，与要导入的源码比较（忽略换行写法、末尾空白和空白行）；有二进制段时确认二进制数据存在。
        /// 通过返回 null，否则返回原因。
        /// PB 导出时按 forward prototypes 的顺序重新排列函数/事件的实现，手工编辑的文件里实现顺序与原型不同时，
        /// 逐行比较会不一致但内容其实完整：这种情况下按“相邻的函数/事件块排序后比较”判定通过，并通过 note 提示。
        /// </summary>
        private static string Verify(OrcaSession session, PreparedFile p, out string note)
        {
            note = null;
            string actual;
            try
            {
                int escaped;
                actual = AnsiText.Decode(session.ExportEntry(p.File.TargetLibrary, p.File.Name, p.File.Type), Encoding.Default, out escaped);
            }
            catch (OrcaException ex)
            {
                return "导入后读不到该对象：" + ex.Message;
            }

            var la = NormalizeForCompare(actual);
            var le = NormalizeForCompare(p.Body);
            if (!SameText(la, le))
            {
                if (SameText(CanonicalizeBlockOrder(la), CanonicalizeBlockOrder(le)))
                {
                    note = "  提示：PB 按 forward prototypes 的顺序重新排列了函数/事件实现，内容一致；"
                        + "重新导出后文件中的顺序会与 PBL 一致";
                }
                else
                {
                    int i = 0;
                    while (i < la.Count && i < le.Count && la[i].Text == le[i].Text) i++;
                    if (la.Count < le.Count && i == la.Count)
                        return string.Format("导入后的源码被截断：PBL 中只到文件第 {0} 行（非空行 文件 {1} / PBL {2}）",
                            le[i].Line + p.File.HeaderLineCount, le.Count, la.Count);
                    return string.Format("导入后的源码与文件不一致：从文件第 {0} 行起不同（非空行 文件 {1} / PBL {2}）\r\n    文件：{3}\r\n    PBL ：{4}",
                        i < le.Count ? le[i].Line + p.File.HeaderLineCount : 0, le.Count, la.Count,
                        i < le.Count ? Shorten(le[i].Text) : "（文件已结束）",
                        i < la.Count ? Shorten(la[i].Text) : "（PBL 中已结束）");
                }
            }

            if (p.Binary != null)
            {
                try
                {
                    bool quirk;
                    string actualBinary = session.TryExportBinary(p.File.TargetLibrary, p.File.Name, out quirk);
                    if (actualBinary == null)
                        return "OLE/二进制数据没有导入，该对象中的 OLE 控件会丢失";
                    if (BinarySection.DataLines(BinarySection.Normalize(actualBinary)) != BinarySection.DataLines(p.Binary))
                        note = (note == null ? string.Empty : note + "\r\n")
                            + "  警告：导入后 PBL 中的 OLE/二进制数据与文件中的不一致，请在 IDE 中检查该对象的 OLE 控件";
                }
                catch (OrcaException ex)
                {
                    return "OLE/二进制数据校验失败：" + ex.Message;
                }
            }
            return null;
        }

        private struct SourceLine
        {
            public int Line;    // 在 Body 中的行号（从 1 起）
            public string Text;
        }

        /// <summary>统一换行、去掉行尾空白和空白行，保留每行原来的行号。</summary>
        private static List<SourceLine> NormalizeForCompare(string s)
        {
            var lines = LineBreak.Split(s ?? string.Empty);
            var result = new List<SourceLine>(lines.Length);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd(' ', '\t', '\0');
                if (line.Trim().Length > 0) result.Add(new SourceLine { Line = i + 1, Text = line });
            }
            return result;
        }

        private static bool SameText(IList<SourceLine> a, IList<SourceLine> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!string.Equals(a[i].Text, b[i].Text, StringComparison.Ordinal)) return false;
            return true;
        }

        // 函数/事件实现块：头行以 ";" 结束原型（脚本第一行可能紧跟在 ";" 后面），到 end function / end subroutine / end event 为止。
        // forward prototypes 中的原型行没有 ";"，不会被当成块。
        private static readonly Regex RoutineHeader = new Regex(
            @"^(global\s+|public\s+|private\s+|protected\s+)?(function|subroutine)\s[^;]*\)\s*;", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RoutineEnd = new Regex(@"^end\s+(function|subroutine)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex EventHeader = new Regex(@"^event\s[^;]*;", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex EventEnd = new Regex(@"^end\s+event\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>把连续出现的函数/事件实现块按内容排序，其余行保持原位，用于忽略 PB 导出时对实现顺序的调整。</summary>
        private static List<SourceLine> CanonicalizeBlockOrder(List<SourceLine> lines)
        {
            var result = new List<SourceLine>(lines.Count);
            int i = 0;
            while (i < lines.Count)
            {
                var group = new List<List<SourceLine>>();
                Regex end;
                while (i < lines.Count && (end = BlockEnd(lines[i].Text)) != null)
                {
                    int j = i + 1;
                    while (j < lines.Count && !end.IsMatch(lines[j].Text)) j++;
                    if (j >= lines.Count) break; // 没有结束行：不当作块
                    group.Add(lines.GetRange(i, j - i + 1));
                    i = j + 1;
                }
                if (group.Count > 0)
                {
                    group.Sort((x, y) => string.CompareOrdinal(
                        string.Join("\n", x.Select(l => l.Text)), string.Join("\n", y.Select(l => l.Text))));
                    foreach (var block in group) result.AddRange(block);
                }
                else
                {
                    result.Add(lines[i++]);
                }
            }
            return result;
        }

        private static Regex BlockEnd(string line)
        {
            if (RoutineHeader.IsMatch(line)) return RoutineEnd;
            if (EventHeader.IsMatch(line)) return EventEnd;
            return null;
        }

        private static string Shorten(string s)
        {
            s = s.Trim();
            return s.Length > 100 ? s.Substring(0, 100) + "…" : s;
        }

        private sealed class PreparedFile
        {
            public SourceFile File;
            public string Body;
            public string Binary;
            public List<string> Messages = new List<string>();
        }
    }
}

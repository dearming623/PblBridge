using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using PblBridge.Orca;

namespace PblBridge.Export
{
    public sealed class ExportOptions
    {
        public string OutputDirectory { get; set; }

        /// <summary>每个 PBL 导出到 “PBL名_pbl” 子目录（见 LibraryFolder）。</summary>
        public bool SubfolderPerLibrary { get; set; } = true;

        /// <summary>补上 IDE 导出时会写入的 $PBExportHeader$ / $PBExportComments$ 行，保证可再导入 PB。</summary>
        public bool AddExportHeader { get; set; } = true;

        /// <summary>统一换行为 CRLF。</summary>
        public bool NormalizeLineEndings { get; set; } = true;

        /// <summary>ORCA 返回内容的编码，PB7 为系统 ANSI 代码页。</summary>
        public Encoding SourceEncoding { get; set; } = Encoding.Default;

        public Encoding OutputEncoding { get; set; } = Encoding.Default;
    }

    public sealed class ExportProgress
    {
        public int Done { get; set; }
        public int Total { get; set; }
        public string Current { get; set; }

        /// <summary>需要写入日志的消息（失败、警告），普通进度为 null。</summary>
        public string Message { get; set; }
    }

    public sealed class ExportSummary
    {
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public int Skipped { get; set; }

        /// <summary>其中带二进制数据段（OLE 等）的对象数。</summary>
        public int WithBinary { get; set; }

        /// <summary>带二进制数据段的对象（PBL\文件名），写入日志便于核对。</summary>
        public List<string> BinaryObjects { get; } = new List<string>();

        /// <summary>以 PBORCA_BINARY 导出时 ORCA 返回 -10、按“没有二进制数据”处理的对象（PBL\文件名）。</summary>
        public List<string> NoBinaryByBufferCode { get; } = new List<string>();

        /// <summary>源码已导出、但读取二进制数据出错的对象数。</summary>
        public int BinaryWarnings { get; set; }

        /// <summary>有字节写成 ~hXX 转义的对象（PBL\文件名）。</summary>
        public List<string> EscapedObjects { get; } = new List<string>();

        /// <summary>导出日志文件路径。</summary>
        public string LogFile { get; set; }

        public bool Cancelled { get; set; }
    }

    public static class ExportService
    {
        private const string HeaderPrefix = "$PBExportHeader$";
        private const string CommentsPrefix = "$PBExportComments$";
        private static readonly Regex LineBreak = new Regex("\r\n|\r|\n", RegexOptions.Compiled);

        /// <summary>
        /// 批量导出。内部创建并持有一个 ORCA 会话，必须在同一个线程内完成（调用方用 Task.Run 包一层即可）。
        /// </summary>
        public static ExportSummary Export(
            IList<LibraryEntry> entries,
            ExportOptions options,
            IProgress<ExportProgress> progress,
            CancellationToken cancellationToken)
        {
            if (entries == null) throw new ArgumentNullException(nameof(entries));
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (string.IsNullOrWhiteSpace(options.OutputDirectory)) throw new ArgumentException("未指定输出目录。");

            var summary = new ExportSummary();
            var written = new Dictionary<string, LibraryEntry>(StringComparer.OrdinalIgnoreCase);
            var log = new List<string>();
            var binaryErrorCounts = new Dictionary<string, int>();
            var started = DateTime.Now;
            OrcaSession session = new OrcaSession();

            try
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        summary.Cancelled = true;
                        break;
                    }

                    var entry = entries[i];
                    var messages = new List<string>();
                    string where = Path.GetFileName(entry.LibraryPath) + "\\" + entry.FileName;

                    if (!PbObjectTypes.IsExportable(entry.Type))
                    {
                        summary.Skipped++;
                    }
                    else
                    {
                        // 失败时换一个新的 ORCA 会话重试一次：前一个对象的错误可能让会话状态异常，导致后面连续失败
                        for (int attempt = 1; attempt <= 2; attempt++)
                        {
                            try
                            {
                                ExportToFile(session, entry, options, written, summary, messages, binaryErrorCounts);
                                if (attempt == 2) messages.Add("提示：" + where + " 第一次失败，重新打开 ORCA 会话后重试成功");
                                break;
                            }
                            catch (Exception ex)
                            {
                                if (attempt == 1)
                                {
                                    messages.Add(string.Format("重试：{0} 第一次失败（{1}），重新打开 ORCA 会话后重试", where, ex.Message));
                                    session.Dispose();
                                    session = new OrcaSession();
                                    continue;
                                }
                                summary.Failed++;
                                messages.Add(string.Format("失败：{0} - {1}（{2}）", where, ex.Message, ex.GetType().Name));
                            }
                        }
                    }

                    string message = messages.Count > 0 ? string.Join("\r\n", messages) : null;
                    if (message != null) log.Add(message);
                    if (progress != null)
                    {
                        progress.Report(new ExportProgress
                        {
                            Done = i + 1,
                            Total = entries.Count,
                            Current = entry.FileName,
                            Message = message,
                        });
                    }
                }
            }
            finally
            {
                session.Dispose();
            }

            // 二进制段读取错误汇总（按错误信息归类）
            foreach (var kv in binaryErrorCounts)
                log.Add(string.Format("汇总：{0} 个对象读取 OLE/二进制数据时出错，源码已正常导出：{1}", kv.Value, kv.Key));

            summary.LogFile = WriteLogFile(options.OutputDirectory, entries.Count, summary, log, started);
            if (progress != null && binaryErrorCounts.Count > 0)
            {
                progress.Report(new ExportProgress
                {
                    Done = entries.Count,
                    Total = entries.Count,
                    Message = string.Join("\r\n", binaryErrorCounts.Select(kv => string.Format(
                        "汇总：{0} 个对象读取 OLE/二进制数据时出错（源码已正常导出）：{1}", kv.Value, kv.Key))),
                });
            }
            return summary;
        }

        /// <summary>导出一个对象并写文件；出错时抛异常（由调用方重试 / 计入失败）。</summary>
        private static void ExportToFile(OrcaSession session, LibraryEntry entry, ExportOptions options,
            Dictionary<string, LibraryEntry> written, ExportSummary summary, List<string> messages,
            Dictionary<string, int> binaryErrorCounts)
        {
            string rawBinary, binaryWarning;
            bool wrapped, bufferQuirk;
            int escapedBytes;
            // 输出编码就是 ORCA 的代码页（ANSI 导出）时，解不了的字节原样写回，文件与 PBL 中的字节一致；
            // 其他编码（UTF-8 等）无法表示这些字节，写成 ~hXX。
            bool keepRawBytes = KeepsRawBytes(options);
            string text = ExportOne(session, entry, options, out rawBinary, out wrapped, out binaryWarning, out bufferQuirk, out escapedBytes,
                keepRawBytes ? (Func<byte, string>)RawByteMark : null);

            string dir = options.SubfolderPerLibrary
                ? Path.Combine(options.OutputDirectory, LibraryFolder.GetFolderName(entry.LibraryPath))
                : options.OutputDirectory;
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, SanitizeFileName(entry.FileName));
            if (keepRawBytes) File.WriteAllBytes(path, EncodeWithRawBytes(text, options.OutputEncoding));
            else File.WriteAllText(path, text, options.OutputEncoding);

            // 以下只在写文件成功后统计，避免重试时重复计数
            LibraryEntry previous;
            if (written.TryGetValue(path, out previous) && previous != entry)
            {
                messages.Add(string.Format("警告：{0} 与 {1} 中的同名对象冲突，已覆盖 {2}",
                    Path.GetFileName(entry.LibraryPath), Path.GetFileName(previous.LibraryPath), path));
            }
            written[path] = entry;
            summary.Succeeded++;
            if (escapedBytes > 0 && !keepRawBytes)
            {
                summary.EscapedObjects.Add(Path.GetFileName(entry.LibraryPath) + "\\" + entry.FileName);
                messages.Add(string.Format("提示：{0}\\{1} 中有 {2} 个字节无法按代码页 {3} 解码，已写成 ~hXX 转义（导入后值不变）",
                    Path.GetFileName(entry.LibraryPath), entry.FileName, escapedBytes, options.SourceEncoding.CodePage));
            }

            if (rawBinary != null)
            {
                summary.WithBinary++;
                summary.BinaryObjects.Add(Path.GetFileName(entry.LibraryPath) + "\\" + entry.FileName);
                if (summary.WithBinary == 1) messages.Add(DescribeBinarySample(entry, rawBinary, wrapped));
            }
            if (bufferQuirk) summary.NoBinaryByBufferCode.Add(Path.GetFileName(entry.LibraryPath) + "\\" + entry.FileName);
            if (binaryWarning != null)
            {
                // 同类错误只逐条记录前 5 个，其余在最后汇总
                // 按 ORCA 返回码归类（错误信息里带对象名，不能直接按文本归类）
                var code = Regex.Match(binaryWarning, @"\((-?\d+)\)");
                string key = code.Success
                    ? "ORCA 返回 " + code.Groups[1].Value + "（" + OrcaException.DescribeCode(int.Parse(code.Groups[1].Value)) + "）"
                    : binaryWarning;
                int n;
                binaryErrorCounts.TryGetValue(key, out n);
                binaryErrorCounts[key] = n + 1;
                summary.BinaryWarnings++;
                if (n < 5)
                    messages.Add(string.Format("警告：{0}\\{1} 源码已导出，读取 OLE/二进制数据出错：{2}",
                        Path.GetFileName(entry.LibraryPath), entry.FileName, binaryWarning));
            }
        }

        /// <summary>把本次导出的全部警告/失败写入输出目录下的日志文件，返回其路径（写失败时返回 null）。</summary>
        private static string WriteLogFile(string outputDirectory, int total, ExportSummary summary, List<string> log, DateTime started)
        {
            try
            {
                Directory.CreateDirectory(outputDirectory);
                string path = Path.Combine(outputDirectory, "_pblbridge_export.log");
                var sb = new StringBuilder();
                sb.AppendLine("PblBridge " + typeof(ExportService).Assembly.GetName().Version + " 导出日志");
                sb.AppendLine("开始：" + started.ToString("yyyy-MM-dd HH:mm:ss") + "    结束：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("系统 ANSI 代码页：" + Encoding.Default.CodePage);
                sb.AppendLine(string.Format("对象 {0} 个：成功 {1}（含 OLE {2}，OLE 读取出错 {3}），失败 {4}，跳过 {5}{6}",
                    total, summary.Succeeded, summary.WithBinary, summary.BinaryWarnings, summary.Failed, summary.Skipped,
                    summary.Cancelled ? "，已取消" : string.Empty));
                sb.AppendLine();
                foreach (var line in log) sb.AppendLine(line);
                if (summary.BinaryObjects.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("含 OLE/二进制数据段的对象（" + summary.BinaryObjects.Count + " 个）：");
                    foreach (var o in summary.BinaryObjects) sb.AppendLine("  " + o);
                }
                if (summary.NoBinaryByBufferCode.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("以下 " + summary.NoBinaryByBufferCode.Count + " 个对象以 PBORCA_BINARY 导出时 ORCA 返回 -10（缓冲区太小，加大到上限仍如此），"
                                  + "按“没有 OLE/二进制数据”处理。如果 PB IDE 导出其中某个对象时带有 Binary Data Section，请反馈：");
                    foreach (var o in summary.NoBinaryByBufferCode) sb.AppendLine("  " + o);
                }
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
                return path;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>输出编码与 ORCA 的代码页相同（ANSI 导出），可以把解不了的字节原样写回。</summary>
        private static bool KeepsRawBytes(ExportOptions options)
        {
            var output = options.OutputEncoding;
            return output.CodePage == options.SourceEncoding.CodePage
                   && !(output is UTF8Encoding) && !(output is UnicodeEncoding) && !(output is UTF32Encoding);
        }

        /// <summary>
        /// 解不了的字节在文本中的临时写法：单独的低位代理字符 U+DC00 + 字节值。
        /// 正常解码的文本里不会出现单独的代理字符，写文件时（<see cref="EncodeWithRawBytes"/>）还原为原字节。
        /// </summary>
        private static string RawByteMark(byte b)
        {
            return ((char)(0xDC00 + b)).ToString();
        }

        /// <summary>按 <paramref name="encoding"/> 编码，<see cref="RawByteMark"/> 写成的字符还原为原字节。</summary>
        internal static byte[] EncodeWithRawBytes(string text, Encoding encoding)
        {
            var output = new MemoryStream(text.Length + 16);
            int start = 0;
            for (int i = 0; i <= text.Length; i++)
            {
                bool mark = i < text.Length && text[i] >= '\uDC80' && text[i] <= '\uDCFF'
                            && !(i > 0 && char.IsHighSurrogate(text[i - 1]));
                if (i < text.Length && !mark) continue;
                if (i > start)
                {
                    byte[] run = encoding.GetBytes(text.Substring(start, i - start));
                    output.Write(run, 0, run.Length);
                }
                if (mark) output.WriteByte((byte)(text[i] - 0xDC00));
                start = i + 1;
            }
            return output.ToArray();
        }

        internal static string ExportOne(OrcaSession session, LibraryEntry entry, ExportOptions options, out string rawBinary, out bool wrapped)
        {
            string binaryWarning;
            bool bufferQuirk;
            int escapedBytes;
            return ExportOne(session, entry, options, out rawBinary, out wrapped, out binaryWarning, out bufferQuirk, out escapedBytes);
        }

        /// <summary>
        /// 导出一个对象的完整文件内容（源码 + 二进制段）。rawBinary 为 ORCA 返回的二进制段原文，没有时为 null。
        /// 读取二进制段出错不会让整个对象失败：源码照常返回，错误放在 binaryWarning 中。
        /// </summary>
        internal static string ExportOne(OrcaSession session, LibraryEntry entry, ExportOptions options,
            out string rawBinary, out bool wrapped, out string binaryWarning, out bool bufferQuirk, out int escapedBytes,
            Func<byte, string> escape = null)
        {
            binaryWarning = null;
            bufferQuirk = false;
            byte[] raw = session.ExportEntry(entry.LibraryPath, entry.Name, entry.Type);
            // 当前代码页解不了的字节默认写成 ~hXX，避免丢字节（见 AnsiText）；ANSI 导出时由 escape 标记、写文件时还原
            string source = escape != null
                ? AnsiText.Decode(raw, 0, raw.Length, options.SourceEncoding, escape, out escapedBytes)
                : AnsiText.Decode(raw, options.SourceEncoding, out escapedBytes);

            // 二进制数据段（OLE 等）：PB7 的 ORCA 不会随源码导出，需要单独以 PBORCA_BINARY 导出后追加。
            // PB7 的目录和 LibraryEntryInformation 都看不到 Binary 条目，所以每个对象都直接尝试导出。
            rawBinary = null;
            wrapped = false;
            string binary = null;
            bool verbatim = false;
            if (PbObjectTypes.CanHaveBinary(entry.Type)
                && source.IndexOf(BinarySection.StartMarker, StringComparison.Ordinal) < 0)
            {
                try
                {
                    rawBinary = session.TryExportBinary(entry.LibraryPath, entry.Name, out bufferQuirk);
                }
                catch (OrcaException ex)
                {
                    // 没有二进制数据的对象，ORCA 可能返回 -3 以外的错误码；不能因此让源码导出失败
                    rawBinary = null;
                    binaryWarning = ex.Message;
                }
                if (rawBinary != null)
                {
                    // PB7 实测：返回内容已是 IDE 格式（以换行 + 开始标记开头，带结束标记），原样追加
                    verbatim = rawBinary.IndexOf(BinarySection.StartMarker, StringComparison.Ordinal) >= 0
                               && rawBinary.IndexOf(BinarySection.EndMarker, StringComparison.Ordinal) >= 0;
                    binary = verbatim ? rawBinary.TrimEnd('\0') : BinarySection.EnsureMarkers(rawBinary, out wrapped);
                    // 去掉 ORCA 重复写出的最后一行、最后一行补 0，与 IDE 导出一致（见 BinarySection.Normalize）
                    binary = BinarySection.Normalize(binary);
                }
            }

            return BuildSource(entry, source, binary, verbatim, options);
        }

        /// <summary>第一个带二进制段的对象，在日志里记录 ORCA 返回内容的首尾行，便于核对格式。</summary>
        private static string DescribeBinarySample(LibraryEntry entry, string rawBinary, bool wrapped)
        {
            var lines = LineBreak.Split(rawBinary.Trim('\r', '\n', '\0', ' '));
            Func<string, string> cut = s => s.Length > 80 ? s.Substring(0, 80) + "..." : s;
            return string.Format(
                "二进制段：{0} 含 OLE/二进制数据，ORCA 返回 {1} 行，{2}。\r\n    首行：{3}\r\n    次行：{4}\r\n    末行：{5}",
                entry.FileName, lines.Length,
                wrapped ? "未带开始/结束标记，已自动补上" : "已带开始/结束标记",
                cut(lines[0]), lines.Length > 1 ? cut(lines[1]) : string.Empty, cut(lines[lines.Length - 1]));
        }

        internal static string BuildSource(LibraryEntry entry, string source, string binarySection, ExportOptions options)
        {
            return BuildSource(entry, source, binarySection, false, options);
        }

        /// <param name="verbatim">true：binarySection 是 ORCA 原样返回的完整段，直接接在源码后面，不增删任何字符。</param>
        internal static string BuildSource(LibraryEntry entry, string source, string binarySection, bool verbatim, ExportOptions options)
        {
            if (binarySection != null && verbatim)
            {
                source = source.TrimEnd('\0') + binarySection;
            }
            else if (binarySection != null)
            {
                source = source.TrimEnd('\0');
                if (!source.EndsWith("\n")) source += "\r\n";
                source += binarySection + "\r\n";
            }

            var sb = new StringBuilder(source.Length + 256);
            if (options.AddExportHeader && !source.StartsWith(HeaderPrefix, StringComparison.Ordinal))
            {
                sb.Append(HeaderPrefix).Append(entry.FileName).Append("\r\n");
                if (!string.IsNullOrEmpty(entry.Comments))
                    sb.Append(CommentsPrefix).Append(entry.Comments).Append("\r\n");
            }
            sb.Append(source);

            string text = sb.ToString();
            return options.NormalizeLineEndings ? LineBreak.Replace(text, "\r\n") : text;
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }
    }
}

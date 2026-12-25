using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using PblBridge.Orca;

namespace PblBridge.Export
{
    /// <summary>
    /// 单个对象的诊断导出：保存 ORCA 原始返回数据，并与 PB IDE 导出的同一对象逐行对比，
    /// 用于定位“导出文件与 IDE 不一致”的问题。
    /// </summary>
    public static class ExportDiagnostics
    {
        private static readonly Regex LineBreak = new Regex("\r\n|\r|\n", RegexOptions.Compiled);

        /// <summary>执行诊断，返回报告文本；文件写入 outputRoot\diag_对象名_时间。</summary>
        public static string Run(LibraryEntry entry, ExportOptions options, string outputRoot, string ideFile, out string diagDirectory)
        {
            diagDirectory = Path.Combine(outputRoot, "diag_" + entry.Name + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Directory.CreateDirectory(diagDirectory);

            var r = new StringBuilder();
            r.AppendLine("PB7 导出诊断报告");
            r.AppendLine("对象：" + entry.FileName + "    PBL：" + entry.LibraryPath);
            r.AppendLine("目录中标记含二进制：" + entry.HasBinary + "    系统 ANSI 代码页：" + Encoding.Default.CodePage);
            r.AppendLine("工具版本：" + typeof(ExportDiagnostics).Assembly.GetName().Version);
            r.AppendLine();

            string toolText = null;
            using (var session = new OrcaSession())
            {
                var src = session.ExportRaw(entry.LibraryPath, entry.Name, entry.Type);
                File.WriteAllBytes(Path.Combine(diagDirectory, "orca_source.raw"), src.Data);
                Describe(r, "ORCA 源码导出（" + PbObjectTypes.GetDisplayName(entry.Type) + "）", src, false);

                var bin = session.ExportRaw(entry.LibraryPath, entry.Name, PbObjectType.Binary);
                File.WriteAllBytes(Path.Combine(diagDirectory, "orca_binary.raw"), bin.Data);
                Describe(r, "ORCA 二进制导出（PBORCA_BINARY）", bin, true);

                int srcEnd = src.FirstNul >= 0 ? src.FirstNul : src.Data.Length;
                r.AppendLine("   源码结尾 8 字节：" + BitConverter.ToString(src.Data, Math.Max(0, srcEnd - 8), Math.Min(8, srcEnd)).Replace("-", " "));

                try
                {
                    string rawBinary;
                    bool wrapped;
                    toolText = ExportService.ExportOne(session, entry, options, out rawBinary, out wrapped);
                    File.WriteAllText(Path.Combine(diagDirectory, "tool_" + entry.FileName), toolText, Encoding.Default);
                    r.AppendLine("== 工具生成的导出文件：tool_" + entry.FileName
                                 + (rawBinary == null ? "（未追加二进制段）" : wrapped ? "（二进制段已自动补标记）" : "（二进制段原样追加）"));
                }
                catch (Exception ex)
                {
                    r.AppendLine("== 工具导出失败：" + ex.Message);
                }
            }
            r.AppendLine();

            if (!string.IsNullOrEmpty(ideFile) && toolText != null)
            {
                string ideText = File.ReadAllText(ideFile, Encoding.Default);
                File.Copy(ideFile, Path.Combine(diagDirectory, "ide_" + Path.GetFileName(ideFile)), true);
                Compare(r, ideText, toolText);
            }
            else
            {
                r.AppendLine("（未提供 IDE 导出文件，跳过对比）");
            }

            File.WriteAllText(Path.Combine(diagDirectory, "report.txt"), r.ToString(), new UTF8Encoding(true));
            return r.ToString();
        }

        private static void Describe(StringBuilder r, string title, RawExportResult x, bool binary)
        {
            r.AppendLine("== " + title);
            r.AppendFormat("   LibraryEntryInformation 返回 {0}{1}，lSourceSize={2}，lObjectSize={3}\r\n",
                x.InfoRc, x.InfoRc == 0 ? string.Empty : "（" + OrcaException.DescribeCode(x.InfoRc) + "）" + Suffix(x.InfoError),
                x.InfoSourceSize, x.InfoObjectSize);
            r.AppendFormat("   LibraryEntryExport 返回 {0}{1}，缓冲区 {2} 字节，第一个 0 字节位置 {3}，最后非 0 字节位置 {4}\r\n",
                x.ExportRc, x.ExportRc == 0 ? string.Empty : "（" + OrcaException.DescribeCode(x.ExportRc) + "）" + Suffix(x.ExportError),
                x.BufferSize, x.FirstNul, x.LastNonZero);
            if (x.ExportRc != 0 || x.Data.Length == 0) return;

            int textLen = x.FirstNul >= 0 ? x.FirstNul : x.Data.Length;
            int printable = 0, crlf = 0, other = 0, hex = 0;
            for (int i = 0; i < textLen; i++)
            {
                byte b = x.Data[i];
                if (b == 13 || b == 10) crlf++;
                else if (b >= 32 && b < 127)
                {
                    printable++;
                    if ((b >= '0' && b <= '9') || (b >= 'a' && b <= 'f') || (b >= 'A' && b <= 'F')) hex++;
                }
                else other++;
            }
            r.AppendFormat("   文本部分 {0} 字节：可打印 {1}（其中十六进制字符 {2}），换行 {3}，其他 {4}\r\n",
                textLen, printable, hex, crlf, other);
            if (x.LastNonZero >= textLen)
                r.AppendFormat("   注意：第一个 0 字节之后还有 {0} 字节非 0 数据（可能是原始二进制而非文本）\r\n", x.LastNonZero + 1 - textLen);

            if (binary)
            {
                string text = Encoding.Default.GetString(x.Data, 0, textLen);
                var lines = LineBreak.Split(text.TrimEnd('\r', '\n'));
                r.AppendFormat("   共 {0} 行；各行长度（前 10 行）：{1}\r\n", lines.Length,
                    string.Join(", ", lines.Take(10).Select(l => l.Length)));
                foreach (var l in lines.Take(3)) r.AppendLine("   | " + Cut(l, 120));
                if (lines.Length > 3) r.AppendLine("   | ...\r\n   | " + Cut(lines[lines.Length - 1], 120));
            }
            r.AppendLine("   前 64 字节（十六进制）：" + BitConverter.ToString(x.Data, 0, Math.Min(64, x.Data.Length)).Replace("-", " "));
        }

        private static void Compare(StringBuilder r, string ideText, string toolText)
        {
            r.AppendLine("== 与 IDE 导出文件对比");

            // 整个文件逐字符对比（包括换行、空行、文件末尾）
            int whole = FirstDiff(ideText, toolText);
            if (whole < 0)
            {
                r.AppendLine("   整个文件：逐字符完全相同");
                return;
            }
            r.AppendFormat("   整个文件：IDE {0} 字符，工具 {1} 字符，第一个不同位置 {2}（第 {3} 行）\r\n",
                ideText.Length, toolText.Length, whole, ideText.Substring(0, Math.Min(whole, ideText.Length)).Count(c => c == '\n') + 1);
            r.AppendLine("     IDE ：" + Escape(Window(ideText, whole)));
            r.AppendLine("     工具：" + Escape(Window(toolText, whole)));

            string ideSrc, ideBin, toolSrc, toolBin;
            BinarySection.Split(ideText, out ideSrc, out ideBin);
            BinarySection.Split(toolText, out toolSrc, out toolBin);

            // 源码部分
            var a = Lines(ideSrc);
            var b = Lines(toolSrc);
            r.AppendFormat("   源码部分：IDE {0} 行，工具 {1} 行\r\n", a.Length, b.Length);
            ListLineDiffs(r, a, b, 5);

            // 二进制段
            if (ideBin == null && toolBin == null)
            {
                r.AppendLine("   二进制段：两边都没有");
                return;
            }
            if (ideBin == null || toolBin == null)
            {
                r.AppendLine("   二进制段：" + (ideBin == null ? "IDE 文件没有，工具有" : "IDE 文件有，工具没有"));
                return;
            }
            var ia = Lines(ideBin);
            var ib = Lines(toolBin);
            r.AppendFormat("   二进制段：IDE {0} 行，工具 {1} 行\r\n", ia.Length, ib.Length);
            r.AppendLine("   IDE 各行长度：" + string.Join(", ", ia.Select(l => l.Length)));
            r.AppendLine("   工具各行长度：" + string.Join(", ", ib.Select(l => l.Length)));
            ListLineDiffs(r, ia, ib, 10);

            // 去掉每行前 2 个字符（记录类型）后拼接数据行，看内容是否相同、仅分行不同
            string ideData = string.Concat(ia.Where(IsDataLine).Select(l => l.Substring(2)));
            string toolData = string.Concat(ib.Where(IsDataLine).Select(l => l.Substring(2)));
            int pos = FirstDiff(ideData, toolData);
            r.AppendFormat("   数据行（以 '2' 开头，去掉前 2 字符后拼接）：IDE {0} 字符，工具 {1} 字符，{2}\r\n",
                ideData.Length, toolData.Length,
                pos < 0 ? "内容完全相同" : "第一个不同位置 " + pos);
            if (pos >= 0)
            {
                r.AppendLine("     IDE ：" + Window(ideData, pos));
                r.AppendLine("     工具：" + Window(toolData, pos));
            }
        }

        private static void ListLineDiffs(StringBuilder r, string[] a, string[] b, int max)
        {
            int shown = 0, total = 0;
            for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                string x = i < a.Length ? a[i] : null;
                string y = i < b.Length ? b[i] : null;
                if (string.Equals(x, y, StringComparison.Ordinal)) continue;
                total++;
                if (shown >= max) continue;
                shown++;
                if (x == null || y == null)
                {
                    r.AppendFormat("     第 {0} 行：{1}\r\n", i + 1, x == null ? "仅工具有：" + Cut(y, 120) : "仅 IDE 有：" + Cut(x, 120));
                    continue;
                }
                int p = FirstDiff(x, y);
                r.AppendFormat("     第 {0} 行（长度 IDE {1} / 工具 {2}，第 {3} 个字符起不同）\r\n", i + 1, x.Length, y.Length, p);
                r.AppendLine("       IDE ：" + Window(x, p));
                r.AppendLine("       工具：" + Window(y, p));
            }
            r.AppendLine(total == 0 ? "     完全相同" : string.Format("     共 {0} 行不同{1}", total, total > shown ? "（只列出前 " + shown + " 行）" : string.Empty));
        }

        private static bool IsDataLine(string line)
        {
            return line.Length >= 2 && line[0] == '2';
        }

        private static string[] Lines(string s)
        {
            return LineBreak.Split(s.TrimEnd('\r', '\n', '\0'));
        }

        private static int FirstDiff(string a, string b)
        {
            int n = Math.Min(a.Length, b.Length);
            for (int i = 0; i < n; i++)
                if (a[i] != b[i]) return i;
            return a.Length == b.Length ? -1 : n;
        }

        private static string Window(string s, int pos)
        {
            int start = Math.Max(0, pos - 30);
            int len = Math.Min(80, s.Length - start);
            if (len <= 0) return "（到此结束）";
            return (start > 0 ? "..." : string.Empty) + s.Substring(start, len).Replace(" ", "·") + (start + len < s.Length ? "..." : string.Empty);
        }

        private static string Escape(string s)
        {
            return s.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\0", "\\0");
        }

        private static string Cut(string s, int max)
        {
            return s.Length > max ? s.Substring(0, max) + "...(" + s.Length + ")" : s;
        }

        private static string Suffix(string s)
        {
            return string.IsNullOrEmpty(s) ? string.Empty : " " + s;
        }
    }
}

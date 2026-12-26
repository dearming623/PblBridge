using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace PblBridge.Orca
{
    /// <summary>
    /// 源码文件末尾的二进制数据段（OLE 控件等），与 PB IDE 导出格式一致：
    /// <code>
    /// Start of PowerBuilder Binary Data Section : Do NOT Edit
    /// ...十六进制数据...
    /// End of PowerBuilder Binary Data Section : No Source Expected After This Point
    /// </code>
    /// 在 PBL 中它是与对象同名、类型为 PBORCA_BINARY 的独立条目。
    /// </summary>
    public static class BinarySection
    {
        public const string StartMarker = "Start of PowerBuilder Binary Data Section : Do NOT Edit";
        public const string EndMarker = "End of PowerBuilder Binary Data Section : No Source Expected After This Point";

        /// <summary>把源码拆成“源码部分”和“二进制段”（从 StartMarker 所在行开始到结尾）；没有二进制段时后者为 null。</summary>
        public static void Split(string text, out string source, out string binary)
        {
            int idx = text.IndexOf(StartMarker, StringComparison.Ordinal);
            if (idx < 0)
            {
                source = text;
                binary = null;
                return;
            }
            source = text.Substring(0, idx);
            binary = text.Substring(idx);

            // ORCA/IDE 导出的二进制段以一个换行开头，所以文件里在源码结尾和开始标记之间有一个空行。
            // 这个空行属于二进制段，不还回去的话每往返一次源码末尾就会多一个空行。
            if (source.EndsWith("\r\n\r\n", StringComparison.Ordinal))
                source = source.Substring(0, source.Length - 2);
            else if (source.EndsWith("\n\n", StringComparison.Ordinal))
                source = source.Substring(0, source.Length - 1);
        }

        /// <summary>每个数据行存放的字节数（行文本为 2 个字符前缀 + 十六进制）。</summary>
        public const int BytesPerLine = 1996;

        /// <summary>数据行的完整长度（字符）。</summary>
        public const int LineWidth = 2 + BytesPerLine * 2;

        // 流的开始 / 结束行，如 "0Auo_e230_objects.bin 5128 1552598737"、"18w_ole_example.bin 345308 910060317"
        private static readonly Regex StreamHeader = new Regex(@"^([01])(.)(\S+) (\d+) (\d+)\s*$", RegexOptions.Compiled);

        /// <summary>
        /// 把 ORCA 导出的二进制段整理成 PB IDE 的格式。PB7 实测（uo_e230_objects、uo_opos_ss_obj、w_ole_example）：
        /// <list type="number">
        /// <item>ORCA 导出二进制段时，每个流的最后一个数据行都会重复写一次；IDE 导出没有这一行。</item>
        /// <item>ORCA 的最后一行只有剩余的实际字节；IDE 用 0 补满整行（LineWidth 个字符）。</item>
        /// </list>
        /// ORCA 导入时不看流头部声明的长度，按每块 BytesPerLine 字节连续读取十六进制：
        /// 重复行（连同它的前缀）会被当作数据收进 PBL，每往返一次 OLE 数据就多一段；不补 0 的短行也会多读入几个字节。
        /// 整理成 IDE 格式后，导入结果与导入 IDE 导出的文件相同，往返多次长度不变。
        /// 只处理与流头部声明的长度对得上的情况，其他格式原样返回。
        /// </summary>
        /// <param name="removed">去掉的重复行数</param>
        /// <param name="padded">补 0 的行数</param>
        public static string Normalize(string binary, out int removed, out int padded)
        {
            removed = 0;
            padded = 0;
            if (string.IsNullOrEmpty(binary)) return binary;

            var lines = new List<string>(binary.Split(new[] { "\r\n" }, StringSplitOptions.None));
            for (int i = 0; i < lines.Count; i++)
            {
                var head = StreamHeader.Match(lines[i]);
                if (!head.Success || head.Groups[1].Value != "0") continue;

                // 收集本流的数据行，直到结束行
                long length = long.Parse(head.Groups[4].Value);
                int first = i + 1, end = first;
                while (end < lines.Count && lines[end].Length > 0 && lines[end][0] == '2') end++;
                int count = end - first;
                int expected = (int)((length + BytesPerLine - 1) / BytesPerLine);
                if (expected == 0 || count < expected) { i = end - 1; continue; }

                bool fullLinesOk = true;
                for (int k = first; k < first + expected - 1; k++)
                    if (lines[k].Length != LineWidth) fullLinesOk = false;
                if (!fullLinesOk) { i = end - 1; continue; }

                // 1. 去掉重复的最后一行
                if (count == expected + 1 && lines[end - 1] == lines[end - 2])
                {
                    lines.RemoveAt(end - 1);
                    removed++;
                    end--;
                    count--;
                }

                // 2. 最后一行补 0 到整行
                if (count == expected)
                {
                    int last = first + expected - 1;
                    long lastBytes = length - (long)(expected - 1) * BytesPerLine;
                    if (lines[last].Length == 2 + lastBytes * 2 && lines[last].Length < LineWidth)
                    {
                        lines[last] = lines[last] + new string('0', LineWidth - lines[last].Length);
                        padded++;
                    }
                }
                i = end - 1;
            }
            return removed == 0 && padded == 0 ? binary : string.Join("\r\n", lines);
        }

        public static string Normalize(string binary)
        {
            int removed, padded;
            return Normalize(binary, out removed, out padded);
        }

        /// <summary>二进制段中的全部数据行（各流依次相连），用于比较导入前后的 OLE 数据。</summary>
        public static string DataLines(string binary)
        {
            if (string.IsNullOrEmpty(binary)) return string.Empty;
            var sb = new StringBuilder();
            foreach (var line in binary.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
                if (line.Length > 0 && line[0] == '2') sb.Append(line.TrimEnd()).Append('\n');
            return sb.ToString();
        }

        /// <summary>保证二进制段带有开始/结束标记行（ORCA 返回的内容如已带则原样返回）。</summary>
        public static string EnsureMarkers(string binary, out bool wrapped)
        {
            // 只去掉首尾换行和 \0，不动空格：PB 的数据行（如 "1Bxxx.bin "）可能带有尾随空格
            string trimmed = binary.Trim('\r', '\n', '\0');
            wrapped = false;
            if (!trimmed.StartsWith(StartMarker, StringComparison.Ordinal))
            {
                trimmed = StartMarker + "\r\n" + trimmed;
                wrapped = true;
            }
            if (trimmed.IndexOf(EndMarker, StringComparison.Ordinal) < 0)
            {
                trimmed = trimmed + "\r\n" + EndMarker;
                wrapped = true;
            }
            return trimmed;
        }
    }
}

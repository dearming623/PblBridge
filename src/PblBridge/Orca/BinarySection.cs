using System;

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

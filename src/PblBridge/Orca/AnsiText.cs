using System;
using System.Text;

namespace PblBridge.Orca
{
    /// <summary>
    /// 按系统 ANSI 代码页把 PB7 源码字节解码为文本，且不丢字节。
    /// PB7 源码里可能有当前代码页解不了的字节，如英文系统上做的控件属性 DisplayData="\xC0"：
    /// 在中文代码页下 0xC0 是双字节首字节，会和后面的引号一起被解成“?”，引号丢失，源码再也编译不过；
    /// .NET 的 950 解码器对 0x80、0xFF 等字节甚至直接丢弃。
    /// 这里把无法原样还原的字节写成 PowerScript 的转义 ~hXX（字符串中等价于该字节），其余字符照常解码。
    /// 得到的文本可按该代码页无损编码，导入后 PB 编译出的值与原字节相同。
    /// </summary>
    public static class AnsiText
    {
        /// <summary>解码；<paramref name="escaped"/> 为写成 ~hXX 的字节数。末尾的 \0 原样保留。</summary>
        public static string Decode(byte[] bytes, Encoding encoding, out int escaped)
        {
            return Decode(bytes, 0, bytes.Length, encoding, out escaped);
        }

        public static string Decode(byte[] bytes, int offset, int count, Encoding encoding, out int escaped)
        {
            return Decode(bytes, offset, count, encoding, b => "~h" + b.ToString("X2"), out escaped);
        }

        /// <summary>
        /// 解码，无法原样还原的字节用 <paramref name="escape"/> 写出（默认写法是 PowerScript 的 ~hXX）。
        /// 命令行的 view / edit 用一个代码页里不存在的标记代替 ~hXX，写回时能还原成原字节，文件逐字节不变。
        /// </summary>
        public static string Decode(byte[] bytes, int offset, int count, Encoding encoding, Func<byte, string> escape, out int escaped)
        {
            escaped = 0;
            var strict = Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

            // 绝大多数源码：整段严格解码，并且能原样编码回去
            string text;
            if (TryDecode(strict, bytes, offset, count, out text)) return text;

            // 逐个字符：先试双字节字符，再试单字节字符，都不能原样还原的字节写成 ~hXX
            var sb = new StringBuilder(count + 16);
            int i = offset, end = offset + count;
            while (i < end)
            {
                byte b = bytes[i];
                if (b < 0x80)
                {
                    sb.Append((char)b);
                    i++;
                    continue;
                }
                string ch;
                if (i + 1 < end && TryDecode(strict, bytes, i, 2, out ch) && IsOneChar(ch))
                {
                    sb.Append(ch);
                    i += 2;
                }
                else if (TryDecode(strict, bytes, i, 1, out ch) && IsOneChar(ch))
                {
                    sb.Append(ch);
                    i++;
                }
                else
                {
                    sb.Append(escape(b));
                    escaped++;
                    i++;
                }
            }
            return sb.ToString();
        }

        /// <summary>严格解码，且编码回去与原字节完全相同。</summary>
        private static bool TryDecode(Encoding strict, byte[] bytes, int offset, int count, out string text)
        {
            text = null;
            try
            {
                string s = strict.GetString(bytes, offset, count);
                byte[] back = strict.GetBytes(s);
                if (back.Length != count) return false;
                for (int k = 0; k < count; k++)
                    if (back[k] != bytes[offset + k]) return false;
                text = s;
                return true;
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
            catch (EncoderFallbackException)
            {
                return false;
            }
        }

        private static bool IsOneChar(string s)
        {
            return s.Length == 1 || (s.Length == 2 && char.IsSurrogatePair(s[0], s[1]));
        }
    }
}

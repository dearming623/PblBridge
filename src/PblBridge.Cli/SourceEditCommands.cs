using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using PblBridge.Orca;

namespace PblBridge.Cli
{
    /// <summary>
    /// 按文件原来的编码读写源码文件，供 AI 助手查看和修改 ANSI（系统代码页）源码：
    /// 它们的编辑工具只能处理 UTF-8，而 PB7 的源码文件是 ANSI，且可能混有其他代码页的字节。
    /// <para>
    /// 文件先无损解码为文本：当前代码页能原样还原的字节照常解码，其余单个字节写成标记 ~{XX}。
    /// 修改在文本上进行（按字符对齐，不会匹配到双字节字符的半个字节），再按原编码编码回去，标记还原为原字节。
    /// 写回前确认未修改的文件能逐字节还原，否则不写。
    /// </para>
    /// </summary>
    internal static class SourceText
    {
        private static readonly Regex Marker = new Regex(@"~\{([0-9A-Fa-f]{2})\}", RegexOptions.CultureInvariant);

        internal sealed class Loaded
        {
            public string Path;
            public byte[] Bytes;
            public string Text;
            public string EncodingName;
            public bool Utf8;
            public bool Bom;
            public int Escaped;
            public string NewLine;
        }

        public static string FormatMarker(byte b)
        {
            return "~{" + b.ToString("X2") + "}";
        }

        public static Loaded Load(string path)
        {
            if (!File.Exists(path)) throw new CliException(ExitCodes.Usage, "文件不存在：" + path);
            byte[] bytes = File.ReadAllBytes(path);
            var f = new Loaded { Path = path, Bytes = bytes };

            if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
                throw new CliException(ExitCodes.Usage, "不支持 UTF-16 文件：" + path);

            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                f.Utf8 = true;
                f.Bom = true;
                f.Text = StrictUtf8().GetString(bytes, 3, bytes.Length - 3);
                f.EncodingName = "UTF-8 BOM";
            }
            else if (bytes.Any(b => b >= 0x80) && TryUtf8(bytes, out f.Text))
            {
                f.Utf8 = true;
                f.EncodingName = "UTF-8";
            }
            else
            {
                f.Text = AnsiText.Decode(bytes, 0, bytes.Length, Encoding.Default, FormatMarker, out f.Escaped);
                f.Text = EscapePrivateUse(f.Text, ref f.Escaped);
                f.EncodingName = bytes.Any(b => b >= 0x80) ? "ANSI " + Encoding.Default.CodePage : "ASCII";
                // 文件本身含有形如 ~{XX} 的文字时无法区分，不处理
                if (!Same(Encode(f, f.Text), bytes))
                    throw new CliException(ExitCodes.Failed, "无法无损解码该文件（文件中含有 ~{XX} 形式的文字？），请改用其他方式编辑：" + path);
            }
            f.NewLine = f.Text.Contains("\r\n") ? "\r\n" : "\n";
            return f;
        }

        /// <summary>
        /// 代码页的造字区（如 Big5 的 0x8140–0xA0FE、0xFA40–0xFEFE）解码为 Unicode 私用区字符（U+E000–U+F8FF），
        /// 显示不出来，也无法照抄到修改内容里。把它们按原字节写成 ~{XX}~{YY}。
        /// </summary>
        private static string EscapePrivateUse(string text, ref int escaped)
        {
            if (!text.Any(c => c >= '\uE000' && c <= '\uF8FF')) return text;
            var strict = Encoding.GetEncoding(Encoding.Default.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            var sb = new StringBuilder(text.Length + 32);
            foreach (char c in text)
            {
                if (c < '\uE000' || c > '\uF8FF')
                {
                    sb.Append(c);
                    continue;
                }
                foreach (byte b in strict.GetBytes(c.ToString())) sb.Append(FormatMarker(b));
                escaped++;
            }
            return sb.ToString();
        }

        /// <summary>按文件原来的编码编码文本；ANSI 文件中的 ~{XX} 还原为原字节。字符无法表示时抛出异常。</summary>
        public static byte[] Encode(Loaded f, string text)
        {
            if (f.Utf8)
            {
                byte[] body = StrictUtf8().GetBytes(text);
                if (!f.Bom) return body;
                var withBom = new byte[body.Length + 3];
                withBom[0] = 0xEF; withBom[1] = 0xBB; withBom[2] = 0xBF;
                Buffer.BlockCopy(body, 0, withBom, 3, body.Length);
                return withBom;
            }

            var strict = Encoding.GetEncoding(Encoding.Default.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            var output = new MemoryStream(text.Length + 16);
            int pos = 0;
            foreach (Match m in Marker.Matches(text))
            {
                Append(output, strict, text.Substring(pos, m.Index - pos));
                output.WriteByte(Convert.ToByte(m.Groups[1].Value, 16));
                pos = m.Index + m.Length;
            }
            Append(output, strict, text.Substring(pos));
            return output.ToArray();
        }

        private static void Append(MemoryStream output, Encoding strict, string segment)
        {
            if (segment.Length == 0) return;
            byte[] b;
            try
            {
                b = strict.GetBytes(segment);
            }
            catch (EncoderFallbackException ex)
            {
                string ch = ex.CharUnknown != '\0' ? ex.CharUnknown.ToString() : new string(new[] { ex.CharUnknownHigh, ex.CharUnknownLow });
                throw new CliException(ExitCodes.Usage, string.Format(
                    "字符“{0}”（U+{1:X4}）无法用代码页 {2} 表示，文件的编码不能改变。",
                    ch, char.ConvertToUtf32(ch, 0), strict.CodePage));
            }
            output.Write(b, 0, b.Length);
        }

        public static string[] Lines(string text)
        {
            return text.Replace("\r\n", "\n").Split('\n');
        }

        private static Encoding StrictUtf8()
        {
            return new UTF8Encoding(false, true);
        }

        private static bool TryUtf8(byte[] bytes, out string text)
        {
            try
            {
                text = StrictUtf8().GetString(bytes);
                return true;
            }
            catch (DecoderFallbackException)
            {
                text = null;
                return false;
            }
        }

        public static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }
    }

    /// <summary>view：按原编码显示源码文件，带行号。</summary>
    internal static class ViewCommand
    {
        public static CommandResult Run(CommandContext ctx)
        {
            var a = ctx.Args;
            var r = new CommandResult();
            if (a.Positionals.Count != 1) return r.Fail(ExitCodes.Usage, "请给出一个文件。");
            var f = SourceText.Load(CliConfig.FullPathFromCommandLine(a.Positionals[0]));
            string[] lines = SourceText.Lines(f.Text);
            int total = lines.Length;
            if (total > 0 && lines[total - 1].Length == 0) total--; // 末尾换行之后的空行不算

            int from = PositiveInt(a, "offset", 1);
            int limit = PositiveInt(a, "limit", 2000);
            int to = Math.Min(total, from + limit - 1);

            var shown = new List<string>();
            for (int i = from; i <= to; i++) shown.Add(lines[i - 1]);

            r.Data["file"] = f.Path;
            r.Data["encoding"] = f.EncodingName;
            r.Data["escapedBytes"] = f.Escaped;
            r.Data["totalLines"] = total;
            r.Data["from"] = from;
            r.Data["to"] = to;
            r.Data["lines"] = shown;

            r.Line(string.Format("{0}（{1}，{2} 行{3}）", f.Path, f.EncodingName, total,
                f.Escaped > 0 ? "，" + f.Escaped + " 处无法显示的字节或造字区字符写成了 ~{XX}，修改时原样保留" : string.Empty));
            for (int i = 0; i < shown.Count; i++) r.Line((from + i) + "\t" + shown[i]);
            if (to < total) r.Line(string.Format("……（还有 {0} 行，用 --offset {1} 继续）", total - to, to + 1));
            return r;
        }

        private static int PositiveInt(CliArgs a, string name, int fallback)
        {
            string v = a.Get(name);
            if (v == null) return fallback;
            int n;
            if (!int.TryParse(v, out n) || n < 1) throw new CliException(ExitCodes.Usage, "--" + name + " 应为正整数：" + v);
            return n;
        }
    }

    /// <summary>edit：按原编码修改源码文件（文本替换），未修改的字节保持不变。</summary>
    internal static class EditCommand
    {
        private sealed class Edit
        {
            public string Old;
            public string New;
            public bool All;
        }

        public static CommandResult Run(CommandContext ctx)
        {
            var a = ctx.Args;
            var r = new CommandResult();
            if (a.Positionals.Count != 1) return r.Fail(ExitCodes.Usage, "请给出一个要修改的文件。");
            if (a.Get("edits") == null) return r.Fail(ExitCodes.Usage, "请用 --edits 指定修改内容的 JSON 文件。");

            var f = SourceText.Load(CliConfig.FullPathFromCommandLine(a.Positionals[0]));
            var edits = ReadEdits(CliConfig.FullPathFromCommandLine(a.Get("edits")));

            string text = f.Text;
            var changes = new List<object>();
            var summary = new List<string>();
            for (int k = 0; k < edits.Count; k++)
            {
                var e = edits[k];
                string oldText = Normalize(e.Old, f.NewLine);
                string newText = Normalize(e.New, f.NewLine);
                string label = "第 " + (k + 1) + " 处修改";
                if (oldText.Length == 0) return r.Fail(ExitCodes.Usage, label + "：old 不能为空。");
                if (oldText == newText) return r.Fail(ExitCodes.Usage, label + "：old 与 new 相同。");

                var positions = Find(text, oldText);
                if (positions.Count == 0)
                    return r.Fail(ExitCodes.Failed, label + "：文件中找不到 old 的内容（注意缩进用的是 Tab 还是空格，可先用 view 查看原文）。文件未修改。");
                if (positions.Count > 1 && !e.All)
                    return r.Fail(ExitCodes.Failed, string.Format("{0}：old 在文件中出现 {1} 次（第 {2} 行），请加上前后文使其唯一，或设置 \"all\": true。文件未修改。",
                        label, positions.Count, string.Join("、", positions.Take(10).Select(p => LineOf(text, p))) + (positions.Count > 10 ? "……" : string.Empty)));

                int line = LineOf(text, positions[0]);
                text = e.All ? text.Replace(oldText, newText) : text.Substring(0, positions[0]) + newText + text.Substring(positions[0] + oldText.Length);
                changes.Add(new JsonObject { { "edit", k + 1 }, { "line", line }, { "count", positions.Count } });
                summary.Add(string.Format("  第 {0} 处：第 {1} 行{2}", k + 1, line,
                    positions.Count > 1 ? "起，共 " + positions.Count + " 处" : string.Empty));
            }

            byte[] output = SourceText.Encode(f, text); // 新文字无法用原编码表示时在这里报错，文件未修改
            string tmp = f.Path + ".pblbridge-edit.tmp";
            File.WriteAllBytes(tmp, output);
            File.Copy(tmp, f.Path, true);
            File.Delete(tmp);

            r.Data["file"] = f.Path;
            r.Data["encoding"] = f.EncodingName;
            r.Data["changes"] = changes;
            r.Data["bytesBefore"] = f.Bytes.Length;
            r.Data["bytesAfter"] = output.Length;
            r.Line(string.Format("已修改 {0}（{1}）：", f.Path, f.EncodingName));
            foreach (string s in summary) r.Line(s);
            return r;
        }

        private static List<Edit> ReadEdits(string path)
        {
            if (!File.Exists(path)) throw new CliException(ExitCodes.Usage, "修改内容文件不存在：" + path);
            object root;
            try
            {
                root = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (ArgumentException ex)
            {
                throw new CliException(ExitCodes.Usage, "修改内容不是有效的 JSON：" + ex.Message);
            }
            var dict = root as Dictionary<string, object>;
            var list = (dict != null && dict.ContainsKey("edits") ? dict["edits"] : root) as IEnumerable;
            if (list == null || root is string) throw new CliException(ExitCodes.Usage, "修改内容应为 [{\"old\": \"...\", \"new\": \"...\"}, ...]。");

            var edits = new List<Edit>();
            foreach (var item in list)
            {
                var d = item as Dictionary<string, object>;
                if (d == null || !(d.ContainsKey("old") && d["old"] is string) || !(d.ContainsKey("new") && d["new"] is string))
                    throw new CliException(ExitCodes.Usage, "每处修改都要有字符串 old 和 new。");
                edits.Add(new Edit
                {
                    Old = (string)d["old"],
                    New = (string)d["new"],
                    All = d.ContainsKey("all") && d["all"] is bool && (bool)d["all"],
                });
            }
            if (edits.Count == 0) throw new CliException(ExitCodes.Usage, "没有任何修改。");
            return edits;
        }

        /// <summary>换行统一为文件使用的换行。</summary>
        private static string Normalize(string s, string newLine)
        {
            s = s.Replace("\r\n", "\n");
            return newLine == "\n" ? s : s.Replace("\n", newLine);
        }

        private static List<int> Find(string text, string value)
        {
            var result = new List<int>();
            int i = 0;
            while ((i = text.IndexOf(value, i, StringComparison.Ordinal)) >= 0)
            {
                result.Add(i);
                i += value.Length;
            }
            return result;
        }

        private static int LineOf(string text, int index)
        {
            int line = 1;
            for (int i = 0; i < index; i++)
                if (text[i] == '\n') line++;
            return line;
        }
    }
}

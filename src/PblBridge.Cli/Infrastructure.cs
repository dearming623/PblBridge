using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PblBridge.Cli
{
    internal static class ExitCodes
    {
        public const int Ok = 0;

        /// <summary>有对象失败：导出失败、导入/编译错误、生成失败。</summary>
        public const int Failed = 1;

        /// <summary>用法或配置错误（参数、配置文件、找不到对象等），没有执行任何修改。</summary>
        public const int Usage = 2;

        /// <summary>环境错误：加载 ORCA、读取 PBL 失败。</summary>
        public const int Environment = 3;

        public const int Cancelled = 130;
    }

    /// <summary>带退出码的错误，由 Main 统一输出。</summary>
    internal sealed class CliException : Exception
    {
        public CliException(int exitCode, string message) : base(message)
        {
            ExitCode = exitCode;
        }

        public int ExitCode { get; private set; }
    }

    /// <summary>同步回调的 IProgress（Progress&lt;T&gt; 在控制台程序里会异步投递到线程池，顺序不可靠）。</summary>
    internal sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;

        public SyncProgress(Action<T> action)
        {
            _action = action;
        }

        public void Report(T value)
        {
            _action(value);
        }
    }

    /// <summary>一个命令的结果：退出码、错误、JSON 数据和文本输出。</summary>
    internal sealed class CommandResult
    {
        public int ExitCode { get; set; }
        public string Error { get; set; }
        public JsonObject Data { get; } = new JsonObject();
        public StringBuilder Text { get; } = new StringBuilder();

        public void Line(string text = "")
        {
            Text.AppendLine(text);
        }

        public CommandResult Fail(int exitCode, string error)
        {
            ExitCode = exitCode;
            Error = error;
            return this;
        }
    }

    /// <summary>
    /// 输出约定：过程日志写 stderr（--quiet 关闭）；结果写 stdout，--json 时为一个 JSON 对象。
    /// </summary>
    internal sealed class Output
    {
        private readonly bool _quiet;

        public Output(bool json, bool quiet, bool verbose)
        {
            Json = json;
            _quiet = quiet;
            Verbose = verbose && !quiet;
        }

        public bool Json { get; private set; }

        /// <summary>输出每个对象的状态变化。</summary>
        public bool Verbose { get; private set; }

        public void Log(string message)
        {
            if (_quiet || message == null) return;
            Console.Error.WriteLine(message.TrimEnd());
        }

        public void Write(string command, CommandResult r)
        {
            if (Json)
            {
                var envelope = new JsonObject
                {
                    { "ok", r.ExitCode == ExitCodes.Ok },
                    { "command", command },
                    { "exitCode", r.ExitCode },
                    { "version", Program.Version },
                };
                if (r.Error != null) envelope.Add("error", r.Error);
                foreach (var kv in r.Data) envelope.Add(kv.Key, kv.Value);
                Console.Out.WriteLine(Cli.Json.Write(envelope));
            }
            else
            {
                if (r.Text.Length > 0) Console.Out.Write(r.Text.ToString());
                if (r.Error != null) Console.Error.WriteLine("错误：" + r.Error.TrimEnd());
            }
            Console.Out.Flush();
        }
    }

    /// <summary>保持插入顺序的 JSON 对象。</summary>
    internal sealed class JsonObject : IEnumerable<KeyValuePair<string, object>>
    {
        private readonly List<KeyValuePair<string, object>> _items = new List<KeyValuePair<string, object>>();

        public void Add(string key, object value)
        {
            int i = _items.FindIndex(kv => kv.Key == key);
            var item = new KeyValuePair<string, object>(key, value);
            if (i >= 0) _items[i] = item;
            else _items.Add(item);
        }

        public object this[string key]
        {
            set { Add(key, value); }
        }

        public IEnumerator<KeyValuePair<string, object>> GetEnumerator()
        {
            return _items.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }

    /// <summary>简单的 JSON 写出（带缩进，非 ASCII 字符原样输出）。</summary>
    internal static class Json
    {
        public static string Write(object value)
        {
            var sb = new StringBuilder();
            Write(sb, value, 0);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, object v, int indent)
        {
            if (v == null) { sb.Append("null"); return; }
            var s = v as string;
            if (s != null) { Quote(sb, s); return; }
            if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
            if (v is Enum) { Quote(sb, v.ToString()); return; }
            if (v is DateTime)
            {
                var d = (DateTime)v;
                if (d == DateTime.MinValue) sb.Append("null");
                else Quote(sb, d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                return;
            }
            if (v is int || v is long || v is short || v is byte || v is uint || v is ulong)
            {
                sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
                return;
            }
            if (v is double || v is float || v is decimal)
            {
                sb.Append(Convert.ToDouble(v, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture));
                return;
            }

            IEnumerable<KeyValuePair<string, object>> pairs = v as JsonObject;
            var dict = v as IDictionary;
            if (pairs == null && dict != null)
                pairs = dict.Keys.Cast<object>().Select(k => new KeyValuePair<string, object>(Convert.ToString(k, CultureInfo.InvariantCulture), dict[k]));
            if (pairs != null)
            {
                var list = pairs.ToList();
                if (list.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\n");
                for (int i = 0; i < list.Count; i++)
                {
                    sb.Append(' ', (indent + 1) * 2);
                    Quote(sb, list[i].Key);
                    sb.Append(": ");
                    Write(sb, list[i].Value, indent + 1);
                    if (i < list.Count - 1) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(' ', indent * 2).Append('}');
                return;
            }

            var seq = v as IEnumerable;
            if (seq != null)
            {
                var items = seq.Cast<object>().ToList();
                if (items.Count == 0) { sb.Append("[]"); return; }
                bool simple = items.All(x => x == null || x is string || x is bool || x is Enum || x.GetType().IsPrimitive);
                if (simple && items.Sum(x => x == null ? 4 : x.ToString().Length + 4) < 100)
                {
                    sb.Append('[');
                    for (int i = 0; i < items.Count; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        Write(sb, items[i], indent);
                    }
                    sb.Append(']');
                    return;
                }
                sb.Append("[\n");
                for (int i = 0; i < items.Count; i++)
                {
                    sb.Append(' ', (indent + 1) * 2);
                    Write(sb, items[i], indent + 1);
                    if (i < items.Count - 1) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(' ', indent * 2).Append(']');
                return;
            }

            Quote(sb, Convert.ToString(v, CultureInfo.InvariantCulture));
        }

        private static void Quote(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    /// <summary>把多行消息拆成行（去掉行尾空白和空行）。</summary>
    internal static class TextLines
    {
        private static readonly Regex LineBreak = new Regex("\r\n|\r|\n", RegexOptions.Compiled);

        public static List<string> Split(IEnumerable<string> messages)
        {
            var lines = new List<string>();
            foreach (var m in messages)
            {
                if (m == null) continue;
                foreach (var line in LineBreak.Split(m))
                    if (line.Trim().Length > 0) lines.Add(line.TrimEnd());
            }
            return lines;
        }
    }

    /// <summary>
    /// 把 ORCA 编译信息（OrcaSession.FormatCompileError 的格式）解析成结构化数据。
    /// 上下文行“  » Library: …”“  » Object: …”及其后的脚本名（如 Function Source、cb_ok.clicked）给出位置，
    /// “    [错误] 行 24 列 0 (0024): Error C0015: 内容” 是一条信息。
    /// 行号是相对于该脚本的行号：脚本头行（function …; / event …;）为第 1 行，不是文件行号。
    /// </summary>
    internal static class CompileMessages
    {
        private static readonly Regex Context = new Regex(@"^\s*»\s*(?<ctx>.*)$", RegexOptions.Compiled);
        private static readonly Regex ContextPair = new Regex(@"^(?<key>Library|Object):\s*(?<value>.+)$", RegexOptions.Compiled);
        private static readonly Regex Item = new Regex(
            @"^\s*\[(?<level>[^\]]+)\]\s*行\s*(?<line>-?\d+)\s*列\s*(?<col>-?\d+)\s*(?<rest>.*)$", RegexOptions.Compiled);
        // PB7 的信息文本形如 “(0024): Error       C0015: Undefined variable: x”
        private static readonly Regex Text = new Regex(
            @"^(\(\d+\):\s*)?((Error|Warning|Information|Obsolete|Fatal)\s+)?(?<code>[A-Z]\d{3,5})\s*:\s*(?<text>.*)$", RegexOptions.Compiled);

        public static List<JsonObject> Parse(IEnumerable<string> messages)
        {
            var result = new List<JsonObject>();
            string library = null, obj = null, script = null;
            foreach (var line in TextLines.Split(messages))
            {
                var m = Context.Match(line);
                if (m.Success)
                {
                    string ctx = m.Groups["ctx"].Value.Trim();
                    var pair = ContextPair.Match(ctx);
                    if (pair.Success && pair.Groups["key"].Value == "Library")
                    {
                        library = pair.Groups["value"].Value.Trim();
                        obj = script = null;
                    }
                    else if (pair.Success)
                    {
                        obj = pair.Groups["value"].Value.Trim();
                        script = null;
                    }
                    else
                    {
                        script = ctx;
                    }
                    continue;
                }
                m = Item.Match(line);
                if (!m.Success) continue;
                string rest = m.Groups["rest"].Value.Trim();
                string code = string.Empty;
                var t = Text.Match(rest);
                if (t.Success)
                {
                    code = t.Groups["code"].Value;
                    rest = t.Groups["text"].Value.Trim();
                }
                result.Add(new JsonObject
                {
                    { "library", library },
                    { "object", obj },
                    { "script", script },
                    { "level", Level(m.Groups["level"].Value) },
                    { "line", int.Parse(m.Groups["line"].Value, CultureInfo.InvariantCulture) },
                    { "column", int.Parse(m.Groups["col"].Value, CultureInfo.InvariantCulture) },
                    { "code", code },
                    { "message", rest },
                });
            }
            return result;
        }

        private static string Level(string text)
        {
            switch (text)
            {
                case "信息": return "info";
                case "过时": return "obsolete";
                case "警告": return "warning";
                case "错误": return "error";
                case "严重": return "fatal";
                default: return text;
            }
        }
    }
}

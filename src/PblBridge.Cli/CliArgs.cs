using System;
using System.Collections.Generic;
using System.Linq;

namespace PblBridge.Cli
{
    /// <summary>
    /// 命令行参数：第一个非选项参数是命令，其余非选项参数是位置参数。
    /// 选项写作 --name value 或 --name=value；带值选项的值原样取下一个参数（可以以 - 开头，如 --args "-debug"）。
    /// 列表型选项（--lib、--type、--name、--libraries）可重复，也可以用逗号分隔。
    /// </summary>
    internal sealed class CliArgs
    {
        /// <summary>带值的选项。</summary>
        public static readonly HashSet<string> ValueOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "config", "pbt", "orca", "source", "app",
            "out", "lib", "type", "name", "encoding",
            "default-lib", "new-lib-dir", "workdir", "args", "keep", "ide", "libraries",
            "offset", "limit", "edits",
        };

        /// <summary>开关选项。</summary>
        public static readonly HashSet<string> FlagOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "json", "utf8", "quiet", "verbose", "help",
            "flat", "no-header",
            "one-by-one", "no-backup", "rebuild", "no-recursive", "no-update-pbt",
            "no-import", "force", "from-gui",
        };

        private readonly Dictionary<string, List<string>> _values = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public string Command { get; private set; }
        public List<string> Positionals { get; } = new List<string>();

        public static CliArgs Parse(string[] argv)
        {
            var a = new CliArgs();
            bool rest = false;
            for (int i = 0; i < argv.Length; i++)
            {
                string tok = argv[i];
                if (!rest && tok == "--")
                {
                    rest = true;
                    continue;
                }
                if (!rest && (tok == "-h" || tok == "/?"))
                {
                    a._flags.Add("help");
                    continue;
                }
                if (!rest && tok.StartsWith("--", StringComparison.Ordinal) && tok.Length > 2)
                {
                    string name = tok.Substring(2);
                    string inline = null;
                    int eq = name.IndexOf('=');
                    if (eq >= 0)
                    {
                        inline = name.Substring(eq + 1);
                        name = name.Substring(0, eq);
                    }
                    if (ValueOptions.Contains(name))
                    {
                        string value = inline;
                        if (value == null)
                        {
                            if (i + 1 >= argv.Length) throw new CliException(ExitCodes.Usage, "选项 --" + name + " 需要一个值。");
                            value = argv[++i];
                        }
                        List<string> list;
                        if (!a._values.TryGetValue(name, out list)) a._values[name] = list = new List<string>();
                        list.Add(value);
                    }
                    else if (FlagOptions.Contains(name))
                    {
                        if (inline != null) throw new CliException(ExitCodes.Usage, "选项 --" + name + " 不带值。");
                        a._flags.Add(name);
                    }
                    else
                    {
                        throw new CliException(ExitCodes.Usage, "未知选项：--" + name);
                    }
                    continue;
                }
                if (a.Command == null && !rest) a.Command = tok.ToLowerInvariant();
                else a.Positionals.Add(tok);
            }
            return a;
        }

        public bool Has(string flag)
        {
            return _flags.Contains(flag);
        }

        /// <summary>选项的值（重复时取最后一个）；没有时返回 null。</summary>
        public string Get(string name)
        {
            List<string> list;
            return _values.TryGetValue(name, out list) ? list[list.Count - 1] : null;
        }

        /// <summary>列表型选项的全部值（逗号分隔的拆开，去掉空项）。</summary>
        public List<string> GetList(string name)
        {
            List<string> list;
            if (!_values.TryGetValue(name, out list)) return new List<string>();
            return list.SelectMany(v => v.Split(',')).Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
        }

        /// <summary>用到的全部选项名。</summary>
        public IEnumerable<string> UsedOptions
        {
            get { return _values.Keys.Concat(_flags); }
        }
    }
}

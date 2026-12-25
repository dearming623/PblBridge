using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace PblBridge.Cli
{
    /// <summary>
    /// 命令行配置：pblbridge.json（从当前目录向上查找，或 --config / 环境变量 PBLBRIDGE_CONFIG 指定），
    /// 再用命令行选项覆盖。配置文件中的相对路径相对于配置文件所在目录，命令行中的相对路径相对于当前目录。
    /// 不读取界面程序的 settings.ini（init --from-gui 除外），两者互不影响。
    /// </summary>
    internal sealed class CliConfig
    {
        public const string FileName = "pblbridge.json";

        /// <summary>使用的配置文件；没有找到时为 null。</summary>
        public string FilePath { get; private set; }

        /// <summary>配置文件中的相对路径以此为基准。</summary>
        public string BaseDirectory { get; private set; }

        public string OrcaDirectory { get; set; } = string.Empty;
        public string Pbt { get; set; } = string.Empty;
        public List<string> Libraries { get; } = new List<string>();
        public string Application { get; set; } = string.Empty;
        public string SourceDirectory { get; set; } = string.Empty;
        public string NewLibraryDirectory { get; set; } = string.Empty;
        public bool UpdatePbt { get; set; } = true;

        public string ExportEncoding { get; set; } = EncodingOption.Ansi;
        public bool SubfolderPerLibrary { get; set; } = true;
        public bool AddExportHeader { get; set; } = true;

        public bool ImportBackup { get; set; } = true;
        public bool ImportOneByOne { get; set; }
        public bool ImportRecursive { get; set; } = true;

        public string RunWorkingDirectory { get; set; } = string.Empty;
        public string RunArguments { get; set; } = string.Empty;
        public int RunKeepBuilds { get; set; } = 5;

        /// <summary>配置文件中不认识的项等提示。</summary>
        public List<string> Warnings { get; } = new List<string>();

        public static CliConfig Load(CliArgs args)
        {
            string path = args.Get("config");
            if (string.IsNullOrEmpty(path)) path = Environment.GetEnvironmentVariable("PBLBRIDGE_CONFIG");
            if (!string.IsNullOrEmpty(path))
            {
                path = Path.GetFullPath(path);
                if (!File.Exists(path)) throw new CliException(ExitCodes.Usage, "配置文件不存在：" + path);
            }
            else
            {
                path = Find(Environment.CurrentDirectory);
            }

            var c = new CliConfig
            {
                FilePath = path,
                BaseDirectory = path != null ? Path.GetDirectoryName(path) : Environment.CurrentDirectory,
            };
            if (path != null) c.Read(path);
            c.ApplyOverrides(args);
            return c;
        }

        /// <summary>从 dir 开始向上查找 pblbridge.json。</summary>
        public static string Find(string dir)
        {
            var d = new DirectoryInfo(dir);
            while (d != null)
            {
                string f = Path.Combine(d.FullName, FileName);
                if (File.Exists(f)) return f;
                d = d.Parent;
            }
            return null;
        }

        /// <summary>命令行选项的相对路径相对于当前目录。</summary>
        public static string FullPathFromCommandLine(string path)
        {
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim()));
        }

        private void ApplyOverrides(CliArgs a)
        {
            string v;
            if ((v = a.Get("pbt")) != null)
            {
                Pbt = FullPathFromCommandLine(v);
                Libraries.Clear();
            }
            if ((v = a.Get("orca")) != null) OrcaDirectory = FullPathFromCommandLine(v);
            if ((v = a.Get("source")) != null) SourceDirectory = FullPathFromCommandLine(v);
            if ((v = a.Get("app")) != null) Application = v.Trim();
            if ((v = a.Get("new-lib-dir")) != null) NewLibraryDirectory = FullPathFromCommandLine(v);
            if ((v = a.Get("workdir")) != null) RunWorkingDirectory = FullPathFromCommandLine(v);
            if ((v = a.Get("args")) != null) RunArguments = v;
            if ((v = a.Get("encoding")) != null) ExportEncoding = ParseEncodingKey(v, "--encoding");
            if ((v = a.Get("keep")) != null)
            {
                int n;
                if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) || n < 0)
                    throw new CliException(ExitCodes.Usage, "--keep 应为不小于 0 的整数：" + v);
                RunKeepBuilds = n;
            }
        }

        public Encoding GetExportEncoding()
        {
            return EncodingOption.All.First(e => e.Key == ExportEncoding).GetEncoding();
        }

        public static string ParseEncodingKey(string value, string where)
        {
            string key = (value ?? string.Empty).Trim().ToLowerInvariant().Replace("-", string.Empty);
            if (key == "utf8nobom") key = EncodingOption.Utf8;
            if (key == "936" || key == "gb2312") key = EncodingOption.Gbk;
            if (EncodingOption.All.Any(e => e.Key == key)) return key;
            throw new CliException(ExitCodes.Usage, where + " 应为 ansi、gbk、utf8 或 utf8bom：" + value);
        }

        #region 读取 JSON

        private void Read(string path)
        {
            Dictionary<string, object> root;
            try
            {
                root = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object>;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is IOException)
            {
                throw new CliException(ExitCodes.Usage, "配置文件格式错误：" + path + "：" + ex.Message);
            }
            if (root == null) throw new CliException(ExitCodes.Usage, "配置文件应为一个 JSON 对象：" + path);

            foreach (var kv in root)
            {
                switch (kv.Key)
                {
                    case "orcaDir": OrcaDirectory = PathValue(kv); break;
                    case "pbt": Pbt = PathValue(kv); break;
                    case "libraries":
                        Libraries.Clear();
                        Libraries.AddRange(ListValue(kv).Select(s => ResolvePath(s)).Where(s => s.Length > 0));
                        break;
                    case "application": Application = StringValue(kv).Trim(); break;
                    case "sourceDir": SourceDirectory = PathValue(kv); break;
                    case "newLibraryDir": NewLibraryDirectory = PathValue(kv); break;
                    case "updatePbt": UpdatePbt = BoolValue(kv); break;
                    case "export": ReadSection(kv, ReadExport); break;
                    case "import": ReadSection(kv, ReadImport); break;
                    case "run": ReadSection(kv, ReadRun); break;
                    default:
                        if (!kv.Key.StartsWith("$", StringComparison.Ordinal) && !kv.Key.StartsWith("_", StringComparison.Ordinal))
                            Warnings.Add("配置文件中有不认识的项：" + kv.Key);
                        break;
                }
            }
        }

        private void ReadExport(KeyValuePair<string, object> kv)
        {
            switch (kv.Key)
            {
                case "encoding": ExportEncoding = ParseEncodingKey(StringValue(kv), "export.encoding"); break;
                case "subfolderPerLibrary": SubfolderPerLibrary = BoolValue(kv); break;
                case "addHeader": AddExportHeader = BoolValue(kv); break;
                default: Warnings.Add("配置文件中有不认识的项：export." + kv.Key); break;
            }
        }

        private void ReadImport(KeyValuePair<string, object> kv)
        {
            switch (kv.Key)
            {
                case "backup": ImportBackup = BoolValue(kv); break;
                case "oneByOne": ImportOneByOne = BoolValue(kv); break;
                case "recursive": ImportRecursive = BoolValue(kv); break;
                default: Warnings.Add("配置文件中有不认识的项：import." + kv.Key); break;
            }
        }

        private void ReadRun(KeyValuePair<string, object> kv)
        {
            switch (kv.Key)
            {
                case "workingDir": RunWorkingDirectory = PathValue(kv); break;
                case "arguments": RunArguments = StringValue(kv); break;
                case "keepBuilds":
                    if (!(kv.Value is int) || (int)kv.Value < 0) throw TypeError(kv.Key, "不小于 0 的整数");
                    RunKeepBuilds = (int)kv.Value;
                    break;
                default: Warnings.Add("配置文件中有不认识的项：run." + kv.Key); break;
            }
        }

        private static void ReadSection(KeyValuePair<string, object> kv, Action<KeyValuePair<string, object>> read)
        {
            var section = kv.Value as Dictionary<string, object>;
            if (section == null) throw TypeError(kv.Key, "对象");
            foreach (var item in section) read(item);
        }

        private string PathValue(KeyValuePair<string, object> kv)
        {
            return ResolvePath(StringValue(kv));
        }

        private string ResolvePath(string value)
        {
            value = Environment.ExpandEnvironmentVariables((value ?? string.Empty).Trim());
            if (value.Length == 0) return string.Empty;
            return Path.GetFullPath(Path.Combine(BaseDirectory, value));
        }

        private static string StringValue(KeyValuePair<string, object> kv)
        {
            if (kv.Value == null) return string.Empty;
            var s = kv.Value as string;
            if (s == null) throw TypeError(kv.Key, "字符串");
            return s;
        }

        private static bool BoolValue(KeyValuePair<string, object> kv)
        {
            if (!(kv.Value is bool)) throw TypeError(kv.Key, "true 或 false");
            return (bool)kv.Value;
        }

        private static IEnumerable<string> ListValue(KeyValuePair<string, object> kv)
        {
            var arr = kv.Value as object[];
            if (arr == null || arr.Any(x => !(x is string))) throw TypeError(kv.Key, "字符串数组");
            return arr.Cast<string>();
        }

        private static CliException TypeError(string key, string expected)
        {
            return new CliException(ExitCodes.Usage, "配置项 " + key + " 应为" + expected + "。");
        }

        #endregion
    }
}

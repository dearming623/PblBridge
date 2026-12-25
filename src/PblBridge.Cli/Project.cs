using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using PblBridge.Export;
using PblBridge.Import;
using PblBridge.Orca;

namespace PblBridge.Cli
{
    /// <summary>
    /// 命令行的工程状态（对应界面的 Workspace）：库列表、对象目录、当前应用。
    /// 全部在主线程同步执行，ORCA 回调也在主线程。
    /// </summary>
    internal sealed class Project
    {
        private Dictionary<string, string> _libraryIndex;

        private Project(CliConfig config)
        {
            Config = config;
        }

        public CliConfig Config { get; private set; }

        /// <summary>库列表来自的 PBT；库列表来自 libraries 配置时为 null。</summary>
        public string PbtPath { get; private set; }

        /// <summary>库列表（PB 查找顺序），只含存在的 PBL。</summary>
        public List<string> Libraries { get; } = new List<string>();

        /// <summary>库列表中不存在的 PBL。</summary>
        public List<string> MissingLibraries { get; } = new List<string>();

        /// <summary>全部对象，按库列表顺序、类型、名称排序。</summary>
        public List<LibraryEntry> Entries { get; } = new List<LibraryEntry>();

        /// <summary>当前应用；找不到时为 null，原因见 <see cref="ApplicationProblem"/>。</summary>
        public LibraryEntry Application { get; private set; }

        public string ApplicationProblem { get; private set; }

        /// <summary>确保 pborc70.dll 已加载：配置的目录，没有时自动查找。</summary>
        public static void EnsureOrca(CliConfig config)
        {
            if (OrcaLoader.IsLoaded) return;
            string dir = config.OrcaDirectory;
            if (string.IsNullOrEmpty(dir)) dir = OrcaLoader.DetectPbDirectory();
            if (string.IsNullOrEmpty(dir))
                throw new CliException(ExitCodes.Environment,
                    "找不到 pborc70.dll：请在 pblbridge.json 的 orcaDir 中指定 PB7 目录，或使用 --orca。");
            string error;
            if (!OrcaLoader.TryLoad(dir, out error)) throw new CliException(ExitCodes.Environment, error);
        }

        /// <summary>读取库列表并加载全部 PBL 的对象目录。</summary>
        public static Project Load(CliConfig config, Output output)
        {
            var p = new Project(config);
            IList<string> libs;
            if (!string.IsNullOrEmpty(config.Pbt))
            {
                if (!File.Exists(config.Pbt)) throw new CliException(ExitCodes.Usage, "PBT 文件不存在：" + config.Pbt);
                try
                {
                    libs = PbtParser.GetLibraryList(config.Pbt);
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is ArgumentException)
                {
                    throw new CliException(ExitCodes.Usage, "读取 PBT 失败：" + ex.Message);
                }
                p.PbtPath = config.Pbt;
            }
            else if (config.Libraries.Count > 0)
            {
                libs = config.Libraries;
            }
            else
            {
                throw new CliException(ExitCodes.Usage,
                    "没有配置库列表：请在 pblbridge.json 中设置 pbt（或 libraries），或使用 --pbt。可先运行 init 生成配置文件。");
            }

            foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (File.Exists(lib)) p.Libraries.Add(lib);
                else p.MissingLibraries.Add(lib);
            }
            foreach (var m in p.MissingLibraries) output.Log("警告：库列表中的 PBL 不存在：" + m);
            if (p.Libraries.Count == 0) throw new CliException(ExitCodes.Usage, "库列表中的 PBL 都不存在。");

            EnsureOrca(config);
            using (var session = new OrcaSession())
            {
                foreach (var lib in p.Libraries)
                {
                    try
                    {
                        string comments;
                        p.Entries.AddRange(session.GetDirectory(lib, out comments));
                    }
                    catch (OrcaException ex)
                    {
                        throw new CliException(ExitCodes.Environment,
                            "读取 PBL 失败：" + ex.Message + "（请确认是 PB7 的 PBL、没有被 PB IDE 独占打开）");
                    }
                }
            }
            var order = p.Libraries.Select((l, i) => new { l, i }).ToDictionary(x => x.l, x => x.i, StringComparer.OrdinalIgnoreCase);
            var sorted = p.Entries
                .OrderBy(e => order.ContainsKey(e.LibraryPath) ? order[e.LibraryPath] : int.MaxValue)
                .ThenBy(e => e.Type)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            p.Entries.Clear();
            p.Entries.AddRange(sorted);

            var apps = p.Entries.Where(e => e.Type == PbObjectType.Application).ToList();
            if (!string.IsNullOrEmpty(config.Application))
            {
                p.Application = apps.FirstOrDefault(e => string.Equals(e.Name, config.Application, StringComparison.OrdinalIgnoreCase));
                if (p.Application == null)
                    p.ApplicationProblem = "库列表中没有名为 " + config.Application + " 的 Application 对象"
                        + (apps.Count > 0 ? "（有：" + string.Join("，", apps.Select(e => e.Name)) + "）" : string.Empty);
            }
            else
            {
                p.Application = apps.FirstOrDefault();
                if (p.Application == null) p.ApplicationProblem = "库列表中没有 Application 对象";
            }
            return p;
        }

        /// <summary>导入、生成、运行需要当前应用。</summary>
        public LibraryEntry RequireApplication()
        {
            if (Application == null)
                throw new CliException(ExitCodes.Usage, ApplicationProblem + "。导入、生成和运行需要应用的完整库列表（建议用 PBT）。");
            return Application;
        }

        /// <summary>新建 PBL 的目录：配置的目录，没有时为当前应用（或第一个 PBL）所在目录。</summary>
        public string NewLibraryDirectory
        {
            get
            {
                if (!string.IsNullOrEmpty(Config.NewLibraryDirectory)) return Config.NewLibraryDirectory;
                return Path.GetDirectoryName(Application != null ? Application.LibraryPath : Libraries[0]);
            }
        }

        /// <summary>同名同类型对象所在的 PBL（库列表中靠前者），没有返回 null。</summary>
        public string FindLibraryOf(string name, PbObjectType type)
        {
            if (_libraryIndex == null)
            {
                _libraryIndex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in Entries)
                {
                    string k = e.Name + "|" + (int)e.Type;
                    if (!_libraryIndex.ContainsKey(k)) _libraryIndex[k] = e.LibraryPath;
                }
            }
            string lib;
            return _libraryIndex.TryGetValue(name + "|" + (int)type, out lib) ? lib : null;
        }

        /// <summary>按完整路径、文件名或不带扩展名的名称在库列表中找 PBL。</summary>
        public string ResolveLibrary(string spec)
        {
            string s = spec.Trim();
            string full = null;
            try
            {
                full = Path.GetFullPath(s);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
            {
                // 不是路径，按名称匹配
            }
            var lib = Libraries.FirstOrDefault(l =>
                string.Equals(l, full, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileName(l), s, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileNameWithoutExtension(l), s, StringComparison.OrdinalIgnoreCase));
            if (lib == null)
                throw new CliException(ExitCodes.Usage, "库列表中没有 PBL：" + spec + "（有：" + string.Join("，", Libraries.Select(Path.GetFileName)) + "）");
            return lib;
        }
    }

    /// <summary>按 --lib / --type / --name 和位置参数（对象名，可带扩展名、可用 * ? 通配）筛选对象。</summary>
    internal static class EntryFilter
    {
        public static List<LibraryEntry> Apply(Project p, CliArgs a, IEnumerable<string> names)
        {
            var libs = a.GetList("lib").Select(p.ResolveLibrary).ToList();
            var types = a.GetList("type").Select(ParseType).ToList();
            var patterns = a.GetList("name").Concat(names).Select(NamePattern.Create).ToList();
            return p.Entries.Where(e =>
                    (libs.Count == 0 || libs.Contains(e.LibraryPath, StringComparer.OrdinalIgnoreCase))
                    && (types.Count == 0 || types.Contains(e.Type))
                    && (patterns.Count == 0 || patterns.Any(n => n.IsMatch(e))))
                .ToList();
        }

        /// <summary>类型名（Window）或扩展名（srw / .srw）。</summary>
        public static PbObjectType ParseType(string s)
        {
            string t = s.Trim().TrimStart('.');
            foreach (PbObjectType type in Enum.GetValues(typeof(PbObjectType)))
            {
                if (string.Equals(t, type.ToString(), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(t, PbObjectTypes.GetDisplayName(type), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(t, PbObjectTypes.GetExtension(type).TrimStart('.'), StringComparison.OrdinalIgnoreCase))
                    return type;
            }
            throw new CliException(ExitCodes.Usage, "未知对象类型：" + s + "（可用：" + string.Join("，",
                Enum.GetValues(typeof(PbObjectType)).Cast<PbObjectType>().Where(PbObjectTypes.IsExportable)
                    .Select(x => PbObjectTypes.GetDisplayName(x) + "/" + PbObjectTypes.GetExtension(x).TrimStart('.'))) + "）");
        }

        private sealed class NamePattern
        {
            private Regex _regex;
            private bool _withExtension;

            public static NamePattern Create(string pattern)
            {
                string p = pattern.Trim();
                PbObjectType ignored;
                return new NamePattern
                {
                    // 带 .srw 等扩展名时按文件名匹配，否则按对象名匹配
                    _withExtension = PbObjectTypes.TryFromExtension(Path.GetExtension(p), out ignored),
                    _regex = new Regex("^" + Regex.Escape(p).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                };
            }

            public bool IsMatch(LibraryEntry e)
            {
                return _regex.IsMatch(_withExtension ? e.FileName : e.Name);
            }
        }
    }

    /// <summary>收集要导入的源码文件：默认扫描源码目录；给了位置参数时只取这些文件/目录（文件名可用通配符）。</summary>
    internal static class SourceCollector
    {
        public static ScanResult Collect(CliConfig config, IList<string> paths, bool recursive)
        {
            if (paths.Count == 0)
            {
                if (string.IsNullOrEmpty(config.SourceDirectory))
                    throw new CliException(ExitCodes.Usage, "没有配置源码目录：请在 pblbridge.json 中设置 sourceDir，或使用 --source，或直接给出要导入的文件。");
                if (!Directory.Exists(config.SourceDirectory))
                    throw new CliException(ExitCodes.Usage, "源码目录不存在：" + config.SourceDirectory);
                return ImportPipeline.Scan(config.SourceDirectory, recursive);
            }

            var result = new ScanResult();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            foreach (var arg in paths)
            {
                IEnumerable<string> files;
                bool wildcard = Path.GetFileName(arg).IndexOfAny(new[] { '*', '?' }) >= 0;
                string full;
                if (wildcard)
                {
                    string dirPart = Path.GetDirectoryName(arg);
                    full = CliConfig.FullPathFromCommandLine(string.IsNullOrEmpty(dirPart) ? "." : dirPart);
                }
                else
                {
                    full = CliConfig.FullPathFromCommandLine(arg);
                }

                if (wildcard)
                {
                    if (!Directory.Exists(full)) throw new CliException(ExitCodes.Usage, "目录不存在：" + full);
                    files = Directory.EnumerateFiles(full, Path.GetFileName(arg), SearchOption.TopDirectoryOnly).Where(SourceFileReader.IsSourceFile);
                }
                else if (Directory.Exists(full))
                {
                    files = Directory.EnumerateFiles(full, "*.sr?", option).Where(SourceFileReader.IsSourceFile);
                }
                else if (File.Exists(full))
                {
                    if (!SourceFileReader.IsSourceFile(full)) throw new CliException(ExitCodes.Usage, "不是 PB 源码文件（.sr?）：" + arg);
                    files = new[] { full };
                }
                else
                {
                    throw new CliException(ExitCodes.Usage, "文件或目录不存在：" + arg);
                }

                foreach (var path in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    if (!seen.Add(path)) continue;
                    try
                    {
                        result.Files.Add(SourceFileReader.Read(path, RootFor(config, path)));
                    }
                    catch (Exception ex)
                    {
                        result.Errors.Add(path + "：" + ex.Message);
                    }
                }
            }
            foreach (var g in result.Files.GroupBy(f => f.Name + "|" + (int)f.Type, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                result.Warnings.Add("警告：同一对象有多个源码文件：" + string.Join("，", g.Select(f => f.RelativePath)));
            return result;
        }

        /// <summary>相对路径的基准：在源码目录下用源码目录，否则用文件所在目录的上一级（保留 xxx_pbl\ 部分）。</summary>
        private static string RootFor(CliConfig config, string path)
        {
            if (!string.IsNullOrEmpty(config.SourceDirectory)
                && path.StartsWith(config.SourceDirectory.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return config.SourceDirectory;
            string dir = Path.GetDirectoryName(path);
            return Path.GetDirectoryName(dir) ?? dir;
        }
    }

    /// <summary>导入过程中每个文件的最终状态和消息。</summary>
    internal sealed class FileReport
    {
        public SourceFile File { get; set; }
        public string Status { get; set; }
        public List<string> Messages { get; } = new List<string>();

        public bool Succeeded
        {
            get { return Status != null && Status.StartsWith("成功", StringComparison.Ordinal); }
        }
    }

    /// <summary>收集 ImportService 的进度回调：按文件归类消息，同时把消息写入日志。</summary>
    internal sealed class ImportCollector : IProgress<ImportProgress>
    {
        private readonly Output _output;
        private readonly Dictionary<SourceFile, FileReport> _byFile = new Dictionary<SourceFile, FileReport>();

        public ImportCollector(Output output)
        {
            _output = output;
        }

        public List<FileReport> Files { get; } = new List<FileReport>();

        /// <summary>不属于某个文件的消息（备份、新建 PBL、整批导入返回值、全量重建结果等）。</summary>
        public List<string> General { get; } = new List<string>();

        /// <summary>全部日志，按出现顺序（保存到 _pblbridge_import.log）。</summary>
        public List<string> AllLines { get; } = new List<string>();

        public void Report(ImportProgress p)
        {
            if (p.File != null)
            {
                FileReport r;
                if (!_byFile.TryGetValue(p.File, out r))
                {
                    _byFile[p.File] = r = new FileReport { File = p.File };
                    Files.Add(r);
                }
                if (p.Status != null)
                {
                    r.Status = p.Status;
                    if (_output.Verbose) _output.Log("  [" + p.Status + "] " + p.File.RelativePath);
                }
                if (p.Message != null) r.Messages.Add(p.Message);
            }
            else if (p.Message != null)
            {
                General.Add(p.Message);
            }
            if (p.Message != null) Log(p.Message);
        }

        public void Log(string message)
        {
            AllLines.Add(message);
            _output.Log(message);
        }
    }
}

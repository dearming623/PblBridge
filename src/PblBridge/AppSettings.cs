using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace PblBridge
{
    /// <summary>
    /// 设置文件 %APPDATA%\PblBridge\settings.ini，按功能分节：
    /// [Common]（“设置”页的公共项）、[Export]、[Import]、[Run]。
    /// 也能读取旧版本不分节的 key=value 格式，保存时一律写成分节格式。
    /// </summary>
    internal sealed class AppSettings
    {
        // ---- 公共（“设置”页） ----
        public string PbDirectory { get; set; } = string.Empty;

        /// <summary>源码目录：导出目标、导入来源。旧版本分开保存的 OutputDirectory / ImportDirectory 读取时合并到这里。</summary>
        public string SourceDirectory { get; set; } = string.Empty;

        /// <summary>新建 PBL 的目录；为空表示当前应用 PBL 所在目录。</summary>
        public string NewLibraryDirectory { get; set; } = string.Empty;

        /// <summary>导入新建 PBL 时写回 PBT 的库列表。</summary>
        public bool UpdatePbt { get; set; } = true;

        /// <summary>库列表（顺序即 PB 的查找顺序）。</summary>
        public List<string> Libraries { get; set; } = new List<string>();

        /// <summary>最近一次“从 PBT 添加”的 PBT 文件。</summary>
        public string PbtPath { get; set; } = string.Empty;

        // ---- 导出 ----
        public string OutputEncoding { get; set; } = EncodingOption.Ansi;
        public bool SubfolderPerLibrary { get; set; } = true;
        public bool AddExportHeader { get; set; } = true;

        // ---- 导入 ----
        public bool ImportRecursive { get; set; } = true;
        public bool ImportBackup { get; set; } = true;
        public bool ImportOneByOne { get; set; }
        public bool ImportRebuild { get; set; }

        // ---- 运行 ----
        public string RunWorkingDirectory { get; set; } = string.Empty;
        public string RunArguments { get; set; } = string.Empty;

        /// <summary>运行前先把源码目录导入到 PBL。</summary>
        public bool RunImportFirst { get; set; } = true;
        public bool RunBackup { get; set; } = true;

        /// <summary>只保留最近几份运行文件（.pb7-run 下的目录）；0 表示全部保留。</summary>
        public int RunKeepBuilds { get; set; } = 5;

        // 当前应用（公共设置，保存在 [Common] 的 ApplicationLibrary / ApplicationName）
        public string RunApplicationLibrary { get; set; } = string.Empty;
        public string RunApplicationName { get; set; } = string.Empty;

        private static string FilePath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "PblBridge", "settings.ini");
            }
        }

        /// <summary>改名前（Pb7Exporter）的设置文件；新文件不存在时从这里读取，原文件保留不动。</summary>
        private static string LegacyFilePath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Pb7Exporter", "settings.ini");
            }
        }

        /// <summary>旧版本不分节的键 → 分节后的“节.键”。</summary>
        private static readonly Dictionary<string, string> LegacyKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "PbDirectory", "Common.PbDirectory" },
            { "SourceDirectory", "Common.SourceDirectory" },
            { "NewLibraryDirectory", "Common.NewLibraryDirectory" },
            { "UpdatePbt", "Common.UpdatePbt" },
            { "PbtPath", "Common.PbtPath" },
            { "Library", "Common.Library" },
            { "RunApplicationLibrary", "Common.ApplicationLibrary" },
            { "RunApplicationName", "Common.ApplicationName" },
            { "OutputDirectory", "Legacy.OutputDirectory" },
            { "ImportDirectory", "Legacy.ImportDirectory" },
            { "OutputEncoding", "Export.Encoding" },
            { "SubfolderPerLibrary", "Export.SubfolderPerLibrary" },
            { "AddExportHeader", "Export.AddExportHeader" },
            { "ImportRecursive", "Import.Recursive" },
            { "ImportBackup", "Import.Backup" },
            { "ImportOneByOne", "Import.OneByOne" },
            { "ImportRebuild", "Import.Rebuild" },
            { "RunWorkingDirectory", "Run.WorkingDirectory" },
            { "RunArguments", "Run.Arguments" },
            { "RunImportFirst", "Run.ImportFirst" },
            { "RunBackup", "Run.Backup" },
            { "RunKeepBuilds", "Run.KeepBuilds" },
        };

        public static AppSettings Load()
        {
            var s = new AppSettings();
            try
            {
                string path = File.Exists(FilePath) ? FilePath : LegacyFilePath;
                if (File.Exists(path)) s.Read(File.ReadAllLines(path, Encoding.UTF8));
            }
            catch (Exception)
            {
                // 设置文件损坏时使用默认值
            }
            return s;
        }

        /// <summary>解析设置文件的各行（分节格式或旧版本不分节格式）。</summary>
        internal void Read(IEnumerable<string> lines)
        {
            string section = null; // null = 还没遇到节名，按旧格式的键处理
            string oldOutput = null, oldImport = null;
            foreach (var raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    section = line.Substring(1, line.Length - 2).Trim();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                string qualified;
                if (section == null)
                {
                    if (!LegacyKeys.TryGetValue(key, out qualified)) continue;
                }
                else
                {
                    qualified = section + "." + key;
                }

                switch (qualified.ToLowerInvariant())
                {
                    case "common.pbdirectory": PbDirectory = value; break;
                    case "common.sourcedirectory": SourceDirectory = value; break;
                    case "common.newlibrarydirectory": NewLibraryDirectory = value; break;
                    case "common.updatepbt": UpdatePbt = value != "0"; break;
                    case "common.pbtpath": PbtPath = value; break;
                    case "common.library": if (value.Length > 0) Libraries.Add(value); break;
                    case "common.applicationlibrary": RunApplicationLibrary = value; break;
                    case "common.applicationname": RunApplicationName = value; break;
                    case "legacy.outputdirectory": oldOutput = value; break;
                    case "legacy.importdirectory": oldImport = value; break;
                    case "export.encoding": OutputEncoding = value; break;
                    case "export.subfolderperlibrary": SubfolderPerLibrary = value != "0"; break;
                    case "export.addexportheader": AddExportHeader = value != "0"; break;
                    case "import.recursive": ImportRecursive = value != "0"; break;
                    case "import.backup": ImportBackup = value != "0"; break;
                    case "import.onebyone": ImportOneByOne = value == "1"; break;
                    case "import.rebuild": ImportRebuild = value == "1"; break;
                    case "run.workingdirectory": RunWorkingDirectory = value; break;
                    case "run.arguments": RunArguments = value; break;
                    case "run.importfirst": RunImportFirst = value != "0"; break;
                    case "run.backup": RunBackup = value != "0"; break;
                    case "run.keepbuilds":
                        int keep;
                        if (int.TryParse(value, out keep) && keep >= 0) RunKeepBuilds = keep;
                        break;
                }
            }
            if (string.IsNullOrEmpty(SourceDirectory)) // 旧版本：导出目录、导入目录分开保存，优先取导入目录
                SourceDirectory = !string.IsNullOrEmpty(oldImport) ? oldImport : oldOutput ?? string.Empty;
        }

        /// <summary>生成分节格式的设置文件内容。</summary>
        internal List<string> ToLines()
        {
            var lines = new List<string>
            {
                "; PblBridge 设置。[Common] 是“设置”页的公共项，其余各节分别属于导出 / 导入 / 运行页签。",
                "",
                "[Common]",
                "PbDirectory=" + PbDirectory,
                "SourceDirectory=" + SourceDirectory,
                "NewLibraryDirectory=" + NewLibraryDirectory,
                "UpdatePbt=" + Flag(UpdatePbt),
                "PbtPath=" + PbtPath,
                "ApplicationLibrary=" + RunApplicationLibrary,
                "ApplicationName=" + RunApplicationName,
            };
            lines.AddRange(Libraries.Select(l => "Library=" + l));
            lines.AddRange(new[]
            {
                "",
                "[Export]",
                "Encoding=" + OutputEncoding,
                "SubfolderPerLibrary=" + Flag(SubfolderPerLibrary),
                "AddExportHeader=" + Flag(AddExportHeader),
                "",
                "[Import]",
                "Recursive=" + Flag(ImportRecursive),
                "Backup=" + Flag(ImportBackup),
                "OneByOne=" + Flag(ImportOneByOne),
                "Rebuild=" + Flag(ImportRebuild),
                "",
                "[Run]",
                "WorkingDirectory=" + RunWorkingDirectory,
                "Arguments=" + RunArguments,
                "ImportFirst=" + Flag(RunImportFirst),
                "Backup=" + Flag(RunBackup),
                "KeepBuilds=" + RunKeepBuilds,
            });
            return lines;
        }

        private static string Flag(bool value)
        {
            return value ? "1" : "0";
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                // 先写临时文件再替换，避免写到一半时出错导致设置丢失
                string temp = FilePath + ".tmp";
                File.WriteAllLines(temp, ToLines(), Encoding.UTF8);
                if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
                else File.Move(temp, FilePath);
            }
            catch (Exception)
            {
                // 保存设置失败不影响使用
            }
        }
    }

    internal sealed class EncodingOption
    {
        public const string Ansi = "ansi";
        public const string Gbk = "gbk";
        public const string Utf8Bom = "utf8bom";
        public const string Utf8 = "utf8";

        public string Key { get; private set; }
        public string Text { get; private set; }

        private EncodingOption(string key, string text)
        {
            Key = key;
            Text = text;
        }

        public static readonly EncodingOption[] All =
        {
            new EncodingOption(Ansi, "系统 ANSI（可直接导回 PB7）"),
            new EncodingOption(Gbk, "GBK / 936"),
            new EncodingOption(Utf8Bom, "UTF-8 带 BOM（仅供阅读/版本管理）"),
            new EncodingOption(Utf8, "UTF-8 无 BOM（仅供阅读/版本管理）"),
        };

        public Encoding GetEncoding()
        {
            switch (Key)
            {
                case Gbk: return Encoding.GetEncoding(936);
                case Utf8Bom: return new UTF8Encoding(true);
                case Utf8: return new UTF8Encoding(false);
                default: return Encoding.Default;
            }
        }

        public override string ToString()
        {
            return Text;
        }
    }
}

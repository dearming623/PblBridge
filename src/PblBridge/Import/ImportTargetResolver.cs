using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PblBridge.Export;
using PblBridge.Orca;

namespace PblBridge.Import
{
    /// <summary>
    /// 为源码文件确定目标 PBL，不依赖界面。顺序：
    /// xxx_pbl\ 目录 → 已加载的 xxx.pbl；没有则在 <see cref="NewLibraryDirectory"/> 中新建 xxx.pbl；
    /// 不是 xxx_pbl 目录 → 同名对象所在 PBL → <see cref="DefaultLibrary"/>。手工指定的保持不变。
    /// </summary>
    public sealed class ImportTargetResolver
    {
        private readonly IList<string> _libraries;
        private readonly Func<string, PbObjectType, string> _findExisting;

        /// <param name="libraries">当前库列表。</param>
        /// <param name="findExisting">同名同类型对象所在的 PBL（库列表中靠前者），没有返回 null。</param>
        public ImportTargetResolver(IList<string> libraries, Func<string, PbObjectType, string> findExisting)
        {
            _libraries = libraries;
            _findExisting = findExisting;
        }

        /// <summary>xxx_pbl 目录没有对应的已加载 PBL 时，新建 PBL 的存放目录；为空则不新建。</summary>
        public string NewLibraryDirectory { get; set; }

        /// <summary>其他规则都匹配不到时使用的 PBL；为 null 则不指定。</summary>
        public string DefaultLibrary { get; set; }

        public IList<string> Libraries
        {
            get { return _libraries; }
        }

        /// <param name="all">true：重新确定全部非手工指定的文件；false：只更新依赖默认 PBL / 新建目录的文件。</param>
        public void Resolve(IEnumerable<SourceFile> files, bool all)
        {
            foreach (var f in files)
            {
                if (f.TargetSource == TargetSource.Manual) continue;
                if (!all && f.TargetSource != TargetSource.Default && f.TargetSource != TargetSource.None
                    && f.TargetSource != TargetSource.NewLibrary) continue;

                string lib = FindLibraryForFolder(f.FilePath);
                string newLib;
                if (lib != null)
                {
                    f.TargetLibrary = lib;
                    f.TargetSource = TargetSource.Folder;
                }
                else if ((newLib = PlannedNewLibrary(f.FilePath)) != null)
                {
                    f.TargetLibrary = newLib;
                    f.TargetSource = TargetSource.NewLibrary;
                }
                else if ((lib = ExistingLibrary(f)) != null)
                {
                    f.TargetLibrary = lib;
                    f.TargetSource = TargetSource.Existing;
                }
                else if (DefaultLibrary != null)
                {
                    f.TargetLibrary = DefaultLibrary;
                    f.TargetSource = TargetSource.Default;
                }
                else
                {
                    f.TargetLibrary = null;
                    f.TargetSource = TargetSource.None;
                }
            }
        }

        /// <summary>文件所在目录名（去掉 _pbl 后缀）与哪个已加载的 PBL 同名；没有则返回 null。</summary>
        public string FindLibraryForFolder(string filePath)
        {
            string folder = Path.GetFileName(Path.GetDirectoryName(filePath));
            if (string.IsNullOrEmpty(folder)) return null;
            string baseName = LibraryFolder.GetLibraryBaseName(folder);
            return _libraries.FirstOrDefault(l =>
                string.Equals(Path.GetFileNameWithoutExtension(l), baseName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// 文件在 xxx_pbl 目录中、但没有已加载的 xxx.pbl 时，返回将要使用的新 PBL 路径（新建 PBL 目录\xxx.pbl）。
        /// 不是 xxx_pbl 目录或未设置新建目录时返回 null。
        /// </summary>
        public string PlannedNewLibrary(string filePath)
        {
            string folder = Path.GetFileName(Path.GetDirectoryName(filePath));
            string dir = NewLibraryDirectory == null ? null : NewLibraryDirectory.Trim();
            if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(dir)) return null;
            if (!folder.EndsWith(LibraryFolder.Suffix, StringComparison.OrdinalIgnoreCase) || folder.Length <= LibraryFolder.Suffix.Length) return null;
            try
            {
                return Path.GetFullPath(Path.Combine(dir, LibraryFolder.GetLibraryBaseName(folder) + ".pbl"));
            }
            catch (ArgumentException)
            {
                return null; // 目录输入不完整/非法
            }
            catch (NotSupportedException)
            {
                return null;
            }
        }

        /// <summary>同名同类型对象当前所在的 PBL（库列表中靠前者），没有则返回 null。</summary>
        public string ExistingLibrary(SourceFile f)
        {
            return _findExisting(f.Name, f.Type);
        }

        /// <summary>导入会覆盖目标 PBL 中已有的同名对象。</summary>
        public bool IsOverwrite(SourceFile f)
        {
            string existing = ExistingLibrary(f);
            return existing != null && string.Equals(existing, f.TargetLibrary, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>同名对象已在“另一个” PBL 中，导入后库列表里会出现两个同名对象。</summary>
        public bool IsDuplicateElsewhere(SourceFile f)
        {
            string existing = ExistingLibrary(f);
            return existing != null && f.TargetLibrary != null
                   && !string.Equals(existing, f.TargetLibrary, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>“目录 → PBL”的识别结果，每项一行，供写日志。</summary>
        public IList<string> DescribeFolders(string root, IEnumerable<SourceFile> files)
        {
            var lines = new List<string>();
            var groups = files
                .GroupBy(f => Path.GetDirectoryName(f.FilePath), StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
            var unmatched = new List<string>();
            foreach (var g in groups)
            {
                string lib = FindLibraryForFolder(g.First().FilePath);
                string newLib = lib == null ? PlannedNewLibrary(g.First().FilePath) : null;
                string rel = g.Key.Length > root.Length ? g.Key.Substring(root.TrimEnd('\\').Length).TrimStart('\\') : "（根目录）";
                if (lib != null)
                    lines.Add(string.Format("  {0} → {1}（{2} 个文件）", rel, lib, g.Count()));
                else if (newLib != null)
                    lines.Add(string.Format("  {0} → {1}（{2} 个文件，{3}）", rel, newLib, g.Count(),
                        File.Exists(newLib) ? "文件已存在但未加载，将加入库列表" : "PBL 不存在，导入时自动新建"));
                else
                    unmatched.Add(string.Format("{0}（{1} 个文件）", rel, g.Count()));
            }
            if (unmatched.Count > 0)
            {
                lines.Add("提示：以下目录不是 xxx_pbl 目录，按“同名对象所在 PBL → 默认 PBL”确定目标，或在列表中右键手工指定：");
                lines.AddRange(unmatched.Select(u => "  " + u));
            }
            return lines;
        }
    }
}

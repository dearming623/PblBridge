using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PblBridge.Export;
using PblBridge.Orca;

namespace PblBridge
{
    /// <summary>
    /// 导出、导入、运行三个功能共用的工程状态：ORCA 目录、PBL 库列表、PBT、对象目录、当前应用，
    /// 以及源码目录、新建 PBL 目录等公共设置（界面上只在“设置”页修改）。
    /// 各功能只读取它；修改通过这里的方法进行，修改后触发 <see cref="Changed"/>。
    /// 只能在界面线程上调用（读取 PBL 目录的 ORCA 调用在后台线程执行，结果回到调用线程再写入）。
    /// </summary>
    internal sealed class Workspace
    {
        private readonly List<string> _libraries = new List<string>();
        private readonly List<LibraryEntry> _entries = new List<LibraryEntry>();
        private string _applicationLibrary = string.Empty;
        private string _applicationName = string.Empty;
        private Dictionary<string, string> _libraryIndex; // "name|type" -> PBL，对象目录变化后重建

        private string _sourceDirectory = string.Empty;
        private string _newLibraryDirectory = string.Empty;
        private bool _updatePbt = true;

        /// <summary>库列表、对象目录、PBT 或当前应用变化后触发。</summary>
        public event EventHandler Changed;

        /// <summary>源码目录、新建 PBL 目录或“写回 PBT”变化后触发。</summary>
        public event EventHandler DirectoriesChanged;

        /// <summary>pborc70.dll 所在目录。</summary>
        public string OrcaDirectory { get; set; } = string.Empty;

        /// <summary>源码目录：导出的目标，也是导入和运行时导入的来源（其下是 xxx_pbl 子目录）。</summary>
        public string SourceDirectory
        {
            get { return _sourceDirectory; }
            set { SetValue(ref _sourceDirectory, (value ?? string.Empty).Trim()); }
        }

        /// <summary>导入时新建 PBL 的存放目录；为空表示使用 <see cref="DefaultNewLibraryDirectory"/>。</summary>
        public string NewLibraryDirectory
        {
            get { return _newLibraryDirectory; }
            set { SetValue(ref _newLibraryDirectory, (value ?? string.Empty).Trim()); }
        }

        /// <summary>实际使用的新建 PBL 目录。</summary>
        public string EffectiveNewLibraryDirectory
        {
            get { return _newLibraryDirectory.Length > 0 ? _newLibraryDirectory : DefaultNewLibraryDirectory; }
        }

        /// <summary>导入新建 PBL 时把它写回 <see cref="PbtPath"/> 的库列表（修改前备份）。</summary>
        public bool UpdatePbt
        {
            get { return _updatePbt; }
            set
            {
                if (_updatePbt == value) return;
                _updatePbt = value;
                OnDirectoriesChanged();
            }
        }

        private void SetValue(ref string field, string value)
        {
            if (string.Equals(field, value, StringComparison.Ordinal)) return;
            field = value;
            OnDirectoriesChanged();
        }

        private void OnDirectoriesChanged()
        {
            var handler = DirectoriesChanged;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        /// <summary>最近一次“从 PBT 添加”的 PBT；导入新建 PBL 时可写回它的库列表。没有时为 null。</summary>
        public string PbtPath { get; private set; }

        /// <summary>库列表，顺序即 PB 的查找顺序。</summary>
        public IReadOnlyList<string> Libraries
        {
            get { return _libraries; }
        }

        /// <summary>已加载 PBL 中的全部对象，按库列表顺序、类型、名称排序。</summary>
        public IReadOnlyList<LibraryEntry> Entries
        {
            get { return _entries; }
        }

        /// <summary>库列表中的全部 Application 对象。</summary>
        public IEnumerable<LibraryEntry> Applications
        {
            get { return _entries.Where(e => e.Type == PbObjectType.Application); }
        }

        /// <summary>保存的当前应用；不在已加载的 PBL 中时为 null。</summary>
        public LibraryEntry Application
        {
            get
            {
                return Applications.FirstOrDefault(e =>
                    string.Equals(e.LibraryPath, _applicationLibrary, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(e.Name, _applicationName, StringComparison.OrdinalIgnoreCase));
            }
        }

        /// <summary>当前应用；未设置或已不存在时取库列表中的第一个 Application 对象。</summary>
        public LibraryEntry ApplicationOrDefault
        {
            get { return Application ?? Applications.FirstOrDefault(); }
        }

        /// <summary>新建 PBL 的默认目录：当前应用所在目录，没有应用时取第一个 PBL 所在目录。</summary>
        public string DefaultNewLibraryDirectory
        {
            get
            {
                var app = ApplicationOrDefault;
                if (app != null) return Path.GetDirectoryName(app.LibraryPath);
                return _libraries.Count > 0 ? Path.GetDirectoryName(_libraries[0]) : string.Empty;
            }
        }

        public void SetApplication(LibraryEntry app)
        {
            string lib = app != null ? app.LibraryPath : string.Empty;
            string name = app != null ? app.Name : string.Empty;
            if (string.Equals(lib, _applicationLibrary, StringComparison.OrdinalIgnoreCase)
                && string.Equals(name, _applicationName, StringComparison.OrdinalIgnoreCase)) return;
            _applicationLibrary = lib;
            _applicationName = name;
            OnChanged();
        }

        public int EntryCount(string library)
        {
            return _entries.Count(e => string.Equals(e.LibraryPath, library, StringComparison.OrdinalIgnoreCase));
        }

        public bool ContainsLibrary(string library)
        {
            return _libraries.Contains(library, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>同名同类型对象所在的 PBL（库列表中靠前者，与 PB 查找顺序一致）；没有则返回 null。</summary>
        public string FindLibraryOf(string name, PbObjectType type)
        {
            if (_libraryIndex == null)
            {
                _libraryIndex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in _entries) // 已按库列表顺序排序，先出现的优先
                {
                    string k = IndexKey(e.Name, e.Type);
                    if (!_libraryIndex.ContainsKey(k)) _libraryIndex[k] = e.LibraryPath;
                }
            }
            string lib;
            return _libraryIndex.TryGetValue(IndexKey(name, type), out lib) ? lib : null;
        }

        private static string IndexKey(string name, PbObjectType type)
        {
            return name + "|" + (int)type;
        }

        #region 库列表

        /// <summary>从 PBT 读取库列表。返回其中存在的 PBL，缺失的放入 <paramref name="missing"/>；记住该 PBT。</summary>
        public IList<string> UsePbt(string pbtPath, out IList<string> missing)
        {
            var libs = PbtParser.GetLibraryList(pbtPath);
            missing = libs.Where(l => !File.Exists(l)).ToList();
            PbtPath = Path.GetFullPath(pbtPath);
            OnChanged();
            return libs.Where(File.Exists).ToList();
        }

        /// <summary>
        /// 读取 PBL 目录并追加到库列表末尾（已在列表中的忽略）。ORCA 必须已加载。
        /// 返回成功读取的 PBL 及其对象数；读取失败的错误信息放入 errors。
        /// </summary>
        public async Task<LibraryLoadResult> AddLibrariesAsync(IEnumerable<string> paths)
        {
            var newPaths = paths
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(p => !ContainsLibrary(p))
                .ToList();
            var result = new LibraryLoadResult();
            if (newPaths.Count == 0) return result;

            var loaded = await Task.Run(() =>
            {
                var list = new List<KeyValuePair<string, IList<LibraryEntry>>>();
                using (var session = new OrcaSession())
                {
                    foreach (var p in newPaths)
                    {
                        try
                        {
                            string comments;
                            list.Add(new KeyValuePair<string, IList<LibraryEntry>>(p, session.GetDirectory(p, out comments)));
                        }
                        catch (Exception ex)
                        {
                            result.Errors.Add(ex.Message);
                        }
                    }
                }
                return list;
            });

            foreach (var kv in loaded)
            {
                if (ContainsLibrary(kv.Key)) continue;
                _libraries.Add(kv.Key);
                _entries.AddRange(kv.Value);
                result.Loaded.Add(new KeyValuePair<string, int>(kv.Key, kv.Value.Count));
            }
            SortEntries();
            if (result.Loaded.Count > 0) OnChanged();
            return result;
        }

        /// <summary>重新读取全部 PBL 目录，可在末尾追加新的 PBL（如导入时新建的）。勾选状态会重置。</summary>
        public Task<LibraryLoadResult> ReloadAsync(IEnumerable<string> extraLibraries = null)
        {
            var paths = _libraries.ToList();
            if (extraLibraries != null) paths.AddRange(extraLibraries);
            ClearLibraries(false);
            return AddLibrariesAsync(paths.Where(File.Exists));
        }

        /// <summary>调整库列表顺序（PB 的查找顺序）。delta 为 -1 上移、+1 下移。</summary>
        public void MoveLibrary(string library, int delta)
        {
            int i = _libraries.FindIndex(l => string.Equals(l, library, StringComparison.OrdinalIgnoreCase));
            int j = i + delta;
            if (i < 0 || j < 0 || j >= _libraries.Count) return;
            _libraries.RemoveAt(i);
            _libraries.Insert(j, library);
            SortEntries();
            OnChanged();
        }

        public void RemoveLibraries(IEnumerable<string> libraries)
        {
            var paths = new HashSet<string>(libraries, StringComparer.OrdinalIgnoreCase);
            if (paths.Count == 0) return;
            _entries.RemoveAll(e => paths.Contains(e.LibraryPath));
            _libraries.RemoveAll(paths.Contains);
            OnChanged();
        }

        /// <param name="forgetPbt">同时忘记 PBT（库列表不再来自它）。</param>
        public void ClearLibraries(bool forgetPbt = true)
        {
            if (forgetPbt) PbtPath = null;
            _entries.Clear();
            _libraries.Clear();
            OnChanged();
        }

        private void SortEntries()
        {
            var libOrder = _libraries.Select((l, i) => new { l, i })
                .ToDictionary(x => x.l, x => x.i, StringComparer.OrdinalIgnoreCase);
            var sorted = _entries
                .OrderBy(e => libOrder.ContainsKey(e.LibraryPath) ? libOrder[e.LibraryPath] : int.MaxValue)
                .ThenBy(e => e.Type)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _entries.Clear();
            _entries.AddRange(sorted);
        }

        #endregion

        #region ORCA

        /// <summary>
        /// 确保 pborc70.dll 已加载。已从其他目录加载时返回 true，并在 <paramref name="notice"/> 中给出提示；
        /// 首次加载成功时 notice 为加载路径说明。
        /// </summary>
        public bool EnsureOrca(out string error, out string notice)
        {
            error = null;
            notice = null;
            string wanted = (OrcaDirectory ?? string.Empty).Trim();
            if (OrcaLoader.IsLoaded)
            {
                string loaded = OrcaLoader.LoadedPath;
                if (loaded != null && wanted.Length > 0 &&
                    !string.Equals(Path.GetDirectoryName(loaded), wanted.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    notice = "提示：已从 " + loaded + " 加载 ORCA，更换目录需重启程序。";
                }
                return true;
            }

            if (OrcaLoader.TryLoad(wanted, out error))
            {
                notice = "已加载 ORCA：" + OrcaLoader.LoadedPath;
                return true;
            }
            return false;
        }

        #endregion

        #region 设置

        /// <summary>读取公共设置。上次的 PBL 列表不在这里读取，由界面加载 ORCA 后调用 <see cref="AddLibrariesAsync"/>。</summary>
        public void Load(AppSettings settings)
        {
            OrcaDirectory = settings.PbDirectory;
            PbtPath = !string.IsNullOrEmpty(settings.PbtPath) && File.Exists(settings.PbtPath) ? settings.PbtPath : null;
            _applicationLibrary = settings.RunApplicationLibrary ?? string.Empty;
            _applicationName = settings.RunApplicationName ?? string.Empty;
            _sourceDirectory = settings.SourceDirectory ?? string.Empty;
            _newLibraryDirectory = settings.NewLibraryDirectory ?? string.Empty;
            _updatePbt = settings.UpdatePbt;
        }

        public void Save(AppSettings settings)
        {
            settings.PbDirectory = (OrcaDirectory ?? string.Empty).Trim();
            settings.Libraries = _libraries.ToList();
            settings.PbtPath = PbtPath ?? string.Empty;
            settings.RunApplicationLibrary = _applicationLibrary;
            settings.RunApplicationName = _applicationName;
            settings.SourceDirectory = _sourceDirectory;
            settings.NewLibraryDirectory = _newLibraryDirectory;
            settings.UpdatePbt = _updatePbt;
        }

        #endregion

        private void OnChanged()
        {
            _libraryIndex = null;
            var handler = Changed;
            if (handler != null) handler(this, EventArgs.Empty);
        }
    }

    internal sealed class LibraryLoadResult
    {
        /// <summary>成功读取的 PBL 及其对象数。</summary>
        public IList<KeyValuePair<string, int>> Loaded { get; } = new List<KeyValuePair<string, int>>();

        public IList<string> Errors { get; } = new List<string>();
    }
}

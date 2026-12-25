using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace PblBridge.Orca
{
    /// <summary>
    /// 一个 ORCA 会话。会话不是线程安全的：在哪个线程创建，就在哪个线程使用并释放。
    /// 库管理类函数（目录、导出）不需要设置库列表和当前应用。
    /// </summary>
    public sealed class OrcaSession : IDisposable
    {
        private const int MaxExportBuffer = 64 * 1024 * 1024;

        private IntPtr _handle;

        public OrcaSession()
        {
            _handle = OrcaNative.PBORCA_SessionOpen();
            if (_handle == IntPtr.Zero)
                throw new OrcaException(0, "PBORCA_SessionOpen 失败，无法创建 ORCA 会话。");
        }

        public string GetLastError()
        {
            var sb = new StringBuilder(1024);
            OrcaNative.PBORCA_SessionGetError(_handle, sb, sb.Capacity);
            return sb.ToString().Trim();
        }

        /// <summary>列出 PBL 中的全部对象。</summary>
        public IList<LibraryEntry> GetDirectory(string libraryPath, out string libraryComments)
        {
            EnsureOpen();
            var result = new List<LibraryEntry>();
            Exception callbackError = null;

            OrcaNative.ListProc proc = (pEntry, pUser) =>
            {
                if (callbackError != null) return;
                try
                {
                    var e = (OrcaNative.PBORCA_DIRENTRY)Marshal.PtrToStructure(pEntry, typeof(OrcaNative.PBORCA_DIRENTRY));
                    result.Add(new LibraryEntry
                    {
                        LibraryPath = libraryPath,
                        Name = Marshal.PtrToStringAnsi(e.lpszEntryName),
                        Type = e.otEntryType,
                        Comments = e.szComments ?? string.Empty,
                        Modified = FromTimeT(e.lCreateTime),
                        Size = e.lEntrySize,
                    });
                }
                catch (Exception ex)
                {
                    callbackError = ex;
                }
            };

            var comments = new StringBuilder(OrcaNative.MaxComment + 1);
            int rc = OrcaNative.PBORCA_LibraryDirectory(_handle, libraryPath, comments, comments.Capacity, proc, IntPtr.Zero);
            GC.KeepAlive(proc);

            Check(rc, "读取库目录", libraryPath);
            if (callbackError != null) throw callbackError;

            libraryComments = comments.ToString();

            // Binary 条目不是独立对象：标记到同名对象上，并从列表中去掉
            var binaryNames = new HashSet<string>(
                result.Where(e => e.Type == PbObjectType.Binary).Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
            if (binaryNames.Count > 0)
            {
                foreach (var e in result)
                    if (e.Type != PbObjectType.Binary && binaryNames.Contains(e.Name)) e.HasBinary = true;
                result.RemoveAll(e => e.Type == PbObjectType.Binary);
            }
            return result;
        }

        /// <summary>导出一个对象的源码，返回 ANSI 原始字节（不含结尾的 \0）。</summary>
        public byte[] ExportEntry(string libraryPath, string entryName, PbObjectType type)
        {
            EnsureOpen();

            int sourceSize = 0;
            OrcaNative.PBORCA_ENTRYINFO info;
            if (OrcaNative.PBORCA_LibraryEntryInformation(_handle, libraryPath, entryName, type, out info) == OrcaNative.PBORCA_OK)
                sourceSize = info.lSourceSize;

            int bufferSize = Math.Max(sourceSize * 2 + 4096, 64 * 1024);
            while (true)
            {
                var buffer = new byte[bufferSize];
                int rc = OrcaNative.PBORCA_LibraryEntryExport(_handle, libraryPath, entryName, type, buffer, bufferSize);
                if (rc == OrcaNative.PBORCA_OK)
                {
                    int len = Array.IndexOf(buffer, (byte)0);
                    if (len < 0) len = buffer.Length;
                    var data = new byte[len];
                    Buffer.BlockCopy(buffer, 0, data, 0, len);
                    return data;
                }
                if (rc == OrcaNative.PBORCA_BUFFERTOOSMALL && bufferSize < MaxExportBuffer)
                {
                    bufferSize = Math.Min(bufferSize * 4, MaxExportBuffer);
                    continue;
                }
                Check(rc, "导出对象", entryName);
            }
        }

        // ---------------- 导入相关：需要先设置库列表和当前应用 ----------------

        public void SetLibraryList(IList<string> libraries)
        {
            EnsureOpen();
            var arr = new List<string>(libraries).ToArray();
            Check(OrcaNative.PBORCA_SessionSetLibraryList(_handle, arr, arr.Length), "设置库列表", arr.Length + " 个库");
        }

        public void SetCurrentApplication(string applicationLibrary, string applicationName)
        {
            EnsureOpen();
            Check(OrcaNative.PBORCA_SessionSetCurrentAppl(_handle, applicationLibrary, applicationName),
                "设置当前应用", applicationName);
        }

        /// <summary>新建一个空的 PBL（库管理函数，不需要库列表）。</summary>
        public void CreateLibrary(string libraryPath, string comments)
        {
            EnsureOpen();
            Check(OrcaNative.PBORCA_LibraryCreate(_handle, libraryPath, comments ?? string.Empty), "新建 PBL", libraryPath);
        }

        /// <summary>导入并编译一个对象。返回 ORCA 返回码，编译信息追加到 messages。</summary>
        public int ImportEntry(string libraryPath, string entryName, PbObjectType type, string comments, string syntax, IList<string> messages)
        {
            EnsureOpen();
            OrcaNative.ErrProc proc = (p, u) => messages.Add(FormatCompileError(p));
            // 二进制条目的注释按文档传 NULL
            if (type != PbObjectType.Binary && comments == null) comments = string.Empty;
            int size;
            string padded = PadForDbcs(syntax, out size);
            int rc = OrcaNative.PBORCA_CompileEntryImport(_handle, libraryPath, entryName, type,
                comments, padded, size, proc, IntPtr.Zero);
            GC.KeepAlive(proc);
            AppendLastError(rc, messages);
            return rc;
        }

        /// <summary>批量导入并编译多个对象（PBORCA_CompileEntryImportList）。</summary>
        public int ImportEntries(IList<string> libraries, IList<string> names, IList<PbObjectType> types,
            IList<string> comments, IList<string> syntaxes, IList<string> messages)
        {
            EnsureOpen();
            int n = names.Count;
            var libArr = new string[n];
            var nameArr = new string[n];
            var typeArr = new PbObjectType[n];
            var cmtArr = new string[n];
            var synArr = new string[n];
            var sizeArr = new int[n];
            for (int i = 0; i < n; i++)
            {
                libArr[i] = libraries[i];
                nameArr[i] = names[i];
                typeArr[i] = types[i];
                cmtArr[i] = types[i] == PbObjectType.Binary ? null : (comments[i] ?? string.Empty);
                synArr[i] = PadForDbcs(syntaxes[i], out sizeArr[i]);
            }

            OrcaNative.ErrProc proc = (p, u) => messages.Add(FormatCompileError(p));
            int rc = OrcaNative.PBORCA_CompileEntryImportList(_handle, libArr, nameArr, typeArr, cmtArr, synArr, sizeArr, n, proc, IntPtr.Zero);
            GC.KeepAlive(proc);
            AppendLastError(rc, messages);
            return rc;
        }

        /// <summary>全量重建应用。PB7 的 ORCA 若没有此函数会抛 EntryPointNotFoundException。</summary>
        public int RebuildApplication(IList<string> messages)
        {
            EnsureOpen();
            OrcaNative.ErrProc proc = (p, u) => messages.Add(FormatCompileError(p));
            int rc = OrcaNative.PBORCA_ApplicationRebuild(_handle, OrcaNative.PBORCA_FULL_REBUILD, proc, IntPtr.Zero);
            GC.KeepAlive(proc);
            AppendLastError(rc, messages);
            return rc;
        }

        public void CreateDynamicLibrary(string libraryPath)
        {
            EnsureOpen();
            Check(OrcaNative.PBORCA_DynamicLibraryCreate(_handle, libraryPath, null, 0), "生成 PBD", libraryPath);
        }

        public void CreateExecutable(string executablePath, int libraryCount, IList<string> messages)
        {
            EnsureOpen();
            // 每个库都生成 PBD，保留通过字符串动态引用的窗口和 DataWindow。
            var flags = Enumerable.Repeat(1, libraryCount).ToArray();
            OrcaNative.LinkProc proc = (p, u) =>
            {
                // PBORCA_LINKERR 的第一个成员为 lpszMessageText。
                messages.Add(Marshal.PtrToStringAnsi(Marshal.ReadIntPtr(p)) ?? "未知链接错误");
            };
            // PB7 的图标参数必须传空串；传 NULL 会返回 -1（参数无效）。
            int rc = OrcaNative.PBORCA_ExecutableCreate(_handle, executablePath, string.Empty, null,
                proc, IntPtr.Zero, flags, flags.Length, 0);
            GC.KeepAlive(proc);
            Check(rc, "生成 EXE", executablePath);
        }

        private void AppendLastError(int rc, IList<string> messages)
        {
            if (rc == OrcaNative.PBORCA_OK) return;
            string detail = GetLastError();
            messages.Add(string.Format("ORCA 返回 {0}（{1}）{2}", rc, OrcaException.DescribeCode(rc),
                string.IsNullOrEmpty(detail) ? string.Empty : "：" + detail));
        }

        private static string FormatCompileError(IntPtr p)
        {
            try
            {
                var e = (OrcaNative.PBORCA_COMPERR)Marshal.PtrToStructure(p, typeof(OrcaNative.PBORCA_COMPERR));
                string number = Marshal.PtrToStringAnsi(e.lpszMessageNumber) ?? string.Empty;
                string text = Marshal.PtrToStringAnsi(e.lpszMessageText) ?? string.Empty;
                if (e.iLevel == 0) return "  » " + text; // 上下文：对象 / 脚本名
                string level;
                switch (e.iLevel)
                {
                    case 1: level = "信息"; break;
                    case 2: level = "过时"; break;
                    case 3: level = "警告"; break;
                    case 4: level = "错误"; break;
                    case 5: level = "严重"; break;
                    default: level = "级别" + e.iLevel; break;
                }
                return string.Format("    [{0}] 行 {1} 列 {2} {3} {4}", level, e.iLineNumber, e.iColumnNumber, number, text).TrimEnd();
            }
            catch (Exception ex)
            {
                return "    （无法解析编译信息：" + ex.Message + "）";
            }
        }

        /// <summary>
        /// PB7 ORCA 导入时的长度问题（实测 f_msg_box_fixed：3045 字节 / 2711 个字符，导入后只保留了前 2711 字节）：
        /// ORCA 实际只读取“lEntrySyntaxBuffSize − 双字节字符数”个字节，每个汉字会让源码末尾少一个字节。
        /// 绕开办法：在末尾补上与双字节字符数相同个数的空格，并按补齐后的字节数传长度，
        /// 这样 ORCA 读到的恰好是完整的原始源码（补的空格被截掉）。纯 ASCII 源码不受影响。
        /// </summary>
        internal static string PadForDbcs(string syntax, out int size)
        {
            if (string.IsNullOrEmpty(syntax))
            {
                size = 0;
                return syntax ?? string.Empty;
            }
            int bytes = Encoding.Default.GetByteCount(syntax);
            int doubleByteChars = bytes - syntax.Length;
            if (doubleByteChars > 0) syntax += new string(' ', doubleByteChars);
            size = bytes + Math.Max(doubleByteChars, 0);
            return syntax;
        }

        /// <summary>删除库中的一个条目（测试/清理用）。返回 ORCA 返回码。</summary>
        public int DeleteEntry(string libraryPath, string entryName, PbObjectType type)
        {
            EnsureOpen();
            return OrcaNative.PBORCA_LibraryEntryDelete(_handle, libraryPath, entryName, type);
        }

        /// <summary>诊断用：导出并保留完整缓冲区（不在第一个 \0 处截断），同时记录各返回码。</summary>
        public RawExportResult ExportRaw(string libraryPath, string entryName, PbObjectType type)
        {
            EnsureOpen();
            var r = new RawExportResult();
            OrcaNative.PBORCA_ENTRYINFO info;
            r.InfoRc = OrcaNative.PBORCA_LibraryEntryInformation(_handle, libraryPath, entryName, type, out info);
            if (r.InfoRc == OrcaNative.PBORCA_OK)
            {
                r.InfoSourceSize = info.lSourceSize;
                r.InfoObjectSize = info.lObjectSize;
            }
            else
            {
                r.InfoError = GetLastError();
            }

            int bufferSize = Math.Max(Math.Max(r.InfoSourceSize, r.InfoObjectSize) * 2 + 4096, 64 * 1024);
            while (true)
            {
                var buffer = new byte[bufferSize];
                r.ExportRc = OrcaNative.PBORCA_LibraryEntryExport(_handle, libraryPath, entryName, type, buffer, bufferSize);
                if (r.ExportRc == OrcaNative.PBORCA_BUFFERTOOSMALL && bufferSize < MaxExportBuffer)
                {
                    bufferSize = Math.Min(bufferSize * 4, MaxExportBuffer);
                    continue;
                }
                r.BufferSize = bufferSize;
                if (r.ExportRc != OrcaNative.PBORCA_OK) r.ExportError = GetLastError();
                r.FirstNul = Array.IndexOf(buffer, (byte)0);
                r.LastNonZero = Array.FindLastIndex(buffer, b => b != 0);
                int keep = Math.Max(r.FirstNul, r.LastNonZero + 1);
                r.Data = new byte[Math.Max(keep, 0)];
                Buffer.BlockCopy(buffer, 0, r.Data, 0, r.Data.Length);
                return r;
            }
        }

        /// <summary>
        /// 导出对象的二进制数据段（十六进制文本）；对象没有二进制数据时返回 null。
        /// 注意：PB7 中对 PBORCA_BINARY 调 LibraryEntryInformation 总是返回 -3（实测），
        /// 不能用它判断是否存在，只能直接尝试导出。
        /// </summary>
        public string TryExportBinary(string libraryPath, string entryName)
        {
            bool bufferQuirk;
            return TryExportBinary(libraryPath, entryName, out bufferQuirk);
        }

        /// <param name="bufferQuirk">
        /// ORCA 返回 -10（缓冲区太小）且缓冲区已加到上限：PB7 实测，没有二进制数据的对象会这样返回
        /// （真正带 OLE 的对象几 KB 缓冲区就能导出），按“没有二进制数据”处理并通过此参数告知调用方。
        /// </param>
        public string TryExportBinary(string libraryPath, string entryName, out bool bufferQuirk)
        {
            bufferQuirk = false;
            byte[] data;
            try
            {
                data = ExportEntry(libraryPath, entryName, PbObjectType.Binary);
            }
            catch (OrcaException ex)
            {
                if (ex.Code == -3) return null; // 对象不存在 = 没有二进制数据
                if (ex.Code == OrcaNative.PBORCA_BUFFERTOOSMALL)
                {
                    bufferQuirk = true;
                    return null;
                }
                throw;
            }
            string text = Encoding.Default.GetString(data);
            return text.Trim('\r', '\n', '\0', ' ').Length == 0 ? null : text;
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                OrcaNative.PBORCA_SessionClose(_handle);
                _handle = IntPtr.Zero;
            }
        }

        private void EnsureOpen()
        {
            if (_handle == IntPtr.Zero) throw new ObjectDisposedException(nameof(OrcaSession));
        }

        private void Check(int rc, string action, string target)
        {
            if (rc == OrcaNative.PBORCA_OK) return;
            string detail = GetLastError();
            string msg = string.Format("{0}失败 [{1}]：{2} ({3})", action, target, OrcaException.DescribeCode(rc), rc);
            if (!string.IsNullOrEmpty(detail)) msg += " - " + detail;
            throw new OrcaException(rc, msg);
        }

        private static DateTime FromTimeT(int seconds)
        {
            if (seconds <= 0) return DateTime.MinValue;
            return DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime;
        }
    }
}

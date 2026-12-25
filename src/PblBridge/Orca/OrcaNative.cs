using System;
using System.Runtime.InteropServices;
using System.Text;

namespace PblBridge.Orca
{
    /// <summary>
    /// PowerBuilder 7 ORCA 接口（pborc70.dll）的 P/Invoke 声明。
    /// PB7 为 ANSI 版本，所有字符串均按系统 ANSI 代码页传递，调用约定为 WINAPI (stdcall)。
    /// </summary>
    internal static class OrcaNative
    {
        public const string DllName = "pborc70.dll";
        public const int MaxComment = 255; // PBORCA_MAXCOMMENT

        // 返回码（pborca.h）
        public const int PBORCA_OK = 0;
        public const int PBORCA_BUFFERTOOSMALL = -10;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        public struct PBORCA_DIRENTRY
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxComment + 1)]
            public string szComments;
            public int lCreateTime;     // time_t
            public int lEntrySize;
            public IntPtr lpszEntryName;
            public PbObjectType otEntryType;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        public struct PBORCA_ENTRYINFO
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxComment + 1)]
            public string szComments;
            public int lCreateTime;
            public int lObjectSize;
            public int lSourceSize;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate void ListProc(IntPtr pDirEntry, IntPtr pUserData);

        [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
        public static extern IntPtr PBORCA_SessionOpen();

        [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
        public static extern void PBORCA_SessionClose(IntPtr hORCASession);

        [DllImport(DllName, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        public static extern void PBORCA_SessionGetError(IntPtr hORCASession, StringBuilder lpszErrorBuffer, int iErrorBufferSize);

        [DllImport(DllName, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        public static extern int PBORCA_LibraryDirectory(
            IntPtr hORCASession,
            string lpszLibName,
            StringBuilder lpszLibComments,
            int iCmntsBuffSize,
            ListProc pListProc,
            IntPtr pUserData);

        [DllImport(DllName, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        public static extern int PBORCA_LibraryEntryInformation(
            IntPtr hORCASession,
            string lpszLibName,
            string lpszEntryName,
            PbObjectType otEntryType,
            out PBORCA_ENTRYINFO pEntryInfo);

        // ---------------- 导入 / 编译 ----------------

        [StructLayout(LayoutKind.Sequential)]
        public struct PBORCA_COMPERR
        {
            public int iLevel;
            public IntPtr lpszMessageNumber;
            public IntPtr lpszMessageText;
            public uint iColumnNumber;
            public uint iLineNumber;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate void ErrProc(IntPtr pCompErr, IntPtr pUserData);

        [DllImport(DllName, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        public static extern int PBORCA_SessionSetLibraryList(
            IntPtr hORCASession,
            [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string[] pLibNames,
            int iNumberOfLibs);

        [DllImport(DllName, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        public static extern int PBORCA_SessionSetCurrentAppl(IntPtr hORCASession, string lpszApplLibName, string lpszApplName);

        [DllImport(DllName, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        public static extern int PBORCA_CompileEntryImport(
            IntPtr hORCASession,
            string lpszLibraryName,
            string lpszEntryName,
            PbObjectType otEntryType,
            string lpszComments,
            string lpszEntrySyntax,
            int lEntrySyntaxBuffSize,
            ErrProc pCompErrorProc,
            IntPtr pUserData);

        /// <summary>批量导入：ORCA 内部分两遍处理，可解决对象之间（包括循环）的引用。</summary>
        [DllImport(DllName, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        public static extern int PBORCA_CompileEntryImportList(
            IntPtr hORCASession,
            [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string[] pLibraryNames,
            [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string[] pEntryNames,
            PbObjectType[] otEntryType,
            [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string[] pComments,
            [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string[] pEntrySyntaxBuffers,
            int[] pEntrySyntaxBuffSizes,
            int iNumberOfEntries,
            ErrProc pCompErrorProc,
            IntPtr pUserData);

        [DllImport(DllName, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        public static extern int PBORCA_LibraryEntryDelete(IntPtr hORCASession, string lpszLibName, string lpszEntryName, PbObjectType otEntryType);

        [DllImport(DllName, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        public static extern int PBORCA_LibraryCreate(IntPtr hORCASession, string lpszLibraryName, string lpszLibraryComments);

        public const int PBORCA_FULL_REBUILD = 1;
        public const int PBORCA_INCREMENTAL_REBUILD = 2;

        [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
        public static extern int PBORCA_ApplicationRebuild(IntPtr hORCASession, int eRebldType, ErrProc pCompErrorProc, IntPtr pUserData);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate void LinkProc(IntPtr pLinkError, IntPtr pUserData);

        // PB7 的接口没有新版本文档中的最后一个 pbcPara 参数。
        [DllImport(DllName, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        public static extern int PBORCA_DynamicLibraryCreate(
            IntPtr hORCASession, string lpszLibraryName, string lpszPBRName, int lFlags);

        [DllImport(DllName, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        public static extern int PBORCA_ExecutableCreate(
            IntPtr hORCASession, string lpszExeName, string lpszIconName, string lpszPBRName,
            LinkProc pLinkErrProc, IntPtr pUserData, [In] int[] iPBDFlags, int iNumberOfPBDFlags, int lFlags);

        /// <summary>导出缓冲区以 byte[] 接收，由调用方按 ANSI 代码页解码。</summary>
        [DllImport(DllName, CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi)]
        public static extern int PBORCA_LibraryEntryExport(
            IntPtr hORCASession,
            string lpszLibName,
            string lpszEntryName,
            PbObjectType otEntryType,
            [Out] byte[] lpszExportBuffer,
            int lExportBufferSize);
    }
}

using System;
using System.IO;

namespace PblBridge.Export
{
    /// <summary>导出时“每个 PBL 一个子目录”的命名规则：mainwin.pbl → mainwin_pbl。导入时反向识别。</summary>
    public static class LibraryFolder
    {
        public const string Suffix = "_pbl";

        public static string GetFolderName(string libraryPath)
        {
            return Path.GetFileNameWithoutExtension(libraryPath) + Suffix;
        }

        /// <summary>
        /// 由目录名得到 PBL 名（不含扩展名）：“mainwin_pbl” → “mainwin”。
        /// 不带后缀的目录名（旧版本导出）原样返回，也按 PBL 名匹配。
        /// </summary>
        public static string GetLibraryBaseName(string folderName)
        {
            if (string.IsNullOrEmpty(folderName)) return folderName;
            return folderName.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) && folderName.Length > Suffix.Length
                ? folderName.Substring(0, folderName.Length - Suffix.Length)
                : folderName;
        }
    }
}

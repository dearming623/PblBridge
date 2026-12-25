using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PblBridge.Export
{
    /// <summary>读取 / 修改 PB7 目标文件（.pbt）中的 LibList。</summary>
    public static class PbtParser
    {
        /// <summary>
        /// 把 PBL 追加到 PBT 的 LibList 末尾（已在列表中的跳过）。PBT 目录下的 PBL 写相对路径，其他写绝对路径。
        /// 修改前把 PBT 复制为 .bak_时间戳；返回备份路径，没有需要追加的 PBL 时返回 null。
        /// </summary>
        public static string AddLibraries(string pbtPath, IEnumerable<string> libraries)
        {
            string text = File.ReadAllText(pbtPath, Encoding.Default);
            var match = LibListPattern.Match(text);
            if (!match.Success)
                throw new InvalidDataException("PBT 文件中没有找到 LibList：" + pbtPath);

            var existing = new HashSet<string>(GetLibraryList(pbtPath), StringComparer.OrdinalIgnoreCase);
            var toAdd = libraries.Select(Path.GetFullPath).Where(l => existing.Add(l)).ToList();
            if (toAdd.Count == 0) return null;

            string baseDir = Path.GetDirectoryName(Path.GetFullPath(pbtPath)).TrimEnd('\\') + "\\";
            var group = match.Groups[1];
            bool doubled = group.Value.Contains(@"\\"); // 沿用原文件的反斜杠写法
            var entries = toAdd.Select(l =>
            {
                string p = l.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase) ? l.Substring(baseDir.Length) : l;
                return doubled ? p.Replace(@"\", @"\\") : p;
            });
            string value = group.Value.TrimEnd(';');
            value = (value.Length > 0 ? value + ";" : string.Empty) + string.Join(";", entries);

            string backup = pbtPath + ".bak_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            File.Copy(pbtPath, backup, false);
            File.WriteAllText(pbtPath, text.Substring(0, group.Index) + value + text.Substring(group.Index + group.Length), Encoding.Default);
            return backup;
        }

        private static readonly Regex LibListPattern =
            new Regex("LibList\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static IList<string> GetLibraryList(string pbtPath)
        {
            string text = File.ReadAllText(pbtPath, Encoding.Default);
            var match = LibListPattern.Match(text);
            if (!match.Success)
                throw new InvalidDataException("PBT 文件中没有找到 LibList：" + pbtPath);

            string baseDir = Path.GetDirectoryName(Path.GetFullPath(pbtPath));
            return match.Groups[1].Value
                .Split(';')
                .Select(s => s.Trim().Replace(@"\\", @"\"))
                .Where(s => s.Length > 0)
                .Select(s => Path.GetFullPath(Path.IsPathRooted(s) ? s : Path.Combine(baseDir, s)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}

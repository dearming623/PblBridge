using System;
using System.IO;
using System.Linq;
using System.Text;
using PblBridge.Orca;

namespace PblBridge.Import
{
    /// <summary>目标 PBL 是如何确定的。</summary>
    public enum TargetSource
    {
        None,
        /// <summary>同名同类型对象已在某个 PBL 中，导入到原位置（覆盖）。</summary>
        Existing,
        /// <summary>文件所在子目录与某个 PBL 同名（与“每个 PBL 一个子目录”导出对应）。</summary>
        Folder,
        /// <summary>使用默认目标 PBL。</summary>
        Default,
        /// <summary>用户手工指定。</summary>
        Manual,
        /// <summary>xxx_pbl 目录没有对应的已加载 PBL：导入前新建 xxx.pbl（或加入已存在但未加载的同名文件）。</summary>
        NewLibrary,
    }

    /// <summary>一个待导入的源码文件（.srw/.srd/...）。</summary>
    public sealed class SourceFile
    {
        public string FilePath { get; set; }
        public string RelativePath { get; set; }
        public string Name { get; set; }
        public PbObjectType Type { get; set; }
        public string Comments { get; set; }

        /// <summary>去掉 $PBExportHeader$ / $PBExportComments$ 和二进制段后的源码。</summary>
        public string Body { get; set; }

        /// <summary>二进制数据段（从 “Start of PowerBuilder Binary Data Section” 行到文件末尾）；没有时为 null。</summary>
        public string BinarySection { get; set; }

        /// <summary>文件开头被去掉的导出头行数：Body 的第 1 行是文件的第 HeaderLineCount + 1 行。</summary>
        public int HeaderLineCount { get; set; }

        public string EncodingName { get; set; }
        public string TargetLibrary { get; set; }
        public TargetSource TargetSource { get; set; }
        public bool Checked { get; set; } = true;
    }

    public static class SourceFileReader
    {
        private const string HeaderPrefix = "$PBExportHeader$";
        private const string CommentsPrefix = "$PBExportComments$";

        public static bool IsSourceFile(string path)
        {
            PbObjectType t;
            return PbObjectTypes.TryFromExtension(Path.GetExtension(path), out t);
        }

        public static SourceFile Read(string path, string rootDirectory)
        {
            PbObjectType type;
            if (!PbObjectTypes.TryFromExtension(Path.GetExtension(path), out type))
                throw new InvalidDataException("不支持的文件类型：" + path);

            string encodingName;
            string text = Decode(File.ReadAllBytes(path), out encodingName);

            string name = Path.GetFileNameWithoutExtension(path);
            string comments = string.Empty;
            int headerLines = 0;

            // 去掉开头的导出头，PB IDE 导入时同样会忽略它们
            while (true)
            {
                int eol = text.IndexOf('\n');
                string line = (eol < 0 ? text : text.Substring(0, eol)).TrimEnd('\r');
                if (line.StartsWith(HeaderPrefix, StringComparison.Ordinal))
                {
                    string headerName = Path.GetFileNameWithoutExtension(line.Substring(HeaderPrefix.Length).Trim());
                    if (headerName.Length > 0) name = headerName;
                }
                else if (line.StartsWith(CommentsPrefix, StringComparison.Ordinal))
                {
                    comments = line.Substring(CommentsPrefix.Length).Trim();
                }
                else
                {
                    break;
                }
                text = eol < 0 ? string.Empty : text.Substring(eol + 1);
                headerLines++;
            }

            string relative = path;
            if (!string.IsNullOrEmpty(rootDirectory))
            {
                string root = Path.GetFullPath(rootDirectory).TrimEnd('\\') + "\\";
                if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    relative = path.Substring(root.Length);
            }

            string body, binary;
            Orca.BinarySection.Split(text, out body, out binary);

            return new SourceFile
            {
                FilePath = path,
                RelativePath = relative,
                Name = name,
                Type = type,
                Comments = comments,
                Body = body,
                BinarySection = binary,
                HeaderLineCount = headerLines,
                EncodingName = encodingName,
            };
        }

        /// <summary>BOM 优先；无 BOM 时若是合法 UTF-8 则按 UTF-8，否则按系统 ANSI。</summary>
        private static string Decode(byte[] bytes, out string encodingName)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                encodingName = "UTF-8 BOM";
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encodingName = "UTF-16 LE";
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            }
            if (bytes.Any(b => b >= 0x80))
            {
                try
                {
                    string s = new UTF8Encoding(false, true).GetString(bytes);
                    encodingName = "UTF-8";
                    return s;
                }
                catch (DecoderFallbackException)
                {
                    // 不是 UTF-8，按 ANSI 处理
                }
            }
            encodingName = "ANSI";
            // 当前代码页解不了的字节（如 PB IDE 导出的 DisplayData="\xC0"）写成 ~hXX，见 AnsiText
            int escaped;
            string text = AnsiText.Decode(bytes, Encoding.Default, out escaped);
            if (escaped > 0) encodingName = "ANSI（" + escaped + " 个字节写成 ~hXX）";
            return text;
        }
    }
}

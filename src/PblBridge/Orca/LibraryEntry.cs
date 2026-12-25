using System;

namespace PblBridge.Orca
{
    /// <summary>PBL 中的一个对象条目。</summary>
    public sealed class LibraryEntry
    {
        public string LibraryPath { get; set; }
        public string Name { get; set; }
        public PbObjectType Type { get; set; }
        public string Comments { get; set; }
        public DateTime Modified { get; set; }
        public int Size { get; set; }

        /// <summary>PBL 目录中存在同名的 Binary 条目（对象含 OLE 等二进制数据）。</summary>
        public bool HasBinary { get; set; }

        /// <summary>界面上的勾选状态。</summary>
        public bool Checked { get; set; } = true;

        public string FileName
        {
            get { return Name + PbObjectTypes.GetExtension(Type); }
        }
    }
}

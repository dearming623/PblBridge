namespace PblBridge.Orca
{
    /// <summary>诊断导出的原始结果。</summary>
    public sealed class RawExportResult
    {
        public int InfoRc { get; set; }
        public string InfoError { get; set; }
        public int InfoSourceSize { get; set; }
        public int InfoObjectSize { get; set; }

        public int ExportRc { get; set; }
        public string ExportError { get; set; }
        public int BufferSize { get; set; }

        /// <summary>缓冲区中第一个 0 字节的位置（-1 表示没有）。</summary>
        public int FirstNul { get; set; }

        /// <summary>缓冲区中最后一个非 0 字节的位置。</summary>
        public int LastNonZero { get; set; }

        /// <summary>到 max(第一个 0, 最后一个非 0 + 1) 为止的数据。</summary>
        public byte[] Data { get; set; }
    }
}

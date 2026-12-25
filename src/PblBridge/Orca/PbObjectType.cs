using System;

namespace PblBridge.Orca
{
    /// <summary>与 pborca.h 中 PBORCA_TYPE 枚举一一对应。</summary>
    public enum PbObjectType
    {
        Application = 0,
        DataWindow = 1,
        Function = 2,
        Menu = 3,
        Query = 4,
        Structure = 5,
        UserObject = 6,
        Window = 7,
        Pipeline = 8,
        Project = 9,
        ProxyObject = 10,
        Binary = 11,
    }

    public static class PbObjectTypes
    {
        /// <summary>与 PB IDE 导出时使用的扩展名一致。</summary>
        public static string GetExtension(PbObjectType type)
        {
            switch (type)
            {
                case PbObjectType.Application: return ".sra";
                case PbObjectType.DataWindow: return ".srd";
                case PbObjectType.Function: return ".srf";
                case PbObjectType.Menu: return ".srm";
                case PbObjectType.Query: return ".srq";
                case PbObjectType.Structure: return ".srs";
                case PbObjectType.UserObject: return ".sru";
                case PbObjectType.Window: return ".srw";
                case PbObjectType.Pipeline: return ".srp";
                case PbObjectType.Project: return ".srj";
                case PbObjectType.ProxyObject: return ".srx";
                default: return ".bin";
            }
        }

        public static string GetDisplayName(PbObjectType type)
        {
            switch (type)
            {
                case PbObjectType.Application: return "Application";
                case PbObjectType.DataWindow: return "DataWindow";
                case PbObjectType.Function: return "Function";
                case PbObjectType.Menu: return "Menu";
                case PbObjectType.Query: return "Query";
                case PbObjectType.Structure: return "Structure";
                case PbObjectType.UserObject: return "UserObject";
                case PbObjectType.Window: return "Window";
                case PbObjectType.Pipeline: return "Pipeline";
                case PbObjectType.Project: return "Project";
                case PbObjectType.ProxyObject: return "Proxy";
                default: return "Binary";
            }
        }

        public static bool TryFromExtension(string extension, out PbObjectType type)
        {
            foreach (PbObjectType t in Enum.GetValues(typeof(PbObjectType)))
            {
                if (IsExportable(t) && string.Equals(GetExtension(t), extension, StringComparison.OrdinalIgnoreCase))
                {
                    type = t;
                    return true;
                }
            }
            type = PbObjectType.Binary;
            return false;
        }

        /// <summary>逐个导入时的顺序：被依赖的类型在前，减少编译失败。</summary>
        public static int GetImportOrder(PbObjectType type)
        {
            switch (type)
            {
                case PbObjectType.Structure: return 0;
                case PbObjectType.Function: return 1;
                case PbObjectType.Query: return 2;
                case PbObjectType.DataWindow: return 3;
                case PbObjectType.Pipeline: return 4;
                case PbObjectType.ProxyObject: return 5;
                case PbObjectType.UserObject: return 6;
                case PbObjectType.Menu: return 7;
                case PbObjectType.Window: return 8;
                case PbObjectType.Application: return 9;
                case PbObjectType.Project: return 10;
                default: return 11;
            }
        }

        /// <summary>
        /// 可能带二进制数据段（OLE 控件、OLE 列等）的类型。Function/Structure/Menu 等不会有，
        /// 而且 PB7 的 ORCA 对它们以 PBORCA_BINARY 导出时会返回 -10（缓冲区太小，加大缓冲区也一样），不应尝试。
        /// </summary>
        public static bool CanHaveBinary(PbObjectType type)
        {
            return type == PbObjectType.Window || type == PbObjectType.UserObject || type == PbObjectType.DataWindow;
        }

        /// <summary>Binary 条目（OLE 等二进制数据）没有可导出的源码。</summary>
        public static bool IsExportable(PbObjectType type)
        {
            return type != PbObjectType.Binary;
        }
    }
}

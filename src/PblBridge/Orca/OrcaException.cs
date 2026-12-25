using System;

namespace PblBridge.Orca
{
    public sealed class OrcaException : Exception
    {
        public int Code { get; private set; }

        public OrcaException(int code, string message)
            : base(message)
        {
            Code = code;
        }

        /// <summary>pborca.h 中的返回码说明。</summary>
        public static string DescribeCode(int code)
        {
            switch (code)
            {
                case 0: return "成功";
                case -1: return "参数无效";
                case -2: return "重复操作";
                case -3: return "对象不存在";
                case -4: return "库文件名无效";
                case -5: return "未设置库列表";
                case -6: return "库不在库列表中";
                case -7: return "库文件读写错误（文件被占用、损坏或无权限）";
                case -8: return "对象已存在";
                case -9: return "名称无效";
                case -10: return "缓冲区太小";
                case -11: return "编译错误";
                case -12: return "链接错误";
                case -13: return "未设置当前应用";
                case -14: return "对象没有祖先";
                case -15: return "对象没有引用";
                case -16: return "PBD 数量无效";
                case -17: return "创建 PBD 失败";
                case -18: return "源代码管理错误";
                default: return "未知错误";
            }
        }
    }
}

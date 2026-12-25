using System;
using System.Runtime.InteropServices;

namespace PblBridge.Cli
{
    /// <summary>
    /// 启动程序（run）前，把本进程的标准输入 / 输出 / 错误句柄设为不可继承。
    /// <para>
    /// Process.Start（UseShellExecute = false）以 bInheritHandles = TRUE 创建子进程，
    /// 调用方（PowerShell、Git Bash、AI 助手的 Shell 工具）通过管道读取本程序输出时，
    /// 启动的程序会继承管道的写端：本程序退出后管道仍不关闭，调用方一直等到该程序退出才返回，
    /// 有的调用方还会在结束命令时把它一起结束。清除继承标志后，启动的程序与调用方的管道无关。
    /// </para>
    /// 本程序自己写输出不受影响（句柄本身不变，只是不再被子进程继承）。
    /// </summary>
    internal static class StdHandles
    {
        private const int StdInputHandle = -10;
        private const int StdOutputHandle = -11;
        private const int StdErrorHandle = -12;
        private const uint HandleFlagInherit = 0x00000001;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetHandleInformation(IntPtr hObject, uint dwMask, uint dwFlags);

        public static void DisableInheritance()
        {
            foreach (int id in new[] { StdInputHandle, StdOutputHandle, StdErrorHandle })
            {
                IntPtr handle = GetStdHandle(id);
                if (handle == IntPtr.Zero || handle == new IntPtr(-1)) continue;
                // 失败（如控制台伪句柄）时忽略：控制台句柄不会让调用方等待
                SetHandleInformation(handle, HandleFlagInherit, 0);
            }
        }
    }
}

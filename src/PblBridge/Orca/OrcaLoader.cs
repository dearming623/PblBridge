using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PblBridge.Orca
{
    /// <summary>
    /// 负责定位并加载 pborc70.dll。
    /// 先 SetDllDirectory 让其依赖的 PB7 运行库（pbvm70.dll 等）也能被找到，
    /// 再按完整路径 LoadLibrary；之后 DllImport("pborc70.dll") 会直接使用已加载的模块。
    /// 注意：DLL 一旦加载，本进程内无法再切换到其他目录。
    /// </summary>
    public static class OrcaLoader
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string lpPathName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetModuleFileName(IntPtr hModule, StringBuilder lpFilename, int nSize);

        public static bool IsLoaded
        {
            get { return GetModuleHandle(OrcaNative.DllName) != IntPtr.Zero; }
        }

        /// <summary>已加载的 pborc70.dll 的完整路径；未加载时为 null。</summary>
        public static string LoadedPath
        {
            get
            {
                IntPtr h = GetModuleHandle(OrcaNative.DllName);
                if (h == IntPtr.Zero) return null;
                var sb = new StringBuilder(1024);
                return GetModuleFileName(h, sb, sb.Capacity) > 0 ? sb.ToString() : null;
            }
        }

        public static bool TryLoad(string pbDirectory, out string error)
        {
            error = null;
            if (IsLoaded) return true;

            if (Environment.Is64BitProcess)
            {
                error = "当前进程是 64 位，无法加载 32 位的 pborc70.dll。请以 x86 方式编译运行。";
                return false;
            }

            string dllPath;
            if (!string.IsNullOrWhiteSpace(pbDirectory))
            {
                dllPath = Path.Combine(pbDirectory, OrcaNative.DllName);
                if (!File.Exists(dllPath))
                {
                    error = "目录中找不到 " + OrcaNative.DllName + "：" + pbDirectory;
                    return false;
                }
                SetDllDirectory(pbDirectory);
            }
            else
            {
                dllPath = OrcaNative.DllName; // 按系统默认顺序（程序目录、PATH 等）查找
            }

            if (LoadLibrary(dllPath) == IntPtr.Zero)
            {
                int code = Marshal.GetLastWin32Error();
                error = "加载 " + dllPath + " 失败：" + new Win32Exception(code).Message + " (" + code + ")。"
                        + "请确认 PB7 运行库（pbvm70.dll 等）与 pborc70.dll 在同一目录。";
                return false;
            }
            return true;
        }

        /// <summary>在常见安装位置和 PATH 中查找包含 pborc70.dll 的目录。</summary>
        public static string DetectPbDirectory()
        {
            var candidates = new List<string>();
            candidates.Add(AppDomain.CurrentDomain.BaseDirectory);
            foreach (var root in new[]
                     {
                         Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                         Environment.GetEnvironmentVariable("ProgramFiles"),
                     })
            {
                if (string.IsNullOrEmpty(root)) continue;
                candidates.Add(Path.Combine(root, @"Sybase\Shared\PowerBuilder"));
                candidates.Add(Path.Combine(root, @"Sybase\PowerBuilder 7.0"));
                candidates.Add(Path.Combine(root, @"Sybase\PB7"));
            }
            candidates.Add(@"C:\Sybase\Shared\PowerBuilder");
            candidates.Add(@"C:\PB7");

            string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            candidates.AddRange(path.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries));

            foreach (var dir in candidates)
            {
                try
                {
                    if (File.Exists(Path.Combine(dir.Trim(), OrcaNative.DllName)))
                        return dir.Trim();
                }
                catch (ArgumentException)
                {
                    // PATH 中的非法路径，忽略
                }
            }
            return null;
        }
    }
}

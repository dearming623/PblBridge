using System;
using System.Windows.Forms;
using PblBridge.UI;

namespace PblBridge
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (Environment.Is64BitProcess)
            {
                MessageBox.Show("本程序必须以 32 位 (x86) 运行，否则无法加载 pborc70.dll。",
                    "PB7 导出工具", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            Application.Run(new MainForm());
        }
    }
}

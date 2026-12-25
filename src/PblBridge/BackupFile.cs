using System;
using System.IO;

namespace PblBridge
{
    /// <summary>修改文件前的备份：复制为“原文件名.bak_时间”。</summary>
    public static class BackupFile
    {
        /// <summary>
        /// 把 <paramref name="path"/> 复制为 path.bak_yyyyMMdd_HHmmss；同名备份已存在时（同一秒内多次备份）
        /// 依次改用 path.bak_yyyyMMdd_HHmmss_2、_3 ...，不覆盖已有备份。返回备份文件路径。
        /// </summary>
        public static string Create(string path, DateTime time)
        {
            string stem = path + ".bak_" + time.ToString("yyyyMMdd_HHmmss");
            for (int n = 1; ; n++)
            {
                string backup = n == 1 ? stem : stem + "_" + n;
                if (File.Exists(backup)) continue;
                try
                {
                    File.Copy(path, backup, false);
                    return backup;
                }
                catch (IOException) when (File.Exists(backup))
                {
                    // 另一个进程刚好抢先建了同名备份，换下一个序号
                }
            }
        }

        public static string Create(string path)
        {
            return Create(path, DateTime.Now);
        }
    }
}

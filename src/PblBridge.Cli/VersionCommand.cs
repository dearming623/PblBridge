using System.Collections.Generic;

namespace PblBridge.Cli
{
    /// <summary>version：版本号和功能列表。不读配置、不加载 ORCA，供脚本 / skill 判断 CLI 是否够新。</summary>
    internal static class VersionCommand
    {
        /// <summary>
        /// 功能标识：只增不删、含义不变。行为有变化时在这里加一项，同时升级版本号。
        /// </summary>
        public static readonly string[] Features =
        {
            "json-version",          // 0.2.0 起：所有 --json 结果都带 version 字段
            "run-detached",          // 0.2.0 起：run 启动程序后立即返回，不等待其退出
            "view-edit",             // 0.2.0 起：view / edit 命令（按文件原编码查看、修改源码）
            "init-libraries",        // 0.2.0 起：init --libraries（没有 PBT 时直接列出 PBL）
            "export-escape-hxx",     // 0.2.0 起：导出时代码页解不了的字节写成 PowerScript 转义 ~hXX
            "import-batch-fallback", // 0.2.0 起：整批导入出错时整批改为逐个导入；带 ProxyName 的对象不参与整批
            "verbose",               // 0.2.0 起：--verbose 输出每个对象的状态变化
            "backup-unique",         // 1.0.1 起：同一秒内多次备份不再失败，重名时备份名加 _2、_3 ...
            "binary-ide-format",     // 1.0.2 起：OLE 二进制段去掉 ORCA 重复写出的末行并补 0，与 IDE 导出一致；导入旧文件时自动去掉重复行
        };

        public static CommandResult Run(CommandContext ctx)
        {
            var r = new CommandResult();
            r.Data["features"] = new List<string>(Features);
            r.Line("pblbridge-cli " + Program.Version);
            r.Line("功能：" + string.Join(", ", Features));
            return r;
        }
    }
}

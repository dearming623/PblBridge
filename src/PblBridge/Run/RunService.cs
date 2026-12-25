using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using PblBridge.Orca;

namespace PblBridge.Run
{
    public sealed class RunOptions
    {
        public IList<string> LibraryList { get; set; }
        public string ApplicationLibrary { get; set; }
        public string ApplicationName { get; set; }
        public string WorkingDirectory { get; set; }
        public string Arguments { get; set; }

        /// <summary>只保留最近几份运行文件目录（含本次）；0 表示全部保留。</summary>
        public int KeepBuilds { get; set; }
    }

    public sealed class RunStarted
    {
        public string Executable { get; set; }
        public int ProcessId { get; set; }
    }

    public static class RunService
    {
        /// <summary>在独立目录中重建 PBL 副本并生成 EXE/PBD，不覆盖现有发布文件。</summary>
        public static string Build(RunOptions options, IProgress<string> progress, CancellationToken token)
        {
            if (options.LibraryList == null || options.LibraryList.Count == 0)
                throw new InvalidOperationException("运行需要完整的 PBL 库列表。");
            if (!Directory.Exists(options.WorkingDirectory))
                throw new DirectoryNotFoundException("运行目录不存在：" + options.WorkingDirectory);
            if (!options.LibraryList.Contains(options.ApplicationLibrary, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("应用所在的 PBL 不在库列表中。");
            if (options.LibraryList.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                throw new InvalidOperationException("库列表中有同名 PBL，无法生成运行文件，请先调整库名。");

            token.ThrowIfCancellationRequested();
            string runRoot = Path.Combine(Path.GetDirectoryName(options.ApplicationLibrary), ".pb7-run");
            if (options.KeepBuilds > 0) CleanOldBuilds(runRoot, options.KeepBuilds - 1, progress);
            string buildDir = Path.Combine(runRoot,
                DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(buildDir);
            Report(progress, "运行文件目录：" + buildDir);
            var libraries = new List<string>();
            foreach (var library in options.LibraryList)
            {
                token.ThrowIfCancellationRequested();
                string copy = Path.Combine(buildDir, Path.GetFileName(library));
                File.Copy(library, copy, false);
                File.SetAttributes(copy, File.GetAttributes(copy) & ~FileAttributes.ReadOnly);
                libraries.Add(copy);
            }

            string exe = Path.Combine(buildDir, Path.GetFileNameWithoutExtension(options.ApplicationLibrary) + ".exe");
            using (var session = new OrcaSession())
            {
                session.SetLibraryList(libraries);
                session.SetCurrentApplication(Path.Combine(buildDir, Path.GetFileName(options.ApplicationLibrary)), options.ApplicationName);
                token.ThrowIfCancellationRequested();
                Report(progress, "正在全量重建应用...");
                var messages = new List<string>();
                int rc = session.RebuildApplication(messages);
                foreach (string message in messages) Report(progress, message);
                if (rc != 0)
                    throw new InvalidOperationException("全量重建失败，已停止运行。\r\n" + string.Join("\r\n", messages));
                foreach (string library in libraries)
                {
                    token.ThrowIfCancellationRequested();
                    Report(progress, "正在生成 PBD：" + Path.GetFileName(library));
                    session.CreateDynamicLibrary(library);
                }
                token.ThrowIfCancellationRequested();
                Report(progress, "正在生成 EXE...");
                messages.Clear();
                try { session.CreateExecutable(exe, libraries.Count, messages); }
                finally { foreach (string message in messages) Report(progress, message); }
            }
            token.ThrowIfCancellationRequested();
            if (!File.Exists(exe)) throw new IOException("未生成运行文件：" + exe);
            return exe;
        }

        /// <summary>生成运行文件并启动。返回 EXE 路径和进程号；失败时抛出异常，不会启动。</summary>
        public static RunStarted BuildAndStart(RunOptions options, IProgress<string> progress, CancellationToken token)
        {
            string executable = Build(options, progress, token);
            token.ThrowIfCancellationRequested();
            using (var process = Start(executable, options))
            {
                if (process == null) throw new InvalidOperationException("未能启动程序。");
                Report(progress, string.Format("已启动：{0}（PID {1}）\r\n运行目录：{2}", executable, process.Id, options.WorkingDirectory));
                return new RunStarted { Executable = executable, ProcessId = process.Id };
            }
        }

        public static Process Start(string executablePath, RunOptions options)
        {
            var start = new ProcessStartInfo(executablePath, options.Arguments ?? string.Empty)
            {
                UseShellExecute = false,
                WorkingDirectory = options.WorkingDirectory,
            };
            var paths = new List<string> { Path.GetDirectoryName(executablePath), options.WorkingDirectory };
            if (OrcaLoader.LoadedPath != null) paths.Add(Path.GetDirectoryName(OrcaLoader.LoadedPath));
            paths.AddRange(options.LibraryList.Select(Path.GetDirectoryName));
            paths.Add(start.EnvironmentVariables["PATH"] ?? string.Empty);
            start.EnvironmentVariables["PATH"] = string.Join(";", paths.Distinct(StringComparer.OrdinalIgnoreCase));
            return Process.Start(start);
        }

        /// <summary>
        /// 删除 .pb7-run 下较旧的运行文件目录，只留最近 keep 个。目录名以时间开头，按名称排序即按时间排序。
        /// 仍在运行的程序会锁住文件，删不掉的跳过，下次再删。
        /// </summary>
        private static void CleanOldBuilds(string runRoot, int keep, IProgress<string> progress)
        {
            if (!Directory.Exists(runRoot)) return;
            var old = new DirectoryInfo(runRoot).GetDirectories()
                .Where(d => d.Name.Length > 8 && char.IsDigit(d.Name[0]))
                .OrderByDescending(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .Skip(Math.Max(0, keep))
                .ToList();
            int removed = 0, skipped = 0;
            foreach (var d in old)
            {
                try
                {
                    d.Delete(true);
                    removed++;
                }
                catch (Exception)
                {
                    skipped++; // 程序还在运行等原因，下次再删
                }
            }
            if (removed + skipped > 0)
                Report(progress, string.Format("清理旧的运行文件：删除 {0} 个目录{1}", removed,
                    skipped > 0 ? "，" + skipped + " 个正在使用，下次再删" : string.Empty));
        }

        private static void Report(IProgress<string> progress, string message)
        {
            if (progress != null) progress.Report(message);
        }
    }
}

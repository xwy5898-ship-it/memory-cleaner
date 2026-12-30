using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace QingYu
{
    static class MemoryTests
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        static int Child()
        {
            var buffer = new byte[32 * 1024 * 1024];
            int stride = Environment.SystemPageSize;
            for (int i = 0; i < buffer.Length; i += stride)
                buffer[i] = (byte)(1 + i / stride % 251);

            Console.WriteLine("ready");
            if (Console.ReadLine() != "verify") return 1;
            for (int i = 0; i < buffer.Length; i += stride)
                if (buffer[i] != (byte)(1 + i / stride % 251)) return 2;
            return 0;
        }

        static void Verify(Process child, int selfId, string path)
        {
            var ready = child.StandardOutput.ReadLineAsync();
            Check(ready.Wait(15000) && ready.Result == "ready", "子进程未就绪");
            var status = Memory.Read();
            Check(status.Total > 0 && status.Available >= 0 && status.Available <= status.Total,
                  "系统物理内存读数异常");
            foreach (string file in new[] { "chrome", "codex", "WindowsTerminal", "msedgewebview2", "SunloginClient" })
            {
                Check(Memory.IsAppPath(Path.Combine(Path.GetDirectoryName(path), file + ".exe")), file + " 应支持普通整理");
                Check(!Memory.Defaults.ContainsKey(file), file + " 应由用户主动选择");
            }
            Check(Memory.Defaults.ContainsKey("Code"), "原有默认勾选应保留");
            Check(!Memory.IsAppPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                  && !Memory.IsAppPath(@"C:\Tools\QingYuHost.exe") && !Memory.IsAppPath(@"C:\Tools\MsMpEng.exe"),
                  "系统、通信和防护进程应保持保护");

            // 只整理测试启动的子进程，不修改任何日常运行的应用。
            var targets = Memory.Scan().SelectMany(app => app.Targets).ToList();
            Check(!targets.Any(t => t.Id == selfId), "未排除工具自身");
            Check(targets.Any(t => t.Id == child.Id), "普通应用不在默认名单里时也应可选");
            var target = targets.Single(t => t.Id == child.Id);
            Check(string.Equals(target.Path, path, StringComparison.OrdinalIgnoreCase), "子进程路径不符");

            long? reduction;
            string originalPath = target.Path;
            target.Path = Path.Combine(Path.GetDirectoryName(path), "Other.exe");
            Check(!Memory.Trim(target, () => true, out reduction), "未跳过路径不符的进程");
            target.Path = originalPath;
            target.Created++;
            Check(!Memory.Trim(target, () => true, out reduction), "未跳过创建时间不符的进程");
            target.Created--;
            Check(!Memory.Trim(target, () => false, out reduction), "失去焦点后仍执行整理");

            child.Refresh();
            long before = child.WorkingSet64;
            Check(Memory.Trim(target, () => true, out reduction), "测试进程整理失败");
            Check(!Memory.PrivateOnly || reduction > 0, "测试进程专用工作集未下降");
            child.Refresh();
            long after = child.WorkingSet64;
            Check(!child.HasExited && after < before, "子进程退出或工作集没有下降");
            child.StandardInput.WriteLine("verify");
            Check(child.WaitForExit(15000) && child.ExitCode == 0, "整理后未能完整读回数据");
            Check(!Memory.Trim(target, () => true, out reduction), "已退出进程不应报告成功");
            Console.WriteLine("测试通过，子进程工作集从 {0:F1} MiB 降至 {1:F1} MiB，数据完整。",
                              before / 1048576.0, after / 1048576.0);
        }

        static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "child") return Child();
            using (var self = Process.GetCurrentProcess())
            {
                string path = self.MainModule.FileName;
                var start = new ProcessStartInfo(path, "child") {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true
                };
                using (var child = Process.Start(start))
                {
                    try { Verify(child, self.Id, path); }
                    catch (Exception error) { Console.Error.WriteLine(error); return 1; }
                    finally { child.StandardInput.Close(); }
                }
            }
            return 0;
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace QingYu
{
    internal static class BridgeTests
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool WaitNamedPipe(string name, int milliseconds);

        private static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }

        private static Process Start(string program, string args)
        {
            return Process.Start(new ProcessStartInfo(program, args) {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true
            });
        }

        private static void Send(BinaryWriter output, string text)
        {
            byte[] data = Encoding.UTF8.GetBytes("\"" + text + "\"");
            output.Write(data.Length);
            output.Write(data);
            output.Flush();
        }

        private static void Expect(BinaryReader input, string text)
        {
            var read = Task.Run(() => {
                int size = input.ReadInt32();
                Check(size > 0 && size <= 128, "消息长度异常");
                return Encoding.UTF8.GetString(input.ReadBytes(size));
            });
            Check(read.Wait(4000) && read.Result == "\"" + text + "\"", "没有收到 " + text);
        }

        private static void VerifyPackage()
        {
            var assembly = Assembly.LoadFrom(Path.GetFullPath("一键加速.exe"));
            var extract = assembly.GetType("QingYu.ChromeLink").GetMethod("Extract", BindingFlags.Static | BindingFlags.NonPublic);
            string root = Path.GetFullPath(@"codex_workspace\package-qa");
            extract.Invoke(null, new object[] { root });
            string host = Path.Combine(root, "QingYuHost.exe");
            Check(File.ReadAllBytes(host).SequenceEqual(File.ReadAllBytes(@"codex_workspace\QingYuHost.exe")), "宿主打包错误");
            foreach (var name in new[] { "manifest.json", "guard.js", "worker.js", "popup.js", "popup.html",
                                         "icon16.png", "icon24.png", "icon32.png", "icon48.png", "icon128.png" })
                Check(File.ReadAllBytes(Path.Combine("chrome-extension", name))
                    .SequenceEqual(File.ReadAllBytes(Path.Combine(root, "Extension", name))), "扩展打包错误 " + name);
            Check(File.ReadAllText(Path.Combine(root, "host.json")).Contains(ChromeProtocol.Origin), "没有限制扩展来源");
            using (var badOrigin = Start(host, "chrome-extension://unknown/"))
                Check(badOrigin.WaitForExit(4000) && badOrigin.ExitCode == 1, "未拒绝未知扩展");
            using (var malformed = Start(host, ChromeProtocol.Origin))
            {
                var writer = new BinaryWriter(malformed.StandardInput.BaseStream);
                writer.Write(129);
                writer.Flush();
                Check(malformed.WaitForExit(4000) && malformed.ExitCode == 1, "未拒绝超长消息");
            }
        }

        // 用测试程序本身充当宿主，以独立管道验证真实 Windows 进程间通信。前台状态可控。
        private static void VerifyPipe(string mode)
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            string name = "QingYuTest." + Guid.NewGuid().ToString("N");
            string args = name + " " + Process.GetCurrentProcess().Id + " " + mode;
            using (var child = Start(exe, args))
            using (var writer = new BinaryWriter(child.StandardInput.BaseStream))
            using (var reader = new BinaryReader(child.StandardOutput.BaseStream))
            {
                Send(writer, "ready");
                Check(SpinWait.SpinUntil(() => WaitNamedPipe(@"\\.\pipe\" + name, 10), 4000), "管道未就绪");
                Check(ChromeLink.Exchange(name, "OtherHost.exe", 'S') == null, "错误的宿主路径");
                if (mode == "background")
                    Check(ChromeLink.Exchange(name, exe, 'S') == "", "后台进程不能请求休眠");
                else for (int i = 0; i < 2; i++)
                {
                    var result = Task.Run(() => ChromeLink.Exchange(name, exe, 'S'));
                    Expect(reader, "sleep");
                    if (mode == "switch") Expect(reader, "cancel");
                    string reply = mode == "switch" ? "0 5 stopped" : "1 4 ok";
                    Send(writer, reply);
                    Check(result.Wait(4000) && result.Result == reply, "回复或焦点切换异常");
                    if (mode == "switch") break;
                }
                ChromeLink.Exchange(name, exe, 'Q');
                Check(child.WaitForExit(4000) && child.ExitCode == 0, "宿主未能断开");
            }
        }

        private static int Main(string[] args)
        {
            if (args.Length == 3)
            {
                int checks = 0;
                return NativeHost.Run(new[] { ChromeProtocol.Origin }, args[0], pid =>
                    pid == UInt32.Parse(args[1]) && args[2] != "background" && (args[2] != "switch" || ++checks == 1));
            }
            try
            {
                VerifyPackage();
                VerifyPipe("normal");
                VerifyPipe("switch");
                VerifyPipe("background");
                Check(ChromeLink.Describe("-1 4 ok").Contains("无法核实"), "负数回复");
                Check(ChromeLink.Describe("1 4 ok").Contains("保留 4 页"), "正常回复");
                Console.WriteLine("打包内容、来源限制、消息长度、双向通信、焦点保护和断开测试通过。");
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}

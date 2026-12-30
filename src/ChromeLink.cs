using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace QingYu
{
    internal static class ChromeLink
    {
        private const string Key = @"Software\Google\Chrome\NativeMessagingHosts\" + ChromeProtocol.Host;
        private static readonly string Manifest = Path.Combine(ChromeProtocol.Root, "host.json");
        private static readonly string HostFile = Path.Combine(ChromeProtocol.Root, "QingYuHost.exe");
        private static readonly string EnabledFile = Path.Combine(ChromeProtocol.Root, "enabled");
        internal static readonly string Extension = Path.Combine(ChromeProtocol.Root, "Extension");

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool WaitNamedPipe(string path, int milliseconds);
        [DllImport("kernel32.dll")]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);

        internal static bool Registered
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(Key))
                        return key != null && String.Equals(key.GetValue("") as string, Manifest, StringComparison.OrdinalIgnoreCase);
                }
                catch (System.Security.SecurityException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
        }

        internal static bool Connected
        {
            get { return Registered && WaitNamedPipe(@"\\.\pipe\" + ChromeProtocol.Pipe, 1); }
        }

        internal static bool Enabled
        {
            get { return Registered && File.Exists(EnabledFile); }
            set
            {
                if (value && Registered) File.WriteAllText(EnabledFile, "1");
                else if (File.Exists(EnabledFile)) File.Delete(EnabledFile);
            }
        }

        private static void ExtractFile(string directory, string name)
        {
            string file = Path.Combine(directory, name);
            using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (var bytes = new MemoryStream())
            {
                resource.CopyTo(bytes);
                byte[] data = bytes.ToArray();
                if (!File.Exists(file) || !File.ReadAllBytes(file).SequenceEqual(data))
                    File.WriteAllBytes(file, data);
            }
        }

        internal static void ExtractExtension(string dir)
        {
            Directory.CreateDirectory(dir);
            foreach (string name in new[] { "icon16.png", "icon24.png", "icon32.png", "icon48.png", "icon128.png",
                "worker.js", "guard.js", "popup.html", "popup.js", "manifest.json" })
                ExtractFile(dir, name);
        }

        internal static void Extract(string root)
        {
            ExtractExtension(Path.Combine(root, "Extension"));
            ExtractFile(root, "QingYuHost.exe");
            string json = "{\"name\":\"" + ChromeProtocol.Host + "\",\"description\":\"QingYu Memory\"," +
                "\"path\":\"QingYuHost.exe\",\"type\":\"stdio\",\"allowed_origins\":[\"" + ChromeProtocol.Origin + "\"]}";
            File.WriteAllText(Path.Combine(root, "host.json"), json, new UTF8Encoding(false));
        }

        internal static void Prepare()
        {
            using (var existing = Registry.CurrentUser.OpenSubKey(Key))
                if (existing != null && !Registered) throw new IOException("已有其他本机程序使用此名称，未覆盖。");
            Extract(ChromeProtocol.Root);
            using (var key = Registry.CurrentUser.CreateSubKey(Key))
                key.SetValue("", Manifest, RegistryValueKind.String);
        }

        internal static void Unregister()
        {
            if (!Registered) return;
            Enabled = false;
            using (var key = Registry.CurrentUser.OpenSubKey(Key))
                if (key != null && key.ValueCount == 1 && key.SubKeyCount == 0)
                    Registry.CurrentUser.DeleteSubKey(Key, false);
                else throw new IOException("连接配置已变更，未删除注册项。");
            Request('Q');
        }

        internal static string Describe(string response)
        {
            const string unavailable = "扩展未连接，已跳过标签休眠";
            if (String.IsNullOrEmpty(response)) return unavailable;
            string[] parts = response.Split(' ');
            int slept, skipped;
            if (parts.Length != 3 || !Int32.TryParse(parts[0], out slept) || !Int32.TryParse(parts[1], out skipped)
                || slept < 0 || skipped < 0) return "无法核实 Chrome 结果";
            string result = "Chrome 休眠 " + slept + " 页";
            switch (parts[2])
            {
                case "ok": return slept == 0 ? "Chrome 无可休眠页" : result + "，保留 " + skipped + " 页";
                case "download": return result + "，下载中已暂停";
                case "timeout": return result + "，其余超时跳过";
                case "stopped": return result + "，已停止";
                default: return "Chrome 检查失败";
            }
        }

        internal static string SleepIdle()
        {
            return Describe(Connected ? Request('S') : null);
        }

        private static string Request(char command)
        {
            return Exchange(ChromeProtocol.Pipe, HostFile, command);
        }

        internal static string Exchange(string pipeName, string expectedHost, char command)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
                {
                    pipe.Connect(350);
                    int pid;
                    if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out pid)) return null;
                    using (var server = Process.GetProcessById(pid))
                        if (!String.Equals(server.MainModule.FileName, expectedHost, StringComparison.OrdinalIgnoreCase)) return null;
                    pipe.WriteByte((byte)command);
                    pipe.Flush();
                    if (command == 'Q') return null;
                    var bytes = new byte[128];
                    var read = pipe.ReadAsync(bytes, 0, bytes.Length);
                    if (!read.Wait(13000)) return "0 0 error";
                    return Encoding.ASCII.GetString(bytes, 0, read.Result);
                }
            }
            catch (IOException) { return null; }
            catch (TimeoutException) { return null; }
            catch (Win32Exception) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (AggregateException) { return null; }
        }
    }
}

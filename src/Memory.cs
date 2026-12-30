using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace QingYu
{
    internal sealed class Target
    {
        internal int Id;
        internal long Created;
        internal string Path;
    }

    internal sealed class AppGroup
    {
        internal string Path, Name;
        internal bool Chrome;
        internal long Bytes;
        internal int Count;
        internal readonly List<Target> Targets = new List<Target>();
    }

    internal static class Memory
    {
        // 仅控制初次勾选，其他普通应用由用户手动选择。
        internal static readonly Dictionary<string, string> Defaults =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { "msedge", "Microsoft Edge" },
                { "firefox", "Mozilla Firefox" }, { "brave", "Brave" },
                { "ChatGPT", "ChatGPT" }, { "Feishu", "飞书" }, { "Lark", "Lark" },
                { "Code", "Visual Studio Code" }, { "Kimi Code", "Kimi Code" },
                { "Antigravity", "Antigravity" }, { "Cursor", "Cursor" },
                { "QQ", "QQ" }, { "WeChat", "微信" }, { "Weixin", "微信" },
                { "WeChatAppEx", "微信小程序" }, { "WXWork", "企业微信" },
                { "DingTalk", "钉钉" }, { "wps", "WPS Office" },
                { "et", "WPS 表格" }, { "wpp", "WPS 演示" },
                { "WINWORD", "Word" }, { "EXCEL", "Excel" }, { "POWERPNT", "PowerPoint" }
            };

        private static readonly Dictionary<string, string> Labels =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { "chrome", "Google Chrome" },
                { "svchost", "Windows 服务主机" }, { "explorer", "Windows 资源管理器" },
                { "msedgewebview2", "Microsoft Edge WebView2" }, { "dwm", "桌面窗口管理器" },
                { "MsMpEng", "Microsoft Defender" }, { "SunloginClient", "向日葵远程控制" },
                { "SearchIndexer", "Windows 搜索" }, { "Taskmgr", "任务管理器" }
            };

        private const int Query = 0x1000, SetQuota = 0x0100;
        private static readonly int Self, Session;
        private static readonly SecurityIdentifier User;
        private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\";
        internal static readonly bool PrivateOnly;

        static Memory()
        {
            using (var process = Process.GetCurrentProcess())
            {
                Self = process.Id;
                Session = process.SessionId;
            }
            using (var owner = WindowsIdentity.GetCurrent()) User = owner.User;
            PrivateOnly = SupportsPrivateWorkingSet();
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Status
        {
            internal uint Length, Load;
            internal long Total, Available, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, Extended;
            internal double Percent { get { return 100.0 * (Total - Available) / Total; } }
        }

        // x64 PROCESS_MEMORY_COUNTERS_EX2。旧版系统仅请求前 80 字节。
        [StructLayout(LayoutKind.Explicit, Size = 96)]
        private struct Counters
        {
            [FieldOffset(0)] internal uint Size;
            [FieldOffset(16)] internal long WorkingSet;
            [FieldOffset(80)] internal long PrivateWorkingSet;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref Status status);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool K32EnumProcesses([Out] int[] ids, int size, out int returned);
        [DllImport("kernel32.dll")]
        private static extern SafeProcessHandle OpenProcess(int access, bool inherit, int id);
        [DllImport("kernel32.dll")]
        private static extern bool K32GetProcessMemoryInfo(SafeProcessHandle handle, out Counters info, int size);
        [DllImport("kernel32.dll")]
        private static extern bool K32EmptyWorkingSet(SafeProcessHandle handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle handle, int flags, StringBuilder path, ref int length);
        [DllImport("kernel32.dll")]
        private static extern bool GetProcessTimes(SafeProcessHandle handle, out long created, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll")]
        private static extern bool ProcessIdToSessionId(int id, out int session);
        [DllImport("kernel32.dll")]
        private static extern bool IsProcessCritical(SafeProcessHandle handle, out bool critical);
        [DllImport("advapi32.dll")]
        private static extern bool OpenProcessToken(SafeProcessHandle handle, int access, out IntPtr token);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        internal static Status Read()
        {
            var status = new Status { Length = (uint)Marshal.SizeOf(typeof(Status)) };
            if (!GlobalMemoryStatusEx(ref status)) throw new Win32Exception();
            return status;
        }

        private static bool SupportsPrivateWorkingSet()
        {
            Counters info;
            using (var handle = OpenProcess(Query, false, Self))
                return K32GetProcessMemoryInfo(handle, out info, 96) && info.Size == 96 && info.PrivateWorkingSet > 0;
        }

        private static string ImagePath(SafeProcessHandle handle, StringBuilder buffer)
        {
            int length = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref length) ? buffer.ToString() : null;
        }

        internal static bool IsAppPath(string path)
        {
            if (String.IsNullOrEmpty(path) || path.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase)
                || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
            switch (Path.GetFileNameWithoutExtension(path).ToLowerInvariant())
            {
                case "qingyuhost":
                case "msmpeng":
                case "nissrv":
                case "securityhealthsystray":
                case "securityhealthservice":
                    return false;
                default: return true;
            }
        }

        private static bool IsCandidate(SafeProcessHandle handle, int id, string path, out long created)
        {
            created = 0;
            int session;
            long exit, kernel, user;
            IntPtr token;
            bool critical;
            if (id == Self || !IsAppPath(path)
                || !ProcessIdToSessionId(id, out session) || session != Session
                || !IsProcessCritical(handle, out critical) || critical
                || !GetProcessTimes(handle, out created, out exit, out kernel, out user)
                || !OpenProcessToken(handle, 8, out token)) return false;
            try
            {
                using (var owner = new WindowsIdentity(token)) return User.Equals(owner.User);
            }
            catch (System.Security.SecurityException) { return false; }
            catch (ArgumentException) { return false; }
            finally { CloseHandle(token); }
        }

        internal static List<AppGroup> Scan()
        {
            int returned;
            int[] ids = new int[1024];
            while (true)
            {
                int size = ids.Length * sizeof(int);
                if (!K32EnumProcesses(ids, size, out returned)) throw new Win32Exception();
                if (returned < size) break;
                ids = new int[ids.Length * 2];
            }

            var groups = new Dictionary<string, AppGroup>(StringComparer.OrdinalIgnoreCase);
            var buffer = new StringBuilder(1024);
            for (int i = 0; i < returned / sizeof(int); ++i)
            {
                int id = ids[i];
                using (var handle = OpenProcess(Query, false, id))
                {
                    Counters info;
                    if (handle.IsInvalid || !K32GetProcessMemoryInfo(handle, out info, PrivateOnly ? 96 : 80)) continue;
                    string path = ImagePath(handle, buffer);
                    if (String.IsNullOrEmpty(path)) continue;
                    string file = Path.GetFileNameWithoutExtension(path);
                    AppGroup group;
                    if (!groups.TryGetValue(file, out group))
                    {
                        string name;
                        if (!Defaults.TryGetValue(file, out name) && !Labels.TryGetValue(file, out name)) name = file;
                        group = new AppGroup { Name = name, Path = path, Chrome = file.Equals("chrome", StringComparison.OrdinalIgnoreCase) };
                        groups.Add(file, group);
                    }
                    group.Count++;
                    group.Bytes += PrivateOnly ? info.PrivateWorkingSet : info.WorkingSet;
                    long created;
                    if (!IsCandidate(handle, id, path, out created)) continue;
                    // 只展示当前权限确实可以整理的选项。执行时仍会重新核验进程身份。
                    using (var access = OpenProcess(Query | SetQuota, false, id))
                        if (!access.IsInvalid)
                            group.Targets.Add(new Target { Id = id, Created = created, Path = path });
                }
            }
            return groups.Values.OrderByDescending(g => g.Bytes).ToList();
        }

        internal static bool Trim(Target target, Func<bool> stillActive, out long? reduction)
        {
            reduction = null;
            // 从核验到整理保持同一进程句柄，避免误操作复用旧进程号的新进程。
            using (var handle = OpenProcess(Query | SetQuota, false, target.Id))
            {
                if (handle.IsInvalid) return false;
                string path = ImagePath(handle, new StringBuilder(1024));
                long created;
                if (!String.Equals(path, target.Path, StringComparison.OrdinalIgnoreCase)
                    || !IsCandidate(handle, target.Id, path, out created) || created != target.Created) return false;

                // 单独计算目标进程的即时变化，避免把其他应用的增减算成整理效果。
                Counters before = new Counters(), after;
                bool measured = PrivateOnly && K32GetProcessMemoryInfo(handle, out before, 96);
                if (!stillActive() || !K32EmptyWorkingSet(handle)) return false;
                if (measured && K32GetProcessMemoryInfo(handle, out after, 96))
                    reduction = before.PrivateWorkingSet - after.PrivateWorkingSet;
                return true;
            }
        }
    }
}

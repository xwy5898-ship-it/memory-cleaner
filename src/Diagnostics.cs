using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Xml.Linq;
using Microsoft.Win32;

namespace QingYu
{
    internal sealed class Diagnostics
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Performance
        {
            internal uint Size;
            internal long Committed, Limit, Peak, Total, Available, Cache, Kernel, Paged, NonPaged, PageSize;
            internal uint Handles, Processes, Threads;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Power
        {
            internal byte AC, Flags, Percent, Saver;
            internal int Remaining, Full;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")]
        private static extern bool K32GetPerformanceInfo(out Performance info, int size);
        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out Power power);
        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        internal static readonly string Drive = Path.GetPathRoot(Environment.SystemDirectory);
        private long oldIdle, oldTotal, previousTime;
        private readonly Dictionary<string, long[]> previous = new Dictionary<string, long[]>();
        internal double? Cpu;
        internal long UsedCommit, Limit, NonPaged, SystemCache, DiskFree, DiskTotal;
        internal int Battery;
        internal string Supply, Uptime, Network, Down, Up;
        internal uint Processes;

        internal void Sample()
        {
            long idle, kernel, user;
            if (GetSystemTimes(out idle, out kernel, out user))
            {
                long total = kernel + user;
                if (total > oldTotal && oldTotal > 0)
                    Cpu = Math.Max(0, Math.Min(100, 100 * (1.0 - (idle - oldIdle) / (double)(total - oldTotal))));
                oldTotal = total;
                oldIdle = idle;
            }

            Performance perf;
            if (K32GetPerformanceInfo(out perf, Marshal.SizeOf(typeof(Performance))))
            {
                UsedCommit = perf.Committed * perf.PageSize;
                Limit = perf.Limit * perf.PageSize;
                NonPaged = perf.NonPaged * perf.PageSize;
                SystemCache = perf.Cache * perf.PageSize;
                Processes = perf.Processes;
            }

            var time = TimeSpan.FromMilliseconds(GetTickCount64());
            Uptime = time.Days > 0 ? time.Days + " 天 " + time.Hours + " 小时" : time.Hours + " 小时 " + time.Minutes + " 分";
            Power power;
            Battery = -1;
            Supply = "未检测到电池";
            if (GetSystemPowerStatus(out power))
            {
                if (power.Percent <= 100 && (power.Flags & 128) == 0) Battery = power.Percent;
                Supply = power.AC == 1 ? "已接通电源" : power.AC == 0 ? "电池供电" : "电源状态未知";
                if (power.Saver == 1) Supply += "，节电中";
            }
            try
            {
                var disk = new DriveInfo(Drive);
                DiskTotal = disk.TotalSize;
                DiskFree = disk.AvailableFreeSpace;
            }
            catch (IOException) { DiskTotal = 0; }
            catch (UnauthorizedAccessException) { DiskTotal = 0; }
            SampleNetwork();
        }

        private static string Rate(double bytes)
        {
            return bytes >= 1048576 ? (bytes / 1048576).ToString("0.00") + " MB/s"
                : (bytes / 1024).ToString("0.0") + " KB/s";
        }

        private void SampleNetwork()
        {
            long now = Stopwatch.GetTimestamp();
            double elapsed = (now - previousTime) / (double)Stopwatch.Frequency;
            long received = 0, sent = 0;
            int count = 0;
            string type = "未连接";
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up ||
                        (nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 &&
                         nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet &&
                         nic.NetworkInterfaceType != NetworkInterfaceType.GigabitEthernet)) continue;
                    if (!nic.GetIPProperties().GatewayAddresses.Any()) continue;
                    var stats = nic.GetIPStatistics();
                    long[] last;
                    if (previous.TryGetValue(nic.Id, out last) && elapsed > 0 && elapsed < 8)
                    {
                        received += Math.Max(0, stats.BytesReceived - last[0]);
                        sent += Math.Max(0, stats.BytesSent - last[1]);
                    }
                    previous[nic.Id] = new[] { stats.BytesReceived, stats.BytesSent };
                    count++;
                    type = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "无线网络" : "有线网络";
                }
            }
            catch (NetworkInformationException) { type = "网卡状态未知"; }
            Network = count > 1 ? count + " 个联网接口" : type;
            Down = previousTime == 0 || elapsed <= 0 || elapsed >= 8 ? "采样中" : Rate(received / elapsed);
            Up = previousTime == 0 || elapsed <= 0 || elapsed >= 8 ? "采样中" : Rate(sent / elapsed);
            previousTime = now;
        }

        internal static string Model
        {
            get { return Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", "")); }
        }
        internal static string Processor
        {
            get { return Convert.ToString(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "")).Trim(); }
        }

        // 仅在进入体检或工具页时读取一次，不访问启动命令参数、序列号或用户资料。
        private static void Query(string ns, string select, Action<ManagementBaseObject> collect)
        {
            try
            {
                using (var search = new ManagementObjectSearcher(ns, select))
                using (var results = search.Get())
                    foreach (ManagementBaseObject record in results)
                        using (record) collect(record);
            }
            catch (ManagementException) { }
            catch (COMException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal string Video = "", Windows = "Windows", Defender = "查看 Windows 安全中心", Boot;
        internal readonly List<string> Startup = new List<string>();

        internal static string BootDuration(string xml)
        {
            var data = XElement.Parse(xml).Descendants().FirstOrDefault(x => x.Name.LocalName == "Data" &&
                (string)x.Attribute("Name") == "BootTime");
            uint ms;
            return data != null && UInt32.TryParse(data.Value, out ms) && ms > 0 ?
                "最近开机记录用时 " + (ms / 1000.0).ToString("0.0") + " 秒" : null;
        }

        private static string LastBoot()
        {
            try
            {
                var query = new EventLogQuery("Microsoft-Windows-Diagnostics-Performance/Operational",
                    PathType.LogName, "*[System[EventID=100]]") { ReverseDirection = true };
                using (var reader = new EventLogReader(query))
                using (var record = reader.ReadEvent())
                    if (record != null) return BootDuration(record.ToXml());
            }
            catch (EventLogException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            return null;
        }

        internal void Inspect()
        {
            Boot = LastBoot();
            Startup.Clear();
            Query(@"root\CIMV2", "SELECT Name FROM Win32_StartupCommand", x => {
                string name = Convert.ToString(x["Name"]);
                if (!String.IsNullOrWhiteSpace(name)) Startup.Add(name);
            });
            Startup.Sort(StringComparer.CurrentCultureIgnoreCase);
            Query(@"root\CIMV2", "SELECT Caption FROM Win32_OperatingSystem", x => Windows = Convert.ToString(x["Caption"]));
            var cards = new List<string>();
            Query(@"root\CIMV2", "SELECT Name FROM Win32_VideoController", x => cards.Add(Convert.ToString(x["Name"])));
            Video = String.Join(" / ", cards);
            Defender = "查看 Windows 安全中心";
            Query(@"root\Microsoft\Windows\Defender", "SELECT RealTimeProtectionEnabled FROM MSFT_MpComputerStatus", x => {
                if (x["RealTimeProtectionEnabled"] is bool)
                    Defender = (bool)x["RealTimeProtectionEnabled"] ? "Defender 实时防护已开" : "Defender 实时防护未开";
            });
        }
    }

    internal sealed class SpaceScan
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct BinInfo { internal int Size; internal long Bytes, Items; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBin(string drive, ref BinInfo info);

        internal long Temp, Dumps, Cache, Bin = -1;
        internal int Skipped;
        internal volatile int Visited;
        internal volatile int Compared;
        internal volatile bool Cancelled;

        internal void Read()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var info = new BinInfo { Size = Marshal.SizeOf(typeof(BinInfo)) };
            if (SHQueryRecycleBin(Diagnostics.Drive, ref info) == 0) Bin = info.Bytes;
            Temp = Sum(Path.Combine(local, "Temp"), name => true, DateTime.UtcNow.AddDays(-7));
            Dumps = Sum(Path.Combine(local, "CrashDumps"), name => name.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase), DateTime.MaxValue);
            Cache = Sum(Path.Combine(local, "D3DSCache"), name => true, DateTime.MaxValue) +
                Sum(Path.Combine(local, @"Microsoft\Windows\Explorer"), name => name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase)
                    && name.EndsWith(".db", StringComparison.OrdinalIgnoreCase), DateTime.MaxValue);
        }

        internal long Sum(string path, Func<string, bool> matches, DateTime before)
        {
            long size = 0;
            Visit(path, file => {
                if (file.LastWriteTimeUtc < before && matches(file.Name)) size += file.Length;
            });
            return size;
        }

        // 不跟随目录联接、符号链接或按需下载的文件。
        private void Visit(string path, Action<FileInfo> visit)
        {
            const FileAttributes skip = FileAttributes.ReparsePoint | FileAttributes.Offline |
                (FileAttributes)0x40000 | (FileAttributes)0x400000;
            var dirs = new Stack<DirectoryInfo>();
            dirs.Push(new DirectoryInfo(path));
            while (dirs.Count != 0 && !Cancelled)
            {
                var dir = dirs.Pop();
                try
                {
                    if (!dir.Exists || (dir.Attributes & skip) != 0) { Skipped++; continue; }
                    foreach (var item in dir.EnumerateFileSystemInfos())
                    {
                        if (Cancelled) break;
                        if ((item.Attributes & skip) != 0) { Skipped++; continue; }
                        var folder = item as DirectoryInfo;
                        if (folder != null) { dirs.Push(folder); continue; }
                        Visited++;
                        visit((FileInfo)item);
                    }
                }
                catch (IOException) { Skipped++; }
                catch (UnauthorizedAccessException) { Skipped++; }
                catch (SecurityException) { Skipped++; }
            }
        }

        internal List<string[]> Duplicates(string path)
        {
            var files = new Dictionary<long, List<string>>();
            Visit(path, f => {
                if (f.Length < 1048576 || (f.Attributes & (FileAttributes.System | FileAttributes.Encrypted)) != 0) return;
                List<string> paths;
                if (!files.TryGetValue(f.Length, out paths)) files[f.Length] = paths = new List<string>();
                paths.Add(f.FullName);
            });
            var matches = new List<string[]>();
            var buffer = new byte[65536];
            foreach (var group in files.Where(p => p.Value.Count > 1).OrderByDescending(p => p.Key))
            {
                var hashes = new Dictionary<string, List<string>>();
                foreach (string file in group.Value)
                {
                    if (Cancelled) return new List<string[]>();
                    try
                    {
                        var info = new FileInfo(file);
                        DateTime time = info.LastWriteTimeUtc;
                        if (info.Length != group.Key || (info.Attributes & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0)
                            { Skipped++; continue; }
                        using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (var hash = SHA256.Create())
                        {
                            int n;
                            while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                if (Cancelled) return new List<string[]>();
                                hash.TransformBlock(buffer, 0, n, null, 0);
                            }
                            info.Refresh();
                            if (!info.Exists || info.LastWriteTimeUtc != time || stream.Position != group.Key) { Skipped++; continue; }
                            hash.TransformFinalBlock(buffer, 0, 0);
                            string key = Convert.ToBase64String(hash.Hash);
                            List<string> paths;
                            if (!hashes.TryGetValue(key, out paths)) hashes[key] = paths = new List<string>();
                            paths.Add(file);
                            Compared++;
                        }
                    }
                    catch (IOException) { Skipped++; }
                    catch (UnauthorizedAccessException) { Skipped++; }
                    catch (SecurityException) { Skipped++; }
                }
                matches.AddRange(hashes.Values.Where(paths => paths.Count > 1).Select(paths => paths.ToArray()));
            }
            return matches;
        }
    }
}

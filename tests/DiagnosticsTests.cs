using System;
using System.IO;
using System.Text;
using System.Threading;

namespace QingYu
{
    internal static class DiagnosticsTests
    {
        private static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static string Reading(string id, string value)
        {
            return "{\"Type\":\"Temperature\",\"SensorId\":\"/" + id + "/0/temperature/0\",\"RawValue\":" + value + "}";
        }

        private static void TestTemperatures()
        {
            string data = "{\"Text\":\"Sensor\",\"Children\":[{\"Children\":[" +
                String.Join(",", Reading("intelcpu", "60"), Reading("intelcpu","72"), Reading("gpu-nvidia","48"),
                    Reading("ssd","83"), Reading("gpu-amd","999"), Reading("amdcpu","\"NaN\""), Reading("intelcpu","null")) + "]}]}";
            var result = Temperatures.Parse(Encoding.UTF8.GetBytes(data));
            Check(result.Contains("CPU 72 °C") && result.Contains("GPU 48 °C") && !result.Contains("83"), "传感器读数不正确");
            foreach (string invalid in new[] { "", "{}", "<html>", "{\"Text\":", new string('[', 2000), "null", "false" })
                Check(!Temperatures.Parse(Encoding.UTF8.GetBytes(invalid)).Contains("°C"), "误报温度");
            Check(!Temperatures.Parse(new byte[1024 * 1024 + 1]).Contains("°C"), "超大数据未被跳过");
        }

        private static void TestSizes()
        {
            string dir = Directory.CreateDirectory(Path.Combine("codex_workspace", Guid.NewGuid().ToString("N"))).FullName;
            string old = Path.Combine(dir, "old.dmp"), fresh = Path.Combine(dir, "fresh.tmp");
            string other = Path.Combine(dir, "other.dat");
            try
            {
                File.WriteAllBytes(old, new byte[37]);
                File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-9));
                File.WriteAllBytes(fresh, new byte[11]);
                var scan = new SpaceScan();
                Check(scan.Sum(dir, name => true, DateTime.UtcNow.AddDays(-7)) == 37, "新文件被误计");
                Check(scan.Sum(dir, name => name.EndsWith(".tmp"), DateTime.MaxValue) == 11, "类型筛选错误");
                scan.Cancelled = true;
                Check(scan.Sum(dir, name => true, DateTime.MaxValue) == 0, "取消失败");
                Check(File.ReadAllBytes(old).Length == 37 && File.ReadAllBytes(fresh).Length == 11, "扫描修改了文件");
                var data = new byte[1048576];
                File.WriteAllBytes(old, data);
                File.WriteAllBytes(other, data);
                data[data.Length - 1] = 1;
                File.WriteAllBytes(fresh, data);
                var copies = new SpaceScan().Duplicates(dir);
                Check(copies.Count == 1 && copies[0].Length == 2 && Array.IndexOf(copies[0], Path.GetFullPath(fresh)) < 0,
                    "重复文件检查未区分同大小不同内容");
                Check(scan.Duplicates(dir).Count == 0, "重复检查未能取消");
            }
            finally
            {
                File.Delete(old);
                File.Delete(fresh);
                File.Delete(other);
                Directory.Delete(dir);
            }
        }

        private static int Main()
        {
            try
            {
                TestTemperatures();
                TestSizes();
                Check(Diagnostics.BootDuration("<Event><Data Name='BootTime'>24591</Data></Event>").StartsWith("最近开机记录用时 24"),
                    "事件耗时转换错误");
                Check(Diagnostics.BootDuration("<Event/>") == null, "没有事件时误报耗时");
                var device = new Diagnostics();
                device.Sample();
                Thread.Sleep(120);
                device.Sample();
                Check(device.Cpu >= 0 && device.Cpu <= 100 && device.Processes > 0, "CPU 或进程读数异常");
                Check(device.UsedCommit > 0 && device.Limit >= device.UsedCommit && device.NonPaged > 0 && device.SystemCache > 0,
                    "内存计数异常");
                Console.WriteLine("设备采样、温度解析、无效数据和空间扫描测试通过。");
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}

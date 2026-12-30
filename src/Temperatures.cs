using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization.Json;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace QingYu
{
    // 兼容用户已开启的 LibreHardwareMonitor 本机接口。只读取一次传感器快照。
    internal static class Temperatures
    {
        internal const string Endpoint = "http://127.0.0.1:8085/data.json";
        private const int MaxBytes = 1024 * 1024;

        internal static async Task<string> Read()
        {
            try
            {
                using (var client = new HttpClient(new HttpClientHandler {
                    AllowAutoRedirect = false, UseCookies = false, UseProxy = false, UseDefaultCredentials = false
                }) { Timeout = TimeSpan.FromSeconds(2), MaxResponseContentBufferSize = MaxBytes })
                using (var result = await client.GetAsync(Endpoint).ConfigureAwait(false))
                {
                    var type = result.Content.Headers.ContentType;
                    if (result.StatusCode == HttpStatusCode.OK && type != null &&
                        String.Equals(type.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                        return Parse(await result.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
                }
            }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) { }
            return "未连接到本机 LibreHardwareMonitor，无法读取温度。";
        }

        internal static string Parse(byte[] data)
        {
            const string unknown = "没有识别到有效的 CPU 或 GPU 温度。";
            if (data.Length == 0 || data.Length > MaxBytes) return unknown;
            var readings = new Dictionary<string, double>();
            try
            {
                var limits = new XmlDictionaryReaderQuotas { MaxDepth = 32, MaxStringContentLength = 4096 };
                using (var reader = JsonReaderWriterFactory.CreateJsonReader(data, limits))
                {
                    var root = XElement.Load(reader);
                    if ((string)root.Element("Text") != "Sensor") return unknown;
                    foreach (var item in root.Descendants("item"))
                    {
                        if ((string)item.Element("Type") != "Temperature") continue;
                        var id = (string)item.Element("SensorId") ?? "";
                        string hardware = id.StartsWith("/gpu-", StringComparison.Ordinal) ? "GPU" :
                            id.StartsWith("/intelcpu/", StringComparison.Ordinal) || id.StartsWith("/amdcpu/", StringComparison.Ordinal) ||
                            id.StartsWith("/genericcpu/", StringComparison.Ordinal) ? "CPU" : null;
                        double value;
                        if (hardware == null || !Double.TryParse((string)item.Element("RawValue"), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out value) || !(value > 0 && value <= 150)) continue;
                        double previous;
                        readings.TryGetValue(hardware, out previous);
                        readings[hardware] = Math.Max(value, previous);
                    }
                }
            }
            catch (XmlException) { return unknown; }
            if (readings.Count == 0) return unknown;
            return "当前最高测点    " + String.Join("    ", readings.OrderBy(p => p.Key)
                .Select(p => p.Key + " " + p.Value.ToString("0.#") + " °C"));
        }
    }
}

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace QingYu
{
    internal sealed class Tile : INotifyPropertyChanged
    {
        public string Title { get; private set; }
        public string Glyph { get; private set; }
        public string Target { get; private set; }
        public string Action { get; private set; }
        public string Value { get; private set; }
        public string Note { get; private set; }
        public event PropertyChangedEventHandler PropertyChanged;

        internal Tile(string glyph, string title, string target, string action)
        {
            Glyph = glyph;
            Title = title;
            Target = target;
            Note = Action = action;
            Value = "读取中";
        }

        internal void Set(string value, string note)
        {
            if (value == Value && note == Note) return;
            Value = value;
            Note = note;
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(""));
        }
    }

    internal sealed partial class App
    {
        private readonly Tile[] status = {
            new Tile("\uE950", "物理内存", "MemoryTab", "查看应用占用"),
            new Tile("\uE9D9", "CPU 使用率", "resmon.exe", "资源监视器"),
            new Tile("\uE839", "连续运行", "ToolsTab", "检查启动项"),
            new Tile("\uE968", "系统盘可用空间", "ToolsTab", "扫描磁盘占用"),
            new Tile("\uE701", "网络速率", "ms-settings:network-status", "网络设置"),
            new Tile("\uE945", "电池和电源", "ms-settings:powersleep", "电源设置")
        };

        private readonly Tile[] tools = {
            new Tile("\uEA18", "安全中心", "ms-settings:windowsdefender", "查看 Windows 安全中心"),
            new Tile("\uE895", "驱动更新", "ms-settings:windowsupdate-optionalupdates", "检查可选更新"),
            new Tile("\uE9D9", "任务管理器", "taskmgr.exe", "查看进程与性能"),
            new Tile("\uE950", "硬件详情", "msinfo32.exe", "打开系统信息"),
            new Tile("\uE7F4", "通知管理", "ms-settings:notifications", "减少通知打扰"),
            new Tile("\uE71D", "应用管理", "ms-settings:appsfeatures", "卸载或管理应用"),
            new Tile("\uE7FC", "游戏模式", "ms-settings:gaming-gamemode", "配置 Windows 游戏模式"),
            new Tile("\uE7F8", "图形设置", "ms-settings:display-advancedgraphics", "选择应用使用的 GPU"),
            new Tile("\uE774", "网络测速", "https://speed.cloudflare.com/", "Cloudflare 测速"),
            new Tile("\uE9D2", "网络用量", "ms-settings:network-advancedsettings", "选择数据使用量"),
            new Tile("\uE81C", "可靠性历史", "perfmon.exe", "分析崩溃与故障"),
            new Tile("\uE90F", "故障排查", "ms-settings:troubleshoot", "查看系统修复选项")
        };

        private readonly Diagnostics device = new Diagnostics();
        private SpaceScan spaceScan, copyScan;
        private bool inspecting, inspected, sampling, tabsEnabled, linked, registered;
        private CheckBox linkToggle;
        private string panel = "MemoryPage";

        private void InitPanels()
        {
            Find<ItemsControl>("StatusTiles").ItemsSource = status;
            Find<ItemsControl>("Tools").ItemsSource = tools;
            foreach (var radio in Find<StackPanel>("NavBar").Children.OfType<RadioButton>())
                radio.Checked += delegate { Navigate((string)radio.Tag); };
            Find<Grid>("DevicePage").AddHandler(Button.ClickEvent, new RoutedEventHandler(OpenTool));
            Find<Grid>("ToolsPage").AddHandler(Button.ClickEvent, new RoutedEventHandler(OpenTool));
            Find<Button>("Inspect").Click += delegate { Inspect(); };
            var sensors = Find<Button>("ReadSensors");
            sensors.Click += async delegate {
                var label = Text("SensorReading");
                sensors.IsEnabled = false;
                label.Visibility = Visibility.Visible;
                label.Text = "正在读取本机 LibreHardwareMonitor…";
                try
                {
                    string snapshot = await Temperatures.Read();
                    label.Text = DateTime.Now.ToString("HH:mm:ss") + "    " + snapshot;
                    label.ToolTip = label.Text + Environment.NewLine + Temperatures.Endpoint;
                }
                finally { sensors.IsEnabled = true; }
            };
            Find<Button>("Scan").Click += delegate { ScanSpace(); };
            Find<Button>("ShowCopies").Click += delegate { ShowDuplicates(true); };
            Find<Button>("HideCopies").Click += delegate { ShowDuplicates(false); };
            Find<Button>("CheckCopies").Click += delegate { ScanDuplicates(); };
            Find<ListBox>("CopyList").AddHandler(Button.ClickEvent, new RoutedEventHandler(LocateCopy));
            window.Closed += delegate {
                if (spaceScan != null) spaceScan.Cancelled = true;
                if (copyScan != null) copyScan.Cancelled = true;
            };

            linkToggle = Find<CheckBox>("LinkToggle");
            Text("ExtensionDir").Text = ChromeLink.Extension;
            Text("ExtensionDir").ToolTip = ChromeLink.Extension;
            Find<Button>("ChromeOption").Click += delegate { Find<RadioButton>("ChromeTab").IsChecked = true; };
            Find<Button>("Prepare").Click += delegate {
                Configure(() => {
                    if (!linked) { ChromeLink.Prepare(); return; }
                    ChromeLink.ExtractExtension(ChromeLink.Extension);
                    MessageBox.Show(window, "请在 chrome://extensions 中重新加载内存助手扩展。无需重启浏览器。",
                        "扩展文件已更新", MessageBoxButton.OK, MessageBoxImage.Information);
                });
            };
            Find<Button>("OpenExtension").Click += delegate {
                Configure(() => Process.Start(new ProcessStartInfo(ChromeLink.Extension) { UseShellExecute = true }));
            };
            Find<Button>("CopyExtension").Click += delegate {
                Configure(() => Clipboard.SetText(ChromeLink.Extension));
            };
            Find<Button>("Disconnect").Click += delegate {
                if (MessageBox.Show(window, "取消当前用户的本机连接注册并关闭联动。要移除扩展，请同时在 Chrome 扩展程序页移除内存助手。",
                    "取消注册", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK)
                    Configure(ChromeLink.Unregister);
            };
            RoutedEventHandler toggle = delegate {
                bool enabled = linkToggle.IsChecked == true;
                if (enabled != tabsEnabled) Configure(() => ChromeLink.Enabled = enabled);
            };
            linkToggle.Checked += toggle;
            linkToggle.Unchecked += toggle;
            Find<Button>("OnlyTabs").Click += delegate {
                Find<RadioButton>("MemoryTab").IsChecked = true;
                Run(new System.Collections.Generic.List<AppGroup>(), true);
            };
            UpdateLink();
        }

        private void Navigate(string page)
        {
            Find<Grid>(panel).Visibility = Visibility.Collapsed;
            panel = page;
            Find<Grid>(page).Visibility = Visibility.Visible;
            if (page == "DevicePage" || page == "ToolsPage")
            {
                if (!inspected) Inspect();
                if (page == "DevicePage") Sample();
            }
            if (page == "ChromePage" || page == "MemoryPage") UpdateLink();
            if (page == "MemoryPage") { DrawTrend(); Refresh(); }
        }

        private void Configure(Action change)
        {
            try { change(); }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException ||
                    ex is Win32Exception || ex is COMException)) throw;
                MessageBox.Show(window, ex.Message, "未能完成设置", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            UpdateLink();
        }

        private void UpdateLink()
        {
            if (busy) return;
            registered = ChromeLink.Registered;
            linked = registered && ChromeLink.Connected;
            tabsEnabled = registered && ChromeLink.Enabled;
            linkToggle.IsChecked = tabsEnabled;
            linkToggle.IsEnabled = linked || tabsEnabled;
            Find<Button>("OnlyTabs").IsEnabled = linked;
            Find<Button>("CopyExtension").IsEnabled = registered;
            Find<Button>("OpenExtension").IsEnabled = Directory.Exists(ChromeLink.Extension);
            Find<Button>("Disconnect").IsEnabled = registered;
            Find<Button>("Prepare").Content = linked ? "更新扩展文件" : registered ? "重新准备" : "准备连接";
            Text("LinkStatus").Text = linked ? (tabsEnabled ? "已连接，点击一键加速即可联动。" : "已连接，联动尚未开启。") :
                registered ? "等待扩展连接。请加载扩展或点击扩展图标重连。" : "未连接。请先按右侧步骤加载扩展。";
            Find<Button>("ChromeOption").Content = linked ? (tabsEnabled ? "Chrome 休眠已开" : "Chrome 休眠已关") :
                registered ? "扩展未连接" : "设置 Chrome 休眠";
            UpdateSelection();
        }

        private void OpenTool(object sender, RoutedEventArgs e)
        {
            var button = e.OriginalSource as Button;
            string target = button == null ? null : button.Tag as string;
            if (String.IsNullOrEmpty(target)) return;
            if (target == "MemoryTab" || target == "ToolsTab")
            {
                Find<RadioButton>(target).IsChecked = true;
                return;
            }
            if (target == "https://speed.cloudflare.com/" &&
                MessageBox.Show(window, "测速将打开 Cloudflare 网页，向该服务提供 IP 地址并消耗网络流量。要继续吗？",
                    "网页测速", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            string args = target == "perfmon.exe" ? "/rel" : target == "cleanmgr.exe" ? "/d " + Diagnostics.Drive.Substring(0, 1) : "";
            if (target.EndsWith(".exe", StringComparison.Ordinal)) target = Path.Combine(Environment.SystemDirectory, target);
            try { using (Process.Start(new ProcessStartInfo(target, args) { UseShellExecute = true })) { } }
            catch (Win32Exception ex) { MessageBox.Show(window, ex.Message, "无法打开系统工具"); }
        }

        private async void Inspect()
        {
            if (inspecting) return;
            inspecting = true;
            Find<Button>("Inspect").IsEnabled = false;
            Text("Model").Text = Diagnostics.Model;
            Text("SystemLine").Text = Diagnostics.Processor;
            Text("StartupHint").Text = "正在读取启动记录…";
            try
            {
                await Task.Run(() => device.Inspect());
                inspected = true;
                Text("SystemLine").Text = Diagnostics.Processor + "    " + device.Windows;
                Text("GpuLine").Text = device.Video;
                Text("GpuLine").ToolTip = device.Video;
                Text("BootTime").Text = device.Boot ?? "暂无开机耗时记录";
                Find<ItemsControl>("Startups").ItemsSource = device.Startup.ToArray();
                Text("StartupHint").Text = device.Startup.Count > 0 ?
                    "读取到 " + device.Startup.Count + " 条注册记录，启用状态以 Windows 为准。" : "没有可读取的记录，可在 Windows 中查看。";
                tools[0].Set("", device.Defender);
            }
            finally
            {
                inspecting = false;
                Find<Button>("Inspect").IsEnabled = true;
            }
        }

        private async void Sample()
        {
            if (sampling) return;
            sampling = true;
            try
            {
                await Task.Run(() => device.Sample());
                var mem = Memory.Read();
                status[0].Set(mem.Percent.ToString("0") + "%", "可用 " + Format(mem.Available) + "    共 " + Format(mem.Total));
                status[1].Set(device.Cpu.HasValue ? device.Cpu.Value.ToString("0") + "%" : "采样中",
                    Environment.ProcessorCount + " 个逻辑处理器    " + device.Processes + " 个进程");
                status[2].Set(device.Uptime, device.Startup.Count > 0 ? "检测到 " + device.Startup.Count + " 条启动记录" : "自上次系统启动以来");
                status[3].Set(device.DiskTotal > 0 ? Format(device.DiskFree) : "读取失败",
                    Diagnostics.Drive.Substring(0, 2) + "    共 " + Format(device.DiskTotal));
                status[4].Set("↓ " + device.Down, "↑ " + device.Up + "    " + device.Network);
                status[5].Set(device.Battery >= 0 ? device.Battery + "%" : "无电池读数", device.Supply);
                string advice = mem.Percent >= 90 ? "内存紧张。先保存工作，优先处理闲置标签页和高占用应用。" :
                    device.Limit > 0 && device.UsedCommit > device.Limit * 0.9 ? "系统提交量接近上限，建议保存工作并退出闲置应用。" :
                    device.DiskTotal > 0 && device.DiskFree < device.DiskTotal * 0.1 ? "系统盘剩余不足一成，可前往优化工具查看清理建议。" :
                    device.Cpu > 85 ? "CPU 使用率偏高，建议打开资源监视器查看进程。" :
                    "目前没有检测到明显的内存、CPU 或系统盘压力。";
                Text("Advice").Text = advice;
                Text("MemoryDetails").Text = device.Limit > 0 ?
                    "系统提交量 " + Format(device.UsedCommit) + " / " + Format(device.Limit) +
                    "      系统缓存 " + Format(device.SystemCache) + "      非分页池 " + Format(device.NonPaged) : "";
            }
            catch (Win32Exception) { Text("Advice").Text = "部分数据无法读取，请稍后再试。"; }
            finally { sampling = false; }
        }

        private void ShowDuplicates(bool show)
        {
            if (!show && copyScan != null) copyScan.Cancelled = true;
            Find<Border>("Copies").Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Find<Border>("SystemTools").Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        }

        private void LocateCopy(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            var button = e.OriginalSource as Button;
            string file = button == null ? null : button.CommandParameter as string;
            if (!File.Exists(file)) { Text("CopyStatus").Text = "文件已移动或无法访问。"; return; }
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            try { using (Process.Start(explorer, "/select,\"" + file + "\"")) { } }
            catch (Win32Exception ex) { MessageBox.Show(window, ex.Message, "无法定位文件"); }
        }

        private async void ScanDuplicates()
        {
            if (copyScan != null) { copyScan.Cancelled = true; return; }
            string path;
            using (var picker = new System.Windows.Forms.FolderBrowserDialog {
                Description = "选择本地文件夹，检查至少 1 MB 的重复文件", ShowNewFolderButton = false })
            {
                if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                path = picker.SelectedPath;
            }
            var label = Text("CopyStatus");
            var check = Find<Button>("CheckCopies");
            var list = Find<ListBox>("CopyList");
            list.ItemsSource = null;
            Text("CopyFolder").Text = path;
            Text("CopyFolder").ToolTip = path;
            if (String.IsNullOrEmpty(path) || path.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network)
            {
                label.Text = "请选择本地文件夹，网络目录不会参与扫描。";
                return;
            }
            check.Content = "取消检查";
            label.Text = "正在核对大小和内容…";
            var current = copyScan = new SpaceScan();
            try
            {
                var groups = await Task.Run(() => current.Duplicates(path));
                if (current.Cancelled) { label.Text = "已取消检查，没有删除文件。"; return; }
                list.ItemsSource = groups.SelectMany((files, i) => files.Select(file => new {
                    Name = "第 " + (i + 1) + " 组    " + Path.GetFileName(file), Path = file
                })).ToList();
                label.Text = "比对了 " + current.Compared + " 个文件，找到 " + groups.Count + " 组相同内容" +
                    (current.Skipped > 0 ? "，跳过 " + current.Skipped + " 处。" : "。");
            }
            finally { check.Content = "选择文件夹"; copyScan = null; }
        }

        private async void ScanSpace()
        {
            var scan = Find<Button>("Scan");
            if (spaceScan != null) { spaceScan.Cancelled = true; return; }
            var current = spaceScan = new SpaceScan();
            scan.Content = "取消扫描";
            Text("ScanHint").Text = "正在统计占用，不会删除文件。";
            foreach (string field in new[] { "Temp", "Cache", "Dumps", "Bin" }) Text(field).Text = "扫描中";
            try
            {
                await Task.Run(() => current.Read());
                if (current.Cancelled)
                {
                    foreach (string field in new[] { "Temp", "Cache", "Dumps", "Bin" }) Text(field).Text = "待扫描";
                    Text("ScanHint").Text = "已取消扫描，没有删除文件。";
                    return;
                }
                Text("Temp").Text = Format(current.Temp);
                Text("Cache").Text = Format(current.Cache);
                Text("Dumps").Text = Format(current.Dumps);
                Text("Bin").Text = current.Bin < 0 ? "读取失败" : Format(current.Bin);
                Text("ScanHint").Text = "已统计 " + current.Visited.ToString("N0") + " 个文件" +
                    (current.Skipped > 0 ? "，跳过 " + current.Skipped + " 处" : "，未删除文件");
            }
            finally { scan.Content = "重新扫描"; spaceScan = null; }
        }
    }
}

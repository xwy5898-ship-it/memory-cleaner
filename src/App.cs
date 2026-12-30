using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shape = System.Windows.Shapes.Path;

[assembly: AssemblyTitle("内存助手")]
[assembly: AssemblyDescription("查看应用内存占用，按需整理后台应用工作集")]

namespace QingYu
{
    internal sealed class Row : INotifyPropertyChanged
    {
        internal AppGroup Group;
        public string Name { get { return Group.Name; } }
        public string Path { get { return Group.Path; } }
        public int Count { get { return Group.Count; } }
        public string Size { get { return App.Format(Group.Bytes); } }
        public bool CanTrim { get { return Group.Targets.Count > 0; } }
        public bool IsChrome { get { return Group.Chrome; } }
        private bool selected;
        internal Action<Row> Changed;
        public bool Selected
        {
            get { return selected; }
            set
            {
                if (selected == value) return;
                selected = value;
                if (Changed != null) Changed(this);
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;

        internal void Update(AppGroup group, bool selected)
        {
            Group = group;
            this.selected = selected;
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(""));
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string path, int index, out IntPtr large, IntPtr small, int count);
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);

        private ImageSource icon;
        public ImageSource Icon
        {
            get
            {
                if (icon != null) return icon;
                IntPtr handle;
                if (!Path.StartsWith(@"\\") && ExtractIconEx(Path, 0, out handle, IntPtr.Zero, 1) == 1 && handle != IntPtr.Zero)
                {
                    try { icon = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); }
                    finally { DestroyIcon(handle); }
                }
                if (icon == null)
                    icon = Imaging.CreateBitmapSourceFromHIcon(System.Drawing.SystemIcons.Application.Handle,
                        Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                return icon;
            }
        }
    }

    internal sealed partial class App
    {
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        private readonly Window window;
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly ObservableCollection<Row> rows = new ObservableCollection<Row>();
        private readonly List<Tuple<DateTime, double>> history = new List<Tuple<DateTime, double>>();
        private readonly HashSet<string> excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> manual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly ListBox list;
        private readonly CheckBox all, filter, remember;
        private readonly string excludedFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QingYuMemory", "ExcludedApps.txt");
        private readonly Button boost, refresh;
        private List<AppGroup> snapshot = new List<AppGroup>();
        private bool scanning, busy, syncing;
        private volatile bool stopped;
        private DateTime lastScan;
        private IntPtr handle, actionHandle;

        [STAThread]
        private static void Main()
        {
            // 静态仪表盘不需要 GPU 合成，避免为窗口分配额外的显卡驱动缓冲区。
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            bool first;
            using (var show = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset,
                @"Local\QingYu.Show." + ChromeProtocol.Pipe, out first))
            {
                if (!first) { show.Set(); return; }
                var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                var app = new App();
                app.InitDesktop();
                var listener = System.Threading.ThreadPool.RegisterWaitForSingleObject(show, delegate {
                    app.window.Dispatcher.BeginInvoke(new Action(app.Restore));
                }, null, -1, false);
                try { application.Run(app.window); }
                finally { listener.Unregister(null); }
            }
        }

        private T Find<T>(string name) where T : class { return (T)window.FindName(name); }
        private TextBlock Text(string name) { return Find<TextBlock>(name); }

        internal App()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                window = (Window)XamlReader.Load(stream);
            window.Height = Math.Min(window.Height, SystemParameters.WorkArea.Height);
            window.Width = Math.Min(window.Width, SystemParameters.WorkArea.Width);
            list = Find<ListBox>("Apps");
            list.ItemsSource = rows;
            all = Find<CheckBox>("All");
            filter = Find<CheckBox>("Filter");
            remember = Find<CheckBox>("Remember");
            if (File.Exists(excludedFile))
            {
                try
                {
                    excluded.UnionWith(File.ReadLines(excludedFile).Where(name =>
                        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        Memory.Defaults.ContainsKey(name.Substring(0, name.Length - 4))));
                    remember.IsChecked = true;
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
                    excluded.UnionWith(Memory.Defaults.Keys.Select(name => name + ".exe"));
                    Notice("无法读取排除记录，已取消默认勾选", "请检查本地文件权限。", false);
                }
            }
            remember.Checked += delegate { SaveSelection(); };
            remember.Unchecked += delegate { SaveSelection(); };
            boost = Find<Button>("Boost");
            refresh = Find<Button>("Refresh");
            Text("Metric").ToolTip = Memory.PrivateOnly
                ? "按程序名合计可读取进程的专用工作集。系统内存还包括共享页、内核等占用。"
                : "此系统按工作集统计，含共享内存，合计时可能重复。";
            if (!Memory.PrivateOnly) Text("Metric").Text = "工作集 ↓";

            Find<Button>("Minimize").Click += delegate { window.WindowState = WindowState.Minimized; };
            Find<Button>("Maximize").Click += delegate {
                window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            };
            Find<Button>("Exit").Click += delegate { window.Close(); };
            window.StateChanged += delegate {
                bool zoom = window.WindowState == WindowState.Maximized;
                Find<Button>("Maximize").Content = zoom ? "\uE923" : "\uE922";
                Find<Button>("Maximize").ToolTip = zoom ? "还原" : "最大化";
                Find<Grid>("Root").Margin = new Thickness(zoom ? SystemParameters.WindowResizeBorderThickness.Left + 4 : 0);
                if (window.WindowState != WindowState.Minimized) Tick();
            };
            window.Deactivated += delegate { stopped = true; };
            window.Closed += delegate { stopped = true; timer.Stop(); };
            window.Loaded += delegate {
                handle = new WindowInteropHelper(window).Handle;
                Tick();
                timer.Start();
            };
            timer.Tick += delegate { Tick(); };
            Find<Grid>("Trend").SizeChanged += delegate { DrawTrend(); };
            filter.Checked += OnFilter;
            filter.Unchecked += OnFilter;
            refresh.Click += delegate { Refresh(); };
            all.Checked += OnAll;
            all.Unchecked += OnAll;
            list.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnRowClick));
            boost.Click += delegate { Run(SelectedGroups(), tabsEnabled); };
            InitPanels();
        }

        private List<AppGroup> SelectedGroups()
        {
            return rows.Where(r => r.Selected && r.CanTrim).Select(r => r.Group).ToList();
        }

        internal static string Format(long bytes)
        {
            return bytes >= 1073741824 ? (bytes / 1073741824.0).ToString("0.00") + " GB"
                                       : (bytes / 1048576.0).ToString("0.0") + " MB";
        }

        private void Tick()
        {
            try
            {
                var status = Memory.Read();
                UpdateDesktop(status);
                if (!window.IsVisible || window.WindowState == WindowState.Minimized) return;
                double pct = status.Percent;
                Text("Percent").Text = pct.ToString("0");
                Text("Capacity").Text = "共 " + (status.Total / 1073741824.0).ToString("0.0") + " GB";
                Text("Free").Text = Format(status.Available);
                Text("Used").Text = Format(status.Total - status.Available);
                bool high = pct >= 90, warm = pct >= 80;
                Text("Pressure").Text = high ? "内存紧张" : warm ? "占用偏高" : "内存充足";
                Text("Pressure").Foreground = new SolidColorBrush(high ? Color.FromRgb(207, 68, 39) :
                    warm ? Color.FromRgb(173, 103, 12) : Color.FromRgb(12, 133, 103));
                Find<Border>("Badge").Background = new SolidColorBrush(high ? Color.FromRgb(255, 237, 230) :
                    warm ? Color.FromRgb(255, 246, 220) : Color.FromRgb(228, 249, 241));
                double angle = Math.Min(pct, 99.99) * Math.PI / 50;
                var arc = new ArcSegment(new Point(101 + 92 * Math.Sin(angle), 101 - 92 * Math.Cos(angle)),
                    new Size(92, 92), 0, pct > 50, SweepDirection.Clockwise, true);
                var circle = new PathFigure(new Point(101, 9), new[] { arc }, false);
                Find<Shape>("Gauge").Data = new PathGeometry(new[] { circle });
                DateTime now = DateTime.UtcNow;
                history.Add(Tuple.Create(now, pct));
                history.RemoveAll(p => (now - p.Item1).TotalSeconds > 60);
                if (panel == "MemoryPage")
                {
                    DrawTrend();
                    if ((now - lastScan).TotalSeconds >= 5) { UpdateLink(); Refresh(); }
                }
                if (panel == "ChromePage") UpdateLink();
                if (panel == "DevicePage") Sample();
                if (spaceScan != null) Text("ScanHint").Text = "正在统计，已检查 " + spaceScan.Visited.ToString("N0") + " 个文件";
                if (copyScan != null) Text("CopyStatus").Text = "已查看 " + copyScan.Visited.ToString("N0") +
                    " 个文件，已比对 " + copyScan.Compared + " 个同大小文件。";
            }
            catch (Win32Exception) { Notice("暂时无法读取系统内存，请稍后重试。", "", false); }
        }

        private void DrawTrend()
        {
            var chart = Find<Grid>("Trend");
            double w = chart.ActualWidth, h = chart.ActualHeight;
            if (history.Count == 0 || h < 10 || w < 10) return;
            DateTime now = history.Last().Item1;
            double max = Math.Min(100, Math.Ceiling(history.Max(p => p.Item2)) + 1);
            double min = Math.Max(0, Math.Min(max - 5, Math.Floor(history.Min(p => p.Item2)) - 1));
            double span = Math.Max(1, (now - history[0].Item1).TotalSeconds);
            Text("Duration").Text = history.Count == 1 ? "采样中" : "近 " + Math.Ceiling(span) + " 秒";
            Text("TopLabel").Text = max + "%";
            Text("BottomLabel").Text = min + "%";
            var points = history.Select(p => new Point(w * (1 - (now - p.Item1).TotalSeconds / span),
                3 + (h - 6) * (max - p.Item2) / (max - min))).ToList();
            var line = new PathFigure { StartPoint = points[0] };
            line.Segments.Add(new PolyLineSegment(points.Skip(1), true));
            Find<Shape>("Line").Data = new PathGeometry(new[] { line });
            var area = line.Clone();
            area.Segments.Add(new LineSegment(new Point(w, h), true));
            area.Segments.Add(new LineSegment(new Point(points[0].X, h), true));
            area.IsClosed = true;
            Find<Shape>("Area").Data = new PathGeometry(new[] { area });
            var dot = Find<FrameworkElement>("Dot");
            Canvas.SetLeft(dot, w - 4);
            Canvas.SetTop(dot, points.Last().Y - 4);
            chart.ToolTip = String.Format("最低 {0:0.0}%   最高 {1:0.0}%", history.Min(p => p.Item2), history.Max(p => p.Item2));
        }

        private async void Refresh()
        {
            if (scanning || busy) return;
            scanning = true;
            refresh.IsEnabled = false;
            try
            {
                var result = await Task.Run(() => Memory.Scan());
                if (busy) return;
                snapshot = result;
                lastScan = DateTime.UtcNow;
                ShowRows();
            }
            catch (Win32Exception) { Notice("暂时无法刷新应用列表。", "请稍后点击刷新按钮重试。", false); }
            finally { scanning = false; refresh.IsEnabled = !busy; }
        }

        private void ShowRows()
        {
            int i = 0;
            foreach (AppGroup group in snapshot)
            {
                if (filter.IsChecked == true && group.Targets.Count == 0) continue;
                var row = rows.FirstOrDefault(r => String.Equals(r.Path, group.Path, StringComparison.OrdinalIgnoreCase));
                string name = Path.GetFileName(group.Path);
                bool selected = group.Targets.Count > 0 && (Memory.Defaults.ContainsKey(Path.GetFileNameWithoutExtension(name))
                    ? !excluded.Contains(name) : manual.Contains(name));
                if (row == null)
                    rows.Insert(i, new Row { Group = group, Selected = selected, Changed = OnChoice });
                else
                {
                    row.Update(group, selected);
                    if (rows[i] != row) rows.Move(rows.IndexOf(row), i);
                }
                ++i;
            }
            while (rows.Count > i) rows.RemoveAt(i);
            Text("AppCount").Text = i + " 项";
            Text("Empty").Text = filter.IsChecked == true ? "当前没有可整理的应用" : "没有可读取的应用";
            Text("Empty").Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateSelection();
        }

        private void OnRowClick(object sender, RoutedEventArgs e)
        {
            var source = e.OriginalSource as FrameworkElement;
            var row = source == null ? null : source.DataContext as Row;
            if (row == null || busy || !(source is Button)) return;
            if (row.CanTrim) Run(new List<AppGroup> { row.Group }, false);
        }

        private void OnFilter(object sender, RoutedEventArgs e)
        {
            ShowRows();
            if (rows.Count > 0) list.ScrollIntoView(rows[0]);
        }

        private void OnAll(object sender, RoutedEventArgs e)
        {
            if (syncing) return;
            foreach (var row in rows.Where(r => r.CanTrim))
            {
                row.Update(row.Group, all.IsChecked == true);
                Remember(row);
            }
            if (remember.IsChecked == true) SaveSelection();
            UpdateSelection();
        }

        private void OnChoice(Row row)
        {
            Remember(row);
            if (remember.IsChecked == true) SaveSelection();
            UpdateSelection();
        }

        private void Remember(Row row)
        {
            string name = Path.GetFileName(row.Path);
            if (!Memory.Defaults.ContainsKey(Path.GetFileNameWithoutExtension(name)))
            {
                if (row.Selected) manual.Add(name);
                else manual.Remove(name);
            }
            else if (row.Selected) excluded.Remove(name);
            else excluded.Add(name);
        }

        private void SaveSelection()
        {
            try
            {
                if (remember.IsChecked == true)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(excludedFile));
                    File.WriteAllLines(excludedFile, excluded);
                }
                else if (File.Exists(excludedFile)) File.Delete(excludedFile);
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
                Notice("未能更新排除记录", "本次选择仍然有效，请检查本地文件权限。", false);
            }
        }

        private void UpdateSelection()
        {
            int count = rows.Count(r => r.CanTrim), chosen = rows.Count(r => r.CanTrim && r.Selected);
            all.IsEnabled = !busy && count > 0;
            syncing = true;
            all.IsChecked = chosen == 0 ? false : chosen == count ? true : (bool?)null;
            syncing = false;
            boost.IsEnabled = !busy && (chosen > 0 || (linked && tabsEnabled));
            Text("Scope").Text = chosen > 0 ? "已选 " + chosen + " 个应用" :
                (linked && tabsEnabled ? "仅休眠标签" : count > 0 ? "未选应用" : "无可整理应用");
        }

        private void Notice(string title, string detail, bool success)
        {
            Text("NoticeIcon").Text = success ? "\uE73E" : "\uE946";
            Text("Notice").Text = title;
            Text("Notice").FontWeight = FontWeights.SemiBold;
            Text("Detail").Text = detail;
            Text("Detail").Visibility = detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            Text("Notice").ToolTip = title;
            Text("Detail").ToolTip = detail;
        }

        private bool StillActive()
        {
            if (GetForegroundWindow() != actionHandle) stopped = true;
            return !stopped;
        }

        private async void Run(List<AppGroup> groups, bool includeTabs, bool fromBall = false)
        {
            if (busy || (!fromBall && groups.Count == 0 && !includeTabs)) return;
            actionHandle = fromBall ? new WindowInteropHelper(ball).Handle : handle;
            busy = true;
            stopped = false;
            Find<StackPanel>("NavBar").IsEnabled = Find<Button>("ChromeOption").IsEnabled = false;
            list.IsEnabled = filter.IsEnabled = remember.IsEnabled = refresh.IsEnabled = false;
            Text("BoostText").Text = "正在整理…";
            UpdateSelection();
            Notice(includeTabs ? "正在检查闲置标签" : "正在整理后台应用", "请保留当前窗口，切换窗口会停止后续整理。", false);
            try
            {
                if (fromBall)
                {
                    ShowBallResult("正在整理…");
                    // 主窗口收起时不轮询进程。单击时再扫描，沿用列表中的选择。
                    snapshot = await Task.Run(() => Memory.Scan());
                    if (!StillActive()) { Notice("窗口已切换，已停止整理", "", false); return; }
                    ShowRows();
                    groups = SelectedGroups();
                    if (groups.Count == 0 && !includeTabs)
                    {
                        Notice("请先在主窗口勾选应用", "", false);
                        return;
                    }
                }
                long before = Memory.Read().Available;
                int worked = 0, skipped = 0;
                long? totalReduction = 0;
                string tabs = "";
                await Task.Run(() => {
                    if (includeTabs && StillActive()) tabs = ChromeLink.SleepIdle();
                    foreach (var group in groups)
                    {
                        bool done = false;
                        foreach (var target in group.Targets)
                        {
                            long? reduction;
                            if (!stopped && Memory.Trim(target, StillActive, out reduction))
                            {
                                done = true;
                                totalReduction += reduction;
                            }
                            else skipped++;
                        }
                        if (done) worked++;
                    }
                });
                if (worked == 0 && tabs.Length == 0)
                {
                    Notice("本次没有整理应用", stopped ? "窗口已切换，整理已停止。" : "应用可能已退出或权限不足，请刷新列表后重试。", false);
                    return;
                }
                Text("BoostText").Text = "正在复测…";
                await Task.Delay(1500);
                long after = Memory.Read().Available;
                string title = worked == 0 ? "" : "已整理 " + worked + " 个应用";
                if (worked > 0 && totalReduction.HasValue)
                {
                    long diff = totalReduction.Value;
                    title += Math.Abs(diff) < 0.05 * 1048576 ? "，占用无明显变化"
                        : "，即时" + (diff > 0 ? "减少 " : "增加 ") + Format(Math.Abs(diff));
                }
                if (tabs.Length > 0) title += (title.Length > 0 ? "    " : "") + tabs;
                string detail = "系统可用内存（含波动）  整理前 " + Format(before) + "    整理后 " + Format(after);
                if (skipped > 0) detail += "    跳过 " + skipped + " 个进程";
                Notice(title, detail, worked > 0 || tabs.StartsWith("Chrome 休眠", StringComparison.Ordinal));
            }
            catch (Win32Exception) { Notice("无法读取本次整理前后的内存变化。", "请稍后刷新查看。", false); }
            finally
            {
                busy = false;
                if (fromBall) ShowBallResult(Text("Notice").Text);
                Find<StackPanel>("NavBar").IsEnabled = Find<Button>("ChromeOption").IsEnabled = true;
                Text("BoostText").Text = "一键加速";
                list.IsEnabled = filter.IsEnabled = remember.IsEnabled = refresh.IsEnabled = true;
                UpdateLink();
                if (window.IsVisible && window.WindowState != WindowState.Minimized) Refresh();
            }
        }
    }
}

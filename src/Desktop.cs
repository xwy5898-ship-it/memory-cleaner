using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace QingYu
{
    internal sealed partial class App
    {
        private Window ball;
        private Forms.NotifyIcon tray;
        private bool exiting;
        private readonly DispatcherTimer feedback = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };

        private void InitDesktop()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Ball.xaml"))
                ball = (Window)XamlReader.Load(stream);
            var area = SystemParameters.WorkArea;
            ball.Left = area.Right - ball.Width - 18;
            ball.Top = area.Top + (area.Height - ball.Height) * 0.62;
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("打开内存助手", null, delegate { Restore(); });
            var toggle = menu.Items.Add("隐藏悬浮球", null, delegate {
                if (ball.IsVisible) ball.Hide(); else ball.Show();
            });
            menu.Opening += delegate { toggle.Text = ball.IsVisible ? "隐藏悬浮球" : "显示悬浮球"; };
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出内存助手", null, delegate { Quit(); });
            var icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
            tray = new Forms.NotifyIcon { Text = "内存助手", Icon = icon, ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += delegate(object sender, Forms.MouseEventArgs e) {
                if (e.Button == Forms.MouseButtons.Left) Restore();
            };
            window.Loaded += delegate { ball.Show(); };
            window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
                if (exiting) return;
                e.Cancel = true;
                window.Hide();
            };
            Application.Current.SessionEnding += delegate { exiting = true; };
            window.Closed += delegate {
                exiting = true;
                feedback.Stop();
                ball.Close();
                tray.Visible = false;
                tray.Dispose();
                menu.Dispose();
                icon.Dispose();
            };
            ball.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
                if (!exiting) { e.Cancel = true; ball.Hide(); }
            };
            ball.Deactivated += delegate { stopped = true; };
            var result = (Popup)ball.FindName("Result");
            ball.IsVisibleChanged += delegate { if (!ball.IsVisible) result.IsOpen = false; };
            feedback.Tick += delegate { feedback.Stop(); result.IsOpen = false; };
            var face = (Grid)ball.FindName("Face");
            var actions = face.ContextMenu = new ContextMenu();
            var open = new MenuItem { Header = "打开内存助手" };
            open.Click += delegate { Restore(); };
            actions.Items.Add(open);
            var hide = new MenuItem { Header = "隐藏悬浮球" };
            hide.Click += delegate { ball.Hide(); };
            actions.Items.Add(hide);
            var exit = new MenuItem { Header = "退出内存助手" };
            exit.Click += delegate { Quit(); };
            actions.Items.Add(exit);

            Point down = new Point();
            bool dragging = false;
            face.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                if (busy || e.ClickCount != 1) return;
                dragging = false;
                down = e.GetPosition(face);
                face.CaptureMouse();
            };
            // 鼠标抬起时也核对最后一段位移，避免快速拖动被识别成单击。
            Action<MouseEventArgs> move = e => {
                var delta = e.GetPosition(face) - down;
                if (!dragging && Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                dragging = true;
                result.IsOpen = false;
                ball.Left += delta.X;
                ball.Top += delta.Y;
            };
            face.MouseMove += delegate(object sender, MouseEventArgs e) {
                if (face.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) move(e);
            };
            face.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e) {
                if (!face.IsMouseCaptured) return;
                move(e);
                face.ReleaseMouseCapture();
                if (dragging || !face.IsMouseOver || busy || !ball.Activate()) return;
                UpdateLink();
                Run(null, tabsEnabled, true);
            };
        }

        private void Restore()
        {
            if (exiting) return;
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
            Tick();
        }

        private void Quit()
        {
            exiting = true;
            stopped = true;
            window.Close();
        }

        private void ShowBallResult(string message)
        {
            feedback.Stop();
            if (!ball.IsVisible || exiting) return;
            ((TextBlock)ball.FindName("Summary")).Text = message;
            var result = (Popup)ball.FindName("Result");
            result.Placement = ball.Left < SystemParameters.WorkArea.Left + 290 ? PlacementMode.Right : PlacementMode.Left;
            result.IsOpen = true;
            if (!busy) feedback.Start();
        }

        private void UpdateDesktop(Memory.Status status)
        {
            if (tray == null || exiting) return;
            string load = status.Percent.ToString("0") + "%";
            string hint = "内存助手  " + load + "   可用 " + Format(status.Available);
            if (tray.Text != hint) tray.Text = hint;
            if (!ball.IsVisible) return;
            var face = (Grid)ball.FindName("Face");
            face.ToolTip = hint + "\n单击加速，拖动移位，右键打开菜单";
            var label = (TextBlock)ball.FindName("Load");
            if (label.Text == load) return;
            label.Text = load;
            double angle = Math.Min(status.Percent, 99.99) * Math.PI / 50;
            var arc = new ArcSegment(new Point(31 + 24.5 * Math.Sin(angle), 31 - 24.5 * Math.Cos(angle)),
                new Size(24.5, 24.5), 0, angle > Math.PI, SweepDirection.Clockwise, true);
            ((System.Windows.Shapes.Path)ball.FindName("Gauge")).Data =
                new PathGeometry(new[] { new PathFigure(new Point(31, 6.5), new[] { arc }, false) });
        }
    }
}

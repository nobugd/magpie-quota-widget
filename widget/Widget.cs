using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

partial class Widget : Window {
    // 仅反序列化展示所需字段，不落盘账号邮箱和网关返回的其他信息。
    public class Gateway { public string addr { get; set; } }
    public class Result { public Account[] data { get; set; } }
    public class Account {
        public string pin { get; set; }
        public string name { get; set; }
        public string provider { get; set; }
        public string readAt { get; set; }
        public Period[] windows { get; set; }
    }
    public class Period {
        public string name { get; set; }
        public double? used { get; set; }
        public double? remaining { get; set; }
        // 优先使用网关给出的剩余值。旧版只有已用比例时再换算，缺失两项时保留未知状态。
        public double? LeftPercent {
            get {
                double? value = remaining ?? (100 - used);
                return value.HasValue ? Math.Max(0, Math.Min(100, value.Value)) : (double?)null;
            }
        }
        public string resetsAt { get; set; }
    }
    public class Settings {
        public double opacity { get; set; }
        public string[] hidden { get; set; }
    }
    static readonly string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static readonly string state = Path.Combine(Environment.GetEnvironmentVariable("XDG_STATE_HOME")
        ?? Path.Combine(home, ".local", "state"), "magpie-quota-widget");
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    readonly HttpClient client = new HttpClient(new HttpClientHandler {
        UseProxy = false, AllowAutoRedirect = false
    }) { Timeout = TimeSpan.FromSeconds(3) };
    readonly StackPanel rows = new StackPanel();
    readonly TextBlock status = Label("正在读取…", 11, "#D9FFFFFF");
    readonly Forms.NotifyIcon tray = new Forms.NotifyIcon();
    Account[] cache = new Account[0];
    bool busy;
    string lastView;

    [STAThread]
    public static int Main() {
        bool first;
        // 先创建自动复位事件，首次启动尚未完成时收到的双击也能保留到窗口就绪。
        using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MagpieQuotaWidget.Show"))
        using (var mutex = new Mutex(true, @"Local\MagpieQuotaWidget", out first)) {
            if (!first) {
                // 手动双击唤回旧窗口。服务启动仍等待旧宿主退出，超时返回原有的占用码。
                if (Environment.GetCommandLineArgs().Length == 1) {
                    show.Set();
                    return 0;
                }
                try { if (!mutex.WaitOne(6500)) return 2; }
                catch (AbandonedMutexException) { /* 前一进程退出，当前线程已获得互斥锁。 */ }
            }
            try {
                var app = new Application();
                var widget = new Widget();
                // 等待系统信号不占用界面线程，所有 WPF 操作都切回窗口线程执行。
                var listener = ThreadPool.RegisterWaitForSingleObject(show,
                    (state, timeout) => widget.Dispatcher.BeginInvoke(new Action(widget.Reveal)),
                    null, Timeout.Infinite, false);
                try { return app.Run(widget); }
                finally { listener.Unregister(null); }
            }
            finally { mutex.ReleaseMutex(); }
        }
    }

    void Reveal() {
        // 右键隐藏、穿透或屏幕工作区变化后，双击仍应得到可见、可交互的窗口。
        CancelSlide();
        Show();
        WindowState = WindowState.Normal;
        Topmost = true;
        if (passMenu.Checked) TogglePass();
        AlignEdge();
        PlaceGlass();
        Activate();
    }

    static Brush Ink(string color) { return (Brush)new BrushConverter().ConvertFromString(color); }
    static TextBlock Label(string text, double size, string color) {
        return new TextBlock { Text = text, FontSize = size, Foreground = Ink(color),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    }
    static DockPanel Line(UIElement left, UIElement right) {
        var line = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        line.Children.Add(right);
        line.Children.Add(left);
        return line;
    }

    const double CardWidth = 332;
    // 卡片按剩余额度计算进度比例，按实际排版宽度绘制，避免满额溢出或零值残留亮点。
    static Border Meter(Period w, string color, double height) {
        var fill = new Border { Background = Ink(color), CornerRadius = new CornerRadius(height / 2),
            HorizontalAlignment = HorizontalAlignment.Left };
        var bar = new Border { Height = height, CornerRadius = fill.CornerRadius,
            VerticalAlignment = VerticalAlignment.Center, Background = Ink("#35FFFFFF"), Child = fill };
        bar.SizeChanged += (s,e) => fill.Width = e.NewSize.Width * (w.LeftPercent ?? 0) / 100;
        return bar;
    }

    Widget() {
        Title = "Magpie 额度悬浮窗";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = Topmost = true;
        ShowInTaskbar = ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
        UseLayoutRounding = true;
        Width = CardWidth;
        SizeToContent = SizeToContent.Height;
        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 20;
        Top = area.Top + 24;
        var panel = new StackPanel();
        var title = Label("剩余额度", 17, "#FFFFFF");
        title.FontWeight = FontWeights.Bold;
        cardPin = PinButton();
        cardPin.Margin = new Thickness(9,0,0,0);
        panel.Children.Add(Line(Line(title, status), cardPin));
        panel.Children.Add(new ScrollViewer { Content = rows, MaxHeight = area.Height * .72,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        card = Surface(panel, 38, new Thickness(21, 17, 21, 20));
        SourceInitialized += (s,e) => EnableGlass();
        InitDock();
        // 从自身的图标资源读取小猫，独立复制 EXE 时托盘也能显示相同图标。
        var trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath);
        tray.Icon = trayIcon;
        tray.Text = Title;
        tray.ContextMenu = new Forms.ContextMenu();
        tray.ContextMenu.MenuItems.Add("显示 / 隐藏", (s,e) => { if (IsVisible) Hide(); else Show(); });
        tray.ContextMenu.MenuItems.Add(topMenu);
        topMenu.Click += (s,e) => { Topmost = !Topmost; PlaceGlass(); };
        tray.ContextMenu.MenuItems.Add("退出悬浮窗", (s,e) => Close());
        tray.ContextMenu.MenuItems.Add(1, passMenu);
        tray.ContextMenu.MenuItems.Add(2, ringMenu);
        tray.Visible = true;
        MouseRightButtonUp += (s,e) => Hide();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        // 服务模式绑定启动者进程。即使宿主异常终止，也不会留下孤立窗口。
        var args = Environment.GetCommandLineArgs();
        System.Diagnostics.Process parent = null;
        if (args.Length == 2) {
            int pid;
            if (Int32.TryParse(args[1], out pid)) {
                try { parent = System.Diagnostics.Process.GetProcessById(pid); }
                catch (ArgumentException) { Loaded += (s,e) => Close(); }
            }
        }
        timer.Tick += async (s,e) => {
            if (parent != null && parent.HasExited) { Close(); return; }
            await Refresh();
        };
        Loaded += async (s,e) => { timer.Start(); await Refresh(); };
        Closed += (s,e) => { timer.Stop(); tray.Dispose(); trayIcon.Dispose(); client.Dispose(); };
    }

    // 仅接受环回地址，禁用代理与自动重定向，避免把请求转发到外部。
    string Endpoint() {
        string addr = Environment.GetEnvironmentVariable("MAGPIE_ADDR");
        string file = Path.Combine(home, ".config", "magpie", "gateway.json");
        if (String.IsNullOrEmpty(addr) && File.Exists(file))
            addr = json.Deserialize<Gateway>(File.ReadAllText(file)).addr;
        var uri = new Uri("http://" + (addr ?? "127.0.0.1:3425"));
        if (uri.Host != "127.0.0.1" && uri.Host != "localhost") throw new InvalidDataException("仅支持本机网关");
        return "http://127.0.0.1:" + uri.Port + "/v1/magpie/quotas?kept=1";
    }
    async Task Refresh() {
        if (busy) return;
        busy = true;
        try {
            string message = "缓存读数";
            try {
                var data = json.Deserialize<Result>(await client.GetStringAsync(Endpoint())).data;
                if (data == null) throw new InvalidDataException("缺少额度数据");
                cache = data.Where(a => a.windows != null && a.windows.Length > 0).ToArray();
            } catch (Exception) { message = "离线 · 等待重试"; }
            var settings = new Settings();
            string file = Path.Combine(state, "settings.json");
            try {
                if (File.Exists(file)) settings = json.Deserialize<Settings>(File.ReadAllText(file)) ?? settings;
            } catch (Exception) { message = "设置读取失败"; }
            // 按住图钉、正在拖动或吸附滑行时保留当前控件，避免刷新打断本次手势。
            if (dragging || pressing || sliding || IsMouseCaptured || cardPin.IsPressed || previewPin.IsPressed) return;
            SetTint(settings.opacity >= .4 && settings.opacity <= 1 ? settings.opacity : 1);
            var accounts = cache.Where(a => settings.hidden == null || !settings.hidden.Contains(a.pin)).ToArray();
            // 网关通常在多轮轮询内返回相同数据。只在可见数据、状态或倒计时变化时重排。
            string view = message + json.Serialize(accounts) + DateTime.Now.ToString("yyyyMMddHHmm") +
                String.Join("|",accounts.SelectMany(a => a.windows.Select(w => Reset(w.resetsAt))));
            if (lastView == view) return;
            lastView = view;
            status.Text = message;
            visible = accounts;
            rows.Children.Clear();
            foreach (var a in visible) RenderAccount(a);
            if (rows.Children.Count == 0) rows.Children.Add(Label("暂无可显示的额度窗口", 13, "#D9FFFFFF"));
            UpdateView();
        } finally { busy = false; }
    }

    void RenderAccount(Account a) {
        DateTimeOffset read;
        bool known = DateTimeOffset.TryParse(a.readAt, out read);
        bool stale = !known || DateTimeOffset.Now - read > TimeSpan.FromMinutes(30);
        string stamp = known ? read.LocalDateTime.ToString(read.LocalDateTime.Date == DateTime.Today ? "HH:mm" : "MM-dd HH:mm") : "时间未知";
        var name = AccountLabel(a,14);
        var group = new StackPanel();
        group.Children.Add(Line(name, Label((stale ? "旧读数  " : "") + stamp, 11, "#CCFFFFFF")));
        foreach (var w in a.windows) {
            string color = Tone(a,w);
            string period = w.name == "5 hours" ? "5 小时" : w.name == "7 days" ? "7 天" : w.name == "Month" ? "月度" : w.name;
            // 周期、剩余比例与倒计时各占固定列，中间进度条自动适应可用宽度。
            var line = new DockPanel { Margin = new Thickness(0,8,0,0), Background = Brushes.Transparent };
            line.ToolTip = period + " · 剩余 " + Percent(w) + "\n重置时间  " + ResetAt(w.resetsAt);
            ToolTipService.SetInitialShowDelay(line,300);
            var label = Label(period, 12, "#EBFFFFFF");
            label.Width = 46;
            label.ToolTip = line.ToolTip;
            line.Children.Add(label);
            var reset = Label(Reset(w.resetsAt), 11, "#DBFFFFFF");
            reset.Width = 119;
            reset.TextAlignment = TextAlignment.Right;
            DockPanel.SetDock(reset, Dock.Right);
            line.Children.Add(reset);
            bool low = color == Critical || color == Warning;
            var value = Label(Percent(w), 14, color == Critical ? "#FFB4B0" : color);
            value.FontWeight = low ? FontWeights.Bold : FontWeights.SemiBold;
            value.TextAlignment = TextAlignment.Center;
            var badge = new Border { Width = 52, Margin = new Thickness(7,0,0,0), Child = value,
                Background = low ? Ink(color == Critical ? "#E548131E" : "#D93E290F") : Brushes.Transparent,
                CornerRadius = new CornerRadius(8), Padding = new Thickness(0,1,0,1) };
            DockPanel.SetDock(badge, Dock.Right);
            line.Children.Add(badge);
            line.Children.Add(Meter(w,color,5));
            group.Children.Add(line);
        }
        rows.Children.Add(new Border { Margin = new Thickness(0,12,0,0), Padding = new Thickness(0,10,0,0),
            BorderThickness = new Thickness(0,1,0,0), BorderBrush = Ink("#20FFFFFF"), Child = group });
    }
    static string Reset(string value) {
        DateTimeOffset reset;
        if (!DateTimeOffset.TryParse(value, out reset)) return "重置时间未知";
        var d = reset - DateTimeOffset.Now;
        if (d.TotalSeconds <= 0) return "已到重置时间";
        if (d.TotalMinutes < 1) return "即将重置";
        return (d.Days > 0 ? d.Days + "天 " : "") + (d.Hours > 0 ? d.Hours + "时 " : "") + d.Minutes + "分后重置";
    }
}

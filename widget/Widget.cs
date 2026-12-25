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
        // 充值/余额型（kind=balance）账户的余额文本，如 "¥3.90"；这类账户通常没有额度窗口。
        public string balance { get; set; }
    }
    // Magpie 托盘额度页（Allowances 标签）使用的展示顺序与隐藏设置。
    public class MagpieSettings {
        // 各供应商在托盘额度页的排列顺序，值为 provider id。
        public string[] usageOrder { get; set; }
        // 在托盘额度页隐藏的供应商 id 列表。
        public string[] panelUsageHidden { get; set; }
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
        if (taskbarMenu.Checked) SetTaskbar(false);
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
        // 透明分层窗口无法使用 ClearType，按像素对齐字形可避免小号中文和倒计时发虚。
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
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
        var visibilityMenu = tray.ContextMenu.MenuItems.Add("显示 / 隐藏", (s,e) => ToggleVisibility());
        tray.ContextMenu.Popup += (s,e) => visibilityMenu.Text = taskbarMenu.Checked
            ? (barHidden ? "显示任务栏额度条" : "隐藏任务栏额度条") : (IsVisible ? "隐藏悬浮窗" : "显示悬浮窗");
        tray.ContextMenu.MenuItems.Add(taskbarMenu);
        tray.ContextMenu.MenuItems.Add(topMenu);
        topMenu.Click += (s,e) => { Topmost = !Topmost; PlaceGlass(); };
        tray.ContextMenu.MenuItems.Add("退出悬浮窗", (s,e) => Close());
        tray.ContextMenu.MenuItems.Add(1, passMenu);
        tray.ContextMenu.MenuItems.Add(2, ringMenu);
        tray.Visible = true;
        MouseRightButtonUp += OpenWidgetMenu;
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
                cache = data.Where(HasQuota).ToArray();
            } catch (Exception) { message = "离线 · 等待重试"; }
            var settings = new Settings();
            string file = Path.Combine(state, "settings.json");
            try {
                if (File.Exists(file)) settings = json.Deserialize<Settings>(File.ReadAllText(file)) ?? settings;
            } catch (Exception) { message = "设置读取失败"; }
            // 读取 Magpie 自己的托盘额度页设置，让账户集合与顺序和托盘保持一致；读取失败时保持网关原顺序。
            var panel = new MagpieSettings();
            string panelFile = Path.Combine(home, ".config", "magpie", "settings.json");
            try {
                if (File.Exists(panelFile)) panel = json.Deserialize<MagpieSettings>(File.ReadAllText(panelFile)) ?? panel;
            } catch (Exception) { }
            // 按住图钉、正在拖动或吸附滑行时保留当前控件，避免刷新打断本次手势。
            if (dragging || pressing || sliding || IsMouseCaptured || cardPin.IsPressed || previewPin.IsPressed) return;
            SetTint(settings.opacity >= .4 && settings.opacity <= 1 ? settings.opacity : 1);
            var hiddenProviders = panel.panelUsageHidden ?? new string[0];
            var order = panel.usageOrder ?? new string[0];
            var accounts = cache
                .Where(a => settings.hidden == null || !settings.hidden.Contains(a.pin))
                .Where(a => !hiddenProviders.Contains(a.provider))
                .Where(a => Windows(a).Length > 0 || !ZeroBalance(a.balance))
                .OrderBy(a => OrderRank(a, order))
                .ToArray();
            // 网关通常在多轮轮询内返回相同数据。只在可见数据、状态或倒计时变化时重排。
            string view = message + json.Serialize(accounts) + DateTime.Now.ToString("yyyyMMddHHmm") +
                String.Join("|",accounts.SelectMany(a => Windows(a).Select(w => Reset(w.resetsAt))));
            if (lastView == view) return;
            lastView = view;
            status.Text = message;
            visible = accounts;
            RenderBar();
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
        foreach (var w in Windows(a)) {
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
            var value = Label(Percent(w), 14, TextTone(color));
            value.FontWeight = low ? FontWeights.Bold : FontWeights.SemiBold;
            value.TextAlignment = TextAlignment.Center;
            // 低额度保留粗体和醒目文字颜色，衬底改用中性半透明暗色：
            // 白底上不再出现大块深红/深橙底色，同时仍压得住浅色桌面、保证对比度。
            var badge = new Border { Width = 52, Margin = new Thickness(7,0,0,0), Child = value,
                Background = low ? Ink("#40000000") : Brushes.Transparent,
                CornerRadius = new CornerRadius(8), Padding = new Thickness(0,1,0,1) };
            DockPanel.SetDock(badge, Dock.Right);
            line.Children.Add(badge);
            line.Children.Add(Meter(w,color,5));
            group.Children.Add(line);
        }
        // 充值型账户没有周期窗口，只显示余额；有窗口的账户若也带余额，则补在窗口下方。
        if (!String.IsNullOrWhiteSpace(a.balance)) RenderBalanceRow(group, a.balance);
        rows.Children.Add(new Border { Margin = new Thickness(0,12,0,0), Padding = new Thickness(0,10,0,0),
            BorderThickness = new Thickness(0,1,0,0), BorderBrush = Ink("#20FFFFFF"), Child = group });
    }
    // 以与周期行相同的左侧标签列排版余额，金额右对齐，不显示进度条和重置倒计时。
    static void RenderBalanceRow(StackPanel group, string balance) {
        var line = new DockPanel { Margin = new Thickness(0,8,0,0), Background = Brushes.Transparent };
        line.ToolTip = "账户余额 " + balance;
        ToolTipService.SetInitialShowDelay(line,300);
        var label = Label("余额", 12, "#EBFFFFFF");
        label.Width = 46;
        label.ToolTip = line.ToolTip;
        line.Children.Add(label);
        var value = Label(balance, 14, "#F3F7FF");
        value.FontWeight = FontWeights.SemiBold;
        value.TextAlignment = TextAlignment.Right;
        value.Margin = new Thickness(7,0,0,0);
        value.ToolTip = line.ToolTip;
        DockPanel.SetDock(value, Dock.Right);
        line.Children.Add(value);
        group.Children.Add(line);
    }
    // 额度窗口缺失时按空集合处理，余额型账户的 windows 可能为空或省略。
    static Period[] Windows(Account a) {
        return a.windows ?? new Period[0];
    }
    // 有额度窗口或余额文本的账户都纳入展示；Magpie 的充值型账户只有余额。
    static bool HasQuota(Account a) {
        return Windows(a).Length > 0 || !String.IsNullOrWhiteSpace(a.balance);
    }
    // 与 Magpie 托盘额度页一致：余额为 0 或更少的充值账户默认收在"n 项为 0"里，不直接展示。
    static bool ZeroBalance(string balance) {
        if (String.IsNullOrWhiteSpace(balance)) return false;
        var m = System.Text.RegularExpressions.Regex.Match(balance, @"-?\d[\d,]*(?:\.\d+)?");
        double value;
        return m.Success && Double.TryParse(m.Value.Replace(",", ""), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out value) && value <= 0;
    }
    // 按 Magpie 的 usageOrder 排列；未列入的供应商保持网关返回顺序排在后面。
    static int OrderRank(Account a, string[] order) {
        int index = Array.IndexOf(order, a.provider);
        return index < 0 ? order.Length : index;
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

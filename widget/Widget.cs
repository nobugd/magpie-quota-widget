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
    readonly TextBlock status = Label("正在读取…", 11, "#E8EEF8");
    readonly System.Windows.Shapes.Ellipse statusDot = new System.Windows.Shapes.Ellipse {
        Width = 6, Height = 6, Margin = new Thickness(0, 0, 5, 0),
        VerticalAlignment = VerticalAlignment.Center, Fill = Ink("#30D158")
    };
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
        bool wasPopover = barPopover;
        barPopover = false;
        popoverOwner = null;
        UpdateCardAction();
        if (taskbarMenu.Checked) SetTaskbar(false);
        // 右键隐藏、穿透或屏幕工作区变化后，双击仍应得到可见、可交互的窗口。
        CancelSlide();
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        Show();
        WindowState = WindowState.Normal;
        Topmost = true;
        if (passMenu.Checked) TogglePass();
        if (!wasPopover) AlignEdge();
        else AlignEdge();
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

    const double CardWidth = 340;
    // 卡片凹槽玻璃进度条：带水平语义光泽渐变与 1px 顶部镜面高光，0% 显示左端绯红微点，与任务栏视觉语言完全统一。
    static Brush CardBarFill(string color) {
        Color c1, c2;
        if (color == Critical) {
            c1 = (Color)ColorConverter.ConvertFromString("#FF3B30");
            c2 = (Color)ColorConverter.ConvertFromString("#FF6961");
        } else if (color == Warning) {
            c1 = (Color)ColorConverter.ConvertFromString("#F59E0B");
            c2 = (Color)ColorConverter.ConvertFromString("#FBBF24");
        } else if (color == Healthy) {
            c1 = (Color)ColorConverter.ConvertFromString("#28C754");
            c2 = (Color)ColorConverter.ConvertFromString("#4ADE80");
        } else {
            return Ink(color);
        }
        var b = new LinearGradientBrush(c1, c2, 0);
        b.Freeze();
        return b;
    }
    static Border Meter(Period w, string color, double height) {
        bool empty = w.LeftPercent == 0;
        double pct = w.LeftPercent ?? 0;
        string trackBg = color == Critical ? "#28FF453A" : color == Warning ? "#24FF9F0A" : "#1AFFFFFF";
        var bar = new Border {
            Height = height,
            CornerRadius = new CornerRadius(height / 2),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Ink(trackBg),
            BorderBrush = Ink("#12FFFFFF"),
            BorderThickness = new Thickness(0.5),
            SnapsToDevicePixels = true
        };
        if (pct > 0) {
            var glint = new Border {
                Height = 1,
                Margin = new Thickness(2, 0.5, 2, 0),
                CornerRadius = new CornerRadius(0.5),
                VerticalAlignment = VerticalAlignment.Top,
                Background = Ink("#42FFFFFF")
            };
            var fill = new Border {
                Background = CardBarFill(color),
                CornerRadius = new CornerRadius(height / 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = glint
            };
            bar.Child = fill;
            bar.SizeChanged += (s,e) => fill.Width = Math.Max(height, e.NewSize.Width * pct / 100.0);
        } else if (empty) {
            bar.Child = new Border {
                Width = height, Height = height,
                CornerRadius = new CornerRadius(height / 2),
                Background = Ink(Critical),
                HorizontalAlignment = HorizontalAlignment.Left
            };
        }
        return bar;
    }

    // macOS 风格细长半透明悬浮滚动条，替代厚重的默认 Win32 滚动条。
    static Style SlimScrollBarStyle() {
        const string xaml =
            "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
            "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type ScrollBar}'>" +
            "<Setter Property='Width' Value='7'/><Setter Property='MinWidth' Value='7'/>" +
            "<Setter Property='Background' Value='Transparent'/>" +
            "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='{x:Type ScrollBar}'>" +
            "<Grid Width='7' Background='Transparent'><Track x:Name='PART_Track' IsDirectionReversed='True'>" +
            "<Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='{x:Type Thumb}'>" +
            "<Border x:Name='pill' Background='#34FFFFFF' CornerRadius='2.5' Margin='2,2,0,2'/>" +
            "<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'>" +
            "<Setter TargetName='pill' Property='Background' Value='#60FFFFFF'/></Trigger></ControlTemplate.Triggers>" +
            "</ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track></Grid>" +
            "</ControlTemplate></Setter.Value></Setter></Style>";
        return (Style)System.Windows.Markup.XamlReader.Parse(xaml);
    }

    Widget() {
        Title = "Magpie 额度悬浮窗";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = Topmost = true;
        ShowInTaskbar = ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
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
        var title = Label("剩余额度", 16, "#FFFFFF");
        title.FontWeight = FontWeights.SemiBold;
        cardPin = PinButton();
        cardPin.Margin = new Thickness(8,0,0,0);
        detachBtn = DetachButton();
        detachBtn.Margin = new Thickness(8,0,0,0);
        detachBtn.Visibility = Visibility.Collapsed;
        var actionHost = new Grid();
        actionHost.Children.Add(cardPin);
        actionHost.Children.Add(detachBtn);
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        statusRow.Children.Add(statusDot);
        statusRow.Children.Add(status);
        var head = Line(Line(title, statusRow), actionHost);
        head.Margin = new Thickness(3, 0, 1, 6);
        panel.Children.Add(head);
        var scroller = new ScrollViewer {
            Content = rows, MaxHeight = area.Height * .72,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        scroller.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), SlimScrollBarStyle());
        panel.Children.Add(scroller);
        // 外框超椭圆半径 30 + 内边距 15 + 嵌套子卡圆角 14，达成同心圆角几何比例。
        card = Surface(panel, 30, new Thickness(15, 15, 15, 15));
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
        tray.ContextMenu.MenuItems.Add(allScreensMenu);
        tray.ContextMenu.MenuItems.Add(barStyleMenu);
        tray.ContextMenu.MenuItems.Add(topMenu);
        topMenu.Click += (s,e) => { Topmost = !Topmost; PlaceGlass(); };
        tray.ContextMenu.MenuItems.Add("退出悬浮窗", (s,e) => Close());
        tray.ContextMenu.MenuItems.Add(1, passMenu);
        tray.ContextMenu.MenuItems.Add(2, peekMenu);
        tray.ContextMenu.MenuItems.Add(3, ringMenu);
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
            if (dragging || pressing || sliding || IsMouseCaptured || cardPin.IsPressed || previewPin.IsPressed || AnyBarDragging()) return;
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
            statusDot.Fill = Ink(message.StartsWith("离线") ? Warning : Healthy);
            visible = accounts;
            RenderBars();
            rows.Children.Clear();
            foreach (var a in visible) RenderAccount(a);
            if (rows.Children.Count == 0) rows.Children.Add(Label("暂无可显示的额度窗口", 13, "#D9FFFFFF"));
            UpdateView();
        } finally { busy = false; }
    }

    static Brush GlassPodRim() {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#26FFFFFF"), 0.0));
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#0CFFFFFF"), 0.55));
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#08FFFFFF"), 1.0));
        g.Freeze();
        return g;
    }

    static Brush GlassPodFill() {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        // 在深烟熏玻璃上用微暗内衬而非泛白底色，在纯白窗口背景下对比度更高且层次依然通透。
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#22070A12"), 0.0));
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#30070A12"), 1.0));
        g.Freeze();
        return g;
    }

    void RenderAccount(Account a) {
        DateTimeOffset read;
        bool known = DateTimeOffset.TryParse(a.readAt, out read);
        bool stale = !known || DateTimeOffset.Now - read > TimeSpan.FromMinutes(30);
        string stamp = known ? read.LocalDateTime.ToString(read.LocalDateTime.Date == DateTime.Today ? "HH:mm" : "MM-dd HH:mm") : "时间未知";

        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var titleText = Label(a.name ?? a.provider, 13.5, "#FFFFFF");
        titleText.FontWeight = FontWeights.SemiBold;
        nameRow.Children.Add(titleText);
        string suffix = a.pin != null && a.pin.Length >= 4 ? a.pin.Substring(a.pin.Length - 4) : "";
        if (suffix.Length > 0) {
            var tag = new Border {
                Background = Ink("#1CFFFFFF"),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = Label(suffix, 10, "#E4EBF6")
            };
            nameRow.Children.Add(tag);
        }

        var group = new StackPanel();
        var stampLabel = Label((stale ? "旧读数 · " : "") + stamp, 10.8, stale ? "#FFD166" : "#DEE6F2");
        System.Windows.Documents.Typography.SetNumeralAlignment(stampLabel, FontNumeralAlignment.Tabular);
        group.Children.Add(Line(nameRow, stampLabel));
        foreach (var w in Windows(a)) {
            string color = Tone(a,w);
            string period = w.name == "5 hours" ? "5 小时" : w.name == "7 days" ? "7 天" : w.name == "Month" ? "月度" : w.name;
            var line = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Background = Brushes.Transparent };
            line.ToolTip = period + " · 剩余 " + Percent(w) + "\n重置时间  " + ResetAt(w.resetsAt);
            ToolTipService.SetInitialShowDelay(line,300);
            var label = Label(period, 11.8, "#F2F6FC");
            label.Width = 42;
            label.ToolTip = line.ToolTip;
            line.Children.Add(label);
            var reset = Label(Reset(w.resetsAt), 11, "#E4EBF5");
            reset.Width = 104;
            reset.TextAlignment = TextAlignment.Right;
            System.Windows.Documents.Typography.SetNumeralAlignment(reset, FontNumeralAlignment.Tabular);
            DockPanel.SetDock(reset, Dock.Right);
            line.Children.Add(reset);
            bool low = color == Critical || color == Warning;
            var value = Label(Percent(w), 13.2, TextTone(color));
            value.FontWeight = FontWeights.Bold;
            value.TextAlignment = TextAlignment.Center;
            System.Windows.Documents.Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
            var badge = new Border {
                Width = 48, Margin = new Thickness(7, 0, 0, 0), Child = value,
                Background = low ? Ink("#52080A12") : Brushes.Transparent,
                BorderBrush = color == Critical ? Ink("#75FF5E57") : color == Warning ? Ink("#75FFB340") : Brushes.Transparent,
                BorderThickness = new Thickness(low ? 0.9 : 0),
                CornerRadius = new CornerRadius(7), Padding = new Thickness(0, 1, 0, 1)
            };
            DockPanel.SetDock(badge, Dock.Right);
            line.Children.Add(badge);
            line.Children.Add(Meter(w, color, 6));
            group.Children.Add(line);
        }
        // 充值型账户没有周期窗口，只显示余额；有窗口的账户若也带余额，则补在窗口下方。
        if (!String.IsNullOrWhiteSpace(a.balance)) RenderBalanceRow(group, a.balance);
        // 嵌套微磨砂子卡片（Glass-on-Glass），呈现 Apple Control Center 的清晰分组与通透层次。
        rows.Children.Add(new Border {
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(12, 10, 12, 11),
            CornerRadius = new CornerRadius(14),
            Background = GlassPodFill(),
            BorderBrush = GlassPodRim(),
            BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true,
            Child = group
        });
    }
    // 以与周期行相同的左侧标签列排版余额，金额右对齐，搭配翡翠微点保持视觉统一。
    static void RenderBalanceRow(StackPanel group, string balance) {
        var line = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Background = Brushes.Transparent };
        line.ToolTip = "账户余额 " + balance;
        ToolTipService.SetInitialShowDelay(line, 300);
        var label = Label("余额", 11.8, "#F2F6FC");
        label.Width = 42;
        label.ToolTip = line.ToolTip;
        line.Children.Add(label);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new System.Windows.Shapes.Ellipse {
            Width = 6, Height = 6, Fill = Ink(Healthy), Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        var value = Label(balance, 13.5, "#FFFFFF");
        value.FontWeight = FontWeights.SemiBold;
        value.ToolTip = line.ToolTip;
        System.Windows.Documents.Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
        right.Children.Add(value);
        DockPanel.SetDock(right, Dock.Right);
        line.Children.Add(right);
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

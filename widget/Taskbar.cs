using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

partial class Widget {
    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", EntryPoint="GetMonitorInfoW", CharSet=CharSet.Unicode)]
    static extern bool GetMonitorInfoEx(IntPtr monitor, ref MonitorInfoEx info);

    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    struct MonitorInfoEx {
        public int cbSize;
        public NativeRect Monitor, Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)]
        public string Device;
    }

    sealed class TaskbarInfo {
        public IntPtr Hwnd;
        public string Key;
        public bool IsPrimary;
        public NativeRect Bounds;
        public Rect[] Gaps;
        public double? StartX;
        public bool Folded, LeftAligned;
    }

    sealed class BarInstance {
        public IntPtr ParentHwnd;
        public string Key;
        public bool IsPrimary;
        public double Scale;
        public NativeRect Bounds;
        public Rect[] Gaps;
        public Rect Slot;
        public HwndSource Source;
        public Grid Root;
        public Border HoverOverlay;
        public int DownX, DownY;
        public double DownCenter;
        public int PageOffset, VisibleCount;
        public bool Hovered, Pressing, Moving;
        public string LastRenderKey, TipView;
        public bool TipLight, TipOverflow;
    }

    bool embedded;
    readonly DispatcherTimer barTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
    readonly Dictionary<IntPtr, BarInstance> bars = new Dictionary<IntPtr, BarInstance>();
    Dictionary<string, double> barSlotsPref = new Dictionary<string, double>();
    double? barPreference;
    bool taskbarAllScreens = false;
    bool taskbarLinear = true;
    string taskbarScreen;
    bool probing, probePending, barHidden, lightBar, waitingForSpace;
    int missedProbes;
    bool barPopover;
    BarInstance popoverOwner;
    DateTime popoverClosedAt = DateTime.MinValue;
    Button detachBtn;
    double savedDesktopLeft, savedDesktopTop;
    bool hasSavedDesktopPos;

    // 定位时保留自动隐藏的任务栏，避免误判为显示器断开。拖放和菜单只使用可见任务栏。
    static List<TaskbarInfo> FindTaskbars(bool includeFolded = false) {
        var list = new List<TaskbarInfo>();
        EnumWindows((hwnd, lParam) => {
            if (!IsWindowVisible(hwnd)) return true;
            var sb = new StringBuilder(32);
            GetClassName(hwnd, sb, sb.Capacity);
            string cls = sb.ToString();
            if (cls != "Shell_TrayWnd" && cls != "Shell_SecondaryTrayWnd") return true;
            NativeRect r;
            if (!GetWindowRect(hwnd, out r)) return true;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w <= h || h < 28) return true;
            IntPtr mon = MonitorFromWindow(hwnd, 2);
            var mi = new MonitorInfoEx { cbSize = Marshal.SizeOf(typeof(MonitorInfoEx)) };
            bool hasInfo = mon != IntPtr.Zero && GetMonitorInfoEx(mon, ref mi);
            bool folded = hasInfo && Math.Min(r.Bottom, mi.Monitor.Bottom) - Math.Max(r.Top, mi.Monitor.Top) < h / 2;
            if (folded && !includeFolded) return true;
            bool primary = cls == "Shell_TrayWnd" || (hasInfo && (mi.Flags & 1) != 0);
            string key = hasInfo && !String.IsNullOrEmpty(mi.Device)
                ? mi.Device
                : (primary ? "PRIMARY" : ("MON_" + r.Left + "_" + r.Top));
            list.Add(new TaskbarInfo {
                Hwnd = hwnd, Key = key, IsPrimary = primary,
                Bounds = r, Folded = folded
            });
            return true;
        }, IntPtr.Zero);
        list.Sort((a, b) => a.IsPrimary != b.IsPrimary
            ? (a.IsPrimary ? -1 : 1)
            : a.Bounds.Left.CompareTo(b.Bounds.Left));
        return list;
    }

    static TaskbarInfo TaskbarAtPoint(CursorPoint p) {
        foreach (var tb in FindTaskbars()) {
            if (p.X >= tb.Bounds.Left && p.X < tb.Bounds.Right &&
                p.Y >= tb.Bounds.Top && p.Y < tb.Bounds.Bottom)
                return tb;
        }
        return null;
    }

    bool AnyBarDragging() {
        return bars.Values.Any(b => b.Moving || b.Pressing);
    }

    // 拖拽桌面悬浮窗悬停在任意屏幕的任务栏上方时，预览任务栏落点轮廓。
    bool PreviewTaskbarDrop() {
        CursorPoint p;
        if (!GetCursorPos(out p)) return false;
        var tb = TaskbarAtPoint(p);
        if (tb == null) return false;
        var source = PresentationSource.FromVisual(this);
        double sx = 1, sy = 1;
        if (source != null) {
            var fromDev = source.CompositionTarget.TransformFromDevice;
            sx = fromDev.M11; sy = fromDev.M22;
        }
        double tbLeft = tb.Bounds.Left * sx, tbTop = tb.Bounds.Top * sy;
        double tbWidth = (tb.Bounds.Right - tb.Bounds.Left) * sx;
        double tbHeight = (tb.Bounds.Bottom - tb.Bounds.Top) * sy;
        double hintH = Math.Max(28, Math.Min(40, tbHeight - 8));
        double hintW = Math.Min(Math.Max(148, Math.Min(3, Math.Max(1, visible.Length)) * 140), tbWidth * 0.35);
        double cx = p.X * sx;
        double x = Clamp(cx - hintW / 2, tbLeft + 8, tbLeft + tbWidth - hintW - 8);
        double y = tbTop + (tbHeight - hintH) / 2;

        EnsureSnapHint();
        snapOutline.CornerRadius = new CornerRadius(8);
        snapOutline.Visibility = Visibility.Visible;
        snapRing.Visibility = Visibility.Collapsed;
        snapHint.Width = Math.Round(hintW);
        snapHint.Height = Math.Round(hintH);
        snapHint.Left = Math.Round(x);
        snapHint.Top = Math.Round(y);
        string tag = "Taskbar|" + tb.Key;
        bool appearing = snapTarget != tag;
        snapTarget = tag;
        if (!snapHint.IsVisible) {
            snapHint.BeginAnimation(Window.OpacityProperty, null);
            snapHint.Opacity = 0;
            snapHint.Show();
        }
        if (appearing) {
            snapHint.BeginAnimation(Window.OpacityProperty,
                new DoubleAnimation(snapHint.Opacity, 1, TimeSpan.FromMilliseconds(120)) {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                });
        }
        return true;
    }

    bool DropOnTaskbar() {
        CursorPoint p;
        if (!GetCursorPos(out p)) return false;
        var tb = TaskbarAtPoint(p);
        if (tb == null) return false;
        SetPosition(pressLeft, pressTop);
        double ratio = Clamp((double)(p.X - tb.Bounds.Left) / Math.Max(1, tb.Bounds.Right - tb.Bounds.Left), 0.02, 0.98);
        barSlotsPref[tb.Key] = ratio;
        if (tb.IsPrimary) barPreference = ratio;
        taskbarScreen = tb.Key;
        SetTaskbar(true);
        return true;
    }

    // Windows 的任务栏跟随系统模式，可能与应用模式不同。
    static bool SystemLight() {
        return Equals(Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme", 1), 1);
    }

    // 卡片头部在任务栏详情浮层模式下的「脱离到桌面」按钮。
    Button DetachButton() {
        var button = new Button {
            Width = 26, Height = 26, Cursor = Cursors.Hand, Focusable = false,
            ToolTip = "返回桌面悬浮窗",
            Template = new ControlTemplate(typeof(Button)) {
                VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
            }
        };
        var icon = Label("\uE8A7", 13.5, "#F2F5FA");
        icon.FontFamily = new FontFamily("Segoe MDL2 Assets");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        button.Content = new Border {
            CornerRadius = new CornerRadius(13), Child = icon, Background = Brushes.Transparent,
            RenderTransformOrigin = new Point(.5, .5), RenderTransform = new ScaleTransform()
        };
        button.Click += (s, e) => Reveal();
        button.MouseEnter += (s, e) => {
            AnimatePin(button, 1.07);
            ((Border)button.Content).Background = Ink("#1EFFFFFF");
        };
        button.MouseLeave += (s, e) => {
            AnimatePin(button, 1);
            ((Border)button.Content).Background = Brushes.Transparent;
        };
        button.PreviewMouseLeftButtonDown += (s, e) => AnimatePin(button, .92);
        button.PreviewMouseLeftButtonUp += (s, e) => AnimatePin(button, 1);
        return button;
    }

    void UpdateCardAction() {
        if (cardPin == null || detachBtn == null) return;
        cardPin.Visibility = barPopover ? Visibility.Collapsed : Visibility.Visible;
        detachBtn.Visibility = barPopover ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnDisplaySettingsChanged(object sender, EventArgs e) {
        Dispatcher.BeginInvoke(new Action(() => {
            if (embedded && !barHidden) LocateBars();
            else if (!embedded && !pressing && !dragging) {
                CancelSlide();
                UpdateView();
            }
        }));
    }

    void InitTaskbar(bool restore) {
        barTimer.Tick += (s, e) => { if (!probing) LocateBars(); };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        if (restore) Loaded += (s, e) => SetTaskbar(true);
        Closed += (s, e) => {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            barTimer.Stop();
            RemoveAllBars();
        };
    }

    void SetBarStyle(bool linear) {
        if (taskbarLinear == linear) return;
        taskbarLinear = linear;
        SavePosition(Left, Top);
        if (embedded && !barHidden) {
            foreach (var inst in bars.Values) inst.LastRenderKey = null;
            LocateBars();
            RenderBars();
        }
    }

    void SetAllScreens(bool enabled, string keepScreen) {
        taskbarAllScreens = enabled;
        if (!enabled && !String.IsNullOrEmpty(keepScreen)) taskbarScreen = keepScreen;
        SavePosition(Left, Top);
        if (embedded && !barHidden) LocateBars();
    }

    void SetTaskbar(bool enabled) {
        if (embedded == enabled) return;
        missedProbes = 0;
        waitingForSpace = false;
        if (enabled && clickThrough) TogglePass();
        if (clickThrough) return;
        if (!enabled && barPopover) ClosePopover();
        embedded = enabled;
        barHidden = false;
        if (enabled) {
            FinishSlide();
            savedDesktopLeft = Left;
            savedDesktopTop = Top;
            hasSavedDesktopPos = true;
            barTimer.Start();
            LocateBars();
        } else {
            barTimer.Stop();
            RemoveAllBars();
            if (hasSavedDesktopPos) {
                SetPosition(savedDesktopLeft, savedDesktopTop);
                hasSavedDesktopPos = false;
            }
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
            Show();
            UpdateView();
            AlignEdge();
        }
        SavePosition(Left, Top);
    }

    void ToggleVisibility() {
        if (!embedded) { if (IsVisible) Hide(); else Show(); return; }
        barHidden = !barHidden;
        if (barHidden) {
            ClosePopover();
            barTimer.Stop();
            RemoveAllBars();
            Hide();
        } else {
            barTimer.Start();
            LocateBars();
        }
    }

    void RemoveBar(BarInstance inst) {
        if (inst == null) return;
        if (popoverOwner == inst) ClosePopover();
        if (inst.Root != null && inst.Root.IsMouseCaptured) inst.Root.ReleaseMouseCapture();
        inst.Root = null;
        if (inst.Source != null) {
            try { inst.Source.Dispose(); } catch (Exception) { }
            inst.Source = null;
        }
        bars.Remove(inst.ParentHwnd);
    }

    void RemoveAllBars() {
        foreach (var inst in bars.Values.ToArray()) RemoveBar(inst);
        bars.Clear();
    }

    // 单击任务栏额度条：在该屏幕的任务栏正上方平滑展开磨砂玻璃详情卡片（点外部或 Esc 自动收起，不脱离任务栏）。
    void OpenPopover(BarInstance inst) {
        if (inst == null || inst.Root == null || !embedded || barHidden) return;
        if (barPopover && popoverOwner == inst && IsVisible) {
            ClosePopover();
            return;
        }
        if ((DateTime.UtcNow - popoverClosedAt).TotalMilliseconds < 240) return;
        if (!hasSavedDesktopPos) {
            savedDesktopLeft = Left;
            savedDesktopTop = Top;
            hasSavedDesktopPos = true;
        }
        if (popoverOwner != null) ToolTipService.SetIsEnabled(popoverOwner.Root, true);
        barPopover = true;
        popoverOwner = inst;
        ToolTipService.SetIsEnabled(inst.Root, false);
        // 先在不可见状态完成尺寸和定位。显示后只淡入，避免内容与独立的磨砂窗口逐帧移动。
        BeginAnimation(OpacityProperty, null);
        Opacity = 0;
        UpdateCardAction();
        CancelSlide();
        UpdateView();
        Topmost = true;
        Size measured = RenderSize;
        Show();
        UpdateLayout();
        if (RenderSize != measured) PositionPopover();
        Activate();
        if (SystemParameters.ClientAreaAnimation) {
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            // 首次动画时钟开始前保持透明，避免磨砂层先以全亮度闪现一帧。
            fade.Completed += (s,e) => FinishPopoverFade();
            BeginAnimation(OpacityProperty, fade);
        } else Opacity = 1;
    }

    void FinishPopoverFade() {
        Opacity = 1;
        BeginAnimation(OpacityProperty, null);
    }

    void PositionPopover() {
        if (!barPopover || popoverOwner == null) return;
        var source = PresentationSource.FromVisual(this);
        double sx = 1, sy = 1;
        if (source != null) {
            var fromDev = source.CompositionTarget.TransformFromDevice;
            sx = fromDev.M11; sy = fromDev.M22;
        }
        var inst = popoverOwner;
        double barCenterX = (inst.Bounds.Left + inst.Slot.X + inst.Slot.Width / 2) * sx;
        double barTopY = inst.Bounds.Top * sy;
        IntPtr mon = MonitorFromWindow(inst.ParentHwnd, 2);
        var work = WorkArea(mon);
        double cardW = ActualWidth > 0 ? ActualWidth : CardWidth;
        double cardH = ActualHeight > 0 ? ActualHeight : 240;
        double x = Clamp(barCenterX - cardW / 2, work.Left + 10, work.Right - cardW - 10);
        double y = Math.Max(work.Top + 10, Math.Min(work.Bottom - cardH - 10, barTopY - cardH - 10));
        SetPosition(Math.Round(x), Math.Round(y));
    }

    void ClosePopover() {
        if (!barPopover) return;
        ToolTipService.SetIsEnabled(popoverOwner.Root, true);
        barPopover = false;
        popoverOwner = null;
        popoverClosedAt = DateTime.UtcNow;
        if (IsVisible) Hide();
        FinishPopoverFade();
        UpdateCardAction();
        if (hasSavedDesktopPos) SetPosition(savedDesktopLeft, savedDesktopTop);
    }

    // 拖动任务栏弹出的详情卡片时，直接自然脱离任务栏回到桌面悬浮窗模式。
    void DetachFromPopover() {
        FinishPopoverFade();
        barPopover = false;
        popoverOwner = null;
        hasSavedDesktopPos = false;
        UpdateCardAction();
        if (embedded) {
            embedded = false;
            barTimer.Stop();
            RemoveAllBars();
            edge = "";
            SavePosition(Left, Top);
        }
    }

    // 从任务栏向上拖出时，直接将悬浮窗脱离到指针所在的当前屏幕桌面上。
    void DetachBarToDesktop(BarInstance inst, CursorPoint cursor) {
        if (inst.Root != null && inst.Root.IsMouseCaptured) inst.Root.ReleaseMouseCapture();
        inst.Moving = false;
        inst.Pressing = false;
        barPopover = false;
        popoverOwner = null;
        hasSavedDesktopPos = false;
        UpdateCardAction();
        embedded = false;
        barTimer.Stop();
        RemoveAllBars();
        edge = "";
        UpdateView();
        var source = PresentationSource.FromVisual(this);
        double sx = 1, sy = 1;
        if (source != null) {
            var fromDev = source.CompositionTarget.TransformFromDevice;
            sx = fromDev.M11; sy = fromDev.M22;
        }
        IntPtr mon = MonitorFromPoint(cursor, 2);
        var work = WorkArea(mon);
        double w = ActualWidth > 0 ? ActualWidth : CardWidth;
        double h = ActualHeight > 0 ? ActualHeight : 240;
        double x = Clamp(cursor.X * sx - w / 2, work.Left + 10, work.Right - w - 10);
        double y = Clamp(cursor.Y * sy - h * 0.65, work.Top + 10, work.Bottom - h - 10);
        SetPosition(Math.Round(x), Math.Round(y));
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        Show();
        PlaceGlass();
        Activate();
        SavePosition(Left, Top);
    }

    // UI Automation 返回物理屏幕坐标。同时检查相邻按钮之间以及最后一个按钮到任务栏右缘的尾段空位。
    const double MinBarWidth = 48;
    static Rect[] FreeSlots(TaskbarInfo tb, double scale) {
        var r = tb.Bounds;
        if (r.Bottom - r.Top < 28 * scale) return null;
        var frame = AutomationElement.FromHandle(tb.Hwnd).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "TaskbarFrame"));
        if (frame == null) return null;
        var buttons = new List<Rect>();
        var request = new CacheRequest();
        request.Add(AutomationElement.BoundingRectangleProperty);
        request.Add(AutomationElement.AutomationIdProperty);
        using (request.Activate()) {
            foreach (AutomationElement item in frame.FindAll(TreeScope.Children, System.Windows.Automation.Condition.TrueCondition)) {
                var b = item.Cached.BoundingRectangle;
                if (b.IsEmpty || b.Width <= 0 || b.Height <= 0 || b.Right <= r.Left || b.Left >= r.Right ||
                    b.Bottom <= r.Top || b.Top >= r.Bottom) continue;
                if (item.Cached.AutomationId == "StartButton") tb.StartX = b.Left - r.Left;
                buttons.Add(b);
            }
        }
        if (buttons.Count == 0) return null;
        // 居中图标被挤到最左端也不能据此判成左对齐，否则只剩右侧空位时会跳边。
        tb.LeftAligned = Equals(Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarAl", 1), 0);
        // 通知区展开时，子按钮的 UIA 快照可能还没跟上。整个托盘窗口都要避开。
        var trayWindow = FindWindowEx(tb.Hwnd, IntPtr.Zero, "TrayNotifyWnd", null);
        NativeRect trayRect;
        if (trayWindow != IntPtr.Zero && IsWindowVisible(trayWindow) && GetWindowRect(trayWindow, out trayRect) &&
            trayRect.Right > trayRect.Left && trayRect.Bottom > r.Top && trayRect.Top < r.Bottom)
            buttons.Add(new Rect(trayRect.Left, r.Top, trayRect.Right - trayRect.Left, r.Bottom - r.Top));
        return GapsBetween(buttons, r, scale);
    }

    static Rect[] GapsBetween(List<Rect> buttons, NativeRect r, double scale) {
        int height = r.Bottom - r.Top;
        buttons.Sort((a, b) => a.Left.CompareTo(b.Left));
        var slots = new List<Rect>();
        int inset = (int)Math.Ceiling(6 * scale);
        int left = r.Left + inset;
        double minSlot = MinBarWidth * scale;
        foreach (var b in buttons) {
            int width = (int)Math.Floor(b.Left) - inset - left;
            if (width >= minSlot) slots.Add(new Rect(left - r.Left, 0, width, height));
            left = Math.Max(left, (int)Math.Ceiling(b.Right) + inset);
        }
        // 副屏任务栏有时没有右侧时钟或通知图标，需要把最后一个图标到右边界的剩余空间也纳入空位。
        int tail = r.Right - inset - left;
        if (tail >= minSlot) slots.Add(new Rect(left - r.Left, 0, tail, height));
        return slots.ToArray();
    }

    // 按每个账号的实际内容宽度估算自然槽宽，避免短名留白、长名被无谓省略。
    static double NaturalAccountWidth(Account a, bool linear) {
        var periods = Windows(a);
        string name = a.name ?? a.provider ?? "";
        string suffix = a.pin != null && a.pin.Length >= 4 ? a.pin.Substring(a.pin.Length - 4) : "";
        double titleW = name.Length * 6.8 + (suffix.Length > 0 ? 32 : 0);
        if (linear) {
            double metricsW = periods.Length == 0
                ? Math.Max(76, (a.balance ?? "").Length * 7.6 + 28)
                : (periods.Length == 1 ? 92 : 112);
            double innerW = Math.Max(titleW, metricsW);
            return Math.Ceiling(Clamp(18 + innerW, 116, 146));
        }
        double ringMetricsW = periods.Length == 0
            ? ((a.balance ?? "").Length * 7.2 + 8)
            : (periods.Length == 1 ? 56 : 98);
        double textW = Math.Max(titleW, ringMetricsW);
        return Math.Ceiling(Clamp(48 + textW, 124, 166));
    }

    // 两侧各 1 DIP 边框、3 DIP 内边距。分隔线和页码也参与预算。
    const int BarPadding = 8;
    static int MinAccountWidth(bool linear) { return linear ? 128 : 136; }
    static int BadgeWidth(int n) { return 20 + 12 * n.ToString().Length; }

    static double BarLayout(double available, Account[] accounts, int pageOffset, bool linear,
        out double[] widths, out int badge) {
        double usable = Math.Max(0, Math.Floor(available) - BarPadding);
        int n = accounts.Length;
        badge = 0;
        if (n == 0) {
            widths = new double[0];
            return Math.Min(available, 96);
        }
        int min = MinAccountWidth(linear);
        int count = Math.Min(n, (int)((usable + 1) / (min + 1)));
        if (count < n) {
            int reserve = BadgeWidth(n);
            if (n > 1 && usable >= 72 + reserve) badge = reserve;
            count = Math.Max(1, (int)((usable - badge + 1) / (min + 1)));
        }
        int start = Math.Max(0, Math.Min(pageOffset, n - count));
        double budget = usable - badge - (count - 1);
        widths = new double[count];
        double sum = 0;
        for (int i = 0; i < count; i++) {
            widths[i] = Math.Max(min, NaturalAccountWidth(accounts[start + i], linear));
            sum += widths[i];
        }
        if (sum > budget) {
            if (count == 1) widths[0] = budget;
            else {
                double slack = sum - count * min;
                double remaining = budget - count * min;
                for (int i = 0; i < count; i++) {
                    double extra = widths[i] - min;
                    double used = slack > 0 ? Math.Round(remaining * extra / slack) : 0;
                    widths[i] = min + used;
                    remaining -= used;
                    slack -= extra;
                }
            }
        }
        return BarPadding + widths.Sum() + count - 1 + badge;
    }

    // 被动刷新只在原侧收缩或展开。居中任务栏以「开始」按钮区分两侧，左对齐时只有一个应用区后的空位。
    static Rect PreferredGap(TaskbarInfo tb, double? center) {
        double middle = (tb.Bounds.Right - tb.Bounds.Left) / 2.0;
        bool wantLeft = !tb.LeftAligned && (!center.HasValue || center.Value < middle);
        Rect best = Rect.Empty;
        double score = double.PositiveInfinity;
        foreach (var gap in tb.Gaps) {
            bool left = !tb.LeftAligned && (tb.StartX.HasValue ? gap.Right <= tb.StartX : gap.Left + gap.Width / 2 < middle);
            if (left != wantLeft) continue;
            double distance = center.HasValue ? Math.Abs(Clamp(center.Value, gap.Left, gap.Right) - center.Value) : -gap.Width;
            if (distance < score) { score = distance; best = gap; }
        }
        return best;
    }

    Rect FitBar(Rect gap, double? center, double scale) {
        if (gap.IsEmpty) return Rect.Empty;
        double[] widths; int badge;
        double dip = BarLayout(gap.Width / scale, visible, 0, taskbarLinear, out widths, out badge);
        double width = Math.Min(gap.Width, Math.Ceiling(dip * scale));
        double target = center ?? (gap.Left + gap.Right) / 2;
        double x = Clamp(Math.Round(target - width / 2), gap.Left, gap.Right - width);
        return new Rect(x, 0, width, gap.Height);
    }

    double? PreferenceFor(string key, bool isPrimary) {
        double pref;
        if (barSlotsPref.TryGetValue(key, out pref)) return pref;
        return isPrimary ? barPreference : null;
    }

    void MoveBar(BarInstance inst, Rect slot) {
        bool resize = Math.Abs(slot.Width - inst.Slot.Width) >= 1 || Math.Abs(slot.Height - inst.Slot.Height) >= 1;
        inst.Slot = slot;
        SetWindowPos(inst.Source.Handle, IntPtr.Zero, (int)slot.X, 0, (int)slot.Width, (int)slot.Height, 0x10);
        if (resize) RenderBar(inst, true);
        if (barPopover && popoverOwner == inst) PositionPopover();
    }

    // Liquid Glass 通透玻璃材质：常态几乎零边框融进系统磨砂任务栏，仅留一缕顶部天光倒角与极淡玻璃光泽；
    // 悬停/拖拽时通过独立光学玻璃叠加层平滑点亮（135ms ease-out），零硬框感。
    static Brush LiquidGlassFill(bool light, bool elevated) {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        if (light) {
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(elevated ? "#80FFFFFF" : "#24FFFFFF"), 0.0));
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(elevated ? "#52FFFFFF" : "#0DFFFFFF"), 0.55));
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(elevated ? "#38FFFFFF" : "#04FFFFFF"), 1.0));
        } else {
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(elevated ? "#22FFFFFF" : "#0BFFFFFF"), 0.0));
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(elevated ? "#12FFFFFF" : "#05FFFFFF"), 0.55));
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(elevated ? "#0CFFFFFF" : "#02FFFFFF"), 1.0));
        }
        g.Freeze();
        return g;
    }

    static Brush LiquidGlassRim(bool light, bool elevated) {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        if (light) {
            // 顶部细微天光高光，底部近乎透明消融——消除“灰色铅笔框”感。
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(elevated ? "#D4FFFFFF" : "#78FFFFFF"), 0.0));
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(elevated ? "#28FFFFFF" : "#12FFFFFF"), 0.45));
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(elevated ? "#14000000" : "#08000000"), 1.0));
        } else {
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(elevated ? "#34FFFFFF" : "#18FFFFFF"), 0.0));
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(elevated ? "#14FFFFFF" : "#08FFFFFF"), 0.50));
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(elevated ? "#0AFFFFFF" : "#04FFFFFF"), 1.0));
        }
        g.Freeze();
        return g;
    }

    static Brush FeatheredDivider(bool light) {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        string mid = light ? "#1A000000" : "#1EFFFFFF";
        g.GradientStops.Add(new GradientStop(Colors.Transparent, 0.0));
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(mid), 0.35));
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(mid), 0.65));
        g.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
        g.Freeze();
        return g;
    }

    static void AnimateBarChrome(BarInstance inst, bool instant = false) {
        if (inst.HoverOverlay == null) return;
        double target = inst.Moving || inst.Pressing ? 1.0 : inst.Hovered ? 0.72 : 0.0;
        if (instant || !SystemParameters.ClientAreaAnimation) {
            inst.HoverOverlay.BeginAnimation(UIElement.OpacityProperty, null);
            inst.HoverOverlay.Opacity = target;
            return;
        }
        var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(inst.Moving ? 95 : 145)) {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        inst.HoverOverlay.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    void InitBarInput(BarInstance inst) {
        var root = new Grid { Cursor = Cursors.Hand, UseLayoutRounding = true };
        TextOptions.SetTextFormattingMode(root, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(root, TextRenderingMode.Grayscale);
        inst.Root = root;
        inst.Source.RootVisual = root;
        root.Background = Brushes.Transparent;
        root.MouseEnter += (s, e) => { inst.Hovered = true; AnimateBarChrome(inst); };
        root.MouseLeave += (s, e) => { inst.Hovered = false; AnimateBarChrome(inst); };
        ToolTipService.SetInitialShowDelay(root, 360);
        ToolTipService.SetBetweenShowDelay(root, 0);
        ToolTipService.SetShowDuration(root, 15000);

        root.MouseLeftButtonDown += (s, e) => {
            CursorPoint p;
            if (!GetCursorPos(out p)) return;
            // CaptureMouse 可同步触发 MouseMove。捕获完成前不允许用上一次按下的坐标拖动。
            inst.DownX = p.X;
            inst.DownY = p.Y;
            inst.DownCenter = inst.Slot.X + inst.Slot.Width / 2;
            if (!root.CaptureMouse()) return;
            inst.Pressing = true;
            ToolTipService.SetIsEnabled(root, false);
            AnimateBarChrome(inst, true);
        };
        root.MouseMove += (s, e) => {
            CursorPoint p;
            if ((!inst.Pressing && !inst.Moving) || !root.IsMouseCaptured ||
                e.LeftButton != MouseButtonState.Pressed || !GetCursorPos(out p)) return;
            double scale = inst.Source.CompositionTarget != null ? inst.Source.CompositionTarget.TransformToDevice.M11 : inst.Scale;
            if (!inst.Moving) {
                if (Math.Abs(p.X - inst.DownX) < SystemParameters.MinimumHorizontalDragDistance * scale &&
                    Math.Abs(p.Y - inst.DownY) < SystemParameters.MinimumVerticalDragDistance * scale) return;
                inst.Moving = true;
                inst.Pressing = false;
                root.Cursor = Cursors.SizeWE;
                AnimateBarChrome(inst);
            }
            // 向上拖出任务栏超过 44 逻辑像素时，自然脱离并还原为当前屏幕的桌面悬浮窗。
            if (inst.Bounds.Top - p.Y > 44 * scale) {
                DetachBarToDesktop(inst, p);
                return;
            }
            // 单屏模式下横向拖入另一块显示器的任务栏时，无缝迁移过去。
            if (!taskbarAllScreens && (p.X < inst.Bounds.Left || p.X >= inst.Bounds.Right)) {
                var other = TaskbarAtPoint(p);
                if (other != null && other.Hwnd != inst.ParentHwnd) {
                    double ratio = Clamp((double)(p.X - other.Bounds.Left) / Math.Max(1, other.Bounds.Right - other.Bounds.Left), 0.02, 0.98);
                    barSlotsPref[other.Key] = ratio;
                    if (other.IsPrimary) barPreference = ratio;
                    taskbarScreen = other.Key;
                    root.ReleaseMouseCapture();
                    SavePosition(Left, Top);
                    LocateBars();
                    return;
                }
            }
            if (inst.Gaps != null && inst.Gaps.Length > 0) {
                double center = inst.DownCenter + (p.X - inst.DownX);
                Rect nearest = Rect.Empty;
                double distance = double.PositiveInfinity;
                foreach (var gap in inst.Gaps) {
                    double d = Math.Abs(center - Clamp(center, gap.Left, gap.Right));
                    if (d < distance) { nearest = gap; distance = d; }
                }
                var next = FitBar(nearest, center, scale);
                if (!next.IsEmpty && next != inst.Slot) MoveBar(inst, next);
            }
        };
        root.LostMouseCapture += (s, e) => {
            if (e.OriginalSource != s || s != root) return;
            root.Cursor = Cursors.Hand;
            ToolTipService.SetIsEnabled(root, popoverOwner != inst);
            bool wasMoving = inst.Moving;
            inst.Moving = false;
            inst.Pressing = false;
            AnimateBarChrome(inst);
            if (!wasMoving) return;
            double ratio = Clamp((inst.Slot.X + inst.Slot.Width / 2) / Math.Max(1, inst.Bounds.Right - inst.Bounds.Left), 0.02, 0.98);
            barSlotsPref[inst.Key] = ratio;
            if (inst.IsPrimary) barPreference = ratio;
            SavePosition(Left, Top);
        };
        root.MouseLeftButtonUp += (s, e) => {
            if (s != root || !root.IsMouseCaptured) return;
            bool click = inst.Pressing && new Rect(root.RenderSize).Contains(e.GetPosition(root));
            root.ReleaseMouseCapture();
            if (click) Dispatcher.BeginInvoke(new Action(() => OpenPopover(inst)));
        };
        root.MouseWheel += (s, e) => {
            if (inst.Pressing || inst.Moving || visible.Length <= inst.VisibleCount || e.Delta == 0) return;
            int maxOffset = visible.Length - inst.VisibleCount;
            int next = e.Delta < 0
                ? (inst.PageOffset >= maxOffset ? 0 : inst.PageOffset + 1)
                : (inst.PageOffset <= 0 ? maxOffset : inst.PageOffset - 1);
            if (next != inst.PageOffset) {
                inst.PageOffset = next;
                RenderBar(inst, true);
            }
            e.Handled = true;
        };
        root.MouseRightButtonUp += (s,e) => { e.Handled = true; OpenWidgetMenu(inst, false); };
    }

    async void LocateBars() {
        if (!barTimer.IsEnabled || AnyBarDragging()) return;
        if (probing) { probePending = true; return; }
        probing = true;
        try {
            var allTrays = FindTaskbars(true);
            var targets = new List<TaskbarInfo>();
            if (taskbarAllScreens) {
                targets.AddRange(allTrays);
            } else if (allTrays.Count > 0) {
                var picked = allTrays.FirstOrDefault(t => t.Key == taskbarScreen)
                    ?? allTrays.FirstOrDefault(t => t.IsPrimary)
                    ?? allTrays[0];
                targets.Add(picked);
            }

            double defaultScale = ToDevice(new Point(1, 1)).X;
            if (targets.Count > 0) {
                await Task.Run(() => {
                    foreach (var tb in targets) {
                        if (tb.Folded) continue;
                        try {
                            tb.Gaps = FreeSlots(tb, defaultScale);
                        } catch (ElementNotAvailableException) { }
                        catch (ArgumentException) { }
                        catch (COMException) { }
                        catch (InvalidOperationException) { }
                    }
                });
            }
            if (!barTimer.IsEnabled || AnyBarDragging() || probePending) return;

            bool light = SystemLight();
            bool themeChanged = light != lightBar;
            lightBar = light;

            var alive = new HashSet<IntPtr>(targets.Select(t => t.Hwnd));
            foreach (var staleHwnd in bars.Keys.Where(h => !alive.Contains(h)).ToArray()) {
                RemoveBar(bars[staleHwnd]);
            }

            foreach (var tb in targets) {
                BarInstance inst;
                bool exists = bars.TryGetValue(tb.Hwnd, out inst) &&
                    inst.Source != null && !inst.Source.IsDisposed && inst.Source.Handle != IntPtr.Zero;

                if (tb.Folded || tb.Gaps == null) {
                    if (inst != null && (!exists || tb.Folded)) RemoveBar(inst);
                    continue;
                }
                double scale = exists && inst.Source.CompositionTarget != null
                    ? inst.Source.CompositionTarget.TransformToDevice.M11 : defaultScale;
                double? prefRatio = PreferenceFor(tb.Key, tb.IsPrimary);
                double? center = prefRatio.HasValue ? prefRatio.Value * (tb.Bounds.Right - tb.Bounds.Left) : (double?)null;

                var slot = FitBar(PreferredGap(tb, center), center, scale);
                if (slot.IsEmpty) { RemoveBar(inst); continue; }
                if (exists) {
                    bool moved = inst.Bounds.Left != tb.Bounds.Left || inst.Bounds.Top != tb.Bounds.Top;
                    inst.Key = tb.Key;
                    inst.IsPrimary = tb.IsPrimary;
                    inst.Bounds = tb.Bounds;
                    inst.Gaps = tb.Gaps;
                    inst.Scale = scale;
                    bool resize = Math.Abs(slot.Width - inst.Slot.Width) >= 1 || Math.Abs(slot.Height - inst.Slot.Height) >= 1;
                    if (slot != inst.Slot || moved) MoveBar(inst, slot);
                    else SetWindowPos(inst.Source.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x13);
                    if (themeChanged && !resize) RenderBar(inst, true);
                    continue;
                }

                if (inst != null) RemoveBar(inst);
                try {
                    var source = new HwndSource(new HwndSourceParameters("Magpie Quota") {
                        ParentWindow = tb.Hwnd,
                        WindowStyle = 0x50000000, // WS_CHILD | WS_VISIBLE
                        ExtendedWindowStyle = 0x08000000, // WS_EX_NOACTIVATE
                        UsesPerPixelTransparency = true,
                        PositionX = (int)slot.X, PositionY = 0,
                        Width = (int)slot.Width, Height = (int)slot.Height
                    });
                    inst = new BarInstance {
                        ParentHwnd = tb.Hwnd, Key = tb.Key, IsPrimary = tb.IsPrimary,
                        Scale = source.CompositionTarget != null ? source.CompositionTarget.TransformToDevice.M11 : defaultScale,
                        Bounds = tb.Bounds, Gaps = tb.Gaps, Slot = slot, Source = source
                    };
                    bars[tb.Hwnd] = inst;
                    InitBarInput(inst);
                    RenderBar(inst, true);
                    SetWindowPos(source.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x13);
                } catch (System.ComponentModel.Win32Exception) {
                    if (inst != null) RemoveBar(inst);
                }
            }

            // 区分真实拥挤、自动隐藏和 Explorer 暂时无法读取。空位恢复后沿用原屏幕和位置。
            bool hasLayout = targets.Any(t => t.Gaps != null);
            if (hasLayout || targets.Any(t => t.Folded)) {
                missedProbes = 0;
                if (!barPopover && IsVisible) Hide();
                if (bars.Count > 0) waitingForSpace = false;
                else if (hasLayout && !waitingForSpace) {
                    waitingForSpace = true;
                    tray.ShowBalloonTip(3000, "额度悬浮窗", "原位置空间不足，空位恢复后会自动显示。可在托盘取消嵌入任务栏。", Forms.ToolTipIcon.Info);
                }
            } else if (++missedProbes >= 3) {
                SetTaskbar(false);
                tray.ShowBalloonTip(3000, "额度悬浮窗", "无法读取任务栏布局，已恢复桌面显示。", Forms.ToolTipIcon.Info);
            }
        } finally {
            probing = false;
            if (probePending) {
                probePending = false;
                LocateBars();
            }
        }
    }

    // ─── Apple Battery / Health 第一性语义色板：单一健康色阶（翡翠绿 / 明亮琥珀橙 / 鲜明绯红）───
    // 不再用无意义的青/蓝撞色，也不再使用灰暗无生气的纯灰；一眼即可分辨“充裕 / 偏低 / 告急”。
    bool IsStaleAccount(Account a) {
        if (status.Text != "缓存读数") return true;
        DateTimeOffset read;
        return !DateTimeOffset.TryParse(a.readAt, out read) || DateTimeOffset.Now - read > TimeSpan.FromMinutes(30);
    }

    static string BarArcColor(Period period, bool outer, bool light, bool stale) {
        if (stale || !period.LeftPercent.HasValue) return light ? "#8C929C" : "#7D828C";
        double pct = period.LeftPercent.Value;
        if (pct <= 10) return light ? "#E11D48" : "#FF453A";
        if (pct < 30) return light ? "#EA6A00" : "#FF9F0A";
        // 同色系翡翠绿双层明度：外环饱满翡翠绿、内环清透嫩翠绿，高级统一且层级一目了然。
        return outer ? (light ? "#16A34A" : "#30D158") : (light ? "#34B869" : "#6EE08E");
    }

    static Brush BarLinearFill(Period period, bool light, bool stale) {
        if (stale || !period.LeftPercent.HasValue) return Ink(light ? "#9CA3AF" : "#6E7480");
        double pct = period.LeftPercent.Value;
        Color c1, c2;
        if (pct <= 10) {
            c1 = (Color)ColorConverter.ConvertFromString(light ? "#D91B3A" : "#FF3B30");
            c2 = (Color)ColorConverter.ConvertFromString(light ? "#F43F5E" : "#FF6961");
        } else if (pct < 30) {
            c1 = (Color)ColorConverter.ConvertFromString(light ? "#E05A00" : "#F59E0B");
            c2 = (Color)ColorConverter.ConvertFromString(light ? "#F5820B" : "#FBBF24");
        } else {
            c1 = (Color)ColorConverter.ConvertFromString(light ? "#159A46" : "#28C754");
            c2 = (Color)ColorConverter.ConvertFromString(light ? "#22C55E" : "#4ADE80");
        }
        var b = new LinearGradientBrush(c1, c2, 0);
        b.Freeze();
        return b;
    }

    static string BarTrackColor(Period period, bool light, bool stale) {
        if (stale || !period.LeftPercent.HasValue) return light ? "#14000000" : "#18FFFFFF";
        double pct = period.LeftPercent.Value;
        if (pct <= 10) return light ? "#1CE11D48" : "#2AFF453A";
        if (pct < 30) return light ? "#1AE05A00" : "#26FF9F0A";
        return light ? "#15000000" : "#1AFFFFFF";
    }

    static string BarValueColor(Period period, bool light, bool stale) {
        if (stale || !period.LeftPercent.HasValue) return light ? "#767C86" : "#8E939C";
        double pct = period.LeftPercent.Value;
        if (pct <= 10) return light ? "#D91B3A" : "#FF5247";
        if (pct < 30) return light ? "#D45800" : "#FFA51C";
        return light ? "#111318" : "#F5F7FA";
    }

    static string CurrencyGlyph(string balance) {
        if (String.IsNullOrWhiteSpace(balance)) return "¤";
        string s = balance.Trim();
        char c = s[0];
        if (c == '¥' || c == '￥' || c == '$' || c == '€' || c == '£') return c == '￥' ? "¥" : c.ToString();
        return "¥";
    }

    // 直线微条组件：4px 高圆角胶囊进度条，内嵌极细顶部高光光泽，呈现温润的玻璃质感；0% 显示 4px 绯红左端点。
    static FrameworkElement LinearGauge(Period w, bool light, bool stale) {
        bool empty = w.LeftPercent == 0;
        double pct = w.LeftPercent.HasValue ? Math.Max(0, Math.Min(100, w.LeftPercent.Value)) : 0;
        var track = new Border {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = Ink(BarTrackColor(w, light, stale)),
            SnapsToDevicePixels = true
        };
        if (pct > 0) {
            var glint = new Border {
                Height = 1,
                Margin = new Thickness(1.5, 0.5, 1.5, 0),
                CornerRadius = new CornerRadius(0.5),
                VerticalAlignment = VerticalAlignment.Top,
                Background = Ink(light ? "#48FFFFFF" : "#38FFFFFF")
            };
            var fill = new Border {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = BarLinearFill(w, light, stale),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = glint
            };
            track.Child = fill;
            track.SizeChanged += (s, e) => {
                double full = e.NewSize.Width;
                fill.Width = Math.Max(4, full * pct / 100.0);
            };
        } else if (empty) {
            track.Child = new Border {
                Width = 4, Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = Ink(BarArcColor(w, true, light, stale)),
                HorizontalAlignment = HorizontalAlignment.Left
            };
        }
        return track;
    }

    // 瑞士网格直线样式：精确行高排版（13 + 2 + 13 + 3 + 4 = 35px，居中于 40px 胶囊内），
    // 确保 4px 进度条完整浮现、上下留白均衡，零裁切、零解码负担。
    FrameworkElement BarAccountLinear(Account a, double width, double height, bool light) {
        var periods = Windows(a);
        bool stale = IsStaleAccount(a);
        var primaryInk = light ? "#111318" : "#F5F7FA";
        var secondaryInk = light ? "#5E6470" : "#9CA1AC";

        var stack = new StackPanel {
            Margin = new Thickness(9, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        // 第一行：账号名 + 尾号（紧随名称，统一 13px 精确行高）
        var header = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left, Height = 13 };
        string suffix = a.pin != null && a.pin.Length >= 4 ? a.pin.Substring(a.pin.Length - 4) : "";
        if (suffix.Length > 0) {
            var suf = Label(suffix, 9.8, secondaryInk);
            suf.LineHeight = 13;
            suf.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            suf.Margin = new Thickness(4, 0, 0, 0);
            DockPanel.SetDock(suf, Dock.Right);
            header.Children.Add(suf);
        }
        if (stale) {
            var dot = new Ellipse {
                Width = 5, Height = 5,
                Fill = Ink(light ? "#9CA3AF" : "#7D828C"),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(dot, Dock.Left);
            header.Children.Add(dot);
        }
        var title = Label(a.name ?? a.provider, 11, stale ? secondaryInk : primaryInk);
        title.FontWeight = FontWeights.SemiBold;
        title.LineHeight = 13;
        title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        header.Children.Add(title);
        stack.Children.Add(header);

        // 第二/三行：周期标签数值 + 正下方对齐的 4px 胶囊进度条（或余额与统一基线饰条）
        if (periods.Length == 0) {
            var balRow = new DockPanel { Margin = new Thickness(0, 2, 0, 0), Height = 13 };
            var tag = Label("余额", 10, secondaryInk);
            tag.LineHeight = 13;
            tag.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            var bal = Label(a.balance, 11, stale ? secondaryInk : primaryInk);
            bal.FontWeight = FontWeights.Bold;
            bal.LineHeight = 13;
            bal.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            Typography.SetNumeralAlignment(bal, FontNumeralAlignment.Tabular);
            DockPanel.SetDock(bal, Dock.Right);
            balRow.Children.Add(bal);
            balRow.Children.Add(tag);
            stack.Children.Add(balRow);
            stack.Children.Add(new Border {
                Height = 4, Margin = new Thickness(0, 3, 0, 0),
                CornerRadius = new CornerRadius(2),
                Background = Ink(stale ? (light ? "#18000000" : "#22FFFFFF") : (light ? "#2816A34A" : "#3030D158"))
            });
        } else {
            int cols = Math.Min(2, periods.Length);
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            for (int i = 0; i < cols; i++) {
                if (i > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(9) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            for (int i = 0; i < cols; i++) {
                var w = periods[i];
                var cell = new StackPanel();
                var topLine = new DockPanel { Height = 13 };
                var num = Label(Percent(w), 10.8, BarValueColor(w, light, stale));
                num.FontWeight = FontWeights.Bold;
                num.LineHeight = 13;
                num.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                Typography.SetNumeralAlignment(num, FontNumeralAlignment.Tabular);
                DockPanel.SetDock(num, Dock.Right);
                topLine.Children.Add(num);
                var tag = Label(ShortName(w.name), 9.8, secondaryInk);
                tag.LineHeight = 13;
                tag.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                tag.Margin = new Thickness(0, 0, 2, 0);
                topLine.Children.Add(tag);
                cell.Children.Add(topLine);

                var gauge = LinearGauge(w, light, stale);
                gauge.Margin = new Thickness(0, 3, 0, 0);
                cell.Children.Add(gauge);

                Grid.SetColumn(cell, i * 2);
                grid.Children.Add(cell);
            }
            stack.Children.Add(grid);
        }

        return new Border {
            Width = width,
            Height = height,
            Child = stack,
            Background = Brushes.Transparent
        };
    }

    // 空位只能放一个读数时，显示当前账号剩余最少的周期；完整信息仍可悬停或单击查看。
    FrameworkElement CompactAccount(Account a, double width, bool light, int page, bool showPage) {
        Period lowest = null;
        foreach (var w in Windows(a)) {
            if (w.LeftPercent.HasValue && (lowest == null || w.LeftPercent < lowest.LeftPercent)) lowest = w;
        }
        bool stale = IsStaleAccount(a);
        string muted = light ? "#595F69" : "#C7C7CC";
        string value = lowest != null ? Percent(lowest) : a.balance ?? "—";
        string color = lowest != null ? BarValueColor(lowest, light, stale) : stale ? muted : light ? "#111318" : "#F5F7FA";
        var stack = new StackPanel { Width = width, VerticalAlignment = VerticalAlignment.Center };
        string name = showPage ? (page + 1) + "/" + visible.Length : a.name ?? a.provider;
        var header = Label(name, 10, muted);
        header.TextAlignment = TextAlignment.Center;
        header.LineHeight = 12;
        header.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        stack.Children.Add(header);
        if (lowest != null && width >= 72 && !String.IsNullOrEmpty(lowest.name) && ShortName(lowest.name).Length <= 3)
            value = ShortName(lowest.name) + "  " + value;
        var number = Label(value, 11, color);
        number.TextAlignment = TextAlignment.Center;
        number.FontWeight = FontWeights.SemiBold;
        number.LineHeight = 14;
        number.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        stack.Children.Add(number);
        return stack;
    }

    FrameworkElement BarAccount(Account a, double width, double height, bool light) {
        if (taskbarLinear) return BarAccountLinear(a, width, height, light);
        var periods = Windows(a);
        bool stale = IsStaleAccount(a);
        var primaryInk = light ? "#111318" : "#F5F7FA";
        var secondaryInk = light ? "#5E6470" : "#9CA1AC";

        var row = new DockPanel {
            Margin = new Thickness(7, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        // 左侧视觉锚点：双环 / 单环 / 余额微章，统一 27×27 光学占位，确保节奏绝对齐整。
        var visualBox = new Grid {
            Width = 27, Height = 27,
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        if (periods.Length == 0) {
            var badge = new Border {
                Width = 24, Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = Ink(light ? "#1416A34A" : "#1E30D158"),
                BorderBrush = Ink(light ? "#4816A34A" : "#5530D158"),
                BorderThickness = new Thickness(1.4),
                Child = new TextBlock {
                    Text = CurrencyGlyph(a.balance),
                    FontSize = 11.5, FontWeight = FontWeights.SemiBold,
                    Foreground = Ink(stale ? secondaryInk : (light ? "#15803D" : "#4ADE80")),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            visualBox.Children.Add(badge);
        } else if (periods.Length == 1) {
            var w = periods[0];
            bool empty = w.LeftPercent == 0;
            visualBox.Children.Add(RingArc(24, 2.7, w.LeftPercent,
                BarArcColor(w, true, light, stale), BarTrackColor(w, light, stale), 1, empty));
        } else {
            // 精密同心双环：外环 27px、内环 18.2px、线宽 2.6px，翡翠绿系双明度分层。
            var w0 = periods[0];
            var w1 = periods[1];
            visualBox.Children.Add(RingArc(27, 2.6, w0.LeftPercent,
                BarArcColor(w0, true, light, stale), BarTrackColor(w0, light, stale), 1, w0.LeftPercent == 0));
            visualBox.Children.Add(RingArc(18.2, 2.6, w1.LeftPercent,
                BarArcColor(w1, false, light, stale), BarTrackColor(w1, light, stale), 1, w1.LeftPercent == 0));
        }
        DockPanel.SetDock(visualBox, Dock.Left);
        row.Children.Add(visualBox);

        // 右侧双行信息：统一字号基线，尾号自然紧随名称且在窄槽下优先保留尾号。
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

        // 第一行：账号名 + 尾号
        var header = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left };
        string suffix = a.pin != null && a.pin.Length >= 4 ? a.pin.Substring(a.pin.Length - 4) : "";
        if (suffix.Length > 0) {
            var suf = Label(suffix, 10, secondaryInk);
            suf.Margin = new Thickness(4, 0.5, 0, 0);
            DockPanel.SetDock(suf, Dock.Right);
            header.Children.Add(suf);
        }
        if (stale) {
            var dot = new Ellipse {
                Width = 5, Height = 5,
                Fill = Ink(light ? "#9CA3AF" : "#7D828C"),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(dot, Dock.Left);
            header.Children.Add(dot);
        }
        var title = Label(a.name ?? a.provider, 11.2, stale ? secondaryInk : primaryInk);
        title.FontWeight = FontWeights.SemiBold;
        header.Children.Add(title);
        text.Children.Add(header);

        // 第二行：周期数值
        var values = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 0) };
        if (periods.Length == 0) {
            var bal = Label(a.balance, 11.5, stale ? secondaryInk : primaryInk);
            bal.FontWeight = FontWeights.Bold;
            Typography.SetNumeralAlignment(bal, FontNumeralAlignment.Tabular);
            values.Children.Add(bal);
        } else {
            for (int i = 0; i < Math.Min(2, periods.Length); i++) {
                var w = periods[i];
                var tag = Label(ShortName(w.name), 10, secondaryInk);
                tag.Margin = new Thickness(i > 0 ? 7.5 : 0, 0.5, 3, 0);
                values.Children.Add(tag);

                var num = Label(Percent(w), 11.2, BarValueColor(w, light, stale));
                num.FontWeight = FontWeights.Bold;
                Typography.SetNumeralAlignment(num, FontNumeralAlignment.Tabular);
                values.Children.Add(num);
            }
        }
        text.Children.Add(new Viewbox {
            Child = values,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left
        });
        row.Children.Add(text);

        return new Border {
            Width = width,
            Height = height,
            Child = row,
            Background = Brushes.Transparent
        };
    }

    // Apple HUD 风格任务栏悬停卡片：展示所有账号的完整周期、重置倒计时与余额。
    ToolTip BuildBarToolTip(bool light, bool hasOverflow) {
        var bg = Ink(light ? "#F8FBFBFD" : "#F5202126");
        var rim = Ink(light ? "#20000000" : "#26FFFFFF");
        var primary = light ? "#17181C" : "#F7F8FA";
        var secondary = light ? "#50515A" : "#B9BBC5";
        var resetDetail = light ? "#41424B" : "#D2D4DC";
        var expiredInk = light ? "#9A5700" : "#FFD37A";

        var body = new StackPanel { MinWidth = 220 };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var headTitle = Label("剩余额度", 11.5, primary);
        headTitle.FontWeight = FontWeights.SemiBold;
        var headStatus = Label(status.Text, 10.5, secondary);
        DockPanel.SetDock(headStatus, Dock.Right);
        head.Children.Add(headStatus);
        head.Children.Add(headTitle);
        body.Children.Add(head);

        for (int idx = 0; idx < visible.Length; idx++) {
            var a = visible[idx];
            bool stale = IsStaleAccount(a);
            var block = new StackPanel {
                Margin = new Thickness(0, idx == 0 ? 0 : 6, 0, 0)
            };
            if (idx > 0) {
                body.Children.Add(new Border {
                    Height = 1, Margin = new Thickness(0, 6, 0, 0),
                    Background = Ink(light ? "#12000000" : "#14FFFFFF"),
                    SnapsToDevicePixels = true
                });
            }
            string suffix = AccountSuffix(a);
            var nameLine = Label((a.name ?? a.provider) + suffix + (stale ? " · 旧读数" : ""), 11, primary);
            nameLine.FontWeight = FontWeights.SemiBold;
            block.Children.Add(nameLine);

            foreach (var w in Windows(a)) {
                var pLine = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
                DateTime resetLocal;
                bool hasReset = TryResetTime(w.resetsAt, out resetLocal);
                var reset = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                var resetDate = Label(ResetWide(w.name, w.resetsAt), 11.2, hasReset ? primary : secondary);
                resetDate.TextAlignment = TextAlignment.Right;
                resetDate.FontWeight = hasReset ? FontWeights.SemiBold : FontWeights.Normal;
                Typography.SetNumeralAlignment(resetDate, FontNumeralAlignment.Tabular);
                reset.Children.Add(resetDate);
                if (hasReset) {
                    bool resetPassed = resetLocal <= DateTime.Now;
                    var resetIn = Label(Reset(w.resetsAt), 10.3, resetPassed ? expiredInk : resetDetail);
                    resetIn.TextAlignment = TextAlignment.Right;
                    resetIn.FontWeight = FontWeights.Medium;
                    Typography.SetNumeralAlignment(resetIn, FontNumeralAlignment.Tabular);
                    reset.Children.Add(resetIn);
                }
                DockPanel.SetDock(reset, Dock.Right);
                pLine.Children.Add(reset);

                var leftPart = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var pName = Label(ShortName(w.name), 10.5, secondary);
                pName.Width = 26;
                var pVal = Label(Percent(w), 11, BarValueColor(w, light, stale));
                pVal.FontWeight = FontWeights.SemiBold;
                Typography.SetNumeralAlignment(pVal, FontNumeralAlignment.Tabular);
                leftPart.Children.Add(pName);
                leftPart.Children.Add(pVal);
                pLine.Children.Add(leftPart);
                block.Children.Add(pLine);
            }
            if (!String.IsNullOrWhiteSpace(a.balance)) {
                var bLine = new DockPanel { Margin = new Thickness(0, 2.5, 0, 0) };
                var bTag = Label("余额", 10.5, secondary);
                var bVal = Label(a.balance, 11, primary);
                bVal.FontWeight = FontWeights.SemiBold;
                Typography.SetNumeralAlignment(bVal, FontNumeralAlignment.Tabular);
                DockPanel.SetDock(bVal, Dock.Right);
                bLine.Children.Add(bVal);
                bLine.Children.Add(bTag);
                block.Children.Add(bLine);
            }
            body.Children.Add(block);
        }

        if (visible.Length == 0) {
            body.Children.Add(Label(status.Text.StartsWith("离线") ? "网关离线，等待重连" : "暂无可显示额度", 11, secondary));
        }

        body.Children.Add(new Border {
            Height = 1, Margin = new Thickness(0, 7, 0, 5),
            Background = Ink(light ? "#12000000" : "#14FFFFFF"),
            SnapsToDevicePixels = true
        });
        string hint = hasOverflow
            ? "单击展开卡片 · 左右拖动换位 · 滚轮切换账号 · 上拖回桌面"
            : "单击展开卡片 · 左右拖动换位 · 上拖回桌面 · 右键菜单";
        body.Children.Add(Label(hint, 10, secondary));

        var cardBorder = new Border {
            Background = bg,
            BorderBrush = rim,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(10, 6, 10, 12),
            Child = body,
            SnapsToDevicePixels = true
        };
        var shadow = new DropShadowEffect {
            Color = Colors.Black, BlurRadius = 16, ShadowDepth = 3, Direction = 270,
            Opacity = light ? 0.11 : 0.38
        };
        shadow.Freeze();
        cardBorder.Effect = shadow;

        var tpl = new ControlTemplate(typeof(ToolTip));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        tpl.VisualTree = cp;

        return new ToolTip {
            Template = tpl,
            HasDropShadow = false,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Placement = PlacementMode.Top,
            VerticalOffset = -4,
            Content = cardBorder,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI")
        };
    }

    void RenderBars() {
        foreach (var inst in bars.Values.ToArray()) RenderBar(inst, false);
    }

    void RenderBar(BarInstance inst, bool force) {
        if (inst == null || inst.Source == null || inst.Source.IsDisposed || inst.Root == null) return;
        var size = inst.Source.CompositionTarget != null
            ? inst.Source.CompositionTarget.TransformFromDevice.Transform(new Point(inst.Slot.Width, inst.Slot.Height))
            : new Point(inst.Slot.Width / inst.Scale, inst.Slot.Height / inst.Scale);

        double[] widths; int badgeWidth;
        BarLayout(size.X, visible, inst.PageOffset, taskbarLinear, out widths, out badgeWidth);
        int count = inst.VisibleCount = widths.Length;
        int maxOffset = visible.Length - count;
        if (inst.PageOffset > maxOffset) inst.PageOffset = maxOffset;

        string key = (lightBar ? "L|" : "D|") + (taskbarLinear ? "B|" : "R|") +
            Math.Round(size.X) + "x" + Math.Round(size.Y) +
            "|" + inst.PageOffset + "|" + lastView;
        if (!force && inst.LastRenderKey == key) return;
        inst.LastRenderKey = key;

        double height = Math.Min(size.Y, Math.Max(37, Math.Min(42, size.Y - 6)));
        var strip = new StackPanel {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var dividerInk = count > 1 ? FeatheredDivider(lightBar) : null;
        if (visible.Length == 0) {
            string empty = availableAccounts.Length > 0 ? "已隐藏" : status.Text.StartsWith("离线") ? "离线" : status.Text.StartsWith("正在") ? "读取中" : "无额度";
            strip.Children.Add(Label(empty, 11.5, lightBar ? "#5A5A60" : "#C7C7CC"));
        } else {
            for (int i = 0; i < count && inst.PageOffset + i < visible.Length; i++) {
                if (i > 0) {
                    strip.Children.Add(new Border {
                        Width = 1, Height = 22,
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = dividerInk,
                        SnapsToDevicePixels = true
                    });
                }
                int index = inst.PageOffset + i;
                bool compact = widths[i] < MinAccountWidth(taskbarLinear) || (taskbarLinear && height < 37);
                strip.Children.Add(compact ? CompactAccount(visible[index], widths[i], lightBar, index, maxOffset > 0 && badgeWidth == 0)
                    : BarAccount(visible[index], widths[i], height - 2, lightBar));
            }
            if (badgeWidth > 0) {
                int hiddenCount = visible.Length - count;
                string badgeText = inst.PageOffset > 0
                    ? (inst.PageOffset + 1) + "/" + (maxOffset + 1)
                    : "+" + hiddenCount;
                var badge = new Border {
                    CornerRadius = new CornerRadius(9),
                    Width = badgeWidth - 6,
                    Padding = new Thickness(0, 2, 0, 2),
                    Margin = new Thickness(2, 0, 4, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = Ink(lightBar ? "#10000000" : "#16FFFFFF"),
                    Child = new TextBlock {
                        Text = badgeText,
                        TextAlignment = TextAlignment.Center,
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Ink(lightBar ? "#515154" : "#C7C7CC"),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                strip.Children.Add(badge);
            }
        }


        // 双层通透玻璃容器：底层常驻极淡通透玻璃与顶部天光细边，上层承载悬停/拖拽时的光学点亮效果。
        var hoverLayer = new Border {
            Background = LiquidGlassFill(lightBar, true),
            BorderBrush = LiquidGlassRim(lightBar, true),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Opacity = 0,
            IsHitTestVisible = false,
            SnapsToDevicePixels = true
        };
        var contentHost = new Grid();
        contentHost.Children.Add(hoverLayer);
        contentHost.Children.Add(new Border {
            Padding = new Thickness(3, 0, 3, 0),
            Child = strip
        });

        var panel = new Border {
            Child = contentHost,
            Width = Math.Floor(size.X),
            Background = LiquidGlassFill(lightBar, false),
            BorderBrush = LiquidGlassRim(lightBar, false),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Height = height,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true
        };
        bool overflow = maxOffset > 0;
        if (inst.Root.ToolTip == null || inst.TipView != lastView || inst.TipLight != lightBar || inst.TipOverflow != overflow) {
            inst.Root.ToolTip = BuildBarToolTip(lightBar, overflow);
            inst.TipView = lastView;
            inst.TipLight = lightBar;
            inst.TipOverflow = overflow;
        }

        inst.HoverOverlay = hoverLayer;
        AnimateBarChrome(inst, true);
        inst.Root.Children.Clear();
        inst.Root.Children.Add(panel);
    }
}

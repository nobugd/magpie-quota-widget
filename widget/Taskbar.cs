using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

partial class Widget {
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    readonly Forms.MenuItem taskbarMenu = new Forms.MenuItem("嵌入任务栏");
    readonly DispatcherTimer barTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
    HwndSource bar;
    Rect barSlot;
    Rect[] gaps;
    NativeRect barBounds;
    double? barPreference;
    Grid barRoot;
    int downX, grabOffset;
    bool movingBar;

    bool DropOnTaskbar() {
        NativeRect bounds;
        CursorPoint p;
        if (!GetCursorPos(out p) || !GetWindowRect(FindWindow("Shell_TrayWnd",null),out bounds) ||
            p.X < bounds.Left || p.X >= bounds.Right || p.Y < bounds.Top || p.Y >= bounds.Bottom) return false;
        SetPosition(pressLeft,pressTop);
        barPreference = (double)(p.X-bounds.Left)/(bounds.Right-bounds.Left);
        SetTaskbar(true);
        return true;
    }
    bool probing, barHidden, lightBar;

    // Windows 的任务栏跟随系统模式，可能与应用模式不同。
    static bool SystemLight() {
        return Equals(Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme", 1), 1);
    }

    void OpenWidgetMenu(object sender, System.Windows.Input.MouseButtonEventArgs e) {
        e.Handled = true;
        bool embedded = sender == barRoot;
        bool light = SystemLight();
        var menu = new ContextMenu {
            PlacementTarget = (UIElement)sender,
            Placement = embedded ? System.Windows.Controls.Primitives.PlacementMode.Top : System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            HorizontalOffset = embedded ? Math.Max(0,(barRoot.ActualWidth-168)/2) : 0,
            Background = Ink(light ? "#FAFAFA" : "#292929"), Foreground = Ink(light ? "#202020" : "#F5F5F5"),
            BorderBrush = Ink(light ? "#D0D0D0" : "#454545"), Padding = new Thickness(3), MinWidth = 168
        };
        var switchMode = new MenuItem { Header = embedded ? "返回桌面悬浮窗" : "嵌入任务栏" };
        switchMode.Click += (s,args) => Dispatcher.BeginInvoke(new Action(() => {
            if (embedded) Reveal(); else SetTaskbar(true);
        }));
        menu.Items.Add(switchMode);
        if (embedded) {
            var reset = new MenuItem { Header = "恢复默认位置" };
            reset.Click += (s,args) => {
                barPreference = null;
                SavePosition(Left,Top);
                LocateBar();
            };
            menu.Items.Add(reset);
        } else {
            var pin = new MenuItem { Header = "钉住并穿透" };
            pin.Click += (s,args) => TogglePass();
            menu.Items.Add(pin);
        }
        menu.Items.Add(new Separator());
        var hide = new MenuItem { Header = "隐藏到托盘" };
        hide.Click += (s,args) => Dispatcher.BeginInvoke(new Action(ToggleVisibility));
        menu.Items.Add(hide);
        menu.IsOpen = true;
    }

    void InitTaskbar(bool restore) {
        barTimer.Tick += (s,e) => LocateBar();
        taskbarMenu.Click += (s,e) => SetTaskbar(!taskbarMenu.Checked);
        if (restore) Loaded += (s,e) => SetTaskbar(true);
        Closed += (s,e) => { barTimer.Stop(); RemoveBar(); };
    }

    void SetTaskbar(bool enabled) {
        if (enabled && passMenu.Checked) TogglePass();
        if (passMenu.Checked) return;
        taskbarMenu.Checked = enabled;
        passMenu.Enabled = ringMenu.Enabled = topMenu.Enabled = !enabled;
        barHidden = false;
        if (enabled) {
            FinishSlide();
            barTimer.Start();
            LocateBar();
        } else {
            barTimer.Stop();
            RemoveBar();
            Show();
            AlignEdge();
        }
        SavePosition(Left, Top);
    }

    void ToggleVisibility() {
        if (!taskbarMenu.Checked) { if (IsVisible) Hide(); else Show(); return; }
        barHidden = !barHidden;
        if (barHidden) { barTimer.Stop(); RemoveBar(); Hide(); }
        else { barTimer.Start(); LocateBar(); }
    }

    void RemoveBar() {
        if (barRoot != null && barRoot.IsMouseCaptured) barRoot.ReleaseMouseCapture();
        barRoot = null;
        if (bar != null) { bar.Dispose(); bar = null; }
    }

    // UI Automation 返回物理屏幕坐标。天气按钮的命中范围通常比图标宽得多。
    static Rect[] FreeSlots(IntPtr parent, NativeRect r, double scale) {
        int height = r.Bottom-r.Top;
        if (r.Right-r.Left <= height || height < 30*scale) return null;
        var frame = AutomationElement.FromHandle(parent).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "TaskbarFrame"));
        if (frame == null) return null;
        var buttons = new System.Collections.Generic.List<Rect>();
        bool start = false;
        var request = new CacheRequest();
        request.Add(AutomationElement.BoundingRectangleProperty);
        request.Add(AutomationElement.AutomationIdProperty);
        using (request.Activate()) {
            foreach (AutomationElement item in frame.FindAll(TreeScope.Children,System.Windows.Automation.Condition.TrueCondition)) {
                var b = item.Cached.BoundingRectangle;
                if (b.IsEmpty || b.Width <= 0 || b.Right <= r.Left || b.Left >= r.Right) continue;
                if (item.Cached.AutomationId == "StartButton") start = true;
                buttons.Add(b);
            }
        }
        if (!start) return null;
        buttons.Sort((a,b) => a.Left.CompareTo(b.Left));
        var slots = new System.Collections.Generic.List<Rect>();
        int inset = (int)Math.Ceiling(6*scale), left = r.Left + inset;
        foreach (var b in buttons) {
            int width = (int)Math.Floor(b.Left)-inset-left;
            if (width >= 96*scale) slots.Add(new Rect(left-r.Left,0,width,height));
            left = Math.Max(left,(int)Math.Ceiling(b.Right)+inset);
        }
        return slots.ToArray();
    }

    // 用任务栏宽度的比例记住首选中心。图标增减时只调整实际位置，空位恢复后可自动归位。
    static Rect FitBar(Rect[] slots, double? center, int accounts, double scale) {
        Rect best = Rect.Empty;
        double score = double.PositiveInfinity;
        foreach (var gap in slots) {
            int count = Math.Max(1,Math.Min(accounts,(int)(gap.Width/(130*scale))));
            double width = Math.Min(gap.Width,Math.Ceiling(count*138*scale));
            double target = center ?? (gap.Left+gap.Right)/2;
            double x = Clamp(Math.Round(target-width/2),gap.Left,gap.Right-width);
            double distance = Math.Abs(x+width/2-target);
            if (distance >= score) continue;
            best = new Rect(x,0,width,gap.Height);
            score = distance;
            if (!center.HasValue) break;
        }
        return best;
    }

    Rect PreferredSlot(double scale) {
        return FitBar(gaps,barPreference*(barBounds.Right-barBounds.Left),visible.Length,scale);
    }

    void MoveBar(Rect slot) {
        bool resize = slot.Size != barSlot.Size;
        barSlot = slot;
        SetWindowPos(bar.Handle,IntPtr.Zero,(int)slot.X,0,(int)slot.Width,(int)slot.Height,0x10);
        if (resize) RenderBar();
    }

    void InitBarInput() {
        barRoot = new Grid { Cursor = System.Windows.Input.Cursors.Hand };
        bar.RootVisual = barRoot;
        barRoot.MouseLeftButtonDown += (s,e) => {
            CursorPoint p;
            if (!GetCursorPos(out p) || !barRoot.CaptureMouse()) return;
            downX = p.X;
            grabOffset = downX-barBounds.Left-(int)(barSlot.X+barSlot.Width/2);
            movingBar = false;
        };
        barRoot.MouseMove += (s,e) => {
            CursorPoint p;
            if (s != barRoot || !barRoot.IsMouseCaptured || !GetCursorPos(out p)) return;
            double scale = bar.CompositionTarget.TransformToDevice.M11;
            if (!movingBar && Math.Abs(p.X-downX) < SystemParameters.MinimumHorizontalDragDistance*scale) return;
            movingBar = true;
            barRoot.Cursor = System.Windows.Input.Cursors.SizeWE;
            var next = FitBar(gaps,p.X-barBounds.Left-grabOffset,visible.Length,scale);
            if (next != barSlot) MoveBar(next);
        };
        barRoot.LostMouseCapture += (s,e) => {
            // 菜单关闭也会冒泡此事件，此时所属的任务栏窗口可能已经被移除。
            if (e.OriginalSource != s || s != barRoot) return;
            barRoot.Cursor = System.Windows.Input.Cursors.Hand;
            if (!movingBar) return;
            movingBar = false;
            barPreference = (barSlot.X+barSlot.Width/2)/(barBounds.Right-barBounds.Left);
            SavePosition(Left,Top);
        };
        barRoot.MouseLeftButtonUp += (s,e) => {
            if (s != barRoot || !barRoot.IsMouseCaptured) return;
            bool click = !movingBar;
            barRoot.ReleaseMouseCapture();
            if (click) Dispatcher.BeginInvoke(new Action(Reveal));
        };
        barRoot.MouseRightButtonUp += OpenWidgetMenu;
    }

    async void LocateBar() {
        if (probing) return;
        probing = true;
        try {
            var parent = FindWindow("Shell_TrayWnd", null);
            double scale = ToDevice(new Point(1,1)).X;
            NativeRect bounds;
            Rect[] available = null;
            if (GetWindowRect(parent,out bounds)) {
                try { available = await Task.Run(() => FreeSlots(parent,bounds,scale)); }
                catch (ElementNotAvailableException) { }
                catch (ArgumentException) { }
                catch (COMException) { }
                catch (InvalidOperationException) { }
            }
            if (!barTimer.IsEnabled || parent != FindWindow("Shell_TrayWnd", null)) return;
            if (available != null && available.Length > 0) {
                gaps = available;
                barBounds = bounds;
                var slot = PreferredSlot(scale);
                bool light = SystemLight();
                bool themeChanged = light != lightBar;
                lightBar = light;
                if (bar != null && !bar.IsDisposed && bar.Handle != IntPtr.Zero) {
                    if (movingBar) slot = FitBar(gaps,barSlot.X+barSlot.Width/2,visible.Length,scale);
                    bool resize = slot.Size != barSlot.Size;
                    if (slot != barSlot) MoveBar(slot);
                    else SetWindowPos(bar.Handle, IntPtr.Zero, 0,0,0,0, 0x13);
                    if (themeChanged && !resize) RenderBar();
                    return;
                }
                RemoveBar();
                barSlot = slot;
                try {
                    bar = new HwndSource(new HwndSourceParameters("Magpie Quota") {
                        ParentWindow = parent, WindowStyle = 0x50000000, // WS_CHILD | WS_VISIBLE
                        ExtendedWindowStyle = 0x08000000, UsesPerPixelTransparency = true,
                        PositionX = (int)slot.X, PositionY = 0, Width = (int)slot.Width, Height = (int)slot.Height
                    });
                    InitBarInput();
                    RenderBar();
                    SetWindowPos(bar.Handle, IntPtr.Zero, 0,0,0,0, 0x13);
                    Hide();
                    return;
                } catch (System.ComponentModel.Win32Exception) { RemoveBar(); }
            }
            SetTaskbar(false);
            tray.ShowBalloonTip(3000, "额度悬浮窗", "未找到可用的任务栏空位，已恢复桌面显示。", Forms.ToolTipIcon.Info);
        } finally { probing = false; }
    }

    static string BarColor(Period period, bool outer, bool light) {
        if (!period.LeftPercent.HasValue) return light ? "#50565F" : "#B2BAC6";
        string color = QuotaColor(period, outer ? (light ? "#006354" : "#62E8C2") : (light ? "#154E99" : "#8ABFFF"));
        if (color == Critical) return light ? "#B31327" : "#FF8689";
        if (color == Warning && light) return "#914400";
        return color;
    }

    static FrameworkElement BarAccount(Account a, double width, double height, bool divider, bool light) {
        var periods = Windows(a);
        var row = new DockPanel { Margin = new Thickness(7,0,7,0), VerticalAlignment = VerticalAlignment.Center };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var values = new StackPanel { Orientation = Orientation.Horizontal };
        if (periods.Length == 0) {
            values.Children.Add(Label(a.balance,13,light ? "#20242A" : "#FFFFFF"));
        } else {
            double size = Math.Min(34,height-6);
            var rings = new Grid { Width = size, Height = size, Margin = new Thickness(0,0,7,0) };
            for (int i = 0; i < Math.Min(2,periods.Length); i++) {
                var w = periods[i];
                string color = BarColor(w,i == 0,light);
                rings.Children.Add(Dial(size-i*11,3.5,w,color,true));
                var value = Label(ShortName(w.name) + " " + Percent(w),12,color);
                value.FontWeight = FontWeights.SemiBold;
                if (i > 0) value.Margin = new Thickness(7,0,0,0);
                values.Children.Add(value);
            }
            row.Children.Add(rings);
        }
        foreach (var line in new FrameworkElement[] { AccountLabel(a,11,light), values })
            text.Children.Add(new Viewbox { Child = line, StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left });
        row.Children.Add(text);
        return new Border { Width = width, Child = row, BorderBrush = Ink(light ? "#30000000" : "#35FFFFFF"),
            BorderThickness = new Thickness(divider ? 1 : 0,0,0,0) };
    }

    void RenderBar() {
        if (bar == null || bar.IsDisposed) return;
        var size = bar.CompositionTarget.TransformFromDevice.Transform(new Point(barSlot.Width,barSlot.Height));
        var strip = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center };
        int count = Math.Max(1, Math.Min(visible.Length, (int)(size.X/130)));
        double width = Math.Min(160, Math.Floor(size.X/count));
        double height = Math.Min(42,size.Y-2);
        for (int i = 0; i < count && i < visible.Length; i++)
            strip.Children.Add(BarAccount(visible[i],width,height,i > 0,lightBar));
        string details = String.Join("\n",visible.Select(a => (a.name ?? a.provider) + AccountSuffix(a) + "  " +
            String.Join("  ", Windows(a).Select(w => ShortName(w.name) + " " + Percent(w))) + "  " + a.balance));
        if (visible.Length == 0) strip.Children.Add(new Border { Padding = new Thickness(8,4,8,4),
            Child = Label(status.Text.StartsWith("离线") ? "额度离线" : "暂无额度",12,lightBar ? "#20242A" : "#FFFFFF") });
        // 分层窗口 alpha 为零的区域会穿透鼠标，保留 1/255 让账号间隙也可以拖动和右键。
        var idle = Ink(lightBar ? "#01FFFFFF" : "#01000000");
        var hover = Ink(lightBar ? "#65FFFFFF" : "#20FFFFFF");
        var panel = new Border { Child = strip, Background = idle, CornerRadius = new CornerRadius(6),
            Height = height, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        panel.MouseEnter += (s,e) => panel.Background = hover;
        panel.MouseLeave += (s,e) => panel.Background = idle;
        panel.ToolTip = status.Text + " · 左右拖动换位置，单击返回桌面，右键打开菜单\n外环对应第一项，内环对应第二项\n" + details.TrimEnd();
        barRoot.Children.Clear();
        barRoot.Children.Add(panel);
    }
}

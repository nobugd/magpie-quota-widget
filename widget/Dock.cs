using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Forms = System.Windows.Forms;

partial class Widget {
    public class Position {
        public string edge { get; set; }
        public bool ring { get; set; }
        public bool? peekFade { get; set; }
        public bool taskbar { get; set; }
        public double? taskbarX { get; set; }
        public bool? taskbarAll { get; set; }
        public string taskbarStyle { get; set; }
        public string taskbarScreen { get; set; }
        public System.Collections.Generic.Dictionary<string, double> taskbarSlots { get; set; }
        public double x { get; set; }
        public double y { get; set; }
    }
    readonly string positionFile = System.IO.Path.Combine(state, "position.json");
    readonly Forms.MenuItem passMenu = new Forms.MenuItem("钉住置顶并穿透");
    readonly Forms.MenuItem peekMenu = new Forms.MenuItem("钉住时鼠标靠近渐隐") { Checked = true };
    readonly Forms.MenuItem topMenu = new Forms.MenuItem("切换置顶");
    Button cardPin, previewPin;
    Window pinTarget;
    readonly Forms.MenuItem ringMenu = new Forms.MenuItem("侧边仅显示最低额度");
    Border card;
    Account[] visible = new Account[0];
    string edge = "";
    bool dragging;   // 已超过拖动阈值，窗口正在跟随指针
    bool pressing;   // 已按下但尚未超过拖动阈值，松手仍按单击处理
    bool sliding;    // 松手吸附或方向键贴边时的缓动动画
    Point pressCursor, pressPoint;
    Point lastDragCursor;
    DateTime lastDragTime;
    double dragSpeed; // 拖动瞬时平滑速度（DIP/ms），用于区分跨屏快划与交界处慢贴边
    double pressLeft, pressTop;
    double rawLeft, rawTop; // 未叠加磁吸位移的窗口坐标，用于松手时判断目标边
    // 外缘 36px 磁吸；多屏公共边慢速靠近 22px 也可柔和吸附，快速划过则零阻力直通跨屏。
    const double SnapZone = 36;
    const double SharedSnapZone = 22;
    const double SharedFastSpeed = 0.58;
    const double SlideMs = 210;
    // 拖拽时在目标边缘显示的落点轮廓（独立透明置顶窗，完全穿透鼠标）。
    Window snapHint;
    Grid snapHost;
    Border snapOutline;
    Ellipse snapRing;
    string snapTarget = "";
    string hintKey = "";
    double hintW, hintH, hintRadius;
    bool hintRing;
    // 缓动动画的起止位置与起始渲染时间。
    double slideFromL, slideFromT, slideToL, slideToT;
    TimeSpan slideStart = TimeSpan.MinValue;
    // 设置页给出的背景浓度；拖拽时会再乘上一个轻微提亮系数，制造被拿起的通透感。
    double tint = 1;

    [StructLayout(LayoutKind.Sequential)] struct CursorPoint { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo {
        public int cbSize;
        public NativeRect Monitor, Work;
        public int Flags;
    }
    delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref NativeRect rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out CursorPoint point);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(CursorPoint point, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", SetLastError=true)] static extern int SetWindowLong(IntPtr window, int index, int style);

    void InitDock() {
        Content = card;
        bool restoreBar = false;
        try {
            if (File.Exists(positionFile)) {
                var p = json.Deserialize<Position>(File.ReadAllText(positionFile));
                if (p != null && new[] {"", "Top", "Bottom", "Left", "Right"}.Contains(p.edge)) {
                    edge = p.edge;
                    restoreBar = p.taskbar;
                    taskbarAllScreens = p.taskbarAll ?? false;
                    taskbarLinear = p.taskbarStyle != "ring";
                    taskbarScreen = p.taskbarScreen;
                    barSlotsPref = p.taskbarSlots != null
                        ? new System.Collections.Generic.Dictionary<string, double>(p.taskbarSlots)
                        : new System.Collections.Generic.Dictionary<string, double>();
                    barPreference = p.taskbarX;
                    ringMenu.Checked = p.ring;
                    peekMenu.Checked = p.peekFade ?? true;
                    Left = p.x;
                    Top = p.y;
                }
            }
        } catch (Exception) { status.Text = "位置读取失败"; }
        InitTaskbar(restoreBar);
        Deactivated += (s,e) => {
            if (barPopover && !dragging) ClosePopover();
        };
        LocationChanged += (s,e) => SyncPin();
        IsVisibleChanged += (s,e) => {
            SyncPeek();
            if (IsVisible) Dispatcher.BeginInvoke(new Action(SyncPin));
            else {
                if (pressing || dragging) AbortDrag();
                CancelSlide();
                HideSnapHint(true);
                SyncPin();
            }
        };
        Closed += (s,e) => {
            StopPeek();
            CancelSlide();
            if (snapHint != null) {
                snapHint.BeginAnimation(Window.OpacityProperty, null);
                snapHint.Close();
                snapHint = null;
            }
        };
        // 托盘、快捷键和图钉共用同一开关，避免状态不一致。
        passMenu.Click += (s,e) => TogglePass();
        peekMenu.Click += (s,e) => {
            peekMenu.Checked = !peekMenu.Checked;
            SyncPeek();
            SavePosition(Left, Top);
        };
        ringMenu.Click += (s,e) => {
            ringMenu.Checked = !ringMenu.Checked;
            DockAt(edge);
        };
        // 用隧道事件在 ScrollViewer 等控件消费左键前接管拖动，卡片正文区域也能直接拖；
        // 图钉、滚动条等交互控件仍交给它们自己处理。
        PreviewMouseLeftButtonDown += (s,e) => {
            if (passMenu.Checked || e.LeftButton != MouseButtonState.Pressed || pressing || dragging) return;
            if (InsideInteractive(e.OriginalSource as DependencyObject)) return;
            // 先遵循系统拖动阈值。轻点只展开，不让微小抖动导致位置偏移。
            CancelSlide();
            pressing = true;
            pressPoint = e.GetPosition(this);
            // 用事件自带的指针坐标换算屏幕位置，不读取“当前”光标：
            // 消息稍有延迟时，当前光标可能已经移动，会造成首次拖动偏移。
            var source = PresentationSource.FromVisual(this);
            pressCursor = source == null ? new Point(Left + pressPoint.X, Top + pressPoint.Y)
                : source.CompositionTarget.TransformFromDevice.Transform(PointToScreen(pressPoint));
            lastDragCursor = pressCursor;
            lastDragTime = DateTime.UtcNow;
            dragSpeed = 0;
            pressLeft = Left;
            pressTop = Top;
            CaptureMouse();
        };
        MouseMove += (s,e) => {
            if (!pressing && !dragging) return;
            if (e.LeftButton != MouseButtonState.Pressed) { FinishDrag(); return; }
            var cursor = CursorInDip();
            if (pressing) {
                double dx = cursor.X - pressCursor.X, dy = cursor.Y - pressCursor.Y;
                if (Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(dy) < SystemParameters.MinimumVerticalDragDistance) return;
                pressing = false;
                dragging = true;
                if (barPopover) DetachFromPopover();
                Cursor = Cursors.SizeAll;
                ApplyTint();
            }
            if (dragging) DragAt(cursor);
        };
        MouseLeftButtonUp += (s,e) => {
            if (pressing && !dragging) {
                pressing = false;
                if (IsMouseCaptured) ReleaseMouseCapture();
                if (edge != "") DockAt("");
            } else if (dragging) FinishDrag();
        };
        // 捕获被系统或别的窗口抢走时，也要把窗口稳稳落回最近的边缘或当前位置。
        LostMouseCapture += (s,e) => {
            if (pressing || dragging) FinishDrag();
        };
        // 获取焦点后可用方向键精确选择边缘，避免靠近角落时选错方向。
        PreviewKeyDown += (s,e) => {
            if (e.IsRepeat || (passMenu.Checked && e.Key != Key.P) || pressing || dragging) return;
            if (barPopover) {
                if (e.Key == Key.Escape) { ClosePopover(); e.Handled = true; }
                return;
            }
            if (e.Key == Key.Escape) DockAt("", true);
            else if (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down)
                DockAt(e.Key == Key.Up ? "Top" : e.Key == Key.Down ? "Bottom" : e.Key.ToString(), true);
            else if (e.Key == Key.P) TogglePass();
            else return;
            e.Handled = true;
        };
    }

    // 图钉按钮、滚动条/滑块等交互控件自己处理鼠标，不参与窗口拖动。
    static bool InsideInteractive(DependencyObject source) {
        while (source != null) {
            if (source is System.Windows.Controls.Primitives.ButtonBase ||
                source is System.Windows.Controls.Primitives.Thumb ||
                source is System.Windows.Controls.Primitives.ScrollBar) return true;
            var visual = source as Visual;
            source = visual != null ? VisualTreeHelper.GetParent(visual) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    // 指针在 WPF 逻辑坐标系中的位置。窗口移动后用系统光标计算位移，不依赖会随窗口漂移的控件坐标。
    Point CursorInDip() {
        CursorPoint p;
        if (!GetCursorPos(out p)) return new Point(Left + ActualWidth / 2, Top + ActualHeight / 2);
        var source = PresentationSource.FromVisual(this);
        if (source == null) return new Point(p.X, p.Y);
        return source.CompositionTarget.TransformFromDevice.Transform(new Point(p.X, p.Y));
    }

    static double Clamp(double value, double low, double high) {
        return high < low ? low : Math.Max(low, Math.Min(high, value));
    }

    MonitorInfo GetMonitorInfoSafe(IntPtr monitor) {
        var info = new MonitorInfo { cbSize = Marshal.SizeOf(typeof(MonitorInfo)) };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) info.cbSize = 0;
        return info;
    }

    // WPF 的 Left/Top 使用逻辑像素，而显示器工作区和指针使用物理像素；
    // 统一按当前窗口所在显示器的缩放比例换算，跨显示器时才能得到正确坐标。
    Point ToDevice(Point dip) {
        var source = PresentationSource.FromVisual(this);
        return source == null ? dip : source.CompositionTarget.TransformToDevice.Transform(dip);
    }
    IntPtr MonitorAt(Point dip) {
        Point p = ToDevice(dip);
        var native = new CursorPoint { X = (int)Math.Round(p.X), Y = (int)Math.Round(p.Y) };
        return MonitorFromPoint(native, 2); // MONITOR_DEFAULTTONEAREST：指针落在显示器间隙时也给出最近的屏幕。
    }
    IntPtr MonitorForWindow() {
        return MonitorAt(new Point(Left + ActualWidth / 2, Top + ActualHeight / 2));
    }
    Rect WorkArea(IntPtr monitor) {
        var info = GetMonitorInfoSafe(monitor);
        if (info.cbSize == 0) return SystemParameters.WorkArea;
        var source = PresentationSource.FromVisual(this);
        double sx = 1, sy = 1;
        if (source != null) {
            var fromDevice = source.CompositionTarget.TransformFromDevice;
            sx = fromDevice.M11; sy = fromDevice.M22;
        }
        return new Rect(info.Work.Left * sx, info.Work.Top * sy,
            (info.Work.Right - info.Work.Left) * sx, (info.Work.Bottom - info.Work.Top) * sy);
    }
    // 所有显示器工作区的并集。拖动时限制在这个范围内，既能自由跨屏，又不会掉进任务栏或屏幕外的空隙。
    Rect UnionWorkArea() {
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        MonitorEnumProc collect = delegate(IntPtr monitor, IntPtr hdc, ref NativeRect rect, IntPtr data) {
            var w = WorkArea(monitor);
            left = Math.Min(left, w.Left); top = Math.Min(top, w.Top);
            right = Math.Max(right, w.Right); bottom = Math.Max(bottom, w.Bottom);
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, collect, IntPtr.Zero);
        return right <= left ? SystemParameters.WorkArea : new Rect(left, top, right - left, bottom - top);
    }

    // 共享边表示另一台显示器就在这条边之外。跨屏拖动时这条边不能吸附，否则会被挡在两块屏幕交界处。
    bool SharedEdge(IntPtr monitor, string edge) {
        var info = GetMonitorInfoSafe(monitor);
        if (info.cbSize == 0) return false;
        var b = info.Monitor;
        // 在边的 25%/50%/75% 处各向外取 2 像素探测；只要存在相邻显示器就算共享边。
        for (int i = 1; i <= 3; i++) {
            double t = i * .25;
            int x, y;
            if (edge == "Top") {
                x = b.Left + (int)((b.Right - b.Left) * t); y = b.Top - 2;
            } else if (edge == "Bottom") {
                x = b.Left + (int)((b.Right - b.Left) * t); y = b.Bottom + 2;
            } else if (edge == "Left") {
                x = b.Left - 2; y = b.Top + (int)((b.Bottom - b.Top) * t);
            } else {
                x = b.Right + 2; y = b.Top + (int)((b.Bottom - b.Top) * t);
            }
            IntPtr other = MonitorFromPoint(new CursorPoint { X = x, Y = y }, 0); // MONITOR_DEFAULTTONULL
            if (other != IntPtr.Zero && other != monitor) return true;
        }
        return false;
    }

    // 计算窗口外沿到指针所在显示器工作区四边的距离。越过边缘也算贴边，角落取最靠近的有效边。
    // 外缘使用 SnapZone(36)；多屏共享边在慢速靠近时允许在 sharedZone(22) 内贴边，快速跨屏时传 0 避免阻挡。
    string SnapEdge(double left, double top, double width, double height, Point pointer,
        out double distance, out Rect work, out IntPtr monitor, bool allowShared, double sharedZone, out bool isShared) {
        monitor = MonitorAt(pointer);
        work = WorkArea(monitor);
        double[] values = { top - work.Top, work.Bottom - top - height, left - work.Left, work.Right - left - width };
        string[] names = { "Top", "Bottom", "Left", "Right" };
        bool[] used = new bool[4];
        string pick = "";
        isShared = false;
        double nearest = Math.Max(0, values.Min());
        double maxOvershoot = -Math.Min(width, height) * 0.48;
        for (int n = 0; n < 4; n++) {
            int idx = -1;
            double min = double.MaxValue;
            for (int i = 0; i < 4; i++) {
                if (!used[i] && values[i] < min) { min = values[i]; idx = i; }
            }
            used[idx] = true;
            bool shared = SharedEdge(monitor, names[idx]);
            double limit = shared ? (allowShared ? SnapZone : sharedZone) : SnapZone;
            if (limit <= 0) continue;
            if (min <= limit && (!shared || allowShared || min >= maxOvershoot)) {
                pick = names[idx];
                isShared = shared;
                nearest = Math.Max(0, min);
                break;
            }
        }
        distance = nearest;
        return pick;
    }
    string NearestEdge() {
        double distance; Rect work; IntPtr monitor; bool isShared;
        Point center = new Point(Left + ActualWidth / 2, Top + ActualHeight / 2);
        string name = SnapEdge(Left, Top, ActualWidth, ActualHeight, center, out distance, out work, out monitor, true, SnapZone, out isShared);
        return name;
    }

    void SetPosition(double left, double top) {
        if (Left != left) Left = left;
        if (Top != top) Top = top;
    }

    // 拖动一帧：窗口跟随指针并限制在所有显示器工作区的并集内，靠近有效边缘时施加平滑的磁吸拉力。
    void DragAt(Point cursor) {
        var now = DateTime.UtcNow;
        double dt = (now - lastDragTime).TotalMilliseconds;
        if (dt >= 4) {
            double dist = Math.Sqrt(Math.Pow(cursor.X - lastDragCursor.X, 2) + Math.Pow(cursor.Y - lastDragCursor.Y, 2));
            double inst = dist / dt;
            dragSpeed = dragSpeed * 0.65 + inst * 0.35;
            lastDragCursor = cursor;
            lastDragTime = now;
        }
        double w = ActualWidth, h = ActualHeight;
        var all = UnionWorkArea();
        rawLeft = Clamp(pressLeft + (cursor.X - pressCursor.X), all.Left, all.Right - w);
        rawTop = Clamp(pressTop + (cursor.Y - pressCursor.Y), all.Top, all.Bottom - h);
        // 拖到任意显示器的任务栏上时，直接预览任务栏落点轮廓，不再提示桌面底边吸附。
        if (PreviewTaskbarDrop()) {
            SetPosition(rawLeft, rawTop);
            return;
        }
        string target; double distance; Rect work; IntPtr monitor; bool isShared;
        double sharedZone = dragSpeed <= SharedFastSpeed ? SharedSnapZone : 0;
        target = SnapEdge(rawLeft, rawTop, w, h, cursor, out distance, out work, out monitor, false, sharedZone, out isShared);
        // 越靠近边缘拉力越强，接近边缘时再自然减弱到 0（贴上去时不被拉过头）。
        // 共享边采用更轻柔的微弱引力，仅提供贴合手感、绝不阻拦跨屏拖动。
        double zone = isShared ? SharedSnapZone : SnapZone;
        double pull = 0;
        if (target != "" && distance < zone) {
            double p = 1 - distance / zone;
            double strength = isShared ? .22 : .50;
            pull = distance * strength * p * p * (3 - 2 * p);
        }
        double left = rawLeft, top = rawTop;
        if (target == "Top") top -= pull;
        else if (target == "Bottom") top += pull;
        else if (target == "Left") left -= pull;
        else if (target == "Right") left += pull;
        SetPosition(left, top);
        ShowSnapHint(target, left, top, work, monitor);
    }

    void FinishDrag() {
        if (!pressing && !dragging) return;
        bool wasDragging = dragging;
        pressing = false;
        dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        ClearValue(CursorProperty);
        ApplyTint();
        HideSnapHint(true);
        if (!wasDragging) return;
        if (DropOnTaskbar()) return;
        // 松手后按未叠加磁吸的原始位置判定：仍在有效磁吸区内就吸附到对应显示器的对应边缘。
        string target; double distance; Rect work; IntPtr monitor; bool isShared;
        double sharedZone = dragSpeed <= SharedFastSpeed + 0.12 ? SharedSnapZone : 0;
        target = SnapEdge(rawLeft, rawTop, ActualWidth, ActualHeight, CursorInDip(), out distance, out work, out monitor, false, sharedZone, out isShared);
        DockAt(target, true, monitor);
    }
    void AbortDrag() {
        pressing = false;
        dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        ClearValue(CursorProperty);
        ApplyTint();
        HideSnapHint(true);
    }

    // 拖拽时只预览落点的形状和位置：采用 macOS Sequoia 风格通透银白玻璃落点轮廓。
    void EnsureSnapHint() {
        if (snapHint != null) return;
        var rim = new LinearGradientBrush(Color.FromArgb(225,255,255,255), Color.FromArgb(105,215,230,255), 90);
        rim.Freeze();
        var fill = new SolidColorBrush(Color.FromArgb(30,240,246,255));
        fill.Freeze();
        var glow = new DropShadowEffect { Color = Color.FromRgb(200,222,255), BlurRadius = 18, ShadowDepth = 0, Opacity = .5 };
        glow.Freeze();
        snapOutline = new Border {
            Background = fill, BorderBrush = rim, BorderThickness = new Thickness(1.3),
            Effect = glow, Visibility = Visibility.Collapsed
        };
        snapRing = new Ellipse {
            Fill = fill, Stroke = rim, StrokeThickness = 1.3,
            Effect = glow, Visibility = Visibility.Collapsed
        };
        snapHost = new Grid();
        snapHost.Children.Add(snapOutline);
        snapHost.Children.Add(snapRing);
        snapHint = new Window {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true,
            Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false,
            Topmost = true, IsHitTestVisible = false, Focusable = false, Opacity = 0
        };
        snapHint.SourceInitialized += (s,e) => {
            var hwnd = new WindowInteropHelper(snapHint).Handle;
            // 透明 + 工具窗口 + 不激活：只投影落点轮廓，不抢焦点也不拦截鼠标。
            SetWindowLong(hwnd,-20,GetWindowLong(hwnd,-20)|0x20|0x08000000|0x80);
        };
        snapHint.Content = snapHost;
    }

    // 计算贴到某条边后的实际尺寸，保证落点轮廓与松手后的悬浮窗完全重合。
    void DockMetrics(string next, Rect area, out double w, out double h, out double radius, out bool ring) {
        bool side = next == "Left" || next == "Right";
        ring = side && ringMenu.Checked;
        if (ring) { w = 114; h = 114; radius = 0; return; }
        radius = 24;
        var preview = Strip(side);
        preview.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var pad = side ? new Thickness(10,10,10,12) : new Thickness(13,8,13,8);
        w = side ? 124 : Math.Min(area.Width, Math.Ceiling(preview.DesiredSize.Width) + pad.Left + pad.Right);
        h = Math.Min(area.Height, Math.Ceiling(preview.DesiredSize.Height) + pad.Top + pad.Bottom);
    }

    void ShowSnapHint(string target, double left, double top, Rect area, IntPtr monitor) {
        if (target == "") { HideSnapHint(false); return; }
        EnsureSnapHint();
        string key = target + "|" + ringMenu.Checked + "|" + visible.Length + "|" + status.Text + "|" + monitor + "|" + area;
        if (key != hintKey) {
            hintKey = key;
            DockMetrics(target, area, out hintW, out hintH, out hintRadius, out hintRing);
        }
        double x, y;
        if (target == "Left") {
            x = area.Left;
            y = Clamp(top + (ActualHeight - hintH) / 2, area.Top, area.Bottom - hintH);
        } else if (target == "Right") {
            x = area.Right - hintW;
            y = Clamp(top + (ActualHeight - hintH) / 2, area.Top, area.Bottom - hintH);
        } else if (target == "Top") {
            y = area.Top;
            x = Clamp(left + (ActualWidth - hintW) / 2, area.Left, area.Right - hintW);
        } else {
            y = area.Bottom - hintH;
            x = Clamp(left + (ActualWidth - hintW) / 2, area.Left, area.Right - hintW);
        }
        if (!hintRing) {
            snapOutline.CornerRadius = new CornerRadius(hintRadius);
            snapOutline.Visibility = Visibility.Visible;
            snapRing.Visibility = Visibility.Collapsed;
        } else {
            snapOutline.Visibility = Visibility.Collapsed;
            snapRing.Visibility = Visibility.Visible;
        }
        snapHint.Width = hintW;
        snapHint.Height = hintH;
        snapHint.Left = Math.Round(x);
        snapHint.Top = Math.Round(y);
        bool appearing = snapTarget != target;
        snapTarget = target;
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
    }

    void HideSnapHint(bool instant) {
        snapTarget = "";
        if (snapHint == null) return;
        if (instant) {
            snapHint.BeginAnimation(Window.OpacityProperty, null);
            snapHint.Opacity = 0;
            if (snapHint.IsVisible) snapHint.Hide();
            return;
        }
        if (!snapHint.IsVisible) return;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(130)) {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        fade.Completed += (s,e) => {
            if (snapTarget == "" && snapHint != null && snapHint.IsVisible) {
                snapHint.BeginAnimation(Window.OpacityProperty, null);
                snapHint.Opacity = 0;
                snapHint.Hide();
            }
        };
        snapHint.BeginAnimation(Window.OpacityProperty, fade);
    }

    // 三次缓出：松手瞬间顺势滑出，随后轻柔收住，像被边缘吸进去稳住。
    void SlideTo(double left, double top) {
        CancelSlide();
        if (!SystemParameters.ClientAreaAnimation || (Math.Abs(Left - left) < .5 && Math.Abs(Top - top) < .5)) {
            SetPosition(left, top);
            return;
        }
        slideFromL = Left;
        slideFromT = Top;
        slideToL = left;
        slideToT = top;
        slideStart = TimeSpan.MinValue;
        sliding = true;
        CompositionTarget.Rendering += SlideFrame;
    }
    void SlideFrame(object sender, EventArgs e) {
        if (!sliding) { CompositionTarget.Rendering -= SlideFrame; return; }
        var args = e as RenderingEventArgs;
        if (args == null) return;
        if (slideStart == TimeSpan.MinValue) slideStart = args.RenderingTime;
        double t = (args.RenderingTime - slideStart).TotalMilliseconds / SlideMs;
        if (t < 0) t = 0;
        if (t >= 1) {
            sliding = false;
            CompositionTarget.Rendering -= SlideFrame;
            SetPosition(slideToL, slideToT);
            return;
        }
        double k = 1 - Math.Pow(1 - t, 3);
        SetPosition(slideFromL + (slideToL - slideFromL) * k, slideFromT + (slideToT - slideFromT) * k);
    }
    void CancelSlide() {
        if (!sliding) return;
        sliding = false;
        CompositionTarget.Rendering -= SlideFrame;
    }
    void FinishSlide() {
        if (!sliding) return;
        sliding = false;
        CompositionTarget.Rendering -= SlideFrame;
        SetPosition(slideToL, slideToT);
    }

    // 设置页的背景浓度乘以拖拽时的轻微提亮，只影响底图，不影响文字亮度。
    void ApplyTint() {
        glass.Opacity = tint * (dragging ? .86 : 1);
    }
    void SetTint(double value) {
        tint = value;
        ApplyTint();
    }

    // 按钮使用独立的命中范围，图标本身随悬停、按下轻微缩放，避免影响布局。
    Button PinButton(bool unlock = false) {
        var button = new Button {
            Width = 26, Height = 26, Cursor = Cursors.Hand, Focusable = false,
            Template = new ControlTemplate(typeof(Button)) {
                VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
            }
        };
        if (!unlock) previewPin = button;
        button.Click += (s,e) => TogglePass();
        button.MouseEnter += (s,e) => {
            AnimatePin(button, 1.07);
            ((Border)button.Content).Background = Ink("#1EFFFFFF");
        };
        button.MouseLeave += (s,e) => {
            AnimatePin(button, 1);
            ((Border)button.Content).Background = Brushes.Transparent;
        };
        button.PreviewMouseLeftButtonDown += (s,e) => AnimatePin(button,.92);
        button.PreviewMouseLeftButtonUp += (s,e) => AnimatePin(button,1);
        PaintPin(button);
        return button;
    }

    static void AnimatePin(Button button,double zoom) {
        var visual = (Border)button.Content;
        var transform = (ScaleTransform)visual.RenderTransform;
        var tween = new DoubleAnimation(zoom,TimeSpan.FromMilliseconds(115)) {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        transform.BeginAnimation(ScaleTransform.ScaleXProperty,tween);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty,tween);
    }

    void PaintPin(Button button) {
        bool pinned = passMenu.Checked;
        string hint = pinned ? "取消钉住，恢复拖动" : "钉住置顶，图钉以外的区域可穿透";
        button.ToolTip = hint;
        System.Windows.Automation.AutomationProperties.SetName(button,hint);
        // 只保留图钉图标本身，不绘制圆形底板；钉住时用暖金色区分状态。
        // 透明画刷而非 null，保证按钮的 26×26 命中区域仍然有效。
        var icon = Label("\uE718",14,pinned ? "#FFD166" : "#F4F8FF");
        icon.FontFamily = new FontFamily("Segoe MDL2 Assets");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.RenderTransformOrigin = new Point(.5,.5);
        icon.RenderTransform = new RotateTransform(pinned ? -90 : -45);
        button.Content = new Border { CornerRadius = new CornerRadius(13), Child = icon,
            Background = Brushes.Transparent,
            RenderTransformOrigin = new Point(.5,.5), RenderTransform = new ScaleTransform() };
    }

    // 钉住穿透态下的柔和呼吸式渐隐：基于显示器 VSync 渲染循环平滑追随指针，
    // 采用 7 段类高斯柔和羽化梯度与渐入渐出强度插值，彻底告别生硬挖洞与瞬切闪烁。
    const double PeekRadius = 118;
    bool peekHooked;
    double peekStrength;
    Point peekPos;
    bool peekHasPos;
    TimeSpan peekLastTick = TimeSpan.MinValue;
    static readonly double[] peekOffsets = { 0.0, 0.22, 0.42, 0.60, 0.76, 0.90, 1.0 };
    static readonly double[] peekWeights = { 0.93, 0.86, 0.66, 0.40, 0.18, 0.05, 0.0 };
    readonly GradientStop[] peekStops = new GradientStop[7];
    RadialGradientBrush peekBrush;

    void EnsurePeekBrush() {
        if (peekBrush != null) return;
        peekBrush = new RadialGradientBrush {
            MappingMode = BrushMappingMode.Absolute,
            RadiusX = PeekRadius, RadiusY = PeekRadius
        };
        for (int i = 0; i < peekOffsets.Length; i++) {
            peekStops[i] = new GradientStop(Colors.Black, peekOffsets[i]);
            peekBrush.GradientStops.Add(peekStops[i]);
        }
    }

    void SyncPeek() {
        bool wantHook = passMenu.Checked && IsVisible && (peekMenu.Checked || peekStrength > 0.002);
        if (wantHook && !peekHooked) {
            EnsurePeekBrush();
            peekHooked = true;
            peekLastTick = TimeSpan.MinValue;
            CompositionTarget.Rendering += PeekFrame;
        } else if (!wantHook) {
            StopPeek();
        }
    }

    void StopPeek() {
        if (peekHooked) {
            peekHooked = false;
            CompositionTarget.Rendering -= PeekFrame;
        }
        peekStrength = 0;
        peekHasPos = false;
        peekLastTick = TimeSpan.MinValue;
        var surface = Content as Border;
        if (surface != null && surface.OpacityMask != null) surface.OpacityMask = null;
    }

    void PeekFrame(object sender, EventArgs e) {
        var surface = Content as Border;
        if (!passMenu.Checked || !IsVisible || surface == null || PresentationSource.FromVisual(surface) == null) {
            StopPeek();
            return;
        }
        var args = e as RenderingEventArgs;
        double dt = 16.0;
        if (args != null) {
            if (peekLastTick != TimeSpan.MinValue)
                dt = Clamp((args.RenderingTime - peekLastTick).TotalMilliseconds, 1.0, 64.0);
            peekLastTick = args.RenderingTime;
        }
        CursorPoint cursor;
        bool active = false;
        Point targetPos = peekPos;
        if (peekMenu.Checked && GetCursorPos(out cursor)) {
            targetPos = surface.PointFromScreen(new Point(cursor.X, cursor.Y));
            // 计算指针到卡片矩形边界的距离，越靠近渐隐越自然，远离则丝滑回显。
            double dx = targetPos.X < 0 ? -targetPos.X : (targetPos.X > surface.ActualWidth ? targetPos.X - surface.ActualWidth : 0);
            double dy = targetPos.Y < 0 ? -targetPos.Y : (targetPos.Y > surface.ActualHeight ? targetPos.Y - surface.ActualHeight : 0);
            double edgeDist = Math.Sqrt(dx * dx + dy * dy);
            active = edgeDist < PeekRadius * 0.92;
        }
        double targetStrength = active ? 1.0 : 0.0;
        if (active) {
            if (!peekHasPos) {
                peekPos = targetPos;
                peekHasPos = true;
            } else {
                // 柔和惯性追随指针，避免快速移动时透明区域生硬跳变。
                double follow = 1.0 - Math.Exp(-dt / 34.0);
                peekPos = new Point(
                    peekPos.X + (targetPos.X - peekPos.X) * follow,
                    peekPos.Y + (targetPos.Y - peekPos.Y) * follow);
            }
        }
        // 进入响应灵敏（~95ms 时间常数），离开恢复更从容柔和（~155ms 时间常数）。
        double tau = active ? 95.0 : 155.0;
        double step = 1.0 - Math.Exp(-dt / tau);
        peekStrength += (targetStrength - peekStrength) * step;

        if (!active && peekStrength < 0.004) {
            peekStrength = 0;
            peekHasPos = false;
            if (surface.OpacityMask != null) surface.OpacityMask = null;
            if (!peekMenu.Checked) StopPeek();
            return;
        }

        EnsurePeekBrush();
        for (int i = 0; i < peekStops.Length; i++) {
            byte a = (byte)Math.Round(255.0 * (1.0 - peekWeights[i] * peekStrength));
            var c = Color.FromArgb(a, 0, 0, 0);
            if (peekStops[i].Color != c) peekStops[i].Color = c;
        }
        if (peekBrush.Center != peekPos) peekBrush.Center = peekBrush.GradientOrigin = peekPos;
        if (surface.OpacityMask != peekBrush) surface.OpacityMask = peekBrush;
    }

    // 图钉使用独立的从属窗口，不受局部透明蒙版影响。
    void SyncPin() {
        var anchor = edge == "" ? cardPin : previewPin;
        if (!passMenu.Checked || !IsVisible || anchor == null || !anchor.IsVisible ||
            anchor.ActualWidth == 0 || PresentationSource.FromVisual(anchor) == null) {
            if (pinTarget != null && pinTarget.IsVisible) pinTarget.Hide();
            return;
        }
        if (pinTarget == null) {
            pinTarget = new Window {
                Owner = this, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                // 视觉上只剩图钉图标；1/255 的底色仅用于让分层窗口整块 26×26 都能命中鼠标。
                AllowsTransparency = true, Background = new SolidColorBrush(Color.FromArgb(1,0,0,0)), ShowInTaskbar = false,
                ShowActivated = false, Topmost = true, Width = 26, Height = 26, Content = PinButton(true)
            };
        }
        // 用按钮中心的屏幕坐标定位，兼容预览区 Viewbox 缩放和系统 DPI。
        var center = anchor.PointToScreen(new Point(anchor.ActualWidth/2,anchor.ActualHeight/2));
        var pos = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice.Transform(center);
        pinTarget.Left = pos.X - 13;
        pinTarget.Top = pos.Y - 13;
        if (!pinTarget.IsVisible) pinTarget.Show();
    }

    void TogglePass() {
        const int style = -20, transparent = 0x20;
        FinishSlide();
        var hwnd = new WindowInteropHelper(this).Handle;
        SetWindowLong(hwnd, style, GetWindowLong(hwnd, style) ^ transparent);
        bool pinned = (GetWindowLong(hwnd, style) & transparent) != 0;
        if (pinned == passMenu.Checked) {
            tray.ShowBalloonTip(2500, "额度悬浮窗", "鼠标穿透切换失败，请重新启动悬浮窗", Forms.ToolTipIcon.Warning);
            return;
        }
        passMenu.Checked = pinned;
        // 钉住期间维持置顶，避免窗口穿透后又被其他应用遮挡。
        if (pinned) Topmost = true;
        PlaceGlass();
        topMenu.Enabled = !pinned;
        PaintPin(cardPin);
        UpdateView();
    }

    void DockAt(string next, bool animate = false, IntPtr? targetMonitor = null) {
        CancelSlide();
        HideSnapHint(true);
        hintKey = "";
        double fromL = Left, fromT = Top;
        // 缩放时尽可能保持中心位置，展开后将整个卡片移回可见区域。
        double cx = fromL + ActualWidth/2, cy = fromT + ActualHeight/2;
        bool modeChanged = edge != next;
        edge = next;
        UpdateView();
        // 形态确实变化时才淡入内容，避免原地松手或重复贴同一边时出现闪烁。
        if (modeChanged && SystemParameters.ClientAreaAnimation && Content is Border) {
            ((Border)Content).Child.BeginAnimation(OpacityProperty,
                new DoubleAnimation(.62,1,TimeSpan.FromMilliseconds(150)) { FillBehavior = FillBehavior.Stop });
        }
        Left = cx - Width/2;
        Top = cy - ActualHeight/2;
        AlignEdge(targetMonitor);
        double toL = Left, toT = Top;
        if (animate && SystemParameters.ClientAreaAnimation && (Math.Abs(toL - fromL) > .5 || Math.Abs(toT - fromT) > .5)) {
            SetPosition(fromL, fromT);
            SlideTo(toL, toT);
        }
        SavePosition(toL, toT);
    }
    void SavePosition(double toL, double toT) {
        try {
            Directory.CreateDirectory(state);
            File.WriteAllText(positionFile, json.Serialize(new Position {
                edge = edge, ring = ringMenu.Checked, peekFade = peekMenu.Checked,
                taskbar = taskbarMenu.Checked, taskbarX = barPreference,
                taskbarAll = taskbarAllScreens, taskbarStyle = taskbarLinear ? "bar" : "ring",
                taskbarScreen = taskbarScreen,
                taskbarSlots = barSlotsPref.Count > 0 ? barSlotsPref : null,
                x = toL, y = toT
            }));
        } catch (Exception) { tray.ShowBalloonTip(2500, "额度悬浮窗", "位置保存失败，请检查状态目录权限", Forms.ToolTipIcon.Warning); }
    }
    void AlignEdge(IntPtr? targetMonitor = null) {
        // 按目标显示器或窗口中心所在显示器对齐，多屏公共边贴合时稳稳落在目标屏一侧。
        var a = WorkArea(targetMonitor ?? MonitorForWindow());
        double right = a.Right - Width, bottom = a.Bottom - ActualHeight;
        Left = edge == "Left" ? a.Left : edge == "Right" ? right : Math.Max(a.Left, Math.Min(right, Left));
        Top = edge == "Top" ? a.Top : edge == "Bottom" ? bottom : Math.Max(a.Top, Math.Min(bottom, Top));
    }
    void UpdateView() {
        if (dragging) return;
        bool side = !barPopover && (edge == "Left" || edge == "Right");
        bool ring = side && ringMenu.Checked;
        string mode = barPopover ? "任务栏详情" : edge == "" ? "卡片" : ring ? "圆环" : side ? "竖条" : "横条";
        Title = "Magpie 额度悬浮窗 · " + mode + " · " + visible.Length + " 组 · " + status.Text
            + (passMenu.Checked ? " · 穿透" : "");
        double radius = (barPopover || edge == "") ? 30 : ring ? 0 : 24;
        if (barPopover || edge == "") {
            Width = CardWidth;
            Content = card;
        } else {
            var area = WorkArea(MonitorForWindow());
            var preview = ring ? Ring() : Strip(side);
            // 由实际周期个数决定横条长度，竖条则沿高度排列，始终给任务栏留下空间。
            preview.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            Width = ring ? 114 : side ? 124 : Math.Min(area.Width, Math.Ceiling(preview.DesiredSize.Width)+26);
            var frame = Surface(preview, radius, ring ? new Thickness(8) :
                side ? new Thickness(10,10,10,12) : new Thickness(13,8,13,8));
            frame.MaxHeight = area.Height;
            frame.ToolTip = status.Text + " · 单击展开，拖动换边";
            Content = frame;
        }
        UpdateLayout();
        // 重新展开同一张卡片时尺寸可能不变，仍需恢复对应底图。
        PaintSurface((Border)Content,radius);
        // 钉住后底图已加深但仍保持半透明，不再给正文叠加模糊阴影：
        // 白底桌面上阴影会在白字周围形成灰黑光晕，让字体看起来发脏、发糊。
        if (Content is Border && ((Border)Content).Child != null) {
            ((Border)Content).Child.Effect = null;
        }
        if (barPopover) PositionPopover();
        else AlignEdge();
        SyncPin();
        SyncPeek();
    }
    static string ShortName(string name) {
        return name == "5 hours" ? "5h" : name == "7 days" ? "7d" : name == "Month" ? "月" : name;
    }
    static string Percent(Period w) {
        return w.LeftPercent.HasValue ? w.LeftPercent.Value.ToString("0.#") + "%" : "—";
    }
    const string Healthy = "#30D158";
    const string Warning = "#FF9F0A";
    const string Critical = "#FF453A";
    // 在纯白窗口背后的半透明深玻璃上仍保证高对比度：低额度数字使用明亮高可视色阶。
    static string TextTone(string color) {
        return color == Critical ? "#FF9B96" : color == Warning ? "#FFD37A" : color == Healthy ? "#FFFFFF" : "#E8EEF8";
    }
    string Tone(Account a, Period w) {
        DateTimeOffset read;
        if (status.Text != "缓存读数" || !DateTimeOffset.TryParse(a.readAt, out read)
            || DateTimeOffset.Now - read > TimeSpan.FromMinutes(30) || !w.LeftPercent.HasValue) return "#C8D2E2";
        // 以原始剩余值判定，10% 属于红色，30% 恢复翡翠绿健康色。
        return QuotaColor(w, Healthy);
    }
    static string QuotaColor(Period w, string normal) {
        return w.LeftPercent <= 10 ? Critical : w.LeftPercent < 30 ? Warning : normal;
    }
    static string AccountSuffix(Account a) {
        return a.pin != null && a.pin.Length >= 4 ? "  " + a.pin.Substring(a.pin.Length-4) : "";
    }
    static TextBlock AccountLabel(Account a, double size, bool light = false) {
        var name = Label(a.name ?? a.provider, size, light ? "#20242A" : "#FFFFFF");
        name.FontWeight = FontWeights.SemiBold;
        string suffix = AccountSuffix(a);
        if (suffix.Length > 0) name.Inlines.Add(new System.Windows.Documents.Run(suffix) {
            Foreground = Ink(light ? "#50565F" : "#DCE4F0"), FontSize = size-1, FontWeight = FontWeights.Normal });
        return name;
    }

    // 缩略态显示本地重置时刻，跨天补上日期，避免把过期缓存误读成下一轮重置。
    static string ResetAt(string value) {
        DateTimeOffset time;
        if (!DateTimeOffset.TryParse(value,out time)) return "时间未知";
        if (time <= DateTimeOffset.Now) return "已到重置时间";
        var local = time.LocalDateTime;
        return local.Date == DateTime.Today ? "今天 " + local.ToString("HH:mm") : local.ToString("MM/dd HH:mm");
    }

    // 精密矢量圆弧：替代 StrokeDashArray，避免满额/95% 在 12 点钟位置出现接缝捏合，
    // 0% 可绘制精致的 12 点钟提示点，不再像被填满的暗环。
    static Grid RingArc(double size, double stroke, double? leftPercent, string arcColor, string trackColor, double trackOpacity = 1, bool emptyDot = false) {
        var grid = new Grid { Width = size, Height = size };
        grid.Children.Add(new Ellipse {
            Width = size, Height = size,
            Stroke = Ink(trackColor), Opacity = trackOpacity,
            StrokeThickness = stroke
        });
        if (!leftPercent.HasValue) return grid;
        double pct = Math.Max(0, Math.Min(100, leftPercent.Value));
        double r = (size - stroke) / 2.0;
        double cx = size / 2.0, cy = size / 2.0;
        if (pct >= 99.5) {
            grid.Children.Add(new Ellipse {
                Width = size, Height = size,
                Stroke = Ink(arcColor), StrokeThickness = stroke
            });
        } else if (pct > 0) {
            double visual = Math.Max(pct, 2.2);
            double rad = visual / 100.0 * 2.0 * Math.PI;
            var start = new Point(cx, cy - r);
            var end = new Point(cx + r * Math.Sin(rad), cy - r * Math.Cos(rad));
            var fig = new PathFigure { StartPoint = start, IsClosed = false };
            fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, visual > 50, SweepDirection.Clockwise, true));
            var geo = new PathGeometry();
            geo.Figures.Add(fig);
            geo.Freeze();
            grid.Children.Add(new System.Windows.Shapes.Path {
                Data = geo, Stroke = Ink(arcColor), StrokeThickness = stroke,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            });
        } else if (emptyDot) {
            double dot = stroke * 1.25;
            var mark = new Ellipse {
                Width = dot, Height = dot, Fill = Ink(arcColor),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, Math.Max(0, (stroke - dot) / 2.0), 0, 0)
            };
            grid.Children.Add(mark);
        }
        return grid;
    }

    // 每个周期使用同一套精密矢量圆环。0% 显示清晰红轨 + 12 点钟红点，满额无缝闭合。
    static Grid Dial(double size, double stroke, Period period, string color, bool compact = false) {
        var dial = new Grid { Width = size, Height = size };
        bool empty = period != null && period.LeftPercent == 0;
        bool low = color == Critical || color == Warning;
        if (low && !compact) {
            // 低额度给一层更实的深烟熏内底，即使盖在纯白窗口上，红/橙数字依然锐利清晰。
            dial.Children.Add(new Ellipse { Fill = Ink("#54080A12") });
        }
        string trackColor = color == Critical ? "#52FF5A52" : color == Warning ? "#48FFB340" : "#34FFFFFF";
        dial.Children.Add(RingArc(size, stroke, period == null ? (double?)null : period.LeftPercent,
            color, trackColor, 1.0, empty));
        return dial;
    }

    FrameworkElement Strip(bool side) {
        var direction = side ? Orientation.Vertical : Orientation.Horizontal;
        var strip = new StackPanel { Orientation = direction };
        string caption = status.Text.StartsWith("离线") ? "已离线" : side ? "剩余额度" : "剩余";
        var heading = Label(caption, 11.5, "#FFFFFF");
        heading.FontWeight = FontWeights.SemiBold;
        if (side) {
            var topBar = Line(heading, PinButton());
            topBar.Margin = new Thickness(3, 0, 1, 2);
            strip.Children.Add(topBar);
        } else {
            var tools = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            tools.Children.Add(PinButton());
            heading.HorizontalAlignment = HorizontalAlignment.Center;
            tools.Children.Add(heading);
            strip.Children.Add(tools);
        }
        if (visible.Length == 0) strip.Children.Add(Label(" 暂无额度", 11.5, "#E4EBF6"));
        foreach (var a in visible) {
            var windows = Windows(a);
            bool hasBalance = !String.IsNullOrWhiteSpace(a.balance);
            int slots = windows.Length + (hasBalance ? 1 : 0);
            var group = new StackPanel { Width = side ? 88 : 88*slots-4 };
            var name = AccountLabel(a, 11);
            name.ToolTip = name.Text;
            group.Children.Add(new Viewbox { Child = name, StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left });
            var periods = new StackPanel { Orientation = direction };
            foreach (var w in windows) {
                var cell = new StackPanel { Orientation = Orientation.Horizontal, Width = 84,
                    Margin = new Thickness(0, side ? 7 : 4, side || (w == windows.Last() && !hasBalance) ? 0 : 4, 0) };
                string color = Tone(a,w);
                var dial = Dial(38, 3.3, w, color);
                var value = Label(Percent(w), 11.2, TextTone(color));
                value.FontWeight = FontWeights.Bold;
                System.Windows.Documents.Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
                dial.Children.Add(new Viewbox { Child = value, Margin = new Thickness(5),
                    StretchDirection = StretchDirection.DownOnly });
                cell.Children.Add(dial);
                var info = new StackPanel { Width = 42, Margin = new Thickness(5,0,0,0),
                    VerticalAlignment = VerticalAlignment.Center };
                var pTag = Label(ShortName(w.name), 11, "#FFFFFF");
                pTag.FontWeight = FontWeights.SemiBold;
                info.Children.Add(pTag);
                string stamp = ResetAt(w.resetsAt);
                var rText = Label(stamp == "已到重置时间" ? "待更新" : stamp.Replace(" ","\n"), 10, "#E4EBF5");
                System.Windows.Documents.Typography.SetNumeralAlignment(rText, FontNumeralAlignment.Tabular);
                info.Children.Add(rText);
                cell.ToolTip = name.Text + " · " + ShortName(w.name) + " 剩余 " + Percent(w) + "\n" + Reset(w.resetsAt);
                ToolTipService.SetInitialShowDelay(cell, 300);
                cell.Children.Add(info);
                periods.Children.Add(cell);
            }
            // 余额型账户配统一尺寸的翡翠微章，视觉节奏与相邻圆环完全对齐。
            if (hasBalance) {
                var cell = new StackPanel { Orientation = Orientation.Horizontal, Width = 84,
                    Margin = new Thickness(0, side ? 7 : 4, 0, 0) };
                var emblem = new Border {
                    Width = 34, Height = 34, Margin = new Thickness(2, 2, 5, 2),
                    CornerRadius = new CornerRadius(17),
                    Background = Ink("#360A1812"),
                    BorderBrush = Ink("#7530D158"),
                    BorderThickness = new Thickness(1.6),
                    Child = new TextBlock {
                        Text = CurrencyGlyph(a.balance), FontSize = 14, FontWeight = FontWeights.SemiBold,
                        Foreground = Ink("#6EE7B7"),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                    }
                };
                cell.Children.Add(emblem);
                var info = new StackPanel { Width = 43, VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(Label("余额", 10.5, "#E4EBF5"));
                var amount = Label(a.balance, 11.8, "#FFFFFF");
                amount.FontWeight = FontWeights.Bold;
                System.Windows.Documents.Typography.SetNumeralAlignment(amount, FontNumeralAlignment.Tabular);
                info.Children.Add(amount);
                cell.Children.Add(info);
                cell.ToolTip = name.Text + " · 余额 " + a.balance;
                ToolTipService.SetInitialShowDelay(cell, 300);
                periods.Children.Add(cell);
            }
            group.Children.Add(periods);
            if (side) {
                // 竖条内每组账号包一层精致微磨砂玻璃子块，贴边侧栏更具 VisionOS 悬浮控制条质感。
                strip.Children.Add(new Border {
                    Child = group,
                    CornerRadius = new CornerRadius(12),
                    Background = GlassPodFill(),
                    BorderBrush = GlassPodRim(),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 7, 8, 8),
                    Margin = new Thickness(0, 7, 0, 0),
                    SnapsToDevicePixels = true
                });
            } else {
                var wrap = new StackPanel { Orientation = Orientation.Horizontal };
                wrap.Children.Add(new Border {
                    Width = 1, Height = 36, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 10, 0),
                    Background = FeatheredDivider(false),
                    SnapsToDevicePixels = true
                });
                wrap.Children.Add(group);
                strip.Children.Add(wrap);
            }
        }
        return new Viewbox { Child = strip, StretchDirection = StretchDirection.DownOnly };
    }
    FrameworkElement Ring() {
        var lowest = visible.SelectMany(a => Windows(a).Select(w => new { a,w }))
            .Where(item => item.w.LeftPercent.HasValue).OrderBy(item => item.w.LeftPercent).FirstOrDefault();
        // 只显示余额型账户时没有可比较的百分比，改显示第一个可见账户的余额。
        var funded = lowest == null ? visible.FirstOrDefault(a => !String.IsNullOrWhiteSpace(a.balance)) : null;
        string color = lowest == null ? (funded != null ? Healthy : "#C8D2E2") : Tone(lowest.a, lowest.w);
        var grid = Dial(98, 5.2, lowest == null ? null : lowest.w, color);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        text.Children.Add(PinButton());
        var value = Label(lowest != null ? Percent(lowest.w) : funded != null ? funded.balance : "—", lowest == null ? 14 : 17.5,
            TextTone(color));
        value.FontWeight = FontWeights.Bold;
        value.TextAlignment = TextAlignment.Center;
        System.Windows.Documents.Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
        text.Children.Add(value);
        string detailText = status.Text.StartsWith("离线") ? "已离线" : lowest != null ? ShortName(lowest.w.name) + " 剩余" : funded != null ? "余额" : "无读数";
        var detail = Label(detailText, 10.2, "#F2F6FC");
        detail.TextAlignment = TextAlignment.Center;
        text.Children.Add(detail);
        if (lowest != null) {
            var reset = Label(ResetAt(lowest.w.resetsAt), 9.8, "#E4EBF5");
            reset.TextAlignment = TextAlignment.Center;
            System.Windows.Documents.Typography.SetNumeralAlignment(reset, FontNumeralAlignment.Tabular);
            text.Children.Add(reset);
            grid.ToolTip = lowest.a.name + " · " + Reset(lowest.w.resetsAt) + " · 单击展开";
        } else if (funded != null) {
            grid.ToolTip = (funded.name ?? funded.provider) + " · 余额 " + funded.balance + " · 单击展开";
        }
        grid.Children.Add(text);
        return grid;
    }
}

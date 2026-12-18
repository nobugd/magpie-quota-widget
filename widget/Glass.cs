using System;
using Windows.UI.Composition;
using System.Windows;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

partial class Widget {
    // Windows 合成器只绘制桌面背景。文字、图钉和额度图形由原有 WPF 窗口独立绘制。
    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICompositorDesktopInterop {
        void CreateDesktopWindowTarget(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool top, out IntPtr target);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct QueueOptions { public int size,thread,apartment; }
    [DllImport("CoreMessaging.dll")] static extern int CreateDispatcherQueueController(QueueOptions options,out IntPtr controller);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int size);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, int flags);
    Window backdrop;
    IntPtr blurHandle;
    bool blurred;
    // 背景窗口始终紧跟内容窗口，并在鼠标命中测试中完全透明，避免挡住下层应用。
    void PlaceGlass() {
        if (!blurred) return;
        // 钉住穿透时关闭独立模糊层，只保留半透明底图：底层按钮保持清晰，不被亚克力模糊抹掉。
        if (!IsVisible || layer.Size.X < 1 || passMenu.Checked) {
            if (backdrop.IsVisible) backdrop.Hide();
            return;
        }
        if (!backdrop.IsVisible) backdrop.Show();
        backdrop.Topmost = Topmost;
        var origin = PointToScreen(new Point(0,0));
        SetWindowPos(blurHandle,new WindowInteropHelper(this).Handle,(int)origin.X,(int)origin.Y,
            (int)layer.Size.X,(int)layer.Size.Y,0x10); // SWP_NOACTIVATE
    }
    Compositor compositor;
    Windows.UI.Composition.Desktop.DesktopWindowTarget target;
    IntPtr controller;
    SpriteVisual layer;
    void EnableGlass() {
        if (SystemParameters.HighContrast || SystemParameters.IsRemoteSession) return;
        try {
            if (!Equals(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",1),1)) return;
            backdrop=new Window{WindowStyle=WindowStyle.None,ShowActivated=false,ShowInTaskbar=false,AllowsTransparency=true,
                Background=Brushes.Transparent,ResizeMode=ResizeMode.NoResize,Left=Left,Top=Top,Width=1,Height=1};
            var hwnd=blurHandle=new WindowInteropHelper(backdrop).EnsureHandle();
            SetWindowLong(hwnd,-20,GetWindowLong(hwnd,-20)|0x20|0x08000000);
            Closed += (s,e) => {
                blurred = false;
                backdrop.Close();
                if (controller != IntPtr.Zero) Marshal.Release(controller);
            };
            LocationChanged+=(s,e)=>PlaceGlass();
            IsVisibleChanged+=(s,e)=>PlaceGlass();
            Activated+=(s,e)=>PlaceGlass();
            // DWMWA_USE_HOSTBACKDROPBRUSH 允许系统直接合成窗口后面的内容，应用不采集桌面图像。
            int yes=1;
            Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(hwnd,17,ref yes,4));
            // 使用当前 WPF STA 线程的消息队列，合成器和队列随主窗口释放。
            Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(new QueueOptions{size=12,thread=2,apartment=2},out controller));
            compositor=new Compositor();
            IntPtr ptr;
            ((ICompositorDesktopInterop)(object)compositor).CreateDesktopWindowTarget(hwnd,false,out ptr);
            try { target=(Windows.UI.Composition.Desktop.DesktopWindowTarget)Marshal.GetObjectForIUnknown(ptr); }
            finally { Marshal.Release(ptr); }
            layer=compositor.CreateSpriteVisual();
            layer.Brush=compositor.CreateHostBackdropBrush();
            target.Root=layer;
            blurred=true;
        } catch (Exception ex) {
            // 系统不支持背景合成时仍然展示可读的深色半透明底图。
            System.Diagnostics.Debug.WriteLine("实时模糊不可用，已使用半透明背景：" + ex.Message);
        }
    }
    // 合成器裁剪使用物理像素。圆环保留正圆；其余轮廓的圆角半径取超椭圆对角线的等距近似值，
    // 使模糊区域与 WPF 绘制的半透明底图位于同一轮廓内，不在边缘漏出模糊光晕。
    void ClipBlur(int w,int h,double radius) {
        if (!blurred) return;
        layer.Size=new System.Numerics.Vector2(w,h);
        if (radius == 0) {
            var round = compositor.CreateEllipseGeometry();
            round.Center = new System.Numerics.Vector2(w/2f,h/2f);
            round.Radius = new System.Numerics.Vector2(w/2f,h/2f);
            layer.Clip = compositor.CreateGeometricClip(round);
        } else {
            var shape=compositor.CreateRoundedRectangleGeometry();
            shape.Size=layer.Size;
            shape.CornerRadius=new System.Numerics.Vector2((float)radius*.73f);
            layer.Clip=compositor.CreateGeometricClip(shape);
        }
        PlaceGlass();
    }

    // 背景单独绘制，文字始终由 WPF 按原始分辨率排版。相同尺寸刷新读数时沿用上次的底图。
    readonly ImageBrush glass = new ImageBrush { Stretch = Stretch.Fill };
    double lastRadius, lastScale;
    bool lastPinned;
    Border Surface(UIElement child, double radius, Thickness padding) {
        var surface = new Border { Background = glass, Padding = padding, Child = child };
        surface.SizeChanged += (s,e) => PaintSurface(surface,radius);
        return surface;
    }

    void PaintSurface(Border surface, double radius) {
        if (surface != Content) return;
        var source = PresentationSource.FromVisual(surface);
        double scale = source == null ? 1 : source.CompositionTarget.TransformToDevice.M11;
        int w = (int)Math.Round(surface.ActualWidth * scale);
        int h = (int)Math.Round(surface.ActualHeight * scale);
        if (w < 2 || h < 2) return;
        bool pinned = passMenu.Checked;
        var old = glass.ImageSource as BitmapSource;
        if (old != null && old.PixelWidth == w && old.PixelHeight == h &&
            lastRadius == radius && lastScale == scale && lastPinned == pinned) return;
        lastRadius = radius;
        lastScale = scale;
        lastPinned = pinned;
        if (blurred && !pinned) ClipBlur(w,h,radius * scale);
        glass.ImageSource = GlassBitmap(w,h,radius * scale,scale);
    }

    BitmapSource GlassBitmap(int w, int h, double radius, double scale) {
        var pixels = new byte[w*h*4];
        // 圆环保留正圆。其余轮廓用三次超椭圆，曲率从直边的零平滑增加，避免圆弧接缝。
        bool circle = radius == 0;
        double r = circle ? Math.Min(w,h)/2.0 : Math.Min(radius, Math.Min(w,h)/2.0);
        // 底板使用偏冷的石墨色。旧版叠加后偏灰紫，这里压低暖色并把浓度交给纵向渐变。
        const double bodyR = 7, bodyG = 9, bodyB = 14;
        // 顶部薄而透，底部略厚，既保留通透感，又让小号倒计时压得住明亮桌面。
        // 钉住后关闭实时模糊并进一步降低底色浓度，让下层应用按钮清晰透出；
        // 未钉住的磨砂态保留较低的底色浓度，系统无法模糊时才用更实的底色保证可读性。
        bool pinned = passMenu.Checked;
        bool liveBlur = blurred && !pinned;
        double topAlpha = pinned ? 128 : liveBlur ? 104 : 170;
        double bottomAlpha = pinned ? 152 : liveBlur ? 134 : 200;
        for (int y = 0; y < h; y++) {
            double v = (y+.5)/h;
            double dy = Math.Min(y+.5,h-y-.5);
            for (int x = 0; x < w; x++) {
                double u = (x+.5)/w;
                double dx = Math.Min(x+.5,w-x-.5);
                double distance = Math.Min(dx,dy);
                if (dx < r && dy < r) {
                    double a = r-dx, b = r-dy;
                    distance = r - (circle ? Math.Sqrt(a*a+b*b) : Math.Pow(a*a*a+b*b*b,1.0/3));
                }
                if (distance <= -.5) continue;
                // 在物理像素中心计算边缘覆盖率，留出 2 像素的柔和过渡带，避免硬描边和锯齿。
                double t = Math.Max(0,Math.Min(1,(distance+.5)/2));
                double coverage = t*t*(3-2*t);
                // 轮廓内缘距离（逻辑像素，负值在轮廓外）。
                double dip = distance/scale;
                // 光从左上方照入：顶部更透、底部略沉，右侧比左侧稍暗，形成轻微体积感。
                double light = .30*u + .70*v;
                double body = topAlpha + (bottomAlpha-topAlpha)*Math.Pow(v,.85) + (1-light)*3;
                // 左上斜向柔光带：像一束很淡的反光扫过玻璃，不遮住背后的内容。
                double sheenPos = (u*.82 + v*.58 - .14)/.30;
                double sheen = Math.Exp(-sheenPos*sheenPos) * (circle ? .55 : 1.0);
                double sheenAlpha = (liveBlur ? 14 : pinned ? 15 : 9) * sheen;
                // 轮廓内缘高光：上缘最亮，下缘只保留一线冷光，让圆角轮廓更干净。
                double rimPos = (dip - .85)/.78;
                double rim = Math.Exp(-rimPos*rimPos) * (circle ? .85 : 1.0);
                double rimAlpha = rim * (38 - 25*light);
                // 内缘往里一圈很淡的二次高光，增加玻璃倒角的厚度，不产生白边。
                double innerPos = (dip - 4.5)/4.2;
                double inner = dip > 0 ? Math.Exp(-innerPos*innerPos) * (liveBlur ? 7 : pinned ? 5 : 3) : 0;
                // 确定性的细颗粒，避免大面积透明渐变在浅色背景上出现色带；刷新时不闪动。
                double grain = ((uint)(x*73856093) ^ (uint)(y*19349663)) % 7 * .3 - .9;
                double alpha = body + sheenAlpha + rimAlpha + inner + grain;
                if (alpha <= 0) continue;
                if (alpha > 255) alpha = 255;
                // 直通 alpha：主体保持冷石墨色，柔光与内缘高光平滑过渡到冷白。
                double lightAlpha = sheenAlpha + rimAlpha + inner*.5;
                double bodyAlpha = Math.Max(1, body);
                double cr = (bodyR*bodyAlpha + 236*lightAlpha) / (bodyAlpha + lightAlpha);
                double cg = (bodyG*bodyAlpha + 243*lightAlpha) / (bodyAlpha + lightAlpha);
                double cb = (bodyB*bodyAlpha + 255*lightAlpha) / (bodyAlpha + lightAlpha);
                int i = (y*w+x)*4;
                pixels[i] = (byte)Math.Max(0,Math.Min(255,cb));
                pixels[i+1] = (byte)Math.Max(0,Math.Min(255,cg));
                pixels[i+2] = (byte)Math.Max(0,Math.Min(255,cr));
                pixels[i+3] = (byte)Math.Max(0,Math.Min(255,alpha*coverage));
            }
        }
        var bitmap = BitmapSource.Create(w,h,96*scale,96*scale,PixelFormats.Bgra32,null,pixels,w*4);
        bitmap.Freeze();
        return bitmap;
    }
}

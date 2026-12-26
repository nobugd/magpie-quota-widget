using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

partial class Widget {
    Window activeMenu;

    void OpenWidgetMenu(BarInstance anchor, bool fromTray) {
        CursorPoint pointer;
        if (!GetCursorPos(out pointer)) return;
        if (activeMenu != null) { activeMenu.Close(); return; }
        var monitor = anchor == null ? MonitorFromPoint(pointer, 2) : MonitorFromWindow(anchor.ParentHwnd, 2);
        var work = WorkArea(monitor);
        double scale = ToDevice(new Point(1, 1)).X;
        double x = pointer.X / scale, y = pointer.Y / scale;
        if (anchor != null) {
            x = (anchor.Bounds.Left + anchor.Slot.X + anchor.Slot.Width / 2) / scale;
            y = anchor.Bounds.Top / scale;
            ToolTipService.SetIsEnabled(anchor.Root, false);
        }
        var bar = anchor ?? popoverOwner ?? bars.Values.FirstOrDefault(b => b.Key == taskbarScreen)
            ?? bars.Values.FirstOrDefault(b => b.IsPrimary) ?? bars.Values.FirstOrDefault();
        var menu = BuildMenu(bar, fromTray, (anchor != null || fromTray) && SystemLight());
        activeMenu = menu;
        menu.MaxHeight = work.Height;
        menu.MaxWidth = work.Width;
        // 展开账号时保持触发侧不动，留出阴影和任务栏之间的空隙。
        bool above = anchor != null || y > work.Top + work.Height / 2;
        menu.Left = Math.Round(Clamp(x - (anchor != null ? menu.Width / 2 : 24), work.Left, work.Right - menu.Width));
        menu.Top = work.Top;
        menu.SizeChanged += (s,e) => {
            double top = above ? y - e.NewSize.Height + 10 : y - 5;
            menu.Top = Math.Round(Clamp(top, work.Top, work.Bottom - e.NewSize.Height));
        };
        menu.PreviewKeyDown += (s,e) => {
            if (e.Key == Key.Escape) { e.Handled = true; menu.Close(); }
            else if ((e.Key == Key.Up || e.Key == Key.Down) && !(e.OriginalSource is Slider)) {
                var focus = Keyboard.FocusedElement as UIElement;
                (focus ?? menu).MoveFocus(new TraversalRequest(e.Key == Key.Up ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
                e.Handled = true;
            }
        };
        menu.Closing += (s,e) => activeMenu = null;
        menu.Deactivated += (s,e) => {
            if (activeMenu != menu) return;
            menu.Close();
            Dispatcher.BeginInvoke(new Action(() => {
                if (barPopover && !IsActive && activeMenu == null) ClosePopover();
            }));
        };
        menu.Closed += (s,e) => {
            if (anchor != null && anchor.Root != null) ToolTipService.SetIsEnabled(anchor.Root, popoverOwner != anchor);
        };
        menu.Show();
        menu.Activate();
    }

    static void MenuTheme(Window menu, bool light) {
        var r = menu.Resources;
        r["Glass"] = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(light ? "#FCFCFDFF" : "#F7242B36"),
            (Color)ColorConverter.ConvertFromString(light ? "#F5EBF0F6" : "#F510141D"), 65);
        r["Rim"] = light ? Ink("#210E1C2A") : GlassPodRim();
        r["Text"] = Ink(light ? "#17202A" : "#F4F7FB");
        r["Muted"] = Ink(light ? "#536172" : "#B3BECE");
        r["RuleBrush"] = Ink(light ? "#18111F30" : "#1CFFFFFF");
        r["Inset"] = Ink(light ? "#0D142537" : "#56080C14");
        r["Hover"] = Ink(light ? "#14172535" : "#18FFFFFF");
        r["Press"] = Ink(light ? "#24172535" : "#28FFFFFF");
        r["Track"] = Ink(light ? "#ADB8C5" : "#525C69");
        r["Switch"] = Ink(light ? "#13874A" : "#24B963");
        r["Accent"] = Ink(light ? "#13874A" : Healthy);
        r["AccentText"] = Ink(light ? "#076336" : "#73E89F");
        r["Selected"] = Ink(light ? "#260FB362" : "#3430D158");
    }

    static TextBlock MenuSymbol(Window menu, string glyph) {
        return new TextBlock { Text = glyph, Style = (Style)menu.Resources["Icon"] };
    }

    static void MenuAction(Window menu, StackPanel group, string glyph, string text, Action action) {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(MenuSymbol(menu, glyph));
        row.Children.Add(new TextBlock { Text = text });
        var button = new Button { Content = row };
        AutomationProperties.SetName(button, text);
        button.Click += (s,e) => { menu.Close(); action(); };
        group.Children.Add(button);
    }

    static CheckBox MenuSwitch(Window menu, StackPanel group, string glyph, string text, bool enabled, Action<bool> change) {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(MenuSymbol(menu, glyph));
        row.Children.Add(new TextBlock { Text = text });
        var toggle = new CheckBox { Content = row, IsChecked = enabled };
        AutomationProperties.SetName(toggle, text);
        toggle.Checked += (s,e) => change(true);
        toggle.Unchecked += (s,e) => change(false);
        group.Children.Add(toggle);
        return toggle;
    }

    void MenuAccounts(Window menu) {
        var pane = (Border)menu.FindName("AccountPane");
        var list = (StackPanel)menu.FindName("AccountRows");
        var count = (TextBlock)menu.FindName("Count");
        var arrow = (TextBlock)menu.FindName("Chevron");
        var muted = (Brush)menu.Resources["Muted"];
        Action updateCount = () => count.Text = visible.Length + " / " + availableAccounts.Length;
        updateCount();
        ((Button)menu.FindName("Accounts")).Click += (s,e) => {
            bool expand = pane.Visibility != Visibility.Visible;
            pane.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            arrow.Text = expand ? "\uE70E" : "\uE70D";
            if (!expand) return;
            updateCount();
            list.Children.Clear();
            if (availableAccounts.Length == 0) list.Children.Add(new TextBlock {
                Text = EmptyAccountsText, Foreground = muted, Margin = new Thickness(9, 7, 9, 7)
            });
            foreach (var a in availableAccounts) {
                string name = a.name ?? a.provider ?? "";
                string suffix = AccountSuffix(a);
                var title = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis };
                var pin = new TextBlock { Text = suffix, FontSize = 11.5, Foreground = muted,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                var item = new CheckBox { Content = Line(title, pin), IsChecked = !settings.hidden.Contains(a.pin),
                    IsEnabled = !String.IsNullOrEmpty(a.pin), ToolTip = name + suffix };
                AutomationProperties.SetName(item, name + suffix);
                item.Checked += (sender,args) => { ShowAccount(a.pin, true); updateCount(); };
                item.Unchecked += (sender,args) => { ShowAccount(a.pin, false); updateCount(); };
                list.Children.Add(item);
            }
        };
    }

    void MenuAppearance(Window menu) {
        var tint = (Slider)menu.FindName("Tint");
        var value = (TextBlock)menu.FindName("TintValue");
        tint.Value = TintPercent;
        value.Text = TintPercent + "%";
        tint.ValueChanged += (s,e) => {
            ChangeTint((int)Math.Round(tint.Value));
            value.Text = TintPercent + "%";
        };
        var minus = (Button)menu.FindName("Minus");
        var plus = (Button)menu.FindName("Plus");
        var size = (Button)menu.FindName("ScaleValue");
        ((TextBlock)menu.FindName("ScaleLabel")).Text = embedded ? "详情卡尺寸" : "悬浮窗尺寸";
        Action<double> resize = next => {
            SetUiScale(next);
            size.Content = Math.Round(uiScale * 100) + "%";
            minus.IsEnabled = uiScale > .75;
            plus.IsEnabled = uiScale < 1.35;
        };
        resize(uiScale);
        minus.Click += (s,e) => resize(uiScale - .05);
        plus.Click += (s,e) => resize(uiScale + .05);
        size.Click += (s,e) => resize(1);
    }

    Window BuildMenu(BarInstance bar, bool fromTray, bool light) {
        Window menu;
        using (var stream = typeof(Widget).Assembly.GetManifestResourceStream("Menu.xaml"))
            menu = (Window)XamlReader.Load(stream);
        MenuTheme(menu, light);
        ((Image)menu.FindName("Kitten")).Source = Imaging.CreateBitmapSourceFromHIcon(tray.Icon.Handle,
            Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        bool hidden = embedded ? barHidden : !IsVisible;
        ((TextBlock)menu.FindName("Eye")).Text = hidden ? "\uE7B3" : "\uED1A";
        ((TextBlock)menu.FindName("VisibilityLabel")).Text = hidden ? "显示" : "隐藏";
        var visibility = (Button)menu.FindName("VisibilityAction");
        AutomationProperties.SetName(visibility, hidden ? "显示悬浮窗" : "隐藏到托盘");
        visibility.Click += (s,e) => { menu.Close(); ToggleVisibility(); };
        var taskbar = (RadioButton)menu.FindName("OnBar");
        var desktop = (RadioButton)menu.FindName("OnDesktop");
        taskbar.IsChecked = embedded;
        desktop.IsChecked = !embedded;
        taskbar.Checked += (s,e) => { menu.Close(); SetTaskbar(true); };
        desktop.Checked += (s,e) => { menu.Close(); Reveal(); };
        MenuAccounts(menu);
        MenuAppearance(menu);
        var linear = (RadioButton)menu.FindName("Linear");
        var rings = (RadioButton)menu.FindName("Rings");
        ((TextBlock)menu.FindName("StyleLabel")).Text = embedded ? "任务栏样式" : "贴边样式";
        linear.IsChecked = embedded ? taskbarLinear : dockLinear;
        rings.IsChecked = !linear.IsChecked;
        var options = (StackPanel)menu.FindName("Options");
        var actions = (StackPanel)menu.FindName("Actions");
        if (embedded) {
            linear.Checked += (s,e) => SetBarStyle(true);
            rings.Checked += (s,e) => SetBarStyle(false);
            var screens = new StackPanel();
            MenuSwitch(menu, options, "\uE7F8", "所有屏幕同步显示", taskbarAllScreens, enabled => {
                SetAllScreens(enabled, bar == null ? null : bar.Key);
                screens.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
            });
            screens.Visibility = taskbarAllScreens ? Visibility.Collapsed : Visibility.Visible;
            options.Children.Add(screens);
            if (bar != null) {
                foreach (var tb in FindTaskbars()) {
                    if (tb.Key == bar.Key) continue;
                    MenuAction(menu, screens, "\uE8AB", "移到" + tb.Key.Replace(@"\\.\DISPLAY", "屏幕 ") + " 的任务栏", () => {
                        taskbarScreen = tb.Key;
                        SavePosition(Left, Top);
                        LocateBars();
                    });
                }
                MenuAction(menu, actions, "\uE8A5", popoverOwner == bar ? "收起详情卡片" : "查看完整详情", () => OpenPopover(bar));
            }
            MenuAction(menu, actions, "\uE777", "恢复默认位置", () => {
                string key = bar == null ? taskbarScreen : bar.Key;
                if (key != null) barSlotsPref.Remove(key);
                if (bar == null || bar.IsPrimary) barPreference = null;
                SavePosition(Left, Top);
                LocateBars();
            });
        } else {
            var minimum = MenuSwitch(menu, options, "\uE9D9", "侧边仅显示最低额度", lowestOnly, enabled => {
                lowestOnly = enabled;
                DockAt(edge);
            });
            linear.Checked += (s,e) => { SetDockStyle(true); minimum.IsChecked = false; };
            rings.Checked += (s,e) => { SetDockStyle(false); minimum.IsChecked = false; };
            MenuSwitch(menu, options, "\uE7B3", "钉住时鼠标靠近渐隐", fadeOnHover, enabled => {
                fadeOnHover = enabled;
                SyncPeek();
                SavePosition(Left, Top);
            });
            var top = MenuSwitch(menu, options, "\uE74A", "保持置顶", Topmost, enabled => { Topmost = enabled; PlaceGlass(); });
            top.IsEnabled = !clickThrough;
            MenuAction(menu, actions, "\uE718", clickThrough ? "取消钉住" : "钉住并穿透", TogglePass);
        }
        if (fromTray) MenuAction(menu, actions, "\uE7E8", "退出悬浮窗", Close);
        return menu;
    }
}

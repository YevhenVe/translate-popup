using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;

namespace TranslatePopup;

/// <summary>Notification-area icon on Shell_NotifyIcon directly (no WinForms), with a WPF context menu.</summary>
internal sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8000 + 1; // WM_APP + 1
    private const int WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205;
    // The version is in the tooltip, so hovering the icon tells which build is running.
    private static readonly string Tip = $"Translate Popup {AboutWindow.Version} — press Ctrl+C twice";

    private readonly HwndSource _window;
    private readonly IntPtr _hIcon;
    private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private ContextMenu _menu = new();

    public TrayIcon()
    {
        _window = new HwndSource(new HwndSourceParameters("TranslatePopupTray")
        {
            WindowStyle = unchecked((int)0x80000000),
            Width = 0,
            Height = 0,
        });
        _window.AddHook(WndProc);
        _hIcon = DrawIcon();
        Add();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage && (int)lParam is WM_RBUTTONUP or WM_LBUTTONUP)
        {
            ShowMenu();
            handled = true;
        }
        else if (msg == _taskbarCreated)
        {
            Add(); // Explorer restarted
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        App.Instance.ApplyMenuTheme();
        _menu.IsOpen = false;
        _menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        _menu.Closed += (_, _) => App.Instance.SettingsMenuClosed();
        BuildMenu();
        _menu.IsOpen = true;
        // Without foreground the menu would not close when clicking elsewhere.
        if (PresentationSource.FromVisual(_menu) is HwndSource popup)
            SetForegroundWindow(popup.Handle);
    }

    private void BuildMenu()
    {
        var app = App.Instance;
        _menu.Items.Add(new MenuItem { Header = "Select text and press Ctrl+C twice", IsEnabled = false });
        _menu.Items.Add(new MenuItem { Header = "Enter in the popup replaces the text with it", IsEnabled = false });
        _menu.Items.Add(new Separator());

        // Rules: the language Google detects decides the language to translate into. The popup's own
        // language menu overrides them for one translation.
        var rules = new MenuItem { Header = "Translate into" };
        foreach (var source in Languages.Targets)
            rules.Items.Add(RuleItem(source.Code, source.Name, app.Settings.TargetFor(source.Code)));
        rules.Items.Add(new Separator());
        rules.Items.Add(RuleItem(null, "Other languages", app.Settings.OtherTarget));
        _menu.Items.Add(rules);

        var fixLayout = new MenuItem
        {
            Header = "Fix wrong keyboard layout (ghbdtn → привет)",
            IsCheckable = true,
            IsChecked = app.Settings.FixLayout,
        };
        fixLayout.Click += (_, _) =>
        {
            app.Settings.FixLayout = fixLayout.IsChecked;
            app.Settings.Save();
        };
        _menu.Items.Add(fixLayout);

        // Groq: translation by meaning with the user's own API key, after Google's quick one.
        var hasKey = !string.IsNullOrWhiteSpace(app.Settings.GroqKey);
        var groq = new MenuItem { Header = "Groq (translation by meaning)" };
        var useGroq = new MenuItem
        {
            Header = hasKey ? "Use Groq after Google" : "Use Groq after Google (enter a key first)",
            IsCheckable = true,
            IsChecked = hasKey && app.Settings.UseGroq,
            IsEnabled = hasKey,
        };
        useGroq.Click += (_, _) =>
        {
            app.Settings.UseGroq = useGroq.IsChecked;
            app.Settings.Save();
        };
        groq.Items.Add(useGroq);
        var enterKey = new MenuItem { Header = hasKey ? "Change API key…" : "Enter API key…" };
        enterKey.Click += (_, _) => KeyWindow.ShowOnce();
        groq.Items.Add(enterKey);
        _menu.Items.Add(groq);
        _menu.Items.Add(new Separator());

        var look = new MenuItem { Header = "Popup appearance" };
        // The slider shows transparency (as the item is named); the setting stores how solid the tint is.
        look.Items.Add(SliderItem(Settings.MinTintOpacity, Settings.MaxTintOpacity, 100 - app.Settings.TintOpacity,
            v => $"Background transparency: {v}%", v => app.SetTintOpacity(100 - v, PreviewAnchor())));
        look.Items.Add(SliderItem(Settings.MinShadowOpacity, Settings.MaxShadowOpacity, app.Settings.ShadowOpacity,
            v => $"Shadow opacity: {v}%", v => app.SetShadowOpacity(v, PreviewAnchor())));
        look.Items.Add(SliderItem(Settings.MinFontSize, Settings.MaxFontSize, app.Settings.FontSize,
            v => $"Font size: {v}", v => app.SetFontSize(v, PreviewAnchor())));
        _menu.Items.Add(look);
        _menu.Items.Add(new Separator());

        // Three ways to start with Windows: some PCs (or antivirus programs) skip or clean one of them.
        // The ticks are read back from Windows each time, so they show what is really set up.
        var autostart = new MenuItem { Header = "Start with Windows" };
        var current = Autostart.Current;
        foreach (var (method, label) in new[]
        {
            (AutostartMethod.Off, "Off"),
            (AutostartMethod.Registry, "Registry (Run key)"),
            (AutostartMethod.Shortcut, "Startup folder shortcut"),
            (AutostartMethod.Task, "Task Scheduler"),
        })
        {
            var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = current == method };
            item.Click += (_, _) => Autostart.Set(method);
            autostart.Items.Add(item);
            if (method == AutostartMethod.Off)
                autostart.Items.Add(new Separator());
        }
        autostart.IsChecked = current != AutostartMethod.Off;
        _menu.Items.Add(autostart);
        _menu.Items.Add(new Separator());

        var about = new MenuItem { Header = "About" };
        about.Click += (_, _) => AboutWindow.ShowOnce();
        _menu.Items.Add(about);

        var exit = new MenuItem { Header = "Exit" };
        exit.Click += (_, _) => app.Shutdown();
        _menu.Items.Add(exit);
    }

    /// <summary>"English → Russian ▸" with the other languages to choose from, the current one ticked.</summary>
    private static MenuItem RuleItem(string? source, string sourceName, string target)
    {
        var app = App.Instance;
        var rule = new MenuItem { Header = $"{sourceName} → {Languages.Name(target)}" };
        foreach (var language in Languages.Targets)
        {
            if (language.Code == source)
                continue; // never into its own language
            var item = new MenuItem { Header = language.Name, IsCheckable = true, IsChecked = language.Code == target };
            var code = language.Code;
            item.Click += (_, _) => app.SetTarget(source, code);
            rule.Items.Add(item);
        }
        return rule;
    }

    /// <summary>A labelled slider in steps of one (the wheel moves it by one); the menu stays open while dragging.</summary>
    private static MenuItem SliderItem(int min, int max, int value, Func<int, string> text, Action<int> apply)
    {
        var label = new TextBlock { Text = text(value) };
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            Width = 240,
            SmallChange = 1,
            LargeChange = 1,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            IsMoveToPointEnabled = true,
            Margin = new Thickness(0, 4, 0, 0),
        };
        slider.ValueChanged += (_, e) =>
        {
            label.Text = text((int)e.NewValue);
            apply((int)e.NewValue);
        };
        slider.PreviewMouseWheel += (_, e) =>
        {
            slider.Value += Math.Sign(e.Delta);
            e.Handled = true;
        };
        return new MenuItem
        {
            Header = new StackPanel { Children = { label, slider }, Margin = new Thickness(0, 2, 8, 2) },
            StaysOpenOnClick = true,
        };
    }

    /// <summary>Where the settings preview goes: to the left of the open menu, so neither covers the other.</summary>
    private Native.POINT PreviewAnchor()
    {
        if (PresentationSource.FromVisual(_menu) is HwndSource menu && Native.GetWindowRect(menu.Handle, out var rect))
        {
            var (_, scale) = Native.MonitorAt(new Native.POINT { X = rect.Left, Y = rect.Top });
            var cardWidth = (TranslationPopup.TextWidth + 60) * scale;
            return new Native.POINT { X = rect.Left - (int)cardWidth - (int)(24 * scale), Y = rect.Top };
        }
        Native.GetCursorPos(out var cursor);
        return cursor;
    }

    private void Add()
    {
        var data = NewData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _hIcon;
        data.szTip = Tip;
        Shell_NotifyIcon(NIM_ADD, ref data);
    }

    private NOTIFYICONDATA NewData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _window.Handle,
        uID = 1,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    /// <summary>The icon at the notification area's own size, so it is drawn sharp rather than scaled down.</summary>
    private static IntPtr DrawIcon()
    {
        var size = Math.Max(16, GetSystemMetrics(SM_CXSMICON));
        var png = AppIcon.Png(size);
        return CreateIconFromResourceEx(png, (uint)png.Length, true, 0x00030000, size, size, 0);
    }

    public void Dispose()
    {
        var data = NewData();
        Shell_NotifyIcon(NIM_DELETE, ref data);
        DestroyIcon(_hIcon);
        _window.Dispose();
    }

    private const uint NIM_ADD = 0, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4;
    private const int SM_CXSMICON = 49;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string message);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconFromResourceEx(byte[] data, uint size, bool icon, uint version, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}

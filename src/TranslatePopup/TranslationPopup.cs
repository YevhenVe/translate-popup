using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using static TranslatePopup.Native;

namespace TranslatePopup;

/// <summary>
/// The translation flyout: a borderless, never-activating, topmost window next to the mouse.
/// WPF draws the text; <see cref="AcrylicLayer"/> draws the acrylic card underneath it.
/// The window is <see cref="Padding"/> larger than the card on every side to leave room for the shadow.
/// </summary>
internal sealed class TranslationPopup
{
    public const double Padding = 40;   // DIP around the card, for the shadow (blur + offset must fit)
    public const double Radius = 16;    // card corners, DIP
    public const double TextWidth = 400; // longest line, DIP
    public const double MinCardWidth = 220;
    public const int AnimationMs = 120;
    public const double SlideDip = 8;

    private static readonly Brush CardHitBrush = Frozen(Color.FromArgb(1, 0, 0, 0));
    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private const string CopyGlyph = "", CheckGlyph = "", ArrowGlyph = "\uE72A", ChevronGlyph = "\uE70D";
    public const double MaxCardHeight = 640; // DIP; longer translations scroll

    private readonly HwndSource _backdrop; // acrylic only
    private readonly HwndSource _source;   // text
    private readonly AcrylicLayer _acrylic;
    private readonly Grid _content;
    private readonly TranslateTransform _slide = new();
    private readonly TextBlock _sourceLabel, _arrow, _targetLabel, _chevron;
    private readonly Border _targetButton;
    private readonly Border _cardBorder;
    private ContextMenu? _languageMenu;
    private string? _from, _to; // languages of what is on screen: detected source (null = not yet) and target
    private readonly TextBox _text;
    private readonly TextBlock _sizer; // invisible twin of _text that gives the popup its size
    private readonly ScrollViewer _scroll;
    private readonly Border _copyButton;
    private readonly TextBlock _copyIcon;
    private readonly DispatcherTimer _copiedTimer = new() { Interval = TimeSpan.FromSeconds(1.2) };

    private Brush _textBrush = Brushes.White, _mutedBrush = Brushes.Gray, _hoverBrush = Brushes.Transparent;
    private POINT _anchor;
    private RECT _card;
    private MouseDownHook? _mouseHook;
    private string _copyText = "";
    private bool _dragging, _moved, _preview;
    private int _fitChecks;
    private POINT _dragStart;
    private RECT _dragOrigin;

    public bool IsOpen { get; private set; }

    /// <summary>Dev: ignore clicks elsewhere, so the popup stays up for screenshots.</summary>
    public static bool Pinned { get; set; }

    /// <summary>A language was picked in the popup's menu: translate the same text into it.</summary>
    public event Action<string>? TargetChosen;

    public TranslationPopup()
    {
        _copyIcon = new TextBlock
        {
            FontFamily = IconFont,
            FontSize = 14,
            Text = CopyGlyph,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _copyButton = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Child = _copyIcon,
            ToolTip = "Copy translation",
            HorizontalAlignment = HorizontalAlignment.Right,
            Cursor = Cursors.Hand,
        };
        _copyButton.MouseEnter += (_, _) => _copyButton.Background = _hoverBrush;
        _copyButton.MouseLeave += (_, _) => _copyButton.Background = Brushes.Transparent;
        _copyButton.MouseLeftButtonDown += (_, e) => e.Handled = true; // a click here copies, it doesn't drag
        _copyButton.MouseLeftButtonUp += (_, _) => CopyTranslation();
        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            _copyIcon.Text = CopyGlyph;
        };

        // Header, as Google Translate puts it: "Detect language → RU ⌄". The source side shows the language
        // Google detected; the target is a button with a menu of the languages to translate into.
        _sourceLabel = new TextBlock { FontFamily = TextFont, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        _arrow = new TextBlock
        {
            FontFamily = IconFont,
            FontSize = 11,
            Text = ArrowGlyph,
            Margin = new Thickness(6, 1, 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _targetLabel = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _chevron = new TextBlock
        {
            FontFamily = IconFont,
            FontSize = 9,
            Text = ChevronGlyph,
            Margin = new Thickness(5, 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _targetButton = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 3, 6, 3),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = "Translate into",
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _targetLabel, _chevron } },
        };
        _targetButton.MouseEnter += (_, _) => _targetButton.Background = _hoverBrush;
        _targetButton.MouseLeave += (_, _) => _targetButton.Background = Brushes.Transparent;
        _targetButton.MouseLeftButtonDown += (_, e) => e.Handled = true; // a click here opens the menu, it doesn't drag
        _targetButton.MouseLeftButtonUp += (_, _) => OpenLanguageMenu();

        var header = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        header.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _sourceLabel, _arrow, _targetButton },
        });
        header.Children.Add(_copyButton);

        // A read-only TextBox so the translation can be selected and copied (Ctrl+C, Ctrl+A, right-click menu).
        _text = new TextBox
        {
            Style = (Style)Application.Current.FindResource("PopupText"),
            FontFamily = TextFont,
            FontSize = 15,
            TextWrapping = TextWrapping.Wrap,
        };
        TextBlock.SetLineStackingStrategy(_text, LineStackingStrategy.BlockLineHeight);
        TextBlock.SetLineHeight(_text, 22);
        // A TextBox only lays out the lines it has shown, so measuring it gives the size of the first line.
        // A hidden TextBlock with the same text and font sizes the popup; the TextBox fills that space on top.
        // Its padding matches the TextBox's 2 px text inset, plus 2 px so it wraps a hair earlier than the
        // TextBox and the TextBox never needs a line more than was measured.
        _sizer = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 15,
            LineHeight = 22,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(2, 0, 4, 0),
            Visibility = Visibility.Hidden,
        };
        var textHost = new Grid
        {
            MaxWidth = TextWidth,
            Margin = new Thickness(-2, 0, 4, 0), // undo the TextBox's inset so the text lines up with the label
            Children = { _sizer, _text },
        };
        _text.ContextMenu = TextMenu();
        // Keyboard shortcuts need focus, which the popup normally never takes: clicking into the text grants it.
        _text.PreviewMouseDown += (_, _) => Activate();
        // The outer ScrollViewer does the scrolling (it sizes the popup); the TextBox would swallow the wheel.
        _text.PreviewMouseWheel += (_, e) =>
        {
            _scroll!.ScrollToVerticalOffset(_scroll.VerticalOffset - e.Delta / 3.0);
            e.Handled = true;
        };
        _scroll = new ScrollViewer
        {
            Content = textHost,
            Style = (Style)Application.Current.FindResource("PopupScroll"), // thin Windows 11-style bar (Menus.xaml)
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };

        var stack = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(header, Dock.Top);
        stack.Children.Add(header);
        stack.Children.Add(_scroll);

        _content = new Grid
        {
            Margin = new Thickness(Padding),
            MinWidth = MinCardWidth,
            UseLayoutRounding = true,
            RenderTransform = _slide,
            Children =
            {
                // Alpha 1, not 0: in a layered window fully transparent pixels let clicks through. The card must
                // catch them (drag, text), while the shadow padding around it passes them on to the window below.
                (_cardBorder = new Border { Padding = new Thickness(16, 8, 10, 14), Child = stack, Background = CardHitBrush }),
            },
        };
        TextOptions.SetTextFormattingMode(_content, TextFormattingMode.Ideal);
        _content.MouseLeftButtonDown += StartDrag;
        _content.MouseMove += Drag;
        _content.MouseLeftButtonUp += (_, _) => _content.ReleaseMouseCapture();
        _content.LostMouseCapture += (_, _) => _dragging = false;

        // Two windows at the same spot. Composition visuals always end up above a window's own (WPF) surface,
        // so the acrylic gets a window of its own with no surface at all, and the text sits in a transparent
        // WPF window owned by it — Windows keeps an owned window above its owner.
        _backdrop = new HwndSource(new HwndSourceParameters("TranslatePopupBackdrop")
        {
            WindowStyle = WS_POPUP,
            ExtendedWindowStyle = WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_NOREDIRECTIONBITMAP,
            Width = 1,
            Height = 1,
            PositionX = -32000,
            PositionY = -32000,
        });
        PrepareFrame(_backdrop.Handle);
        // Composition draws this window's only content: keep it matched to the window's real size, whoever resized it.
        _backdrop.AddHook(BackdropProc);
        // Win32 windows only get a working host backdrop brush (the acrylic blur) when they opt in.
        SetDwm(_backdrop.Handle, DWMWA_USE_HOSTBACKDROPBRUSH, 1);

        _source = new HwndSource(new HwndSourceParameters("TranslatePopup")
        {
            WindowStyle = WS_POPUP,
            ExtendedWindowStyle = WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            ParentWindow = _backdrop.Handle, // owner, for a popup
            Width = 1,
            Height = 1,
            PositionX = -32000,
            PositionY = -32000,
            UsesPerPixelTransparency = true,
        });
        _source.SizeToContent = SizeToContent.Manual;
        _source.AddHook(WndProc);
        // A layered window: per-pixel alpha where the acrylic window underneath shows through, and Windows swaps
        // size and pixels in one step — a window with an extended DWM frame showed black for a frame on resize.
        PrepareFrame(_source.Handle);
        _source.RootVisual = _content;

        _acrylic = new AcrylicLayer(_backdrop.Handle);
    }

    /// <summary>No DWM corners, border or backdrop of its own (transparency comes from the content itself).</summary>
    private static void PrepareFrame(IntPtr hwnd)
    {
        SetDwm(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_DONOTROUND);
        SetDwm(hwnd, DWMWA_BORDER_COLOR, DWMWA_COLOR_NONE);
        SetDwm(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, DWMSBT_NONE);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            // Clicks on the buttons or the card must not steal focus from the app being read;
            // a click into the text does, so it can be selected and copied with the keyboard.
            handled = true;
            return new IntPtr(OverText() ? MA_ACTIVATE : MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    private IntPtr BackdropProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_SIZE)
        {
            var size = (long)lParam;
            _acrylic?.Layout((int)(size & 0xFFFF), (int)((size >> 16) & 0xFFFF), CurrentScale(), Padding, Radius);
        }
        return IntPtr.Zero;
    }

    private bool OverText()
    {
        if (!IsOpen || !GetCursorPos(out var cursor))
            return false;
        var local = _text.PointFromScreen(new Point(cursor.X, cursor.Y));
        return local.X >= 0 && local.Y >= 0 && local.X < _text.ActualWidth && local.Y < _text.ActualHeight;
    }

    private void Activate()
    {
        if (GetForegroundWindow() != _source.Handle)
            SetForegroundWindow(_source.Handle);
        _text.Focus();
    }

    /// <summary>The popup has keyboard focus (the user clicked into the text).</summary>
    public bool HasFocus => IsOpen && GetForegroundWindow() == _source.Handle;

    private static ContextMenu TextMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "Copy", Command = ApplicationCommands.Copy, InputGestureText = "" });
        menu.Items.Add(new MenuItem { Header = "Select all", Command = ApplicationCommands.SelectAll });
        menu.Opened += (_, _) => App.Instance.ApplyMenuTheme();
        return menu;
    }

    private double CurrentScale() => _source.CompositionTarget?.TransformToDevice.M11 ?? 1.0;

    /// <summary>Opens (or refreshes) the popup next to <paramref name="anchor"/> with a "translating…" line.</summary>
    /// <param name="target">The language it is being translated into, if already known.</param>
    public void ShowLoading(POINT anchor, string? target)
    {
        _preview = false;
        _anchor = anchor;
        _copyText = "";
        _copyButton.Visibility = Visibility.Hidden;
        SetContent(null, target, "Translating…", muted: true);
    }

    public void ShowResult(string from, string to, string text)
    {
        _copyText = text;
        _copyButton.Visibility = Visibility.Visible;
        SetContent(from, to, text, muted: false);
    }

    public void ShowError(string? target, string message)
    {
        _copyText = "";
        _copyButton.Visibility = Visibility.Hidden;
        SetContent(null, target, message, muted: true);
    }

    /// <summary>
    /// A sample popup for the settings sliders. Unlike a real one it ignores clicks elsewhere
    /// (those land on the menu); whoever opened it closes it.
    /// </summary>
    public void ShowPreview(POINT anchor)
    {
        if (!IsOpen || !_preview)
        {
            _preview = true;
            _anchor = anchor;
            _mouseHook?.Dispose();
            _mouseHook = null;
        }
        _copyText = "";
        _copyButton.Visibility = Visibility.Visible;
        SetContent("en", "ru",
            "This is how a translation will look. Select text in any app and press Ctrl+C twice.", muted: false);
    }

    public bool IsPreview => IsOpen && _preview;

    /// <summary>Re-reads the settings into an open popup (size included).</summary>
    public void Refresh()
    {
        if (!IsOpen)
            return;
        App.Instance.ApplyPopupTheme(this);
        _fitChecks = 0;
        Place();
    }

    private void SetContent(string? from, string? to, string text, bool muted)
    {
        _fitChecks = 0;
        App.Instance.ApplyPopupTheme(this);
        _from = from;
        _to = to;
        _sourceLabel.Text = from is null ? "Detect language" : $"{Languages.Name(from)} (detected)";
        _targetLabel.Text = to is null ? "…" : Languages.Short(to);
        _languageMenu?.SetCurrentValue(ContextMenu.IsOpenProperty, false);
        _text.Text = text;
        _sizer.Text = text;
        _text.Foreground = muted ? _mutedBrush : _textBrush;
        _copyIcon.Text = CopyGlyph;
        _scroll.ScrollToTop();
        Place();
    }

    public void ApplyTheme(bool dark, bool translucent, int tintOpacity, int shadowOpacity, int fontSize)
    {
        _text.FontSize = fontSize;
        _sizer.FontSize = fontSize;
        TextBlock.SetLineHeight(_text, Math.Round(fontSize * 1.45));
        _sizer.LineHeight = Math.Round(fontSize * 1.45);
        _text.SelectionBrush = Frozen(App.AccentColor(dark));
        _textBrush = Frozen(dark ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x1A, 0x1A, 0x1A));
        _mutedBrush = Frozen(dark ? Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x9E, 0x00, 0x00, 0x00));
        _hoverBrush = Frozen(dark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0C, 0x00, 0x00, 0x00));
        _sourceLabel.Foreground = _mutedBrush;
        _arrow.Foreground = _mutedBrush;
        _targetLabel.Foreground = _textBrush;
        _chevron.Foreground = _mutedBrush;
        _copyIcon.Foreground = _mutedBrush;
        _acrylic.ApplyTheme(dark, translucent, tintOpacity, shadowOpacity);
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>Sizes both windows to the content and puts the card just below-right of the anchor, kept on screen.</summary>
    private void Place()
    {
        var hwnd = _source.Handle;
        var (work, scale) = MonitorAt(_anchor);
        if (!IsOpen)
        {
            // Move first while hidden so a monitor with another DPI rescales WPF before we measure.
            SetWindowPos(_backdrop.Handle, IntPtr.Zero, _anchor.X, _anchor.Y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            SetWindowPos(hwnd, IntPtr.Zero, _anchor.X, _anchor.Y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            scale = CurrentScale();
        }

        // At most 640 DIP (and never taller than the screen); the text scrolls inside.
        _cardBorder.MaxHeight = Math.Min(MaxCardHeight, (work.Bottom - work.Top) / scale - 24);
        var (width, height) = MeasureWindow(scale);
        var pad = (int)Math.Round(Padding * scale);
        var gap = (int)Math.Round(12 * scale);

        // Card corner (not window corner) goes just below-right of the pointer.
        var x = _anchor.X + gap - pad;
        var y = _anchor.Y + gap * 3 / 2 - pad;
        if (x + width - pad > work.Right)
            x = work.Right - width + pad;
        if (y + height - pad > work.Bottom)
            y = _anchor.Y - gap - height + pad; // no room below: above the pointer
        x = Math.Max(x, work.Left - pad);
        y = Math.Max(y, work.Top - pad);
        if (IsOpen && _moved && GetWindowRect(hwnd, out var current))
            (x, y) = (current.Left, current.Top);

        var opening = !IsOpen;
        _acrylic.Layout(width, height, scale, Padding, Radius);
        SetWindowPos(_backdrop.Handle, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        _card = new RECT { Left = x + pad, Top = y + pad, Right = x + width - pad, Bottom = y + height - pad };

        if (opening)
        {
            IsOpen = true;
            _moved = false;
            AnimateIn(scale);
        }
        if (!_preview && !Pinned && _mouseHook is null)
            _mouseHook = new MouseDownHook(OnMouseDown);

        // Once WPF has really laid the new content out, check it still needs this size; a stale measure
        // (fonts, the TextBox) would otherwise leave the text spilling out of the card.
        if (_fitChecks++ < 2)
            _source.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, VerifyFit);
    }

    /// <summary>Window size in physical pixels for the current content, card plus shadow padding.</summary>
    private (int Width, int Height) MeasureWindow(double scale)
    {
        _content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var desired = _content.DesiredSize;
        // A pixel or two of slack: layout rounding at arrange time can come out a hair narrower than the
        // measure, which would wrap the text onto a line the window has no room for.
        return ((int)Math.Ceiling((desired.Width + 2) * scale), (int)Math.Ceiling((desired.Height + 1) * scale));
    }

    private void VerifyFit()
    {
        if (!IsOpen || !GetWindowRect(_source.Handle, out var rect))
            return;
        var (width, height) = MeasureWindow(CurrentScale());
        if (Math.Abs(rect.Right - rect.Left - width) > 1 || Math.Abs(rect.Bottom - rect.Top - height) > 1)
            Place();
    }

    private void AnimateIn(double scale)
    {
        _acrylic.AnimateIn(scale);
        var duration = TimeSpan.FromMilliseconds(AnimationMs);
        _content.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, duration));
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(SlideDip, 0, duration * 2)
        {
            EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 },
        });
    }

    // Dragging: both windows move together (an owned window doesn't follow its owner by itself).

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        GetCursorPos(out _dragStart);
        GetWindowRect(_source.Handle, out _dragOrigin);
        _dragging = _content.CaptureMouse();
        e.Handled = true;
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (!_dragging)
            return;
        GetCursorPos(out var now);
        var x = _dragOrigin.Left + now.X - _dragStart.X;
        var y = _dragOrigin.Top + now.Y - _dragStart.Y;
        const uint move = SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE;
        SetWindowPos(_backdrop.Handle, IntPtr.Zero, x, y, 0, 0, move);
        SetWindowPos(_source.Handle, IntPtr.Zero, x, y, 0, 0, move);
        var pad = (int)Math.Round(Padding * CurrentScale());
        var width = _dragOrigin.Right - _dragOrigin.Left;
        var height = _dragOrigin.Bottom - _dragOrigin.Top;
        _card = new RECT { Left = x + pad, Top = y + pad, Right = x + width - pad, Bottom = y + height - pad };
        _moved = true; // later content updates keep it where it was dropped
    }

    /// <summary>The target language button: RU / UA / SP / EN, the current one ticked, the detected one off.</summary>
    public void OpenLanguageMenu()
    {
        if (_preview || !IsOpen)
            return;
        App.Instance.ApplyMenuTheme();
        _languageMenu = new ContextMenu
        {
            PlacementTarget = _targetButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            VerticalOffset = 4,
            Style = (Style)Application.Current.FindResource("LanguageMenu"),
        };
        foreach (var language in Languages.Targets)
        {
            var item = new MenuItem
            {
                Header = language.Short,
                ToolTip = language.Name,
                IsCheckable = true,
                IsChecked = language.Code == _to,
                IsEnabled = _from is null || language.Code != Languages.Normalize(_from), // not into its own language
                Style = (Style)Application.Current.FindResource("LanguageItem"),
            };
            var code = language.Code;
            item.Click += (_, _) =>
            {
                if (code != _to)
                    TargetChosen?.Invoke(code);
            };
            _languageMenu.Items.Add(item);
        }
        _languageMenu.IsOpen = true;
    }

    private void OnMouseDown(POINT point)
    {
        // A click in the language menu is outside the card but belongs to the popup.
        if (_languageMenu is { IsOpen: true })
            return;
        // A click in the text's right-click menu is outside the card but belongs to the popup.
        if (!_card.Contains(point) && _text.ContextMenu is not { IsOpen: true })
            _source.Dispatcher.BeginInvoke(Hide);
    }

    public void Hide()
    {
        if (!IsOpen)
            return;
        IsOpen = false;
        _preview = false;
        if (_languageMenu is { IsOpen: true })
            _languageMenu.IsOpen = false;
        _mouseHook?.Dispose();
        _mouseHook = null;
        const uint hide = SWP_HIDEWINDOW | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE;
        SetWindowPos(_source.Handle, IntPtr.Zero, 0, 0, 0, 0, hide);
        SetWindowPos(_backdrop.Handle, IntPtr.Zero, 0, 0, 0, 0, hide);
    }

    private void CopyTranslation()
    {
        if (_copyText.Length == 0)
            return;
        try
        {
            // The selected part if there is one, else the whole translation.
            Clipboard.SetText(_text.SelectionLength > 0 ? _text.SelectedText : _copyText);
            _copyIcon.Text = CheckGlyph;
            _copiedTimer.Stop();
            _copiedTimer.Start();
        }
        catch (Exception)
        {
            // Clipboard busy in another app; the user can simply click again.
        }
    }
}

using System;
using System.Linq;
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
    private const double ShadowBlur = 32, ShadowDepth = 4, ShadowInset = 8; // DIP; blur + depth must fit in Padding

    private static readonly Brush CardHitBrush = Frozen(Color.FromArgb(1, 0, 0, 0));
    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private const string CopyGlyph = "", CheckGlyph = "", ArrowGlyph = "\uE72A", ChevronGlyph = "\uE70D";
    private const string CloseGlyph = "";
    public const double MaxCardHeight = 640; // DIP; longer translations scroll

    private readonly HwndSource _backdrop; // acrylic only
    private readonly HwndSource _source;   // text
    private readonly AcrylicLayer _acrylic;
    private readonly Grid _content;
    private readonly Grid _shadowHost; // the card's shadow, cut out where the card is
    private readonly System.Windows.Media.Effects.DropShadowEffect _shadowEffect;
    private readonly TextBlock _sourceLabel, _arrow, _targetLabel, _chevron;
    private readonly Border _translateTab, _checkTab; // "Translate | Check" in the header
    private readonly TextBlock _translateTabText, _checkTabText;
    private readonly TextBlock _notes; // under the checked text: what was changed and why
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
    private readonly TextBlock _closeIcon;
    private bool _replaceArmed; // Enter may paste the result over the selection it was made from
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

    /// <summary>On show: the English check (true) or the translation (false).</summary>
    public bool CheckMode { get; private set; }

    /// <summary>A tab was picked (click or Tab): true = check the text, false = translate it.</summary>
    public event Action<bool>? ModeChosen;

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

        // "Translate | Check": the same copied text translated, or (English) checked and smoothed out.
        // Tab switches between them while the popup is up.
        (_translateTab, _translateTabText) = Tab("Translate", "Translate the text (Tab switches)", false);
        (_checkTab, _checkTabText) = Tab("Check", "Check and improve English text (Tab switches)", true);
        var header = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        header.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _translateTab,
                _checkTab,
                new Border { Width = 10 },
                _sourceLabel, _arrow, _targetButton,
            },
        });
        // Clicks elsewhere leave the popup open: it closes with Esc or this button.
        var closeButton = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Child = _closeIcon = new TextBlock
            {
                FontFamily = IconFont,
                FontSize = 10,
                Text = CloseGlyph,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            ToolTip = "Close (Esc)",
            Cursor = Cursors.Hand,
        };
        closeButton.MouseEnter += (_, _) => closeButton.Background = _hoverBrush;
        closeButton.MouseLeave += (_, _) => closeButton.Background = Brushes.Transparent;
        closeButton.MouseLeftButtonDown += (_, e) => e.Handled = true; // a click here closes, it doesn't drag
        closeButton.MouseLeftButtonUp += (_, _) => Hide();
        _copyButton.HorizontalAlignment = HorizontalAlignment.Left;
        header.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(12, 0, 0, 0),
            Children = { _copyButton, closeButton },
        });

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
        var textHost = new SizedByFirstChild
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
        _notes = new TextBlock
        {
            FontFamily = TextFont,
            FontSize = 12.5,
            LineHeight = 18,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = TextWidth,
            Margin = new Thickness(0, 10, 4, 0),
            Visibility = Visibility.Collapsed,
        };
        // Tab in the popup itself (it has focus once its text was clicked) switches too.
        _text.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None && CanSwitch)
            {
                ModeChosen?.Invoke(!CheckMode);
                e.Handled = true;
            }
        };
        _scroll = new ScrollViewer
        {
            Content = new StackPanel { Children = { textHost, _notes } },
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
            Children =
            {
                // Alpha 1, not 0: in a layered window fully transparent pixels let clicks through. The card must
                // catch them (drag, text), while the shadow padding around it passes them on to the window below.
                (_cardBorder = new Border { Padding = new Thickness(16, 8, 10, 14), Child = stack, Background = CardHitBrush }),
            },
        };
        TextOptions.SetTextFormattingMode(_content, TextFormattingMode.Ideal);

        // The shadow, drawn here by WPF: the acrylic window is cut to the card's shape by its region, so it
        // can't hold a shadow any more. A black rounded rectangle casts it, and the clip cuts out the card
        // itself, so neither the rectangle nor the shadow darkens the acrylic.
        _shadowEffect = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = ShadowBlur,
            ShadowDepth = ShadowDepth,
            Direction = 270,
            RenderingBias = System.Windows.Media.Effects.RenderingBias.Quality,
        };
        _shadowHost = new Grid
        {
            IsHitTestVisible = false,
            // Well inside the card: an exact match left the cut-out's anti-aliased edge showing a fringe of the
            // black rectangle (a dark outline on the corners), and a shallow inset left the shadow at full
            // strength right at the card's edge, where the cut-out ended it in a hard dark line.
            Children =
            {
                new Border
                {
                    Margin = new Thickness(ShadowInset),
                    CornerRadius = new CornerRadius(Radius - ShadowInset),
                    Background = Brushes.Black,
                    Effect = _shadowEffect,
                },
            },
        };
        _shadowHost.SizeChanged += (_, e) =>
        {
            var (w, h) = (e.NewSize.Width, e.NewSize.Height);
            var around = new RectangleGeometry(new Rect(-Padding, -Padding, w + 2 * Padding, h + 2 * Padding));
            var card = new RectangleGeometry(new Rect(0, 0, w, h), Radius, Radius);
            var clip = new CombinedGeometry(GeometryCombineMode.Exclude, around, card);
            clip.Freeze();
            _shadowHost.Clip = clip;
        };
        _content.Children.Insert(0, _shadowHost);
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
        CheckMode = false;
        _anchor = anchor;
        _copyText = "";
        _copyButton.Visibility = Visibility.Hidden;
        SetContent(null, target, "Translating…", muted: true);
    }

    /// <param name="engine">Who translated it, shown in the header instead of the language ("Groq"); null = the language.</param>
    public void ShowResult(string from, string to, string text, string? engine = null)
    {
        CheckMode = false;
        _copyText = text;
        _copyButton.Visibility = Visibility.Visible;
        SetContent(from, to, text, muted: false, engine);
    }

    /// <summary>Changes only the engine note of the translation on show, e.g. when Groq failed.</summary>
    public void SetEngineNote(string engine)
    {
        if (IsOpen)
            _sourceLabel.Text = engine;
    }

    /// <summary>
    /// Text typed in the wrong layout, shown fixed: "Typed in EN layout → RU ⌄". The language menu then
    /// translates the fixed text.
    /// </summary>
    public void ShowLayoutFix(POINT anchor, LayoutFix fix)
    {
        _preview = false;
        CheckMode = false;
        _anchor = anchor;
        _copyText = fix.Text;
        _copyButton.Visibility = Visibility.Visible;
        SetContent(fix.Language, fix.Language, fix.Text, muted: false, 
            fix.TypedIn is null ? "Typed in mixed layouts" : $"Typed in {Languages.Short(fix.TypedIn)} layout");
    }

    public void ShowError(string? target, string message)
    {
        CheckMode = false;
        _copyText = "";
        _copyButton.Visibility = Visibility.Hidden;
        SetContent(null, target, message, muted: true);
    }

    /// <summary>Opens (or refreshes) the popup on the Check tab with a "checking…" line.</summary>
    public void ShowCheckLoading(POINT anchor)
    {
        _preview = false;
        _anchor = anchor;
        CheckMode = true;
        _copyText = "";
        _copyButton.Visibility = Visibility.Hidden;
        SetContent(null, null, "Checking…", muted: true, "Groq…");
    }

    /// <summary>The checked text (what Enter and the copy button take) and the notes on what changed.</summary>
    public void ShowCheck(TextCheck check)
    {
        CheckMode = true;
        _copyText = check.Text;
        _copyButton.Visibility = Visibility.Visible;
        var notes = check.Notes.Count > 0 ? string.Join("\n", check.Notes.Select(n => "• " + n))
            : check.Changed ? "Small wording changes, no errors." : "Looks good: nothing to fix.";
        SetContent(null, null, check.Text, muted: false, "Groq", notes);
    }

    public void ShowCheckError(string message)
    {
        CheckMode = true;
        _copyText = "";
        _copyButton.Visibility = Visibility.Hidden;
        SetContent(null, null, message, muted: true, "Check");
    }

    /// <summary>Whether Tab switches the tabs now: a real popup, not the settings preview, with text to work on.</summary>
    public bool CanSwitch => IsOpen && !_preview;

    /// <summary>
    /// Tab pressed in another app: switch only right after the double Ctrl+C (the same rule as Enter), so Tab
    /// in a form filled in later, with the popup still up, isn't taken.
    /// </summary>
    public bool CanSwitchByTab => CanSwitch && _replaceArmed && !HasFocus;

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
        CheckMode = false;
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

    /// <param name="sourceText">The header's left side, instead of the detected language.</param>
    /// <param name="notes">Muted lines under the text (the check's notes); null = none.</param>
    private void SetContent(string? from, string? to, string text, bool muted, string? sourceText = null, string? notes = null)
    {
        _fitChecks = 0;
        App.Instance.ApplyPopupTheme(this);
        _from = from;
        _to = to;
        _sourceLabel.Text = sourceText ?? (from is null ? "Detect language" : $"{Languages.Name(from)} (detected)");
        _targetLabel.Text = to is null ? "…" : Languages.Short(to);
        _languageMenu?.SetCurrentValue(ContextMenu.IsOpenProperty, false);
        _text.Text = text;
        _sizer.Text = text;
        _text.Foreground = muted ? _mutedBrush : _textBrush;
        _notes.Text = notes ?? "";
        _notes.Visibility = notes is null ? Visibility.Collapsed : Visibility.Visible;
        // The check has no languages to pick: only the engine is shown.
        _arrow.Visibility = CheckMode ? Visibility.Collapsed : Visibility.Visible;
        _targetButton.Visibility = CheckMode ? Visibility.Collapsed : Visibility.Visible;
        _copyButton.ToolTip = CheckMode ? "Copy text" : "Copy translation";
        UpdateTabs();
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
        _closeIcon.Foreground = _mutedBrush;
        _notes.Foreground = _mutedBrush;
        UpdateTabs();
        _acrylic.ApplyTheme(dark, translucent, tintOpacity);
        _shadowEffect.Opacity = Math.Clamp(shadowOpacity, 0, 100) / 100.0;
        _shadowHost.Visibility = shadowOpacity > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private (Border, TextBlock) Tab(string title, string tip, bool check)
    {
        var text = new TextBlock { FontFamily = TextFont, FontSize = 12, Text = title, VerticalAlignment = VerticalAlignment.Center };
        var tab = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 3, 7, 3),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = tip,
            Child = text,
        };
        tab.MouseLeftButtonDown += (_, e) => e.Handled = true; // a click here switches, it doesn't drag
        tab.MouseLeftButtonUp += (_, _) =>
        {
            if (CanSwitch && CheckMode != check)
                ModeChosen?.Invoke(check);
        };
        return (tab, text);
    }

    /// <summary>The tab on show stands out: filled and in full colour; the other is muted.</summary>
    private void UpdateTabs()
    {
        foreach (var (tab, text, check) in new[] { (_translateTab, _translateTabText, false), (_checkTab, _checkTabText, true) })
        {
            var on = CheckMode == check;
            tab.Background = on ? _hoverBrush : Brushes.Transparent;
            text.Foreground = on ? _textBrush : _mutedBrush;
            text.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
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
        SetCardRegion(width, height, scale);
        SetWindowsPos(Windows, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        FitToWindow();
        _card = new RECT { Left = x + pad, Top = y + pad, Right = x + width - pad, Bottom = y + height - pad };

        if (opening)
        {
            IsOpen = true;
            _moved = false;
            AnimateIn();
        }
        if (!_preview && !Pinned && _mouseHook is null)
            _mouseHook = new MouseDownHook(OnMouseDown);

        // Once WPF has really laid the new content out, check it still needs this size; a stale measure
        // (fonts, the TextBox) would otherwise leave the text spilling out of the card.
        if (_fitChecks++ < 2)
            _source.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, VerifyFit);
    }

    /// <summary>
    /// Cuts the acrylic window to the card's rounded rectangle, so DWM can't draw the host backdrop's square
    /// corners even on the frames where it ignores the composition clip. A region's edge isn't anti-aliased,
    /// so it is 1 px larger than the card: the smooth composition edge stays whole inside it, and the 1 px
    /// left over sits under the hairline border.
    /// </summary>
    private void SetCardRegion(int width, int height, double scale)
    {
        var pad = (int)Math.Round(Padding * scale);
        var diameter = (int)Math.Round(2 * Radius * scale) + 2;
        var region = CreateRoundRectRgn(pad - 1, pad - 1, width - pad + 2, height - pad + 2, diameter, diameter);
        if (region != IntPtr.Zero && SetWindowRgn(_backdrop.Handle, region, true) == 0)
            DeleteObject(region); // not taken: still ours
    }

    /// <summary>
    /// Takes the size of its first child (the sizer) and lays every child out at that size. In a Grid the
    /// TextBox had a say too, and its size went stale: lines it had wrapped for an earlier, narrower layout
    /// ("Translating…") made a two-line translation open at the full 640 DIP.
    /// </summary>
    private sealed class SizedByFirstChild : Panel
    {
        protected override Size MeasureOverride(Size available)
        {
            if (InternalChildren.Count == 0)
                return default;
            var sizer = InternalChildren[0];
            sizer.Measure(available);
            var size = sizer.DesiredSize;
            for (var i = 1; i < InternalChildren.Count; i++)
                InternalChildren[i].Measure(size);
            return size;
        }

        protected override Size ArrangeOverride(Size final)
        {
            foreach (UIElement child in InternalChildren)
                child.Arrange(new Rect(final));
            return final;
        }
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    /// <summary>Window size in physical pixels for the current content, card plus shadow padding.</summary>
    private (int Width, int Height) MeasureWindow(double scale)
    {
        _content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var desired = _content.DesiredSize;
        // That measure left WPF laying the card out at its natural size; lay it out at the window's again.
        FitToWindow();
        // A pixel or two of slack: layout rounding at arrange time can come out a hair narrower than the
        // measure, which would wrap the text onto a line the window has no room for.
        return ((int)Math.Ceiling((desired.Width + 2) * scale), (int)Math.Ceiling((desired.Height + 1) * scale));
    }

    /// <summary>
    /// Lays the WPF content out at exactly the window's size. The acrylic card fills the window (less the
    /// padding), so the WPF card — and the shadow's cut-out with it — must too: measuring the content
    /// "unconstrained" otherwise left it 2 px narrower than the acrylic, and the shadow fell on the
    /// acrylic's right and bottom edges as a dark line.
    /// </summary>
    private void FitToWindow()
    {
        if (!GetWindowRect(_source.Handle, out var rect) || rect.Right <= rect.Left)
            return;
        var scale = CurrentScale();
        var size = new Size((rect.Right - rect.Left) / scale, (rect.Bottom - rect.Top) / scale);
        _content.Measure(size);
        _content.Arrange(new Rect(size));
    }

    private void VerifyFit()
    {
        if (!IsOpen || !GetWindowRect(_source.Handle, out var rect))
            return;
        if (Environment.GetEnvironmentVariable("TP_DEBUG_LAYOUT") is { } logFile)
        {
            GetWindowRect(_backdrop.Handle, out var back);
            var tl = _cardBorder.PointToScreen(new Point(0, 0));
            var br = _cardBorder.PointToScreen(new Point(_cardBorder.ActualWidth, _cardBorder.ActualHeight));
            var pad = Math.Round(Padding * CurrentScale());
            System.IO.File.AppendAllText(logFile,
                $"scale {CurrentScale()} text {rect.Left},{rect.Top}-{rect.Right},{rect.Bottom} back {back.Left},{back.Top}-{back.Right},{back.Bottom}\n" +
                $"  wpf card {tl.X},{tl.Y}-{br.X},{br.Y}  composition card {rect.Left + pad},{rect.Top + pad}-{rect.Right - pad},{rect.Bottom - pad}\n");
        }
        var (width, height) = MeasureWindow(CurrentScale());
        if (Math.Abs(rect.Right - rect.Left - width) > 1 || Math.Abs(rect.Bottom - rect.Top - height) > 1)
            Place();
    }

    /// <summary>A short fade in, acrylic and text together.</summary>
    private void AnimateIn()
    {
        _acrylic.AnimateIn();
        _content.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(AnimationMs)));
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
        MoveTo(_dragOrigin.Left + now.X - _dragStart.X, _dragOrigin.Top + now.Y - _dragStart.Y);
    }

    /// <summary>Moves both windows (top-left of the window, physical pixels) and keeps it there.</summary>
    public void MoveTo(int x, int y)
    {
        if (!IsOpen || !GetWindowRect(_source.Handle, out var rect))
            return;
        SetWindowsPos(Windows, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        var pad = (int)Math.Round(Padding * CurrentScale());
        _card = new RECT { Left = x + pad, Top = y + pad, Right = x + rect.Right - rect.Left - pad, Bottom = y + rect.Bottom - rect.Top - pad };
        _moved = true; // later content updates keep it where it was dropped
    }

    /// <summary>Acrylic and text windows, always positioned together.</summary>
    private IntPtr[] Windows => new[] { _backdrop.Handle, _source.Handle };

    /// <summary>Dev: the window's top-left, physical pixels.</summary>
    public POINT Position => GetWindowRect(_source.Handle, out var r) ? new POINT { X = r.Left, Y = r.Top } : default;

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
        // A click elsewhere leaves the popup open (Esc or × closes it), but it may have moved the caret or
        // the selection the popup was made from: Enter is no longer a request to replace that.
        // A click in the text's right-click menu is outside the card but belongs to the popup.
        if (!_card.Contains(point) && _text.ContextMenu is not { IsOpen: true })
            _replaceArmed = false;
    }

    /// <summary>Something else was typed: the selection the popup was made from is likely gone.</summary>
    public void Disarm() => _replaceArmed = false;

    /// <summary>A double Ctrl+C: the text it copied is selected, so Enter may replace it once the result is in.</summary>
    public void Arm() => _replaceArmed = true;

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
        SetWindowsPos(Windows, IntPtr.Zero, 0, 0, 0, 0, hide);
    }

    /// <summary>
    /// What Enter would paste over the selection: the translation (or fixed text) on screen. Null while
    /// translating, on an error, in the settings preview, or when the popup itself has focus (Enter is its own then).
    /// </summary>
    public string? ReplacementText => IsOpen && _replaceArmed && !_preview && !HasFocus && _copyText.Length > 0 ? _copyText : null;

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

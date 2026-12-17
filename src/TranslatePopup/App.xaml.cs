using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TranslatePopup;

public partial class App : Application
{
    public static App Instance => (App)Current;

    public Settings Settings { get; private set; } = new();

    private Mutex? _singleInstance;
    private KeyboardHook? _keyboard;
    private TranslationPopup? _popup;
    private TrayIcon? _tray;
    private CancellationTokenSource? _pending;
    private string? _lastText;
    private Native.POINT _lastAnchor;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args is ["--write-ico", var icoPath])
        {
            AppIcon.WriteIco(icoPath, 16, 20, 24, 32, 40, 48, 64, 256);
            Shutdown();
            return;
        }

        // Dev: --autostart-test <out-file> sets up each autostart method in turn, reads back what Windows reports,
        // then restores the method that was set before.
        if (e.Args is ["--autostart-test", var reportFile])
        {
            var before = Autostart.Current;
            var lines = new System.Collections.Generic.List<string> { $"before: {before}" };
            foreach (var method in new[] { AutostartMethod.Shortcut, AutostartMethod.Task, AutostartMethod.Registry, AutostartMethod.Off })
            {
                Autostart.Set(method);
                lines.Add($"set {method} -> reads {Autostart.Current}");
            }
            Autostart.Set(before);
            lines.Add($"restored -> reads {Autostart.Current}");
            System.IO.File.WriteAllLines(reportFile, lines);
            Shutdown();
            return;
        }

        // Dev: --fix-layout <out-file> <in-file> writes the keyboard layouts and spell checkers found, and the fix
        // for each line of the input file.
        if (e.Args is ["--fix-layout", var fixFile, var samplesFile])
        {
            string report;
            try
            {
                report = string.Join("\n", System.IO.File.ReadAllLines(samplesFile)
                    .Where(t => t.Length > 0)
                    .Select(t => $"[{t}]\n{LayoutFixer.Report(t)}"));
            }
            catch (Exception ex)
            {
                report = $"FAIL {ex}";
            }
            System.IO.File.WriteAllText(fixFile, report);
            Shutdown();
            return;
        }

        // Dev: --check <out-file> <text> checks English text with the Groq key saved in the settings, and writes
        // the result (or the error) and how long it took.
        if (e.Args is ["--check", var checkFile, .. var checkWords])
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string report;
            try
            {
                var input = string.Join(" ", checkWords).Replace("\\n", "\n");
                var key = Settings.Load().GroqKey ?? throw new InvalidOperationException("no Groq key in the settings");
                var r = Task.Run(() => Groq.CheckAsync(key.Trim(), input, CancellationToken.None)).GetAwaiter().GetResult();
                report = $"OK {watch.ElapsedMilliseconds} ms\n{r.Text}\n" + string.Join("\n", r.Notes.Select(n => "• " + n));
            }
            catch (Exception ex)
            {
                report = $"FAIL {watch.ElapsedMilliseconds} ms: {ex.GetType().Name}: {ex.Message}";
            }
            System.IO.File.WriteAllText(checkFile, report);
            Shutdown();
            return;
        }

        // Dev: --translate <out-file> <text> writes the translation (or the error) and how long it took.
        if (e.Args is ["--translate", var outFile, .. var words])
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string report;
            try
            {
                // Off the UI thread: blocking it while the request's continuations need it would deadlock.
                var input = string.Join(" ", words).Replace("\\n", "\n");
                var rules = Settings.Load();
                // TP_GROQ_KEY set: Groq after Google, to try it without touching the settings.
                var key = Environment.GetEnvironmentVariable("TP_GROQ_KEY");
                // Like the popup: Google first, then Groq into the language Google picked.
                var r = Task.Run(async () =>
                {
                    var google = await Translator.TranslateAsync(input, null, rules.TargetFor, CancellationToken.None);
                    if (key is not { Length: > 0 })
                        return google;
                    var googleMs = watch.ElapsedMilliseconds;
                    var better = await Groq.TranslateAsync(key, input, google.From, google.To, rules.TargetFor, CancellationToken.None);
                    return better with { Text = $"(Google {googleMs} ms)\n{better.Text}" };
                }).GetAwaiter().GetResult();
                report = $"OK {watch.ElapsedMilliseconds} ms, {r.From}->{r.To}\n{r.Text}";
            }
            catch (Exception ex)
            {
                report = $"FAIL {watch.ElapsedMilliseconds} ms: {ex.GetType().Name}: {ex.Message}";
            }
            System.IO.File.WriteAllText(outFile, report);
            Shutdown();
            return;
        }

        _singleInstance = new Mutex(true, @"Local\TranslatePopup.SingleInstance", out var first);
        if (!first)
        {
            Shutdown(); // already running in the tray
            return;
        }

        Settings = Settings.Load();
        ApplyMenuTheme(); // also colours the popup's text menu
        Autostart.RefreshPath();
        _popup = new TranslationPopup();
        _keyboard = new KeyboardHook();
        _keyboard.DoubleCopy += OnDoubleCopy;
        _keyboard.Escape = () =>
        {
            if (_popup is not { IsOpen: true })
                return false;
            Dispatcher.BeginInvoke(_popup.Hide);
            return true;
        };
        _keyboard.OtherKey = () => _popup?.Disarm();
        _keyboard.Enter = () =>
        {
            if (_popup?.ReplacementText is not { } replacement)
                return false;
            Dispatcher.BeginInvoke(() => ReplaceSelection(replacement));
            return true;
        };
        _popup.TargetChosen += OnTargetChosen;
        _popup.ModeChosen += OnModeChosen;
        _keyboard.Tab = () =>
        {
            if (_popup is not { CanSwitchByTab: true } || _lastText is null)
                return false;
            var check = !_popup.CheckMode;
            Dispatcher.BeginInvoke(() => OnModeChosen(check));
            return true;
        };
        _tray = new TrayIcon();

        // --demo-result "text": dev, show this text as if it were a translation (no Google), pinned on screen:
        // "Translating…" first, then the text, like a real slow translation. "\n" in the text is a line break.
        if (e.Args is ["--demo-result" or "--demo-result-fast", .. var shown])
        {
            var fast = e.Args[0] == "--demo-result-fast"; // like a quick translation: both in the same tick
            TranslationPopup.Pinned = true;
            Native.GetCursorPos(out var at);
            _popup.ShowLoading(at, "ru");
            var result = string.Join(" ", shown).Replace("\\n", "\n");
            if (fast)
            {
                _popup.ShowResult("en", "ru", result);
                // TP_DEMO_MOVE: slide the popup to and fro like a drag, to catch artefacts while it moves.
                if (Environment.GetEnvironmentVariable("TP_DEMO_MOVE") is not null)
                {
                    var step = 0;
                    var mover = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                    mover.Tick += (_, _) =>
                    {
                        var p = _popup.Position;
                        var dx = (step++ / 40) % 2 == 0 ? 3 : -3;
                        _popup.MoveTo(p.X + dx, p.Y + (dx > 0 ? 1 : -1));
                    };
                    mover.Start();
                }
                if (Environment.GetEnvironmentVariable("TP_DEMO_MENU") is not null)
                    Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, _popup.OpenLanguageMenu);
                return;
            }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                _popup.ShowResult("en", "ru", result);
            };
            timer.Start();
        }

        // --about: dev, open the About box right away (for screenshots).
        if (e.Args is ["--about"])
            AboutWindow.ShowOnce();

        // --demo "text": translate this text right away (handy for checking the look).
        if (e.Args is ["--demo", .. var rest])
        {
            var text = rest.Length > 0 ? string.Join(" ", rest) : "The quick brown fox jumps over the lazy dog. Double Ctrl+C shows this popup.";
            Native.GetCursorPos(out var anchor);
            _ = ShowAsync(text, anchor);
        }
    }

    private void OnDoubleCopy()
    {
        // Called from the keyboard hook: note where the pointer is now and return at once.
        // Copying inside the popup itself is just a copy, not a request to translate the translation.
        if (_popup is { HasFocus: true })
            return;
        Native.GetCursorPos(out var anchor);
        Dispatcher.BeginInvoke(async () =>
        {
            // Let the app finish putting the second copy on the clipboard.
            await Task.Delay(120);
            var text = await ReadClipboardAsync();
            if (!string.IsNullOrWhiteSpace(text))
                await ShowAsync(text.Trim(), anchor);
        });
    }

    /// <summary>
    /// Enter while the popup shows a result: paste it over the text that was copied. The popup never takes
    /// focus, so that text is still selected in the app in front. The result stays on the clipboard.
    /// </summary>
    private async void ReplaceSelection(string text)
    {
        _pending?.Cancel();
        _popup?.Hide();
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                break;
            }
            catch (Exception)
            {
                if (attempt == 9)
                    return; // the clipboard stayed locked: better no paste than pasting the old text
                await Task.Delay(40);
            }
        }
        Native.SendCtrlV();
    }

    /// <summary>Text typed in the wrong keyboard layout is shown fixed; anything else is translated.</summary>
    private async Task ShowAsync(string text, Native.POINT anchor)
    {
        _popup?.Arm();
        LayoutFix? fix = null;
        if (Settings.FixLayout)
        {
            try
            {
                fix = LayoutFixer.TryFix(text);
            }
            catch (Exception)
            {
                // Never let the fixer stand in the way of a translation.
            }
        }
        if (fix is null || _popup is null)
        {
            await TranslateAndShowAsync(text, anchor);
            return;
        }
        _pending?.Cancel(); // a translation still on its way would replace the fix
        _lastText = fix.Text; // the language menu translates the fixed text
        _lastAnchor = anchor;
        _popup.ShowLayoutFix(anchor, fix);
    }

    private static async Task<string?> ReadClipboardAsync()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                return Clipboard.ContainsText() ? Clipboard.GetText() : null;
            }
            catch (Exception)
            {
                await Task.Delay(40); // another app still has the clipboard open
            }
        }
        return null;
    }

    /// <param name="target">Into this language (picked in the popup's menu); null = the rule for the detected language.</param>
    private async Task TranslateAndShowAsync(string text, Native.POINT anchor, string? target = null)
    {
        if (_popup is null)
            return;
        _pending?.Cancel();
        var cts = _pending = new CancellationTokenSource();
        using var loadingCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
        _lastText = text;
        _lastAnchor = anchor;

        // Most translations take ~200 ms: only show "translating…" if this one is slower, to avoid a flash.
        var loading = Task.Delay(250, loadingCts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled)
                _popup.ShowLoading(anchor, target);
        }, TaskScheduler.FromCurrentSynchronizationContext());

        var key = Settings.ActiveGroqKey;
        try
        {
            // Google first: it answers in a blink. With a Groq key, its translation by meaning replaces
            // Google's when it comes (and stands in for Google when Google fails).
            Translation? google = null;
            Exception? googleError = null;
            try
            {
                google = await Translator.TranslateAsync(text, target, Settings.TargetFor, cts.Token);
            }
            catch (Exception ex) when (key is not null && !cts.IsCancellationRequested)
            {
                googleError = ex;
            }
            if (cts.IsCancellationRequested)
                return;

            var groq = key is not null && (google is null || Languages.Normalize(google.From) != Languages.Normalize(google.To));
            if (google is not null)
            {
                loadingCts.Cancel(); // drop the pending "translating…"
                if (!_popup.IsOpen)
                    _popup.ShowLoading(anchor, target); // positions the popup at the anchor
                _popup.ShowResult(google.From, google.To, google.Text, groq ? "Google · waiting for Groq…" : null);
            }
            if (!groq)
                return;

            Translation better;
            try
            {
                better = await Groq.TranslateAsync(key!, text, google?.From, google?.To ?? target, Settings.TargetFor, cts.Token);
            }
            catch (Exception ex) when (!cts.IsCancellationRequested)
            {
                if (google is null)
                    throw googleError ?? ex;
                _popup.SetEngineNote(ex is TranslateException t ? $"Google · {t.Message}" : $"Google · Groq: {ex.GetType().Name}");
                return;
            }
            if (cts.IsCancellationRequested)
                return;
            loadingCts.Cancel();
            if (google is not null && (!_popup.IsOpen || _popup.HasFocus))
            {
                // Closed in the meantime, or the user is editing Google's translation: leave it be.
                _popup.SetEngineNote("Google");
                return;
            }
            if (!_popup.IsOpen)
                _popup.ShowLoading(anchor, target);
            _popup.ShowResult(better.From, better.To, better.Text, "Groq");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Superseded by a newer copy.
        }
        catch (Exception ex)
        {
            loadingCts.Cancel();
            if (!_popup.IsOpen)
                _popup.ShowLoading(anchor, target);
            var message = ex switch
            {
                TranslateException t => t.Message,
                TaskCanceledException => "Google didn't respond in time. Check your connection.",
                System.Net.Http.HttpRequestException => "Can't reach Google. Check your connection.",
                _ => "Translation failed: " + ex.Message,
            };
            _popup.ShowError(target, message);
        }
        finally
        {
            try { await loading; } catch (TaskCanceledException) { }
        }
    }

    /// <summary>The popup's Translate | Check tabs (or Tab): the same text translated, or checked.</summary>
    private void OnModeChosen(bool check)
    {
        if (_lastText is not { } text || _popup is not { IsOpen: true })
            return;
        if (check)
            _ = CheckAndShowAsync(text, _lastAnchor);
        else
            _ = TranslateAndShowAsync(text, _lastAnchor);
    }

    private (string Source, TextCheck Result)? _lastCheck; // switching tabs back and forth asks Groq once

    /// <summary>English text checked and smoothed out by Groq, with notes on what changed. Enter pastes it back.</summary>
    private async Task CheckAndShowAsync(string text, Native.POINT anchor)
    {
        if (_popup is null)
            return;
        _pending?.Cancel();
        var cts = _pending = new CancellationTokenSource();
        _lastText = text;
        _lastAnchor = anchor;
        if (_lastCheck is { } cached && cached.Source == text)
        {
            _popup.ShowCheck(cached.Result);
            return;
        }
        // The check needs Groq whether or not translations use it.
        if (Settings.GroqKey is not { Length: > 0 } key)
        {
            _popup.ShowCheckError("Checking needs a Groq key: tray menu → Groq → Enter API key…");
            return;
        }
        if (!LooksEnglish(text))
        {
            _popup.ShowCheckError("Check works with English text only for now.");
            return;
        }

        _popup.ShowCheckLoading(anchor);
        try
        {
            var result = await Groq.CheckAsync(key.Trim(), text, cts.Token);
            if (cts.IsCancellationRequested)
                return;
            _lastCheck = (text, result);
            if (_popup.IsOpen)
                _popup.ShowCheck(result);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Superseded: another tab or a newer copy.
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested && _popup.IsOpen)
                _popup.ShowCheckError(ex is TranslateException t ? t.Message : "Check failed: " + ex.Message);
        }
    }

    /// <summary>Mostly Latin letters: English as far as a quick look can tell (the model copes with the rest).</summary>
    private static bool LooksEnglish(string text)
    {
        var letters = text.Where(char.IsLetter).ToList();
        return letters.Count > 0 && letters.Count(c => c < 'ʰ') >= letters.Count * 0.7;
    }

    /// <summary>
    /// A language picked in the popup's menu: translate the same text into it. Only for this popup —
    /// the next double Ctrl+C follows the rules in the tray menu again.
    /// </summary>
    private void OnTargetChosen(string target)
    {
        if (_lastText is { } text && _popup is { IsOpen: true })
            _ = TranslateAndShowAsync(text, _lastAnchor, target);
    }

    /// <summary>Tray menu: the language to translate into when Google detects <paramref name="source"/> (null = any other).</summary>
    public void SetTarget(string? source, string target)
    {
        if (source is null)
            Settings.OtherTarget = target;
        else
            Settings.Targets[source] = target;
        Settings.Save();
    }

    // Theme

    private static bool DarkApps()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0;
    }

    private static bool TransparencyOn()
    {
        try
        {
            return new Windows.UI.ViewManagement.UISettings().AdvancedEffectsEnabled;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>Read on every open, so theme and "Transparency effects" changes apply without a restart.</summary>
    internal void ApplyPopupTheme(TranslationPopup popup)
    {
        ApplyMenuTheme(); // the popup's scrollbar and menus take their colours from there
        popup.ApplyTheme(DarkApps(), TransparencyOn(), Settings.TintOpacity, Settings.ShadowOpacity, Settings.FontSize);
    }

    // Appearance settings, changed live from the tray menu sliders (saved when the menu closes).

    internal void SetTintOpacity(int value, Native.POINT previewAt)
    {
        Settings.TintOpacity = value;
        Preview(previewAt);
    }

    internal void SetShadowOpacity(int value, Native.POINT previewAt)
    {
        Settings.ShadowOpacity = value;
        Preview(previewAt);
    }

    internal void SetFontSize(int value, Native.POINT previewAt)
    {
        Settings.FontSize = value;
        Preview(previewAt);
    }

    private void Preview(Native.POINT at)
    {
        if (_popup is null)
            return;
        if (_popup.IsOpen && !_popup.IsPreview)
            _popup.Refresh(); // a real translation is on screen: show the change on it
        else
            _popup.ShowPreview(at);
    }

    public void SettingsMenuClosed()
    {
        Settings.Save();
        if (_popup is { IsPreview: true })
            _popup.Hide();
    }

    /// <summary>Menu colours (Menus.xaml) follow the Windows app mode, like Windows 11's own menus.</summary>
    internal void ApplyMenuTheme()
    {
        var dark = DarkApps();
        Resources["Menu.Background"] = Brush(dark ? 0xFF2C2C2C : 0xFFF9F9F9);
        Resources["Menu.Border"] = Brush(dark ? 0xFF3C3C3C : 0xFFE0E0E0);
        Resources["Menu.Highlight"] = Brush(dark ? 0xFF3D3D3D : 0xFFEAEAEA);
        Resources["Menu.Text"] = Brush(dark ? 0xFFF2F2F2 : 0xFF1A1A1A);
        Resources["Menu.DisabledText"] = Brush(dark ? 0xFF8A8A8A : 0xFF8A8A8A);
        Resources["Menu.Separator"] = Brush(dark ? 0xFF424242 : 0xFFE5E5E5);
        Resources["Menu.Track"] = Brush(dark ? 0xFF8A8A8A : 0xFF8A8A8A);
        Resources["Menu.Thumb"] = Brush(dark ? 0xFF454545 : 0xFFFFFFFF);
        Resources["Menu.Accent"] = new SolidColorBrush(AccentColor(dark));
        Resources["Popup.ScrollThumb"] = Brush(dark ? 0x8CFFFFFF : 0x73000000);
    }

    /// <summary>The Windows accent colour in the shade Windows 11 uses for controls in this mode.</summary>
    internal static Color AccentColor(bool dark)
    {
        try
        {
            var c = new global::Windows.UI.ViewManagement.UISettings().GetColorValue(
                dark ? global::Windows.UI.ViewManagement.UIColorType.AccentLight2 : global::Windows.UI.ViewManagement.UIColorType.AccentDark1);
            return Color.FromArgb(c.A, c.R, c.G, c.B);
        }
        catch (Exception)
        {
            return dark ? Color.FromRgb(0x99, 0xEB, 0xFF) : Color.FromRgb(0x00, 0x5F, 0xB8);
        }
    }

    private static SolidColorBrush Brush(uint argb)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        brush.Freeze();
        return brush;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _keyboard?.Dispose();
        _popup?.Hide();
        _tray?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}

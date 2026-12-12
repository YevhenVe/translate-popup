using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace TranslatePopup;

/// <summary>The Groq API key, from the tray menu: paste it, it is checked with Groq and saved.</summary>
public sealed class KeyWindow : Window
{
    private static KeyWindow? _open;

    private readonly TextBox _key;
    private readonly TextBlock _status;
    private readonly Button _save;
    private CancellationTokenSource? _checking;

    /// <summary>Shows the window, or brings the open one to the front.</summary>
    public static void ShowOnce()
    {
        if (_open is not null)
        {
            _open.Activate();
            return;
        }
        _open = new KeyWindow();
        _open.Closed += (_, _) => _open = null;
        _open.Show();
        _open.Activate();
    }

    public KeyWindow()
    {
        var settings = App.Instance.Settings;
        Title = "Groq API key";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Topmost = true;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 14;
        SetResourceReference(BackgroundProperty, "Menu.Background");
        SetResourceReference(ForegroundProperty, "Menu.Text");

        var intro = new TextBlock { TextWrapping = TextWrapping.Wrap };
        intro.Inlines.Add(new Run("Groq translates by meaning, keeping tense and jargon. It is free with your own key: sign in at "));
        intro.Inlines.Add(AboutWindow.Link("console.groq.com/keys", Groq.KeysUrl));
        intro.Inlines.Add(new Run(", press \"Create API Key\", copy it and paste it here."));

        _key = new TextBox
        {
            Text = settings.GroqKey ?? "",
            Margin = new Thickness(0, 16, 0, 0),
            Padding = new Thickness(6, 5, 6, 5),
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 13,
        };
        _key.TextChanged += (_, _) => _status!.Text = "";

        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), MinHeight = 20, Opacity = 0.85 };

        _save = new Button { Content = "Save", IsDefault = true, Width = 90, Margin = new Thickness(8, 0, 0, 0) };
        _save.Click += async (_, _) => await SaveAsync();
        var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 90, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        if (!string.IsNullOrWhiteSpace(settings.GroqKey))
        {
            var remove = new Button { Content = "Remove key", Width = 100 };
            remove.Click += (_, _) =>
            {
                settings.GroqKey = null;
                settings.Save();
                Close();
            };
            buttons.Children.Add(remove);
        }
        buttons.Children.Add(_save);
        buttons.Children.Add(cancel);

        Content = new StackPanel
        {
            Margin = new Thickness(24, 20, 24, 18),
            Width = 420,
            Children = { intro, _key, _status, buttons },
        };

        Loaded += (_, _) =>
        {
            _key.Focus();
            _key.SelectAll();
        };
        Closed += (_, _) => _checking?.Cancel();
        SourceInitialized += (_, _) => Native.SetDarkTitleBar(new WindowInteropHelper(this).Handle,
            TryFindResource("Menu.Background") is SolidColorBrush { Color.R: < 128 });
    }

    private async System.Threading.Tasks.Task SaveAsync()
    {
        var key = _key.Text.Trim();
        if (key.Length == 0)
        {
            _status.Text = "Paste the key first.";
            return;
        }
        if (key.Contains(' '))
        {
            _status.Text = "A key has no spaces: copy it again.";
            return;
        }

        _checking?.Cancel();
        var cts = _checking = new CancellationTokenSource();
        _save.IsEnabled = false;
        _status.Text = "Checking the key with Groq…";
        Mouse.OverrideCursor = Cursors.AppStarting;
        string? problem;
        try
        {
            problem = await Groq.CheckKeyAsync(key, cts.Token);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        if (cts.IsCancellationRequested)
            return;
        _save.IsEnabled = true;
        if (problem is not null)
        {
            _status.Text = problem;
            return;
        }

        var settings = App.Instance.Settings;
        settings.GroqKey = key;
        settings.UseGroq = true;
        settings.Save();
        Close();
    }
}

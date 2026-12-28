using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace LiteIsland;

// Extra options and test buttons of the Settings window (built in code so every switch looks like the others).
public partial class SettingsWindow
{
    private TextBlock? _claudeStatus, _weatherStatus;

    private UIElement Header(string title, string hex)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 24, 0, 10) };
        sp.Children.Add(new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 255, 255, 255)), BorderThickness = new Thickness(0.8) });
        sp.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("SectionHeader") });
        return sp;
    }

    private Border CardOf(params UIElement[] rows)
    {
        var st = new StackPanel();
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0) st.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Hairline"), Margin = new Thickness(16, 0, 0, 0) });
            st.Children.Add(rows[i]);
        }
        return new Border { Style = (Style)FindResource("Card"), Child = st };
    }

    private Grid Row(string title, string? sub, UIElement right, out TextBlock subBlock)
    {
        var g = new Grid { Margin = new Thickness(14, 9, 14, 9) };
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 100, 0) };
        left.Children.Add(new TextBlock { Text = title, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap });
        subBlock = new TextBlock { Text = sub ?? "", Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xEB, 0xEB, 0xF5)), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), Visibility = string.IsNullOrEmpty(sub) ? Visibility.Collapsed : Visibility.Visible };
        left.Children.Add(subBlock);
        g.Children.Add(left);
        if (right is FrameworkElement fe) { fe.HorizontalAlignment = HorizontalAlignment.Right; fe.VerticalAlignment = VerticalAlignment.Center; }
        g.Children.Add(right);
        return g;
    }

    private Grid Row(string title, string? sub, UIElement right) => Row(title, sub, right, out _);

    private CheckBox Sw(bool on, Action<bool> set)
    {
        var c = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = on };
        RoutedEventHandler h = (_, _) => { if (_ready) set(c.IsChecked == true); };
        c.Checked += h; c.Unchecked += h;
        return c;
    }

    private Border Btn(string text, Action click, bool accent = false)
    {
        var b = new Border
        {
            MinWidth = 64, CornerRadius = new CornerRadius(9), Padding = new Thickness(12, 5, 12, 5), Cursor = Cursors.Hand,
            Background = new SolidColorBrush(accent ? Color.FromRgb(0x0A, 0x84, 0xFF) : Color.FromRgb(0x2C, 0x2C, 0x2E)),
            Child = new TextBlock { Text = text, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center }
        };
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    private TextBox Box(string text, double width, Action<string> commit, string? tip = null)
    {
        var t = new TextBox { Style = (Style)FindResource("Field"), Width = width, Text = text, MaxLength = 200, ToolTip = tip };
        t.LostFocus += (_, _) => { if (_ready) commit(t.Text.Trim()); };
        t.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Keyboard.ClearFocus(); commit(t.Text.Trim()); } };
        return t;
    }

    private void Commit() { _s.Clamp(); _s.Save(); _main.ApplySettings(false); }

    private void RefreshClaudeStatus()
    {
        if (_claudeStatus == null) return;
        bool hooks = ClaudeBridge.IsInstalled();
        _claudeStatus.Text = _s.ClaudeBridge ? (hooks ? "On. Claude Code is connected." : "On, but Claude Code is not connected (switch it off and on)") : "Off. Turn on “Claude Code in the island” above.";
    }

    private void RefreshWeatherStatus()
    {
        if (_weatherStatus != null) _weatherStatus.Text = _main.WeatherStatus();
    }

    private void BuildMoreSettings()
    {
        // ----- Weather: city and refresh (added to the existing Weather card) -----
        WeatherRows.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Hairline"), Margin = new Thickness(16, 0, 0, 0) });
        var city = Box(_s.WeatherCity, 150, v => { _s.WeatherCity = v; _s.Save(); _main.ApplyExtraSettings(); RefreshWeatherStatus(); }, "Empty = detect from your internet connection");
        WeatherRows.Children.Add(Row("City", "Empty = detected automatically", city));
        WeatherRows.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Hairline"), Margin = new Thickness(16, 0, 0, 0) });
        WeatherRows.Children.Add(Row("Weather now", "", Btn("Refresh", () =>
        {
            _main.RefreshWeather();
            if (_weatherStatus != null) _weatherStatus.Text = "Checking…";
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            t.Tick += (_, _) => { t.Stop(); RefreshWeatherStatus(); };
            t.Start();
        }), out _weatherStatus));
        RefreshWeatherStatus();

        // ----- Test -----
        MoreHost.Children.Add(Header("Test", "#30D158"));
        MoreHost.Children.Add(CardOf(
            Row("Claude permission prompt", "Shows the Allow / Deny pill under the island, like Claude Code does", Btn("Test", () => _main.TestClaudePrompt(), true)),
            Row("Claude “done” alert", "The short “Claude finished” notice", Btn("Test", () => _main.TestClaudeDone())),
            Row("Claude connection", "", Btn("Check", RefreshClaudeStatus), out _claudeStatus)
        ));
        RefreshClaudeStatus();

        // ----- Island features -----
        MoreHost.Children.Add(Header("Phone", "#64D2FF"));
        MoreHost.Children.Add(CardOf(
            Row("Phone link (iPhone and Android)", "QR code: send files, text and links, use the phone as a remote", Btn("Open", () => _main.OpenTool("phone"), true)),
            Row("Android screen", "Mirror and control an Android phone on this PC (USB or Wi-Fi)", Btn("Open", () => _main.OpenTool("phone")))
        ));

        MoreHost.Children.Add(Header("Island features", "#0A84FF"));
        MoreHost.Children.Add(CardOf(
            Row("Clipboard history", "Kept in memory only, never saved", Sw(_s.ClipHistory, v => { _s.ClipHistory = v; Commit(); })),
            Row("File ring", "Hold the ring key on a selected file", Sw(_s.FileWheel, v => { _s.FileWheel = v; Commit(); })),
            Row("Apps ring", "Hold the apps key for your favorite apps", Sw(_s.AppsRing, v => { _s.AppsRing = v; Commit(); })),
            Row("Copied video link", "Opens the download card", Sw(_s.LinkDetect, v => { _s.LinkDetect = v; Commit(); })),
            Row("Links of any site", "Also sites that are not in the known list", Sw(_s.LinkAnySite, v => { _s.LinkAnySite = v; Commit(); })),
            Row("Pause live wallpaper", "When covered by a window or on battery", Sw(_s.WallpaperPause, v => { _s.WallpaperPause = v; Commit(); }))
        ));

        // ----- Downloads and limits -----
        int[] quals = { 720, 1080, 1440, 2160 };
        TextBlock? qText = null;
        var qBtn = Btn(_s.DefaultQuality + "p", () =>
        {
            int i = Array.IndexOf(quals, _s.DefaultQuality);
            _s.DefaultQuality = quals[(i + 1) % quals.Length];
            if (qText != null) qText.Text = _s.DefaultQuality + "p";
            Commit();
        });
        qText = (TextBlock)qBtn.Child;
        MoreHost.Children.Add(Header("Downloads and limits", "#FF9F0A"));
        MoreHost.Children.Add(CardOf(
            Row("Video quality", "Tap to change", qBtn),
            Row("Download speed limit", "MB per second, 0 = no limit", Box(_s.DlLimitMBps.ToString(), 70, v => { if (int.TryParse(v, out int n)) { _s.DlLimitMBps = Math.Clamp(n, 0, 1000); Commit(); } })),
            Row("Download folder", "Empty = Downloads\\LiteIsland", Box(_s.DownloadDir, 150, v => { _s.DownloadDir = v; Commit(); })),
            Row("Silence kept", "Remove silence: pause left between sounds, in seconds", Box(_s.SilenceKeep.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), 70, v =>
            {
                if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d)) { _s.SilenceKeep = Math.Clamp(d, 0.02, 0.5); Commit(); }
            })),
            Row("Island memory limit", "MB. Applies after a restart", Box(_s.RamLimitMb.ToString(), 70, v => { if (int.TryParse(v, out int n)) { _s.RamLimitMb = Math.Clamp(n, 20, 400); Commit(); } }))
        ));

        // ----- Focus mode -----
        TextBlock? pText = null;
        var pBtn = Btn(_s.Profile, () => { string n = _main.CycleProfile(); if (pText != null) pText.Text = n; });
        pText = (TextBlock)pBtn.Child;
        MoreHost.Children.Add(Header("Focus mode", "#BF5AF2"));
        MoreHost.Children.Add(CardOf(Row("Mode", "Tap to switch (also Ctrl + Alt + M)", pBtn)));
    }
}

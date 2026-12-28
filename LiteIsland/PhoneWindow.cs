using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace LiteIsland;

/// <summary>
/// "Phone": one small window with two pages.
/// Phone link: a QR code for any phone (iPhone or Android, no app) to send and receive files, text and links,
/// read the PC clipboard (when allowed) and use the phone as a remote.
/// Android screen: mirror and control an Android phone on the PC (USB or Wi-Fi, paired with a QR code).
/// It runs in its own helper process, so the island itself stays small.
/// </summary>
internal sealed class PhoneWindow : ToolShell
{
    private PhoneLinkServer? _srv;
    private readonly string _recvDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "LiteIsland Phone");

    private readonly StackPanel _link = new();
    private readonly AndroidPanel _android = new();
    private readonly Chip _tabLink, _tabAndroid, _clipChip;
    private readonly TextBlock _state, _urlText;
    private readonly StackPanel _log = new();
    private readonly TextBox _txt = new();
    private readonly TextBlock _txtHint;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _lastConnected;

    public PhoneWindow() : base("Phone", 440)
    {
        _tabLink = new Chip("Phone link", () => ShowTab(0), 30);
        _tabAndroid = new Chip("Android screen", () => ShowTab(1), 30);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14) };
        _tabLink.Box.Margin = new Thickness(0, 0, 8, 0);
        tabs.Children.Add(_tabLink.Box);
        tabs.Children.Add(_tabAndroid.Box);

        // ---------- Phone link page ----------
        var intro = Kit.T("Scan with the camera of any phone, iPhone or Android. No app needed, both on the same Wi-Fi.", 13, false, Kit.Dim);
        intro.TextWrapping = TextWrapping.Wrap;
        intro.TextTrimming = TextTrimming.None;
        intro.TextAlignment = TextAlignment.Center;
        _link.Children.Add(intro);

        var qrImg = new Image { Width = 200, Height = 200, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(qrImg, BitmapScalingMode.HighQuality);
        var qrBox = new Border
        {
            Width = 200, Height = 200, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0),
            CornerRadius = new CornerRadius(18), Background = Brushes.White, Child = qrImg, ClipToBounds = true
        };
        _link.Children.Add(qrBox);

        _urlText = Kit.T("", 11.5, false, Kit.Faint);
        _urlText.HorizontalAlignment = HorizontalAlignment.Center;
        _urlText.TextAlignment = TextAlignment.Center;
        _urlText.TextWrapping = TextWrapping.Wrap;
        _urlText.TextTrimming = TextTrimming.None;
        _urlText.Margin = new Thickness(0, 8, 0, 0);
        _link.Children.Add(_urlText);

        _state = Kit.T("", 13, true, Kit.Dim);
        _state.HorizontalAlignment = HorizontalAlignment.Center;
        _state.TextAlignment = TextAlignment.Center;
        _state.TextWrapping = TextWrapping.Wrap;
        _state.TextTrimming = TextTrimming.None;
        _state.Margin = new Thickness(0, 6, 0, 0);
        _link.Children.Add(_state);

        var acts = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        acts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        acts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        acts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var send = Kit.Button("file", "Send files", PickFiles, true, 38);
        var copy = Kit.Button("copy", "Copy link", () => { if (_srv != null) Kit.SetClipText(_srv.Url); AddLog("Link copied"); }, false, 38);
        Grid.SetColumn(copy, 2);
        acts.Children.Add(send);
        acts.Children.Add(copy);
        _link.Children.Add(acts);

        var drop = Kit.T("or drop files anywhere on this window", 12, false, Kit.Faint);
        drop.HorizontalAlignment = HorizontalAlignment.Center;
        drop.Margin = new Thickness(0, 8, 0, 0);
        _link.Children.Add(drop);

        // text to the phone
        _txt.Background = Brushes.Transparent;
        _txt.BorderThickness = new Thickness(0);
        _txt.Foreground = Kit.Text;
        _txt.CaretBrush = Kit.Accent;
        _txt.SelectionBrush = Kit.Accent;
        _txt.FontSize = 13.5;
        _txt.Padding = new Thickness(0);
        _txt.VerticalContentAlignment = VerticalAlignment.Center;
        _txt.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; SendText(); } };
        _txtHint = Kit.T("Send text or a link to the phone", 13.5, false, Kit.Faint);
        _txtHint.IsHitTestVisible = false;
        _txtHint.VerticalAlignment = VerticalAlignment.Center;
        _txt.TextChanged += (_, _) => _txtHint.Visibility = _txt.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var tg = new Grid();
        tg.Children.Add(_txtHint);
        tg.Children.Add(_txt);
        var tbox = new Border { Background = Kit.Fill, CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 0, 8, 0), Height = 42, Child = tg };
        var tsend = new Chip("Send", SendText, 28);
        // the Send chip sits inside the field, on the right
        tsend.Box.HorizontalAlignment = HorizontalAlignment.Right;
        tsend.Box.Margin = new Thickness(0, 0, 7, 0);
        tsend.Box.Background = Kit.Accent;
        var tfield = new Grid();
        tfield.Children.Add(tbox);
        tfield.Children.Add(tsend.Box);
        tbox.Padding = new Thickness(14, 0, 80, 0);
        _link.Children.Add(new Border { Margin = new Thickness(0, 16, 0, 0), Child = tfield });

        // clipboard switch
        _clipChip = new Chip("Phone may read my clipboard: Off", ToggleClip, 30);
        _clipChip.Box.HorizontalAlignment = HorizontalAlignment.Center;
        _clipChip.Box.Margin = new Thickness(0, 12, 0, 0);
        _link.Children.Add(_clipChip.Box);

        var folder = new Chip("Open received files", OpenFolder, 28);
        folder.Box.HorizontalAlignment = HorizontalAlignment.Center;
        folder.Box.Margin = new Thickness(0, 8, 0, 0);
        _link.Children.Add(folder.Box);

        _log.Margin = new Thickness(0, 12, 0, 0);
        _link.Children.Add(_log);

        var fw = Kit.T("If the phone cannot open the page, allow LiteIsland in the Windows Firewall for private networks.", 11.5, false, Kit.Faint);
        fw.TextWrapping = TextWrapping.Wrap;
        fw.TextTrimming = TextTrimming.None;
        fw.TextAlignment = TextAlignment.Center;
        fw.Margin = new Thickness(0, 12, 0, 0);
        _link.Children.Add(fw);

        // ---------- shell ----------
        var root = new StackPanel();
        root.Children.Add(tabs);
        root.Children.Add(_link);
        root.Children.Add(_android);
        _android.Visibility = Visibility.Collapsed;

        var sv = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height - 150),
            Content = root
        };
        Body.Children.Add(sv);

        // drag files onto the window = offer them to the phone
        AllowDrop = true;
        PreviewDragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) OfferFiles(files);
            e.Handled = true;
        };

        StartServer(qrImg);
        ShowTab(0);

        _tick.Tick += (_, _) => UpdateState();
        _tick.Start();
        UpdateState();

        Closed += (_, _) =>
        {
            try { _tick.Stop(); } catch { }
            try { _srv?.Dispose(); } catch { }
            try { _android.Shutdown(); } catch { }
        };
    }

    private void StartServer(Image qrImg)
    {
        try
        {
            _srv = new PhoneLinkServer(_recvDir);
            _srv.GetClipboard = () =>
            {
                string? t = null;
                Dispatcher.Invoke(() =>
                {
                    for (int i = 0; i < 5 && t == null; i++)
                    {
                        try { t = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
                        catch { System.Threading.Thread.Sleep(40); }
                    }
                });
                return t;
            };
            _srv.OnFileReceived = (name, size) => Dispatcher.InvokeAsync(() => AddLog("Received " + name + " (" + Size(size) + ")"));
            _srv.OnTextReceived = text => Dispatcher.InvokeAsync(() =>
            {
                string t = text.Trim();
                if (t.Length == 0) return;
                Kit.SetClipText(t);
                AddLog("Text from phone copied: " + (t.Length > 60 ? t.Substring(0, 60) + "..." : t).Replace('\n', ' '));
            });
            qrImg.Source = QrStyle.Render(_srv.Url, 1, 1, 900);
            _urlText.Text = _srv.Url;
        }
        catch (Exception)
        {
            _srv = null;
            _urlText.Text = "";
        }
    }

    private static string Size(long b)
    {
        if (b < 1024) return b + " B";
        if (b < 1024 * 1024) return (b / 1024) + " KB";
        if (b < 1024L * 1024 * 1024) return (b / 1048576.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " MB";
        return (b / 1073741824.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " GB";
    }

    private void ShowTab(int i)
    {
        _link.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
        _android.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
        _tabLink.On = i == 0;
        _tabAndroid.On = i == 1;
        _android.SetActive(i == 1);
    }

    private void UpdateState()
    {
        if (_srv == null) { _state.Text = "Could not start. Check your network and try again."; return; }
        if (!_srv.HasNetwork) { _state.Text = "Connect this PC to Wi-Fi or a cable first."; _state.Foreground = Kit.Dim; return; }
        bool c = _srv.PhoneConnected;
        if (c != _lastConnected) AddLog(c ? "Phone connected" : "Phone disconnected");
        _lastConnected = c;
        _state.Text = c ? "Phone connected" : "Waiting for your phone...";
        _state.Foreground = c ? Kit.Hex("#30D158") : Kit.Dim;
    }

    private void AddLog(string s)
    {
        var t = Kit.T(s, 12, false, Kit.Dim);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.Margin = new Thickness(0, 2, 0, 0);
        _log.Children.Insert(0, t);
        while (_log.Children.Count > 4) _log.Children.RemoveAt(_log.Children.Count - 1);
    }

    private void PickFiles()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Send to phone" };
        if (dlg.ShowDialog(this) == true) OfferFiles(dlg.FileNames);
    }

    private void OfferFiles(string[] paths)
    {
        if (_srv == null) return;
        int n = _srv.AddFiles(paths);
        if (n > 0) AddLog(n == 1 ? "1 file ready on the phone page" : n + " files ready on the phone page");
        else AddLog("Nothing added (folders are not supported, zip them first)");
    }

    private void SendText()
    {
        string t = _txt.Text.Trim();
        if (_srv == null || t.Length == 0) return;
        _srv.AddText(t);
        _txt.Text = "";
        AddLog("Text sent to the phone page");
    }

    private void ToggleClip()
    {
        if (_srv == null) return;
        _srv.AllowClipboard = !_srv.AllowClipboard;
        _clipChip.On = _srv.AllowClipboard;
        _clipChip.Text = "Phone may read my clipboard: " + (_srv.AllowClipboard ? "On" : "Off");
    }

    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(_recvDir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _recvDir + "\"") { UseShellExecute = true });
        }
        catch { }
    }
}

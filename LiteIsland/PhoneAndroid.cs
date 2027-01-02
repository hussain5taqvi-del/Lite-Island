using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace LiteIsland;

/// <summary>Talks to adb (the Android debug bridge that travels with scrcpy). Only used inside the Phone window process.</summary>
internal static class Adb
{
    public sealed record Dev(string Serial, string Name, string State);
    public sealed record Svc(string Name, string Type, string Addr);

    private static bool _started;

    public static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiteIsland", "phone-adb.log");

    /// <summary>A small text log of what the Phone window asked adb and what adb answered (helps to find out why a phone does not connect).</summary>
    public static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            var fi = new FileInfo(LogPath);
            if (fi.Exists && fi.Length > 200_000) File.Delete(LogPath);
            File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss ") + line.Replace('\r', ' ').Replace('\n', ' ') + "\n");
        }
        catch { }
    }

    /// <summary>True when this window started the adb server (then it is also the one that stops it again).</summary>
    public static bool OwnsServer;

    private static ProcessStartInfo Psi(IEnumerable<string> args, bool redirect)
    {
        var psi = new ProcessStartInfo(Tools.AdbExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Tools.ScrcpyDir,
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect,
            StandardOutputEncoding = redirect ? Encoding.UTF8 : null,
            StandardErrorEncoding = redirect ? Encoding.UTF8 : null
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        psi.Environment["ADB_MDNS_OPENSCREEN"] = "1"; // adb finds phones that advertise pairing on the Wi-Fi without Bonjour
        return psi;
    }

    /// <summary>Starts the adb server once, with no pipes attached (so it can keep running without blocking anyone).</summary>
    public static void EnsureServer()
    {
        if (_started) return;
        try { OwnsServer = Process.GetProcessesByName("adb").Length == 0; } catch { OwnsServer = false; }
        using (var p = Process.Start(Psi(new[] { "start-server" }, false)))
            p?.WaitForExit(12000);
        _started = true;
    }

    public static async Task<(int Code, string Text)> RunAsync(IEnumerable<string> args, int timeoutMs = 8000)
    {
        return await Task.Run(async () =>
        {
            EnsureServer();
            using var p = Process.Start(Psi(args, true));
            if (p == null) return (-1, "");
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                Log("adb " + string.Join(' ', args) + " -> timeout");
                return (-1, "timeout");
            }
            // the pipes close with the process; never wait for them for long
            await Task.WhenAny(Task.WhenAll(o, e), Task.Delay(2000)).ConfigureAwait(false);
            string text = (o.IsCompletedSuccessfully ? o.Result : "") + (e.IsCompletedSuccessfully ? e.Result : "");
            string shown = string.Join(' ', args.Select(a => a));
            Log("adb " + shown + " -> " + p.ExitCode + " " + (text.Length > 1500 ? text.Substring(0, 1500) : text));
            return (p.ExitCode, text);
        }).ConfigureAwait(false);
    }

    public static async Task<List<Dev>> DevicesAsync()
    {
        var (_, text) = await RunAsync(new[] { "devices", "-l" }).ConfigureAwait(false);
        var list = new List<Dev>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of", StringComparison.OrdinalIgnoreCase) || line.StartsWith("*")) continue;
            string[] t = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (t.Length < 2) continue;
            string name = t[0];
            foreach (string x in t.Skip(2))
                if (x.StartsWith("model:", StringComparison.Ordinal)) name = x.Substring(6).Replace('_', ' ');
            list.Add(new Dev(t[0], name, t[1]));
        }
        return list;
    }

    /// <summary>Phones that advertise "pairing" or "connect" on the Wi-Fi (Android 11 and newer).</summary>
    public static async Task<List<Svc>> ServicesAsync()
    {
        var (_, text) = await RunAsync(new[] { "mdns", "services" }, 6000).ConfigureAwait(false);
        var list = new List<Svc>();
        foreach (string raw in text.Split('\n'))
        {
            string[] t = raw.Trim().Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (t.Length >= 3 && t[1].StartsWith("_adb", StringComparison.OrdinalIgnoreCase)) list.Add(new Svc(t[0], t[1], t[2]));
        }
        return list;
    }

    /// <summary>Stops the adb server, but only when this window started it.</summary>
    public static void Shutdown()
    {
        if (!_started || !OwnsServer) return;
        try
        {
            using var p = Process.Start(Psi(new[] { "kill-server" }, false));
            p?.WaitForExit(3000);
        }
        catch { }
    }
}

/// <summary>A small pill that can be switched on (used for tabs and toggles in the Phone window).</summary>
internal sealed class Chip
{
    public readonly Border Box;
    private readonly TextBlock _t;
    private bool _on;

    public Chip(string text, Action click, double height = 30)
    {
        _t = Kit.T(text, 13, true, Kit.Text);
        _t.VerticalAlignment = VerticalAlignment.Center;
        _t.TextTrimming = TextTrimming.None;
        Box = new Border
        {
            Height = height,
            CornerRadius = new CornerRadius(height / 2),
            Padding = new Thickness(14, 0, 14, 0),
            Background = Kit.Fill,
            Cursor = Cursors.Hand,
            Child = _t,
            VerticalAlignment = VerticalAlignment.Center
        };
        Box.MouseEnter += (_, _) => { if (!_on) Box.Background = Kit.FillHover; };
        Box.MouseLeave += (_, _) => Box.Background = _on ? Kit.Accent : Kit.Fill;
        Box.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        Kit.Press(Box);
    }

    public bool On
    {
        get => _on;
        set { _on = value; Box.Background = value ? Kit.Accent : Kit.Fill; _t.Foreground = value ? Kit.OnAccent : Kit.Text; }
    }

    public string Text { get => _t.Text; set => _t.Text = value; }
}

/// <summary>
/// The Android page of the Phone window: mirror and control an Android phone on this PC (scrcpy), by USB cable or over
/// Wi-Fi. Wi-Fi pairing uses the phone's own "Pair device with QR code" (Android 11+): the PC shows a QR code, the phone
/// scans it, and the PC finishes pairing and connecting by itself.
/// </summary>
internal sealed class AndroidPanel : StackPanel
{
    private readonly TextBlock _status = Kit.T("", 12.5, false, Kit.Dim);
    private readonly StackPanel _setup = new();
    private readonly StackPanel _main = new();
    private readonly StackPanel _devs = new();
    private readonly StackPanel _pairBox = new() { Visibility = Visibility.Collapsed };
    private readonly Image _qr = new() { Width = 190, Height = 190, Stretch = Stretch.Uniform };
    private readonly TextBlock _pairText = Kit.T("", 12.5, false, Kit.Dim);
    private readonly Chip _stop;
    private readonly Border _stage;
    private readonly TextBlock _stageHint;
    private readonly StackPanel _mirrorBox = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _intro;
    private readonly DispatcherTimer _syncTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private IntPtr _mirrorHwnd;
    private Window? _win;
    private bool _winHooked;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
    private readonly Chip _pairBtn;
    private readonly Chip _soundChip;
    private bool _sound;
    private readonly TextBox _addr = new(), _code = new(), _conn = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(4) };
    private Process? _mirror;
    private string _mirrorErr = "";
    private CancellationTokenSource? _pairCts;
    private bool _refreshing, _active, _downloading;

    public AndroidPanel()
    {
        var intro = Kit.T("Show your Android phone right here and control it with the mouse and keyboard.", 13, false, Kit.Dim);
        _intro = intro;
        intro.TextWrapping = TextWrapping.Wrap;
        intro.TextTrimming = TextTrimming.None;
        Children.Add(intro);

        // ---- first use: get the tool ----
        var need = Kit.T("A small free tool (scrcpy, about 30 MB) is downloaded once.", 12.5, false, Kit.Faint);
        need.TextWrapping = TextWrapping.Wrap;
        need.TextTrimming = TextTrimming.None;
        need.Margin = new Thickness(0, 14, 0, 10);
        _setup.Children.Add(need);
        _setup.Children.Add(Kit.Button("download", "Get Android tools", () => _ = DownloadAsync(), true, 38));
        Children.Add(_setup);

        // ---- phones ----
        _main.Margin = new Thickness(0, 14, 0, 0);
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Kit.T("Phones", 13, true, Kit.Text));
        var refresh = new Chip("Refresh", () => _ = RefreshAsync(), 26);
        Grid.SetColumn(refresh.Box, 1);
        head.Children.Add(refresh.Box);
        _main.Children.Add(head);
        _devs.Margin = new Thickness(0, 8, 0, 0);
        _main.Children.Add(_devs);

        _soundChip = new Chip("Phone sound on PC: Off", () => { _sound = !_sound; _soundChip!.On = _sound; _soundChip.Text = "Phone sound on PC: " + (_sound ? "On" : "Off"); }, 28);
        _soundChip.Box.HorizontalAlignment = HorizontalAlignment.Left;
        _soundChip.Box.Margin = new Thickness(0, 8, 0, 0);
        _main.Children.Add(_soundChip.Box);

        _stop = new Chip("Stop mirroring", StopMirror, 30);
        _stop.Box.HorizontalAlignment = HorizontalAlignment.Center;
        _stop.Box.Margin = new Thickness(0, 10, 0, 0);

        _stageHint = Kit.T("Starting the phone screen...", 12.5, false, Kit.Faint);
        _stageHint.HorizontalAlignment = HorizontalAlignment.Center;
        _stageHint.VerticalAlignment = VerticalAlignment.Center;
        _stage = new Border
        {
            Width = 240, Height = 500, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0),
            CornerRadius = new CornerRadius(10), Background = Brushes.Black, Child = _stageHint
        };
        _mirrorBox.Children.Add(_stage);
        _mirrorBox.Children.Add(_stop.Box);

        // ---- Wi-Fi pairing ----
        var sep = new Border { Height = 1, Background = Kit.Sep, Margin = new Thickness(0, 16, 0, 14) };
        _main.Children.Add(sep);
        _main.Children.Add(Kit.T("No cable? Connect over Wi-Fi", 13, true, Kit.Text));
        var how = Kit.T("Needs Android 11 or newer. On the phone: Settings, Developer options, turn on Wireless debugging.", 12.5, false, Kit.Dim);
        how.TextWrapping = TextWrapping.Wrap;
        how.TextTrimming = TextTrimming.None;
        how.Margin = new Thickness(0, 4, 0, 10);
        _main.Children.Add(how);
        _pairBtn = new Chip("Pair with QR code", () => _ = StartPairAsync(), 34);
        _pairBtn.Box.HorizontalAlignment = HorizontalAlignment.Left;
        _main.Children.Add(_pairBtn.Box);

        var qrBox = new Border
        {
            Width = 190, Height = 190, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0),
            CornerRadius = new CornerRadius(14), Background = Brushes.White, Child = _qr, ClipToBounds = true
        };
        _pairBox.Children.Add(qrBox);
        _pairText.TextWrapping = TextWrapping.Wrap;
        _pairText.TextTrimming = TextTrimming.None;
        _pairText.TextAlignment = TextAlignment.Center;
        _pairText.Margin = new Thickness(0, 10, 0, 0);
        _pairBox.Children.Add(_pairText);
        var cancel = new Chip("Cancel", CancelPair, 28);
        cancel.Box.HorizontalAlignment = HorizontalAlignment.Center;
        cancel.Box.Margin = new Thickness(0, 10, 0, 0);
        _pairBox.Children.Add(cancel.Box);
        _main.Children.Add(_pairBox);

        // ---- pair with a code (fallback) ----
        var codeHead = Kit.T("Or pair with a code", 12.5, true, Kit.Dim);
        codeHead.Margin = new Thickness(0, 16, 0, 6);
        _main.Children.Add(codeHead);
        _main.Children.Add(Field(_addr, "Pairing address (for example 192.168.1.5:37123)"));
        _main.Children.Add(Field(_code, "Pairing code (6 digits)"));
        _main.Children.Add(Field(_conn, "Connect address from the main Wireless debugging screen"));
        var details = new Chip("Copy details", () => _ = CopyDetailsAsync(), 26);
        details.Box.HorizontalAlignment = HorizontalAlignment.Left;
        details.Box.Margin = new Thickness(0, 10, 0, 0);
        var pair = new Chip("Pair and connect", () => _ = PairWithCodeAsync(), 32);
        var connect = new Chip("Connect only", () => _ = ConnectOnlyAsync(_conn.Text.Trim()), 32);
        var prow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        pair.Box.Margin = new Thickness(0, 0, 8, 0);
        prow.Children.Add(pair.Box);
        prow.Children.Add(connect.Box);
        _main.Children.Add(prow);
        _main.Children.Add(details.Box);
        Children.Add(_main);
        Children.Add(_mirrorBox);

        _status.TextWrapping = TextWrapping.Wrap;
        _status.TextTrimming = TextTrimming.None;
        _status.Margin = new Thickness(0, 12, 0, 0);
        Children.Add(_status);

        _tick.Tick += (_, _) => { if (_active && _pairCts == null && !Mirroring) _ = RefreshAsync(); };
        _syncTimer.Tick += (_, _) => SyncMirror();
        UpdateVisibility();
    }

    private static Border Field(TextBox tb, string hint)
    {
        tb.Background = Brushes.Transparent;
        tb.BorderThickness = new Thickness(0);
        tb.Foreground = Kit.Text;
        tb.CaretBrush = Kit.Accent;
        tb.SelectionBrush = Kit.Accent;
        tb.FontSize = 13;
        tb.Padding = new Thickness(0);
        tb.VerticalContentAlignment = VerticalAlignment.Center;
        var h = Kit.T(hint, 13, false, Kit.Faint);
        h.IsHitTestVisible = false;
        h.VerticalAlignment = VerticalAlignment.Center;
        tb.TextChanged += (_, _) => h.Visibility = tb.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var g = new Grid();
        g.Children.Add(h);
        g.Children.Add(tb);
        return new Border { Background = Kit.Fill, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 0, 12, 0), Height = 36, Margin = new Thickness(0, 0, 0, 6), Child = g };
    }

    private void UpdateVisibility()
    {
        bool ready = Tools.HasScrcpy;
        _setup.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        _main.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Say(string s) => _status.Text = s;

    /// <summary>Called by the window when this page is shown or hidden.</summary>
    public void SetActive(bool on)
    {
        _active = on;
        if (on)
        {
            UpdateVisibility();
            if (Tools.HasScrcpy) { _ = RefreshAsync(); _tick.Start(); }
        }
        else _tick.Stop();
        SyncMirror();
    }

    /// <summary>Called when the window closes. The mirror keeps running on its own; adb is only stopped when nothing needs it.</summary>
    public void Shutdown()
    {
        _tick.Stop();
        try { _pairCts?.Cancel(); } catch { }
        StopMirror();   // the phone screen lives inside this window: it goes away with it
        Adb.Shutdown();
    }

    // ---------- download ----------

    private async Task DownloadAsync()
    {
        if (_downloading) return;
        _downloading = true;
        try
        {
            await Tools.EnsureScrcpyAsync(s => Dispatcher.InvokeAsync(() => Say(s)), CancellationToken.None);
            UpdateVisibility();
            Say("Ready. Plug in your phone with USB debugging on, or pair over Wi-Fi.");
            await RefreshAsync();
            _tick.Start();
        }
        catch (Exception ex) { Say("Could not download the tool: " + Short(ex.Message)); }
        finally { _downloading = false; }
    }

    private static string Short(string s) => s.Length > 140 ? s.Substring(0, 140) + "..." : s;

    // ---------- phones ----------

    private async Task RefreshAsync()
    {
        if (_refreshing || !Tools.HasScrcpy) return;
        _refreshing = true;
        try
        {
            var list = await Adb.DevicesAsync();
            Rebuild(list);
        }
        catch (Exception ex) { Say("adb: " + Short(ex.Message)); }
        finally { _refreshing = false; }
    }

    private void Rebuild(List<Adb.Dev> list)
    {
        _devs.Children.Clear();
        if (list.Count == 0)
        {
            var t = Kit.T("No phone found yet. Plug it in with a USB cable (USB debugging on). Then press Go wireless to continue without the cable, or pair over Wi-Fi below.", 12.5, false, Kit.Faint);
            t.TextWrapping = TextWrapping.Wrap;
            t.TextTrimming = TextTrimming.None;
            _devs.Children.Add(t);
            return;
        }
        foreach (var d in list)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(Kit.T(d.Name, 13.5, true, Kit.Text));
            string sub = d.State == "device" ? "Ready" : d.State == "unauthorized" ? "Tap Allow on the phone screen" : d.State == "offline" ? "Offline, replug or reconnect" : d.State;
            info.Children.Add(Kit.T(sub, 11.5, false, Kit.Dim));
            row.Children.Add(info);
            if (d.State == "device")
            {
                var dev = d;
                var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                bool usb = !d.Serial.Contains(':') && !d.Serial.Contains("_adb-tls", StringComparison.OrdinalIgnoreCase);
                if (usb)
                {
                    var wl = new Chip("Go wireless", () => _ = GoWirelessAsync(dev), 30);
                    wl.Box.Margin = new Thickness(0, 0, 6, 0);
                    btns.Children.Add(wl.Box);
                }
                btns.Children.Add(new Chip("Mirror", () => StartMirror(dev), 30) { On = true }.Box);
                Grid.SetColumn(btns, 1);
                row.Children.Add(btns);
            }
            _devs.Children.Add(new Border { Background = Kit.Fill, CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 9, 10, 9), Child = row });
        }
    }

    private bool Mirroring
    {
        get { try { return _mirror != null && !_mirror.HasExited; } catch { return false; } }
    }

    private void StartMirror(Adb.Dev d)
    {
        if (Mirroring) { Say("Already mirroring. Close the phone window or press Stop first."); return; }
        try
        {
            var psi = new ProcessStartInfo(Tools.ScrcpyExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Tools.ScrcpyDir,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            psi.ArgumentList.Add("-s");
            psi.ArgumentList.Add(d.Serial);
            psi.ArgumentList.Add("--window-title");
            psi.ArgumentList.Add("Phone - " + d.Name);
            psi.ArgumentList.Add("--window-borderless");   // the picture is placed inside the Phone window (see AttachAsync)
            // lighter on the PC and the network: Wi-Fi gets a smaller picture, sound only when asked for, 60 frames at most
            bool wifi = d.Serial.Contains(':') || d.Serial.Contains("_adb-tls", StringComparison.OrdinalIgnoreCase);
            psi.ArgumentList.Add("--max-size");
            psi.ArgumentList.Add(wifi ? "1280" : "1920");
            psi.ArgumentList.Add("--max-fps");
            psi.ArgumentList.Add("60");
            psi.ArgumentList.Add("--video-bit-rate");
            psi.ArgumentList.Add(wifi ? "6M" : "12M");
            if (!_sound) psi.ArgumentList.Add("--no-audio");
            psi.Environment["ADB"] = Tools.AdbExe;
            _mirrorErr = "";
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _mirrorErr = e.Data.Trim(); };
            p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data) && e.Data.Contains("ERROR", StringComparison.OrdinalIgnoreCase)) _mirrorErr = e.Data.Trim(); };
            p.Exited += (_, _) => Dispatcher.InvokeAsync(() =>
            {
                EndMirrorUi();
                bool bad = false;
                try { bad = p.ExitCode != 0; } catch { }
                Say(bad && _mirrorErr.Length > 0 ? "Mirroring stopped: " + Short(_mirrorErr) : "Mirroring closed.");
            });
            p.Start();
            p.BeginErrorReadLine();
            p.BeginOutputReadLine();
            _mirror = p;
            BeginMirrorUi();
            Say("Mirroring " + d.Name + ". Use the mouse and keyboard on the picture.");
            _ = AttachAsync(p);
        }
        catch (Exception ex) { Say("Could not start mirroring: " + Short(ex.Message)); }
    }

    // ---------- the phone screen inside this window ----------

    private void BeginMirrorUi()
    {
        _stageHint.Visibility = Visibility.Visible;
        _stage.Width = 240; _stage.Height = 500;
        _intro.Visibility = Visibility.Collapsed;
        _main.Visibility = Visibility.Collapsed;
        _mirrorBox.Visibility = Visibility.Visible;
    }

    private void EndMirrorUi()
    {
        _syncTimer.Stop();
        _mirrorHwnd = IntPtr.Zero;
        _mirrorBox.Visibility = Visibility.Collapsed;
        _intro.Visibility = Visibility.Visible;
        UpdateVisibility();
        if (_active && Tools.HasScrcpy) _ = RefreshAsync();
    }

    /// <summary>
    /// scrcpy draws the picture in its own window. That window is made borderless, hidden from the taskbar, owned by the Phone window
    /// and kept exactly over the black picture area, so it looks and behaves like a part of this window.
    /// </summary>
    private async Task AttachAsync(Process p)
    {
        try
        {
            IntPtr h = IntPtr.Zero;
            for (int i = 0; i < 100; i++)
            {
                if (p.HasExited) return;
                p.Refresh();
                h = p.MainWindowHandle;
                if (h != IntPtr.Zero) break;
                await Task.Delay(120);
            }
            if (h == IntPtr.Zero) { Say("The phone screen did not appear. " + (_mirrorErr.Length > 0 ? Short(_mirrorErr) : "")); return; }
            await Task.Delay(150);

            _win = Window.GetWindow(this);
            if (_win == null) return;
            if (!_winHooked)
            {
                _winHooked = true;
                _win.LocationChanged += (_, _) => SyncMirror();
                _win.StateChanged += (_, _) => SyncMirror();
                _win.SizeChanged += (_, _) => SyncMirror();
                _win.Deactivated += (_, _) => { };
            }

            // the stage gets the shape of the phone picture
            double aspect = 0.46;
            if (GetWindowRect(h, out var r0))
            {
                double w0 = r0.R - r0.L, h0 = r0.B - r0.T;
                if (w0 > 50 && h0 > 50) aspect = w0 / h0;
            }
            aspect = Math.Clamp(aspect, 0.3, 3.0);
            double maxH = Math.Clamp(SystemParameters.WorkArea.Height - 330, 340, 680), maxW = 380;
            double sh = maxH, sw = sh * aspect;
            if (sw > maxW) { sw = maxW; sh = sw / aspect; }
            _stage.Width = Math.Round(sw);
            _stage.Height = Math.Round(sh);
            _stageHint.Visibility = Visibility.Collapsed;

            ShowWindow(h, 0);
            IntPtr owner = new WindowInteropHelper(_win).Handle;
            SetWindowLongPtr(h, -8, owner);                                                    // GWLP_HWNDPARENT: owned by the Phone window
            long ex = GetWindowLongPtr(h, -20).ToInt64();                                       // GWL_EXSTYLE
            ex = (ex & ~0x00040000L) | 0x00000080L;                                             // no taskbar button (not APPWINDOW, is TOOLWINDOW)
            SetWindowLongPtr(h, -20, new IntPtr(ex));
            long st = GetWindowLongPtr(h, -16).ToInt64();                                       // GWL_STYLE
            st &= ~(0x00C00000L | 0x00040000L | 0x00080000L | 0x00020000L | 0x00010000L);       // caption, frame, system menu, min, max
            SetWindowLongPtr(h, -16, new IntPtr(st));
            _mirrorHwnd = h;

            _win.UpdateLayout();
            var wa = SystemParameters.WorkArea;   // the window got taller: keep it on the screen
            if (_win.Top + _win.ActualHeight > wa.Bottom - 8) _win.Top = Math.Max(wa.Top + 8, wa.Bottom - _win.ActualHeight - 8);

            await Task.Delay(60);
            SyncMirror();
            _syncTimer.Start();
        }
        catch (Exception ex) { Say("Could not show the phone screen here: " + Short(ex.Message)); }
    }

    /// <summary>Puts the scrcpy window exactly over the black picture area (or hides it while that area is not visible).</summary>
    private void SyncMirror()
    {
        IntPtr h = _mirrorHwnd;
        if (h == IntPtr.Zero) return;
        try
        {
            if (!IsWindow(h)) { _mirrorHwnd = IntPtr.Zero; return; }
            bool show = _win != null && _win.IsVisible && _win.WindowState != WindowState.Minimized && _stage.IsVisible && _stage.ActualWidth > 20;
            if (!show) { ShowWindow(h, 0); return; }
            var tl = _stage.PointToScreen(new Point(0, 0));
            var br = _stage.PointToScreen(new Point(_stage.ActualWidth, _stage.ActualHeight));
            int x = (int)Math.Round(tl.X), y = (int)Math.Round(tl.Y);
            int w = Math.Max(10, (int)Math.Round(br.X - tl.X)), hh = Math.Max(10, (int)Math.Round(br.Y - tl.Y));
            // HWND_TOPMOST (-1) like the Phone window itself; SWP_NOACTIVATE 0x10 | SWP_SHOWWINDOW 0x40
            SetWindowPos(h, new IntPtr(-1), x, y, w, hh, 0x10 | 0x40);
        }
        catch { }
    }

    private void StopMirror()
    {
        try { if (_mirror != null && !_mirror.HasExited) _mirror.Kill(true); } catch { }
    }

    /// <summary>
    /// The classic scrcpy way to Wi-Fi: with the phone plugged in once, switch it to TCP/IP mode and connect to its Wi-Fi address.
    /// Works on every Android version (no pairing, no mDNS). After this the cable can be removed.
    /// </summary>
    private async Task GoWirelessAsync(Adb.Dev d)
    {
        try
        {
            Say("Switching " + d.Name + " to Wi-Fi...");
            // the phone's Wi-Fi address (read before the switch, the cable connection restarts afterwards)
            var (_, r1) = await Adb.RunAsync(new[] { "-s", d.Serial, "shell", "ip", "route" }, 8000);
            var m = System.Text.RegularExpressions.Regex.Match(r1, @"dev wlan\d+.*?src (\d+\.\d+\.\d+\.\d+)");
            if (!m.Success) m = System.Text.RegularExpressions.Regex.Match(r1, @"src (\d+\.\d+\.\d+\.\d+)");
            if (!m.Success)
            {
                var (_, r2) = await Adb.RunAsync(new[] { "-s", d.Serial, "shell", "ip", "-f", "inet", "addr", "show", "wlan0" }, 8000);
                m = System.Text.RegularExpressions.Regex.Match(r2, @"inet (\d+\.\d+\.\d+\.\d+)/");
            }
            if (!m.Success) { Say("The phone has no Wi-Fi address. Connect it to the same Wi-Fi as this PC and try again."); return; }
            string ip = m.Groups[1].Value;

            var (_, t) = await Adb.RunAsync(new[] { "-s", d.Serial, "tcpip", "5555" }, 10000);
            if (t.Contains("error", StringComparison.OrdinalIgnoreCase)) { Say("Could not switch to Wi-Fi: " + Short(t.Trim())); return; }

            for (int i = 0; i < 6; i++)
            {
                await Task.Delay(1500);
                var (_, o) = await Adb.RunAsync(new[] { "connect", ip + ":5555" }, 10000);
                if (o.Contains("connected to", StringComparison.OrdinalIgnoreCase))
                {
                    var list = await Adb.DevicesAsync();
                    Rebuild(list);
                    var w = list.FirstOrDefault(x => x.State == "device" && x.Serial == ip + ":5555");
                    if (w != null) { Say("Wireless. You can unplug the cable now."); StartMirror(w); return; }
                }
            }
            Say("Switched, but the PC could not reach " + ip + ". Make sure the PC and the phone are on the same Wi-Fi.");
        }
        catch (Exception ex) { Say("Could not go wireless: " + Short(ex.Message)); }
    }

    // ---------- Wi-Fi pairing with a QR code ----------

    private static string Rand(int n)
    {
        const string c = "abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++) sb.Append(c[RandomNumberGenerator.GetInt32(c.Length)]);
        return sb.ToString();
    }

    private void CancelPair()
    {
        try { _pairCts?.Cancel(); } catch { }
    }

    private async Task StartPairAsync()
    {
        if (_pairCts != null) return;
        var cts = new CancellationTokenSource();
        _pairCts = cts;
        _pairBtn.Box.Visibility = Visibility.Collapsed;
        try
        {
            string name = "studio-" + Rand(10), pass = Rand(12);
            _qr.Source = QrStyle.Render("WIFI:T:ADB;S:" + name + ";P:" + pass + ";;", 0, 0, 760);
            _pairBox.Visibility = Visibility.Visible;
            _pairText.Text = "On the phone: Wireless debugging, Pair device with QR code, then scan this.";
            Say("Waiting for the phone...");

            var before = await Adb.DevicesAsync();
            DateTime end = DateTime.UtcNow.AddMinutes(3);
            Adb.Svc? pairing = null;
            while (DateTime.UtcNow < end && !cts.IsCancellationRequested)
            {
                var svcs = await Adb.ServicesAsync();
                pairing = svcs.FirstOrDefault(s => s.Type.Contains("pairing", StringComparison.OrdinalIgnoreCase) && s.Name == name);
                if (pairing != null) break;
                await Task.Delay(1500, cts.Token);
            }
            if (pairing == null)
            {
                if (!cts.IsCancellationRequested)
                    Say("The PC did not see the phone. Make sure both are on the same Wi-Fi, or use the pairing code below.");
                else Say("Cancelled.");
                return;
            }

            Say("Pairing...");
            _pairText.Text = "Found the phone, pairing...";
            var (code, text) = await Adb.RunAsync(new[] { "pair", pairing.Addr, pass }, 20000);
            if (!text.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase))
            {
                Say("Pairing failed: " + Short(text.Trim()));
                return;
            }

            string host = pairing.Addr.Contains(':') ? pairing.Addr.Substring(0, pairing.Addr.LastIndexOf(':')) : pairing.Addr;
            Say("Paired. Connecting...");
            _pairText.Text = "Paired. Connecting...";
            Adb.Dev? found = null;
            string lastOut = "";
            var tries = new Dictionary<string, int>();
            DateTime start2 = DateTime.UtcNow, end2 = start2.AddSeconds(90);
            bool scanned = false;
            Adb.Log("paired with " + pairing.Addr + ", looking for the connect port");
            while (DateTime.UtcNow < end2 && !cts.IsCancellationRequested)
            {
                var now = await Adb.DevicesAsync();
                // ready: either an address we know (the phone's own IP) or a phone that was not there before
                found = now.FirstOrDefault(d => d.State == "device" && (d.Serial.StartsWith(host + ":", StringComparison.Ordinal) || !before.Any(b => b.Serial == d.Serial)));
                if (found != null) break;

                var svcs = await Adb.ServicesAsync();
                var conns = svcs.Where(s => s.Type.Contains("connect", StringComparison.OrdinalIgnoreCase)).ToList();
                var mine = conns.Where(s => s.Addr.StartsWith(host + ":", StringComparison.Ordinal)).ToList();
                if (mine.Count == 0) mine = conns.Take(3).ToList();   // the phone lists itself under another address: try what is offered
                foreach (var c in mine)
                {
                    tries.TryGetValue(c.Addr, out int n);
                    if (n >= 4) continue;
                    tries[c.Addr] = n + 1;
                    var (_, o) = await Adb.RunAsync(new[] { "connect", c.Addr }, 12000);
                    lastOut = o.Trim();
                }
                // mDNS did not give a usable port: ask the phone's ports directly
                if (!scanned && (DateTime.UtcNow - start2).TotalSeconds > 10)
                {
                    scanned = true;
                    _pairText.Text = "Searching the phone's connect port...";
                    var hosts = svcs.Select(x => x.Addr.Contains(':') ? x.Addr.Substring(0, x.Addr.LastIndexOf(':')) : x.Addr)
                                    .Append(host).Where(IsIp4).Distinct().ToList();
                    foreach (string ip in hosts)
                    {
                        var ports = await ScanAsync(ip, cts.Token);
                        Adb.Log("port scan " + ip + ": " + string.Join(',', ports.Take(20)));
                        foreach (int pt in ports.Take(8))
                        {
                            var (_, o) = await Adb.RunAsync(new[] { "connect", ip + ":" + pt }, 10000);
                            lastOut = o.Trim();
                            if (o.Contains("connected to", StringComparison.OrdinalIgnoreCase)) break;
                        }
                    }
                }
                await Task.Delay(1500, cts.Token);
            }
            await RefreshAsync();
            if (found != null) { Say("Connected."); StartMirror(found); }
            else if (cts.IsCancellationRequested) Say("Cancelled.");
            else Say("Paired, but the phone did not connect" + (lastOut.Length > 0 ? " (" + Short(lastOut) + ")" : "") +
                     ". On the phone, Wireless debugging shows an IP address and port: type it in the last box below and press Connect.");
        }
        catch (OperationCanceledException) { Say("Cancelled."); }
        catch (Exception ex) { Say("Pairing failed: " + Short(ex.Message)); }
        finally
        {
            _pairBox.Visibility = Visibility.Collapsed;
            _pairBtn.Box.Visibility = Visibility.Visible;
            _pairCts = null;
            cts.Dispose();
        }
    }

    /// <summary>Finds TCP ports that answer on the phone (the Wireless debugging "connect" port is random, 30000-50000).</summary>
    private static async Task<List<int>> ScanAsync(string ip, CancellationToken ct)
    {
        var open = new System.Collections.Concurrent.ConcurrentBag<int>();
        using var gate = new SemaphoreSlim(300);
        var tasks = new List<Task>();
        for (int port = 30000; port <= 50000 && !ct.IsCancellationRequested; port++)
        {
            await gate.WaitAsync(ct);
            int pt = port;
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    using var c = new TcpClient();
                    var t = c.ConnectAsync(ip, pt);
                    if (await Task.WhenAny(t, Task.Delay(350)) == t && c.Connected) open.Add(pt);
                }
                catch { }
                finally { gate.Release(); }
            }));
        }
        await Task.WhenAll(tasks);
        return open.OrderBy(x => x).ToList();
    }

    private static bool IsIp4(string h) => System.Net.IPAddress.TryParse(h, out var a) && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;

    private async Task CopyDetailsAsync()
    {
        try
        {
            var (_, v) = await Adb.RunAsync(new[] { "version" }, 5000);
            string log = File.Exists(Adb.LogPath) ? File.ReadAllText(Adb.LogPath) : "(no log yet)";
            if (log.Length > 14000) log = log.Substring(log.Length - 14000);
            Kit.SetClipText("LiteIsland phone details\n" + Environment.OSVersion + "\n" + v.Trim() + "\n\n" + log);
            Say("Details copied. Paste them in the chat.");
        }
        catch (Exception ex) { Say("Could not copy the details: " + Short(ex.Message)); }
    }

    // ---------- Wi-Fi pairing with a code (fallback) ----------

    /// <summary>The phone is already paired: connect to the IP address and port that its Wireless debugging screen shows.</summary>
    private async Task ConnectOnlyAsync(string addr)
    {
        if (addr.Length == 0) { Say("Type the IP address and port from the Wireless debugging screen (for example 192.168.1.5:41234)."); return; }
        try
        {
            Say("Connecting...");
            var (_, text) = await Adb.RunAsync(new[] { "connect", addr }, 15000);
            bool ok = text.Contains("connected to", StringComparison.OrdinalIgnoreCase) || text.Contains("already connected", StringComparison.OrdinalIgnoreCase);
            if (!ok) { Say("Could not connect: " + Short(text.Trim())); return; }
            await Task.Delay(600);
            var list = await Adb.DevicesAsync();
            Rebuild(list);
            var d = list.FirstOrDefault(x => x.State == "device" && x.Serial.StartsWith(addr, StringComparison.Ordinal)) ?? list.FirstOrDefault(x => x.State == "device");
            if (d != null) { Say("Connected."); StartMirror(d); }
            else Say("Connected, but the phone is not ready yet. Press Refresh in a moment.");
        }
        catch (Exception ex) { Say("Could not connect: " + Short(ex.Message)); }
    }

    private async Task PairWithCodeAsync()
    {
        string a = _addr.Text.Trim(), c = _code.Text.Trim(), k = _conn.Text.Trim();
        if (a.Length == 0 && c.Length == 0 && k.Length > 0) { await ConnectOnlyAsync(k); return; }
        if (a.Length == 0 || c.Length == 0) { Say("Type the pairing address and the pairing code from the phone."); return; }
        try
        {
            Say("Pairing...");
            var (_, text) = await Adb.RunAsync(new[] { "pair", a, c }, 20000);
            if (!text.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase)) { Say("Pairing failed: " + Short(text.Trim())); return; }
            if (k.Length > 0)
            {
                Say("Paired. Connecting...");
                var (_, t2) = await Adb.RunAsync(new[] { "connect", k }, 15000);
                Say(t2.Contains("connected", StringComparison.OrdinalIgnoreCase) ? "Connected." : "Connect failed: " + Short(t2.Trim()));
            }
            else Say("Paired. The phone should show up below in a moment.");
            await Task.Delay(800);
            await RefreshAsync();
        }
        catch (Exception ex) { Say("Pairing failed: " + Short(ex.Message)); }
    }
}

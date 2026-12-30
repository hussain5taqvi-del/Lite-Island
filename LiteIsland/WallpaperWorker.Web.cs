using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace LiteIsland;

/// <summary>
/// Web (HTML) live wallpapers: the page is shown by Microsoft Edge WebView2 inside the same desktop window that mpv uses for videos.
/// The wallpaper's folder is served from a private address (https://wallpaper.local/), so pages with scripts, fonts and
/// images next to them work. Sound is muted. While the desktop is covered (a window, a game) or on battery the page is
/// suspended: no CPU and the browser gives its memory back.
/// </summary>
internal static partial class WallpaperWorker
{
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);

    // Wallpaper Engine style pages ask for audio / media listeners; and the mouse over the desktop is passed on as mouse moves.
    private const string WebStub =
        "window.wallpaperRegisterAudioListener=window.wallpaperRegisterAudioListener||function(){};" +
        "window.wallpaperRegisterMediaStatusListener=window.wallpaperRegisterMediaStatusListener||function(){};" +
        "window.wallpaperRegisterMediaPropertiesListener=window.wallpaperRegisterMediaPropertiesListener||function(){};" +
        "window.wallpaperRegisterMediaThumbnailListener=window.wallpaperRegisterMediaThumbnailListener||function(){};" +
        "window.__li=function(x,y){try{var t=document.elementFromPoint(x,y)||document.body||document.documentElement;" +
        "t.dispatchEvent(new MouseEvent('mousemove',{clientX:x,clientY:y,screenX:x,screenY:y,bubbles:true,cancelable:true,view:window}))}catch(e){}};";

    private static T WaitTask<T>(Task<T> t, int timeoutMs)
    {
        // WebView2 answers through the window message loop of this thread, so keep pumping messages while waiting
        long end = Environment.TickCount64 + timeoutMs;
        while (!t.IsCompleted)
        {
            PumpMessages(30);
            if (_quit) throw new OperationCanceledException();
            if (Environment.TickCount64 > end) throw new TimeoutException("WebView2 did not answer in time");
        }
        return t.GetAwaiter().GetResult();
    }

    private static int RunWeb(bool pauseCovered, bool pauseBattery)
    {
        string html = _video;
        if (!File.Exists(html)) { Say("E", "The wallpaper file was not found"); return 3; }
        string dir = Path.GetDirectoryName(html)!;

        Say("S", "Starting web wallpaper...");
        try { CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (Exception)
        {
            Say("E", "Web wallpapers need the Microsoft Edge WebView2 Runtime. Get it from https://go.microsoft.com/fwlink/p/?LinkId=2124703 (Windows 11 already has it).");
            return 6;
        }
        if (!CreateHost()) { Say("E", "Could not attach to the desktop"); return 5; }

        int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
        CoreWebView2Controller? ctl = null;
        try
        {
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiteIsland", "webview");
            Directory.CreateDirectory(data);
            var opt = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required --disable-background-networking --disable-breakpad " +
                                             "--no-first-run --renderer-process-limit=1 --disk-cache-size=10485760 --js-flags=--max-old-space-size=192"
            };
            CoreWebView2Environment? env = null;
            for (int i = 0; i < 4 && env == null; i++)
            {
                try { env = WaitTask(CoreWebView2Environment.CreateAsync(null, data, opt), 30000); }
                catch (Exception) when (i < 3 && !_quit) { Thread.Sleep(1500); }   // the previous run may still be closing
            }
            if (env == null) throw new InvalidOperationException("The web engine did not start");

            ctl = WaitTask(env.CreateCoreWebView2ControllerAsync(_host), 30000);
            ctl.Bounds = new System.Drawing.Rectangle(0, 0, w, h);
            ctl.DefaultBackgroundColor = System.Drawing.Color.Black;
            ctl.IsVisible = true;
            var wv = ctl.CoreWebView2;
            wv.Settings.AreDefaultContextMenusEnabled = false;
            wv.Settings.AreDevToolsEnabled = false;
            wv.Settings.IsStatusBarEnabled = false;
            wv.Settings.IsZoomControlEnabled = false;
            wv.Settings.AreBrowserAcceleratorKeysEnabled = false;
            wv.IsMuted = true;

            bool reload = false;
            wv.NewWindowRequested += (_, e) => e.Handled = true;
            wv.ProcessFailed += (_, _) => reload = true;
            wv.NavigationCompleted += (_, e) => { if (!e.IsSuccess) Say("E", "The wallpaper page could not be loaded"); };
            wv.SetVirtualHostNameToFolderMapping("wallpaper.local", dir, CoreWebView2HostResourceAccessKind.Allow);
            _ = wv.AddScriptToExecuteOnDocumentCreatedAsync(WebStub);
            wv.Navigate("https://wallpaper.local/" + Uri.EscapeDataString(Path.GetFileName(html)));

            bool paused = false, battery = false;
            long lastCheck = 0;
            POINT last = default;
            string lastStatus = "";
            void Status(string s) { if (s != lastStatus) { lastStatus = s; Say("S", s); } }

            while (!_quit)
            {
                PumpMessages(33);
                if (_quit) break;
                long now = Environment.TickCount64;

                if (now - lastCheck >= 1000)
                {
                    lastCheck = now;
                    if (!IsWindow(GetParent(_host)))   // explorer restarted: attach again
                    {
                        Embed();
                        try { ctl.Bounds = new System.Drawing.Rectangle(0, 0, w, h); } catch { }
                    }
                    battery = pauseBattery && OnBattery();
                    bool hide = (pauseCovered && IsCovered()) || battery;
                    if (hide && !paused)
                    {
                        paused = true;
                        try
                        {
                            ctl.IsVisible = false;
                            wv.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                            _ = wv.TrySuspendAsync();
                            if (battery) SystemParametersInfo(0x14, 0, IntPtr.Zero, 0); // show the normal wallpaper meanwhile
                        }
                        catch { }
                    }
                    else if (!hide && paused)
                    {
                        paused = false;
                        try
                        {
                            wv.Resume();
                            wv.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                            ctl.IsVisible = true;
                        }
                        catch { }
                    }
                    if (reload && !paused) { reload = false; try { wv.Reload(); } catch { } }
                    Status(paused ? (battery ? "Paused (battery)" : "Paused (desktop is covered)") : "Playing");
                }

                if (!paused && GetCursorPos(out POINT p) && (p.X != last.X || p.Y != last.Y))
                {
                    last = p;
                    double sc = 1;
                    try { sc = ctl.RasterizationScale; } catch { }
                    if (sc <= 0) sc = 1;
                    try { _ = wv.ExecuteScriptAsync("window.__li&&__li(" + (int)(p.X / sc) + "," + (int)(p.Y / sc) + ")"); } catch { }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Say("E", "The web wallpaper could not start: " + ex.Message); }
        finally
        {
            try { ctl?.Close(); } catch { }
        }

        try { if (_host != IntPtr.Zero) DestroyWindow(_host); } catch { }
        try { SystemParametersInfo(0x14, 0, IntPtr.Zero, 0); } catch { }
        Say("S", "Stopped");
        return 0;
    }
}

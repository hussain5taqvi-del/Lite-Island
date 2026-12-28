using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace LiteIsland;

public partial class MainWindow
{
    private ClaudeBridge? _claude;
    private readonly SemaphoreSlim _askGate = new(1, 1);

    /// <summary>Starts or stops the local server that lets Claude Code ask permission through the island.</summary>
    private void ApplyClaudeBridge()
    {
        try
        {
            if (_s.ClaudeBridge && !string.IsNullOrEmpty(_s.ClaudeToken))
            {
                if (_claude != null) return;
                var b = new ClaudeBridge(_s.ClaudeToken);
                b.OnPermission = AskClaude;
                b.OnDone = (project, msg) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    // never cover a question that is waiting for an answer
                    if (_askGate.CurrentCount == 0) return;
                    ClaudeAskWindow.Done(this, project, msg);
                }));
                b.Start();
                _claude = b;
            }
            else if (_claude != null)
            {
                _claude.Stop();
                _claude = null;
            }
        }
        catch { _claude = null; }
    }

    private async Task<int> AskClaude(string tool, string summary, string project)
    {
        // one question at a time; a second one waits its turn (and falls back to Claude's own prompt if it waits too long)
        if (!await _askGate.WaitAsync(TimeSpan.FromSeconds(100)).ConfigureAwait(false)) return 0;
        try
        {
            var t = await Dispatcher.InvokeAsync(() => ClaudeAskWindow.Ask(this, project, tool, summary, TimeSpan.FromSeconds(100)));
            return await t.ConfigureAwait(false);
        }
        finally { _askGate.Release(); }
    }
}

public partial class MainWindow
{
    // ---------- helpers for the "Test" part of Settings ----------

    public async void TestClaudePrompt()
    {
        try
        {
            int r = await ClaudeAskWindow.Ask(this, "my-project", "Bash", "npm run build", TimeSpan.FromSeconds(30));
            await Task.Delay(300);
            ClaudeAskWindow.Done(this, "Test", r == 1 ? "You pressed Allow" : r == 2 ? "You pressed Deny" : "Left to Claude (timeout or Decide in Claude)");
        }
        catch { }
    }

    public void TestClaudeDone() => ClaudeAskWindow.Done(this, "my-project", "Test: Claude finished a task.");

    public string WeatherStatus()
    {
        var w = _weather.Current;
        if (w == null) return "No weather yet (checking the internet)";
        bool f = _s.UseFahrenheit;
        double t = f ? w.TempC * 9 / 5 + 32 : w.TempC;
        return w.City + " · " + Math.Round(t) + "°" + (f ? "F" : "C");
    }

    public void RefreshWeather() => _weather.RefreshNow();

    public void OpenTool(string tool) => LaunchTool(tool);

    public string CycleProfile()
    {
        ApplyProfile(Profiles[(ProfileIndex() + 1) % Profiles.Length].Name);
        return _s.Profile;
    }
}

using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;
using Itachi.Core.Planning;

namespace Itachi.Service;

/// <summary>NEURA's Deep Focus / Pomodoro timer. Broadcasts real remaining seconds every second to the Spatial overlay.</summary>
public sealed class FocusTimer(Kernel k)
{
    DateTimeOffset? _end; int _total; string _label = "Focus"; readonly Lock _gate = new();

    public bool Active { get { lock (_gate) return _end != null; } }
    public object Status()
    {
        lock (_gate)
        {
            var left = _end is { } e ? Math.Max(0, (int)Math.Ceiling((e - k.Clock.Now).TotalSeconds)) : 0;
            return new { active = _end != null && left > 0, left, total = _total, label = _label };
        }
    }

    public void Start(int minutes, string label = "Deep Focus")
    {
        minutes = Math.Clamp(minutes, 1, 180);
        lock (_gate) { _total = minutes * 60; _end = k.Clock.Now.AddMinutes(minutes); _label = label; }
        k.Pipe.Broadcast("focus", Status());
        k.Events.Publish("focus.started", new { minutes, label }, Origin.Owner, "focus");
    }

    public void Stop()
    {
        lock (_gate) { _end = null; _total = 0; }
        k.Pipe.Broadcast("focus", new { active = false, left = 0, total = 0, label = _label });
    }

    public Task Tick()
    {
        bool done = false; string label;
        lock (_gate)
        {
            if (_end == null) return Task.CompletedTask;
            label = _label;
            if (k.Clock.Now >= _end.Value) { _end = null; _total = 0; done = true; }
        }
        k.Pipe.Broadcast("focus", done ? new { active = false, left = 0, total = 0, label } : Status());
        if (done)
        {
            k.Sound("done");
            k.Show(new("notice", [new Notice($"{label} complete. Take a short break.", "normal")], null, 12));
            k.Pipe.Broadcast("shockwave", new { kind = "done" });
            if (k.Voice != null) _ = k.Voice.Say($"{label} complete. Great work.", "en");
        }
        return Task.CompletedTask;
    }
}

/// <summary>Read-only Windows clipboard helper (zero extra dependencies).</summary>
public static class ClipboardText
{
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint hWnd);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern nint GetClipboardData(uint format);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint hMem);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint hMem);
    const uint CfUnicodeText = 13;

    public static string Read()
    {
        if (!OpenClipboard(0)) return "";
        try
        {
            var h = GetClipboardData(CfUnicodeText);
            if (h == 0) return "";
            var p = GlobalLock(h);
            if (p == 0) return "";
            try { return Marshal.PtrToStringUni(p) ?? ""; }
            finally { GlobalUnlock(h); }
        }
        finally { CloseClipboard(); }
    }
}

/// <summary>Generates clean Markdown and dark-red HTML daily reports from real NEURA data.</summary>
public static class DailyReport
{
    public static (string MdPath, string HtmlPath, string Summary) Generate(Kernel k)
    {
        var now = k.Clock.Now;
        var day = now.LocalDateTime.ToString("yyyy-MM-dd");
        var dir = Paths.In("reports");
        Directory.CreateDirectory(dir);
        var mdPath = Path.Combine(dir, $"NEURA-Report-{day}.md");
        var htmlPath = Path.Combine(dir, $"NEURA-Report-{day}.html");

        var done = k.Work.All(false).Where(t => t.Status == Status.Done && t.Done?.LocalDateTime.Date == now.LocalDateTime.Date).ToList();
        var open = k.Work.All().Where(t => t.Actor == Actor.Owner).Take(12).ToList();
        var usage = k.Db.Query("SELECT provider, requests, units_in, units_out FROM usage WHERE day=$day ORDER BY provider", new { day }, r => (r.Str("provider"), r.Int("requests"), r.Int("units_in"), r.Int("units_out")));
        var ledger = k.Guardian.History(15);
        var intact = k.Guardian.VerifyLedger() == null;

        var md = new StringBuilder();
        md.AppendLine($"# NEURA Daily Report — {day}");
        md.AppendLine($"\nGenerated: {now:yyyy-MM-dd HH:mm}  ");
        md.AppendLine($"Ledger integrity: **{(intact ? "Verified" : "Broken")}**\n");
        md.AppendLine($"## Completed Today ({done.Count})");
        if (done.Count == 0) md.AppendLine("- None recorded yet.");
        else foreach (var t in done) md.AppendLine($"- [x] {t.Title} ({t.Estimate} min)");
        md.AppendLine($"\n## Open Tasks ({open.Count})");
        if (open.Count == 0) md.AppendLine("- All clear.");
        else foreach (var t in open) md.AppendLine($"- [ ] {t.Title}{(t.Due is { } d ? $" (due {Phrase.Day(d, now)})" : "")}");
        md.AppendLine("\n## AI Usage Today");
        if (usage.Count == 0) md.AppendLine("- No AI requests logged today.");
        else foreach (var (prov, req, ui, uo) in usage) md.AppendLine($"- **{prov}**: {req} requests ({ui} in / {uo} out tokens)");
        md.AppendLine("\n## Recent Verified Actions");
        if (ledger.Count == 0) md.AppendLine("- No actions recorded.");
        else foreach (var e in ledger) md.AppendLine($"- `{e.Phase}` **{e.Capability}** — {e.Objective} ({e.At:HH:mm})");
        File.WriteAllText(mdPath, md.ToString(), new UTF8Encoding(false));

        static string H(string s) => WebUtility.HtmlEncode(s);
        var html = new StringBuilder();
        html.AppendLine("<!doctype html><html lang='en'><head><meta charset='utf-8'><title>NEURA Report " + H(day) + "</title>");
        html.AppendLine("<style>body{background:#08080a;color:#f5eeef;font-family:Segoe UI,system-ui,sans-serif;max-width:860px;margin:2rem auto;padding:0 1.5rem;line-height:1.5}h1{color:#e11d2e;border-bottom:1px solid #2b1619;padding-bottom:.5rem}h2{color:#f59ea5;margin-top:1.8rem}.card{background:#110b0d;border:1px solid #2b1619;border-radius:10px;padding:1rem 1.25rem;margin:.6rem 0}.ok{color:#75ebba}.warn{color:#f5b85c}li{margin:.3rem 0}</style></head><body>");
        html.AppendLine($"<h1>NEURA Daily Report — {H(day)}</h1>");
        html.AppendLine($"<p>Generated {now:yyyy-MM-dd HH:mm} &middot; Ledger chain: <strong class='{(intact ? "ok" : "warn")}'>{(intact ? "Verified" : "Broken")}</strong></p>");
        html.AppendLine($"<div class='card'><h2>Completed Today ({done.Count})</h2><ul>" + (done.Count == 0 ? "<li>None recorded yet.</li>" : string.Join("", done.Select(t => $"<li>{H(t.Title)} ({t.Estimate} min)</li>"))) + "</ul></div>");
        html.AppendLine($"<div class='card'><h2>Open Tasks ({open.Count})</h2><ul>" + (open.Count == 0 ? "<li>All clear.</li>" : string.Join("", open.Select(t => $"<li>{H(t.Title)}{(t.Due is { } d ? $" — due {H(Phrase.Day(d, now))}" : "")}</li>"))) + "</ul></div>");
        html.AppendLine("<div class='card'><h2>AI Usage Today</h2><ul>" + (usage.Count == 0 ? "<li>No requests logged today.</li>" : string.Join("", usage.Select(u => $"<li><strong>{H(u.Item1)}</strong>: {u.Item2} requests ({u.Item3} in / {u.Item4} out)</li>"))) + "</ul></div>");
        html.AppendLine("<div class='card'><h2>Recent Actions</h2><ul>" + (ledger.Count == 0 ? "<li>No actions recorded.</li>" : string.Join("", ledger.Select(e => $"<li><code>{H(e.Phase)}</code> {H(e.Capability)} — {H(e.Objective)} ({e.At:HH:mm})</li>"))) + "</ul></div>");
        html.AppendLine("</body></html>");
        File.WriteAllText(htmlPath, html.ToString(), new UTF8Encoding(false));

        return (mdPath, htmlPath, $"Daily report saved: {done.Count} done, {open.Count} open. Ledger {(intact ? "verified" : "alert")}.");
    }
}

/// <summary>Fast AI provider switching by voice or command.</summary>
public static class AiSwitch
{
    public static (bool Ok, string Message) Switch(Kernel k, string raw)
    {
        var p = raw.Trim().ToLowerInvariant();
        if (p == "local")
        {
            k.Settings.Set("mind.prefer", "local", Origin.Owner);
            k.Settings.Set("mind.cloud", "false", Origin.Owner);
            return (true, "Switched to local AI only.");
        }
        var id = p switch
        {
            "chatgpt" => "openai",
            "claude" => "anthropic",
            "ollama" => "custom",
            _ => p,
        };
        var prov = Provider.Of(id);
        if (prov == null) return (false, $"Unknown AI provider “{raw}”.");
        k.Settings.Set("cloud.provider", id, Origin.Owner);
        k.Settings.Set("mind.prefer", "cloud", Origin.Owner);
        k.Settings.Set("mind.cloud", "true", Origin.Owner);
        if (p == "ollama" && string.IsNullOrWhiteSpace(k.Settings.Get("cloud.url")))
            k.Settings.Set("cloud.url", "http://localhost:11434/v1", Origin.Owner);
        var ready = k.Cloud.Ready(prov);
        return (true, ready ? $"Switched AI to {prov.Name}." : $"Switched to {prov.Name}. Add its API key and model under Settings → AI.");
    }
}

/// <summary>Public weather + top news briefing through NEURA's SSRF-safe HTTP client.</summary>
public static class WeatherBrief
{
    public static async Task<Reply> Fetch(Kernel k, string? city, string lang, CancellationToken c)
    {
        var q = string.IsNullOrWhiteSpace(city) ? "" : Uri.EscapeDataString(city.Trim());
        string weather = "Weather unavailable offline.";
        try
        {
            var json = await Web.Text($"https://wttr.in/{q}?format=j1", 512_000, c);
            using var d = JsonDocument.Parse(json);
            var cur = d.RootElement.GetProperty("current_condition")[0];
            var area = d.RootElement.TryGetProperty("nearest_area", out var na) && na.GetArrayLength() > 0 ? na[0].GetProperty("areaName")[0].GetProperty("value").GetString() : city ?? "your area";
            var temp = cur.GetProperty("temp_C").GetString();
            var feels = cur.GetProperty("FeelsLikeC").GetString();
            var desc = cur.GetProperty("weatherDesc")[0].GetProperty("value").GetString();
            var hum = cur.GetProperty("humidity").GetString();
            weather = $"{area}: {temp}°C (feels {feels}°C), {desc}, humidity {hum}%.";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException) { }

        List<AgendaItem> items = [new(weather, "Weather", null, "normal")];
        try
        {
            foreach (var n in (await Feeds.News(string.IsNullOrWhiteSpace(city) ? "India" : city, c)).Take(3))
                items.Add(new(n.Title, n.Source, n.At.LocalDateTime.ToString("HH:mm"), "normal"));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }

        return new(weather, new("notice", [new Headline("Morning Briefing", weather), new Agenda([.. items])], null, 18), lang);
    }
}

/// <summary>Proactive PC health alerts (low battery, high RAM, low disk) gated through Attention so it never spams.</summary>
public sealed class HealthMonitor(Kernel k)
{
    [StructLayout(LayoutKind.Sequential)] struct PowerStatus { public byte Ac, Flag, Pct, Saver; public int Life, Full; }
    [StructLayout(LayoutKind.Sequential)] struct MemStatus { public uint Len, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirt, AvailVirt, AvailExt; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out PowerStatus s);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemStatus m);

    DateTimeOffset _checked;
    public async Task Check()
    {
        var now = k.Clock.Now;
        if (now - _checked < TimeSpan.FromMinutes(2)) return;
        _checked = now;
        try
        {
            if (GetSystemPowerStatus(out var p) && p.Ac == 0 && p.Pct is > 0 and <= 15)
                await k.Offer("health.battery", Severity.Attention, $"Battery is at {p.Pct}%. Plug in your charger soon.", null, again: TimeSpan.FromMinutes(20));

            var m = new MemStatus { Len = (uint)Marshal.SizeOf<MemStatus>() };
            if (GlobalMemoryStatusEx(ref m) && m.Load >= 92)
                await k.Offer("health.ram", Severity.Info, $"Memory usage is high ({m.Load}%). Close unused apps if things slow down.", null, again: TimeSpan.FromMinutes(30));

            var root = Path.GetPathRoot(Path.GetFullPath(Paths.Data));
            if (root != null)
            {
                var freeGb = new DriveInfo(root).AvailableFreeSpace / 1e9;
                if (freeGb < 5)
                    await k.Offer("health.disk", Severity.Attention, $"Low disk space on {root} ({freeGb:0.0} GB free).", null, again: TimeSpan.FromHours(2));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

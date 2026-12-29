using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;
using Itachi.Core.Planning;
using Itachi.Core.Store;

namespace Itachi.Service;

public sealed record FocusStats(int TodayMinutes, int WeekMinutes, int CompletedToday, int CompletedTotal, int StreakDays);
public sealed record QuickNote(string Id, string Title, string Body, string Tag, bool Pinned, DateTimeOffset Created, DateTimeOffset Updated);
public sealed record HabitSummary(string Id, string Name, int TargetPerDay, int DoneToday, int CurrentStreak, int LongestStreak, bool CompletedToday);

/// <summary>NEURA's Deep Focus / Pomodoro timer 2.0 with pause/resume, persistent session history, and daily streaks.</summary>
public sealed class FocusTimer(Kernel k)
{
    DateTimeOffset? _end, _started; int _total, _plannedMin, _pausedLeft; bool _paused; string _label = "Focus"; readonly Lock _gate = new();

    public bool Active { get { lock (_gate) return _end != null || _paused; } }
    public bool Paused { get { lock (_gate) return _paused; } }

    public object Status()
    {
        var stats = Stats();
        lock (_gate)
        {
            var left = _paused ? _pausedLeft : _end is { } e ? Math.Max(0, (int)Math.Ceiling((e - k.Clock.Now).TotalSeconds)) : 0;
            return new { active = (_end != null && left > 0) || _paused, paused = _paused, left, total = _total, label = _label, todayMinutes = stats.TodayMinutes, streak = stats.StreakDays };
        }
    }

    public void Start(int minutes, string label = "Deep Focus")
    {
        minutes = Math.Clamp(minutes, 1, 180);
        lock (_gate)
        {
            _total = minutes * 60;
            _plannedMin = minutes;
            _started = k.Clock.Now;
            _end = _started.Value.AddMinutes(minutes);
            _paused = false;
            _pausedLeft = 0;
            _label = label;
        }
        k.Pipe.Broadcast("focus", Status());
        k.Events.Publish("focus.started", new { minutes, label }, Origin.Owner, "focus");
    }

    public bool Pause()
    {
        lock (_gate)
        {
            if (_end == null || _paused) return false;
            _pausedLeft = Math.Max(1, (int)Math.Ceiling((_end.Value - k.Clock.Now).TotalSeconds));
            _end = null;
            _paused = true;
        }
        k.Pipe.Broadcast("focus", Status());
        k.Events.Publish("focus.paused", new { left = _pausedLeft }, Origin.Owner, "focus");
        return true;
    }

    public bool Resume()
    {
        lock (_gate)
        {
            if (!_paused || _pausedLeft <= 0) return false;
            _end = k.Clock.Now.AddSeconds(_pausedLeft);
            _paused = false;
            _pausedLeft = 0;
        }
        k.Pipe.Broadcast("focus", Status());
        k.Events.Publish("focus.resumed", new { }, Origin.Owner, "focus");
        return true;
    }

    public void Stop(bool recordPartial = true)
    {
        DateTimeOffset? started = null; int planned = 0, actual = 0; string label;
        lock (_gate)
        {
            if (_end != null || _paused)
            {
                started = _started;
                planned = _plannedMin;
                var left = _paused ? _pausedLeft : _end is { } e ? Math.Max(0, (int)Math.Ceiling((e - k.Clock.Now).TotalSeconds)) : 0;
                actual = Math.Max(0, (int)Math.Round((_total - left) / 60.0));
            }
            label = _label;
            _end = null; _started = null; _total = 0; _plannedMin = 0; _paused = false; _pausedLeft = 0;
        }
        if (recordPartial && started != null && actual >= 1)
            RecordSession(label, planned, actual, false, started.Value, k.Clock.Now);
        k.Pipe.Broadcast("focus", new { active = false, paused = false, left = 0, total = 0, label, todayMinutes = Stats().TodayMinutes, streak = Stats().StreakDays });
    }

    void RecordSession(string label, int planned, int actual, bool completed, DateTimeOffset started, DateTimeOffset ended)
    {
        k.Db.Exec("INSERT INTO focus_sessions(id,label,planned_min,actual_min,completed,started,ended) VALUES($id,$label,$planned,$actual,$done,$started,$ended)",
            new { id = Ids.New("foc"), label, planned, actual, done = completed, started, ended });
        k.Events.Publish("focus.recorded", new { label, planned, actual, completed }, Origin.System, "focus");
    }

    public FocusStats Stats()
    {
        var now = k.Clock.Now.LocalDateTime.Date;
        var rows = k.Db.Query("SELECT actual_min, completed, started FROM focus_sessions ORDER BY started DESC LIMIT 500", null,
            r => (Min: (int)r.Int("actual_min"), Done: r.Bool("completed"), Day: r.Time("started").LocalDateTime.Date));
        var today = rows.Where(r => r.Day == now).ToList();
        var week = rows.Where(r => r.Day >= now.AddDays(-6)).ToList();
        var days = rows.Where(r => r.Min > 0).Select(r => r.Day).Distinct().ToHashSet();
        int streak = 0;
        var cursor = days.Contains(now) ? now : now.AddDays(-1);
        while (days.Contains(cursor)) { streak++; cursor = cursor.AddDays(-1); }
        return new(today.Sum(r => r.Min), week.Sum(r => r.Min), today.Count(r => r.Done), rows.Count(r => r.Done), streak);
    }

    public Task Tick()
    {
        bool done = false; string label; DateTimeOffset? started = null; int planned = 0;
        lock (_gate)
        {
            if (_end == null || _paused) return Task.CompletedTask;
            label = _label;
            if (k.Clock.Now >= _end.Value)
            {
                started = _started;
                planned = _plannedMin;
                _end = null; _started = null; _total = 0; _plannedMin = 0; done = true;
            }
        }
        if (done)
        {
            if (started != null) RecordSession(label, planned, planned, true, started.Value, k.Clock.Now);
            k.Pipe.Broadcast("focus", Status());
            k.Sound("done");
            var stats = Stats();
            k.Show(new("notice", [new Notice($"{label} complete. Today: {stats.TodayMinutes} min ({stats.StreakDays}-day streak). Take a short break.", "good")], null, 14));
            k.Pipe.Broadcast("shockwave", new { kind = "done" });
            if (k.Voice != null) _ = k.Voice.Say($"{label} complete. Great work.", "en");
        }
        else
        {
            k.Pipe.Broadcast("focus", Status());
        }
        return Task.CompletedTask;
    }
}

/// <summary>Persistent quick notes & scratchpad backed by SQLite FTS5.</summary>
public sealed partial class QuickNotes(Kernel k)
{
    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}]+")] private static partial Regex Sep();
    static string Norm(string s) => Sep().Replace(s.Trim().ToLowerInvariant(), " ").Trim();
    static QuickNote Map(Row r) => new(r.Str("id"), r.Str("title"), r.Str("body"), r.Str("tag"), r.Bool("pinned"), r.Time("created"), r.Time("updated"));

    public QuickNote Add(string text, string tag = "general", bool pinned = false)
    {
        var clean = text.Trim();
        if (clean.Length == 0) throw new ArgumentException("Note text cannot be empty.");
        var nl = clean.IndexOf('\n');
        string title, body;
        if (nl > 0) { title = clean[..nl].Trim(); body = clean[(nl + 1)..].Trim(); }
        else { title = clean.Length <= 64 ? clean : clean[..62].TrimEnd() + "…"; body = clean; }
        if (title.Length > 80) title = title[..78].TrimEnd() + "…";
        var now = k.Clock.Now;
        var n = new QuickNote(Ids.New("not"), title, body, string.IsNullOrWhiteSpace(tag) ? "general" : tag.Trim().ToLowerInvariant(), pinned, now, now);
        k.Db.Tx(() =>
        {
            k.Db.Exec("INSERT INTO notes(id,title,body,tag,pinned,created,updated) VALUES($Id,$Title,$Body,$Tag,$Pinned,$Created,$Updated)", n);
            k.Db.Exec("INSERT INTO notes_fts(id,title,body,tag) VALUES($Id,$Title,$Body,$Tag)", n);
        });
        k.Events.Publish("note.added", new { n.Id, n.Tag, n.Pinned }, Origin.Owner, "notes");
        return n;
    }

    public List<QuickNote> List(int limit = 20, bool pinnedOnly = false) => k.Db.Query(
        pinnedOnly
            ? "SELECT * FROM notes WHERE pinned=1 ORDER BY updated DESC LIMIT $limit"
            : "SELECT * FROM notes ORDER BY pinned DESC, updated DESC LIMIT $limit",
        new { limit = Math.Clamp(limit, 1, 100) }, Map);

    public List<QuickNote> Search(string query, int limit = 12)
    {
        var terms = Norm(query).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t.Length > 1).Take(10).Select(t => $"\"{t}\"*").ToArray();
        if (terms.Length == 0) return List(limit);
        return k.Db.Query("SELECT n.* FROM notes_fts x JOIN notes n ON n.id=x.id WHERE notes_fts MATCH $q ORDER BY n.pinned DESC, bm25(notes_fts) LIMIT $limit",
            new { q = string.Join(" OR ", terms), limit = Math.Clamp(limit, 1, 50) }, Map);
    }

    public QuickNote? Find(string query)
    {
        var q = query.Trim();
        if (int.TryParse(q, out var idx) && idx >= 1)
        {
            var all = List(100);
            return idx <= all.Count ? all[idx - 1] : null;
        }
        return k.Db.Query("SELECT * FROM notes WHERE id=$q", new { q }, Map).FirstOrDefault() ?? Search(q, 1).FirstOrDefault();
    }

    public bool SetPin(string id, bool pinned)
    {
        var n = k.Db.Exec("UPDATE notes SET pinned=$pinned, updated=$now WHERE id=$id", new { id, pinned, now = k.Clock.Now });
        return n > 0;
    }

    public QuickNote? Delete(string id)
    {
        QuickNote? existing = null;
        k.Db.Tx(() =>
        {
            existing = k.Db.Query("SELECT * FROM notes WHERE id=$id", new { id }, Map).FirstOrDefault();
            if (existing == null) return;
            k.Db.Exec("DELETE FROM notes_fts WHERE id=$id", new { id });
            k.Db.Exec("DELETE FROM notes WHERE id=$id", new { id });
        });
        return existing;
    }
}

/// <summary>Persistent daily habits with exact current and longest streak computation.</summary>
public sealed class Habits(Kernel k)
{
    static string DayKey(DateTime d) => d.ToString("yyyy-MM-dd");
    static string Norm(string s) => Regex.Replace(s.Trim().ToLowerInvariant(), @"\s+", " ");

    public HabitSummary Add(string name, int targetPerDay = 1)
    {
        var clean = name.Trim();
        if (clean.Length < 2) throw new ArgumentException("Habit name is too short.");
        var norm = Norm(clean);
        targetPerDay = Math.Clamp(targetPerDay, 1, 20);
        var existing = k.Db.Query("SELECT id, name, target_per_day FROM habits WHERE norm=$norm", new { norm }, r => (Id: r.Str("id"), Name: r.Str("name"), Target: (int)r.Int("target_per_day"))).FirstOrDefault();
        if (existing.Id != null)
        {
            k.Db.Exec("UPDATE habits SET active=1, target_per_day=$target WHERE id=$id", new { id = existing.Id, target = targetPerDay });
            return Summarize(existing.Id, existing.Name, targetPerDay);
        }
        var id = Ids.New("hab");
        k.Db.Exec("INSERT INTO habits(id,name,norm,target_per_day,active,created) VALUES($id,$clean,$norm,$target,1,$now)",
            new { id, clean, norm, target = targetPerDay, now = k.Clock.Now });
        k.Events.Publish("habit.added", new { id, name = clean }, Origin.Owner, "habits");
        return Summarize(id, clean, targetPerDay);
    }

    public HabitSummary? Find(string raw)
    {
        var byId = k.Db.Query("SELECT id, name, target_per_day FROM habits WHERE active=1 AND id=$id",
            new { id = raw.Trim() }, r => (Id: r.Str("id"), Name: r.Str("name"), Target: (int)r.Int("target_per_day"))).FirstOrDefault();
        if (byId.Id != null) return Summarize(byId.Id, byId.Name, byId.Target);
        var n = Norm(raw);
        if (n.Length == 0) return null;
        var rows = k.Db.Query("SELECT id, name, target_per_day, norm FROM habits WHERE active=1 AND (norm=$n OR norm LIKE '%'||$n||'%' OR ($n LIKE '%'||norm||'%' AND length(norm)>2)) ORDER BY norm=$n DESC, length(norm) LIMIT 2",
            new { n }, r => (Id: r.Str("id"), Name: r.Str("name"), Target: (int)r.Int("target_per_day"), Norm: r.Str("norm")));
        if (rows.Count == 0) return null;
        return Summarize(rows[0].Id, rows[0].Name, rows[0].Target);
    }

    public HabitSummary? Log(string nameOrId, DateTimeOffset? when = null)
    {
        var h = k.Db.Query("SELECT id, name, target_per_day FROM habits WHERE id=$id AND active=1", new { id = nameOrId }, r => (Id: r.Str("id"), Name: r.Str("name"), Target: (int)r.Int("target_per_day"))).FirstOrDefault();
        if (h.Id == null)
        {
            var found = Find(nameOrId);
            if (found == null) return null;
            h = (found.Id, found.Name, found.TargetPerDay);
        }
        var day = DayKey((when ?? k.Clock.Now).LocalDateTime.Date);
        k.Db.Exec("INSERT INTO habit_logs(habit,day,count,at) VALUES($id,$day,1,$now) ON CONFLICT(habit,day) DO UPDATE SET count=count+1, at=$now",
            new { id = h.Id, day, now = k.Clock.Now });
        var sum = Summarize(h.Id, h.Name, h.Target);
        k.Events.Publish("habit.logged", new { h.Id, h.Name, sum.CurrentStreak, day }, Origin.Owner, "habits");
        return sum;
    }

    public bool UndoToday(string id)
    {
        var day = DayKey(k.Clock.Now.LocalDateTime.Date);
        return k.Db.Exec("DELETE FROM habit_logs WHERE habit=$id AND day=$day", new { id, day }) > 0;
    }

    public bool Remove(string nameOrId)
    {
        var h = Find(nameOrId);
        var id = h?.Id ?? nameOrId;
        return k.Db.Exec("UPDATE habits SET active=0 WHERE id=$id", new { id }) > 0;
    }

    public List<HabitSummary> All() => k.Db.Query("SELECT id, name, target_per_day FROM habits WHERE active=1 ORDER BY created", null,
        r => Summarize(r.Str("id"), r.Str("name"), (int)r.Int("target_per_day")));

    HabitSummary Summarize(string id, string name, int target)
    {
        var today = k.Clock.Now.LocalDateTime.Date;
        var logs = k.Db.Query("SELECT day, count FROM habit_logs WHERE habit=$id ORDER BY day DESC", new { id },
            r => (Day: DateTime.ParseExact(r.Str("day"), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), Count: (int)r.Int("count")));
        var doneToday = logs.FirstOrDefault(l => l.Day == today).Count;
        var hitDays = logs.Where(l => l.Count >= target).Select(l => l.Day).Distinct().OrderByDescending(d => d).ToList();
        var hitSet = hitDays.ToHashSet();
        int current = 0;
        var cur = hitSet.Contains(today) ? today : today.AddDays(-1);
        while (hitSet.Contains(cur)) { current++; cur = cur.AddDays(-1); }

        int longest = 0, run = 0; DateTime? prev = null;
        foreach (var d in hitDays.OrderBy(d => d))
        {
            run = prev != null && (d - prev.Value).TotalDays == 1 ? run + 1 : 1;
            if (run > longest) longest = run;
            prev = d;
        }
        return new(id, name, target, doneToday, current, longest, doneToday >= target);
    }
}

/// <summary>Live FX currency conversion through NEURA's SSRF-safe HTTP client with 6-hour in-memory cache.</summary>
public static class CurrencyRates
{
    static readonly Lock Gate = new();
    static readonly Dictionary<string, (DateTimeOffset At, Dictionary<string, double> Rates)> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<Reply> Convert(Converter.CurrencyAsk ask, string lang, CancellationToken c)
    {
        Dictionary<string, double>? rates = null;
        lock (Gate)
            if (Cache.TryGetValue(ask.From, out var hit) && DateTimeOffset.UtcNow - hit.At < TimeSpan.FromHours(6))
                rates = hit.Rates;

        if (rates == null)
        {
            try
            {
                var json = await Web.Text($"https://open.er-api.com/v6/latest/{Uri.EscapeDataString(ask.From)}", 256_000, c);
                using var d = JsonDocument.Parse(json);
                if (d.RootElement.TryGetProperty("rates", out var rObj))
                {
                    rates = [];
                    foreach (var p in rObj.EnumerateObject())
                        if (p.Value.TryGetDouble(out var val)) rates[p.Name] = val;
                    lock (Gate) Cache[ask.From] = (DateTimeOffset.UtcNow, rates);
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { }
        }

        if (rates == null || !rates.TryGetValue(ask.To, out var rate))
            return new("Exchange rates are unavailable offline right now.", new("notice", [new Notice("Could not reach live exchange rates.", "warn")], null, 8), lang, Ok: false);

        var outVal = ask.Amount * rate;
        var summary = $"{Converter.Format(ask.Amount)} {ask.From} is about {Converter.Format(outVal)} {ask.To}.";
        return new(summary, new("notice", [new Headline($"{Converter.Format(outVal)} {ask.To}", $"{Converter.Format(ask.Amount)} {ask.From} · 1 {ask.From} = {Converter.Format(rate)} {ask.To}")], "Live rates: open.er-api.com", 16), lang);
    }
}

/// <summary>Instant offline PC quick-stats (battery, RAM, disk, uptime, local LAN IP).</summary>
public static class SystemQuick
{
    [StructLayout(LayoutKind.Sequential)] struct PowerStatus { public byte Ac, Flag, Pct, Saver; public int Life, Full; }
    [StructLayout(LayoutKind.Sequential)] struct MemStatus { public uint Len, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirt, AvailVirt, AvailExt; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out PowerStatus s);
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemStatus m);

    public static string Battery()
    {
        if (!OperatingSystem.IsWindows()) return "Battery info is only available on Windows.";
        try
        {
            if (!GetSystemPowerStatus(out var p) || p.Pct == 255) return "No battery detected (running on AC power).";
            return $"Battery is at {p.Pct}%{(p.Ac == 1 ? ", charging" : ", on battery")}.";
        }
        catch (DllNotFoundException) { return "Battery info unavailable."; }
    }

    public static string Ram()
    {
        if (!OperatingSystem.IsWindows()) return "Memory stats are only available on Windows.";
        try
        {
            var m = new MemStatus { Len = (uint)Marshal.SizeOf<MemStatus>() };
            if (!GlobalMemoryStatusEx(ref m)) return "Memory info unavailable.";
            var usedGb = (m.TotalPhys - m.AvailPhys) / 1e9;
            var totalGb = m.TotalPhys / 1e9;
            return $"RAM usage is {m.Load}% ({usedGb:0.0} GB of {totalGb:0.0} GB used).";
        }
        catch (DllNotFoundException) { return "Memory info unavailable."; }
    }

    public static string Disk()
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(Paths.Data)) ?? Path.GetPathRoot(Environment.CurrentDirectory)!;
            var d = new DriveInfo(root);
            var freeGb = d.AvailableFreeSpace / 1e9;
            var totalGb = d.TotalSize / 1e9;
            var pct = totalGb > 0 ? (1 - freeGb / totalGb) * 100 : 0;
            return $"Drive {d.Name} has {freeGb:0.0} GB free of {totalGb:0.0} GB ({pct:0}% used).";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "Disk info unavailable."; }
    }

    public static string Uptime()
    {
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        return up.TotalDays >= 1 ? $"System uptime is {(int)up.TotalDays}d {up.Hours}h {up.Minutes}m." : $"System uptime is {up.Hours}h {up.Minutes}m.";
    }

    public static string LocalIp()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        return $"Local IP address is {ua.Address} ({ni.Name}).";
            }
        }
        catch (NetworkInformationException) { }
        return "No active local network IPv4 address found.";
    }
}

/// <summary>Read/write Windows clipboard helper (zero extra dependencies).</summary>
public static class ClipboardText
{
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint hWnd);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] static extern nint SetClipboardData(uint format, nint hMem);
    [DllImport("kernel32.dll")] static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint hMem);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint hMem);
    const uint CfUnicodeText = 13, GmemMoveable = 0x0002;

    public static string Read()
    {
        if (!OperatingSystem.IsWindows() || !OpenClipboard(0)) return "";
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

    public static bool Write(string text)
    {
        if (!OperatingSystem.IsWindows() || !OpenClipboard(0)) return false;
        try
        {
            if (!EmptyClipboard()) return false;
            var bytes = (nuint)((text.Length + 1) * 2);
            var hMem = GlobalAlloc(GmemMoveable, bytes);
            if (hMem == 0) return false;
            var p = GlobalLock(hMem);
            if (p == 0) return false;
            try { Marshal.Copy(text.ToCharArray(), 0, p, text.Length); Marshal.WriteInt16(p, text.Length * 2, 0); }
            finally { GlobalUnlock(hMem); }
            return SetClipboardData(CfUnicodeText, hMem) != 0;
        }
        finally { CloseClipboard(); }
    }
}

/// <summary>Generates clean Markdown and dark-red HTML daily reports from real NEURA data (tasks, focus, habits, pinned notes, AI usage, ledger).</summary>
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
        var focus = k.Focus.Stats();
        var habits = k.Habits.All();
        var notes = k.Notes.List(8, pinnedOnly: true);
        var clips = k.Clipboard.List(6, pinnedOnly: true);
        var activeProfile = k.Profiles.Match();
        var watchCount = k.Watches.All().Count(w => w.Enabled);
        var usage = k.Db.Query("SELECT provider, requests, units_in, units_out FROM usage WHERE day=$day ORDER BY provider", new { day }, r => (r.Str("provider"), r.Int("requests"), r.Int("units_in"), r.Int("units_out")));
        var ledger = k.Guardian.History(15);
        var intact = k.Guardian.VerifyLedger() == null;

        var md = new StringBuilder();
        md.AppendLine($"# NEURA Daily Report — {day}");
        md.AppendLine($"\nGenerated: {now:yyyy-MM-dd HH:mm}  ");
        md.AppendLine($"Focus today: **{focus.TodayMinutes} min** ({focus.CompletedToday} sessions, {focus.StreakDays}-day streak)  ");
        if (activeProfile != null) md.AppendLine($"Active profile: **{activeProfile.Name}** ({activeProfile.Tone})  ");
        if (watchCount > 0) md.AppendLine($"Folder watches active: **{watchCount}**  ");
        md.AppendLine($"Ledger integrity: **{(intact ? "Verified" : "Broken")}**\n");
        md.AppendLine($"## Completed Today ({done.Count})");
        if (done.Count == 0) md.AppendLine("- None recorded yet.");
        else foreach (var t in done) md.AppendLine($"- [x] {t.Title} ({t.Estimate} min)");
        md.AppendLine($"\n## Open Tasks ({open.Count})");
        if (open.Count == 0) md.AppendLine("- All clear.");
        else foreach (var t in open) md.AppendLine($"- [ ] {t.Title}{(t.Due is { } d ? $" (due {Phrase.Day(d, now)})" : "")}");
        md.AppendLine($"\n## Habits ({habits.Count(h => h.CompletedToday)}/{habits.Count} done today)");
        if (habits.Count == 0) md.AppendLine("- No habits tracked yet.");
        else foreach (var h in habits) md.AppendLine($"- [{(h.CompletedToday ? "x" : " ")}] **{h.Name}** — {h.CurrentStreak}-day streak (best {h.LongestStreak})");
        if (notes.Count > 0)
        {
            md.AppendLine($"\n## Pinned Notes ({notes.Count})");
            foreach (var n in notes) md.AppendLine($"- **{n.Title}**: {n.Body.Replace('\n', ' ')}");
        }
        if (clips.Count > 0)
        {
            md.AppendLine($"\n## Pinned Clipboard ({clips.Count})");
            foreach (var c in clips) md.AppendLine($"- `{c.ContentType}` {c.Content.Replace('\n', ' ')}");
        }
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
        html.AppendLine("<style>body{background:#08080a;color:#f5eeef;font-family:Segoe UI,system-ui,sans-serif;max-width:860px;margin:2rem auto;padding:0 1.5rem;line-height:1.5}h1{color:#e11d2e;border-bottom:1px solid #2b1619;padding-bottom:.5rem}h2{color:#f59ea5;margin-top:0}.grid{display:grid;grid-template-columns:repeat(3,1fr);gap:.75rem;margin:1rem 0}.kpi{background:#110b0d;border:1px solid #2b1619;border-radius:10px;padding:.85rem 1rem}.kpi b{font-size:1.35rem;color:#e11d2e;display:block}.card{background:#110b0d;border:1px solid #2b1619;border-radius:10px;padding:1rem 1.25rem;margin:.7rem 0}.ok{color:#75ebba}.warn{color:#f5b85c}li{margin:.3rem 0}</style></head><body>");
        html.AppendLine($"<h1>NEURA Daily Report — {H(day)}</h1>");
        html.AppendLine($"<p>Generated {now:yyyy-MM-dd HH:mm} &middot; Ledger chain: <strong class='{(intact ? "ok" : "warn")}'>{(intact ? "Verified" : "Broken")}</strong></p>");
        html.AppendLine($"<div class='grid'><div class='kpi'><b>{focus.TodayMinutes} min</b>Focus today ({focus.StreakDays}d streak)</div><div class='kpi'><b>{done.Count}</b>Tasks completed</div><div class='kpi'><b>{habits.Count(h => h.CompletedToday)}/{habits.Count}</b>Habits hit today</div></div>");
        html.AppendLine($"<div class='card'><h2>Completed Today ({done.Count})</h2><ul>" + (done.Count == 0 ? "<li>None recorded yet.</li>" : string.Join("", done.Select(t => $"<li>{H(t.Title)} ({t.Estimate} min)</li>"))) + "</ul></div>");
        html.AppendLine($"<div class='card'><h2>Open Tasks ({open.Count})</h2><ul>" + (open.Count == 0 ? "<li>All clear.</li>" : string.Join("", open.Select(t => $"<li>{H(t.Title)}{(t.Due is { } d ? $" — due {H(Phrase.Day(d, now))}" : "")}</li>"))) + "</ul></div>");
        html.AppendLine($"<div class='card'><h2>Habits ({habits.Count(h => h.CompletedToday)}/{habits.Count})</h2><ul>" + (habits.Count == 0 ? "<li>No habits tracked yet.</li>" : string.Join("", habits.Select(h => $"<li>{(h.CompletedToday ? "✓" : "○")} <strong>{H(h.Name)}</strong> — {h.CurrentStreak}-day streak (best {h.LongestStreak})</li>"))) + "</ul></div>");
        if (notes.Count > 0)
            html.AppendLine($"<div class='card'><h2>Pinned Notes ({notes.Count})</h2><ul>" + string.Join("", notes.Select(n => $"<li><strong>{H(n.Title)}</strong>: {H(n.Body)}</li>")) + "</ul></div>");
        html.AppendLine("<div class='card'><h2>AI Usage Today</h2><ul>" + (usage.Count == 0 ? "<li>No requests logged today.</li>" : string.Join("", usage.Select(u => $"<li><strong>{H(u.Item1)}</strong>: {u.Item2} requests ({u.Item3} in / {u.Item4} out)</li>"))) + "</ul></div>");
        html.AppendLine("<div class='card'><h2>Recent Actions</h2><ul>" + (ledger.Count == 0 ? "<li>No actions recorded.</li>" : string.Join("", ledger.Select(e => $"<li><code>{H(e.Phase)}</code> {H(e.Capability)} — {H(e.Objective)} ({e.At:HH:mm})</li>"))) + "</ul></div>");
        html.AppendLine("</body></html>");
        File.WriteAllText(htmlPath, html.ToString(), new UTF8Encoding(false));

        return (mdPath, htmlPath, $"Daily report saved: {done.Count} done, {focus.TodayMinutes}m focused, {habits.Count(h => h.CompletedToday)}/{habits.Count} habits. Ledger {(intact ? "verified" : "alert")}.");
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
        if (!OperatingSystem.IsWindows()) return;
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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DllNotFoundException) { }
    }
}

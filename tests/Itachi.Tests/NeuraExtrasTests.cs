using Itachi.Core;
using Itachi.Core.Mind;
using Itachi.Service;

namespace Itachi.Tests;

/// <summary>Tests for NEURA 1.2.0 features: QuickNotes, Habits, FocusTimer 2.0, Converter, theme switching, routines, and DailyReport.</summary>
public class NeuraExtrasTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "neura-extras-" + Guid.NewGuid().ToString("n"));
    readonly FakeClock _clock;
    readonly Scripted _mind = new("local");
    readonly Kernel k;

    public NeuraExtrasTests()
    {
        var d = new DateTime(2026, 12, 29, 10, 0, 0);
        _clock = new(new(d, TimeZoneInfo.Local.GetUtcOffset(d)));
        k = new(_dir, _clock, _ => [_mind]);
    }

    Task<Reply> Ask(string text) => k.Assistant.Ask(text, "cli", false);

    public void Dispose()
    {
        k.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Theory]
    [InlineData("5 km to miles", "mi")]
    [InlineData("100 cm to in", "in")]
    [InlineData("10 kg to lbs", "lb")]
    [InlineData("32 F to C", "0 °C")]
    [InlineData("100 C to F", "212 °F")]
    [InlineData("2 GB to MB", "2,048 MB")]
    public void Unit_converter_computes_exact_values(string query, string expected)
    {
        var r = Converter.Unit(query);
        Assert.NotNull(r);
        Assert.Contains(expected, r!.Value);
    }

    [Fact]
    public void Unit_converter_rejects_mismatched_dimensions()
    {
        Assert.Null(Converter.Unit("5 km to kg"));
        Assert.Null(Converter.Unit("10 GB to hours"));
    }

    [Theory]
    [InlineData("100 USD to INR", 100, "USD", "INR")]
    [InlineData("50 eur in gbp", 50, "EUR", "GBP")]
    [InlineData("25 $ to ₹", 25, "USD", "INR")]
    public void Currency_parser_reads_symbols_and_codes(string query, double amount, string from, string to)
    {
        var ask = Converter.Currency(query);
        Assert.NotNull(ask);
        Assert.Equal((amount, from, to), (ask!.Amount, ask.From, ask.To));
    }

    [Fact]
    public void Currency_parser_rejects_same_currency() => Assert.Null(Converter.Currency("100 USD to USD"));

    [Fact]
    public void World_time_parses_city_and_conversion()
    {
        var a = Converter.WorldTime("what time is it in Tokyo", _clock.Now);
        Assert.NotNull(a);
        Assert.Equal("Tokyo", a!.Label);

        var b = Converter.WorldTime("5 pm PST in IST", _clock.Now);
        Assert.NotNull(b);
        Assert.NotNull(b!.SourceAt);
        Assert.Equal("IST", b.Label);
    }

    [Fact]
    public void Url_cleaner_strips_tracking_params_and_keeps_content_params()
    {
        var (clean, removed, isUrl) = Converter.CleanUrl("https://example.com/post?id=42&utm_source=x&fbclid=abc123&gclid=xyz");
        Assert.True(isUrl);
        Assert.Equal(3, removed);
        Assert.Contains("id=42", clean);
        Assert.DoesNotContain("utm_source", clean);
        Assert.DoesNotContain("fbclid", clean);
        Assert.DoesNotContain("gclid", clean);
    }

    [Theory]
    [InlineData("sk-1234567890abcdefghijklmnop", true)]
    [InlineData("AIzaSyA1234567890abcdefghij", true)]
    [InlineData("ghp_1234567890abcdefghij", true)]
    [InlineData("api_key = supersecret123", true)]
    [InlineData("Buy USB-C cables from Amazon", false)]
    public void Secret_detector_flags_sensitive_values(string input, bool expected)
    {
        Assert.Equal(expected, Converter.LooksSecret(input));
    }

    [Fact]
    public async Task Notes_support_add_fts_search_pin_delete_and_undo()
    {
        var r1 = await Ask("note: review NEURA v2 shader pipeline");
        Assert.True(r1.Ok);
        Assert.Equal("note.add", r1.Intent);

        await Ask("take a note: buy SSD enclosure");
        var list = k.Notes.List();
        Assert.Equal(2, list.Count);

        var hits = k.Notes.Search("shader");
        Assert.Single(hits);
        Assert.Contains("shader", hits[0].Body);

        // Special FTS5 characters must not throw.
        Assert.Empty(k.Notes.Search("\"broken*\" (query)"));

        var pin = await Ask("pin note shader");
        Assert.True(pin.Ok);
        Assert.Single(k.Notes.List(pinnedOnly: true));

        var del = await Ask("delete note SSD");
        Assert.True(del.Ok);
        Assert.Single(k.Notes.List());

        var undo = await Ask("undo");
        Assert.True(undo.Ok);
        Assert.Equal(2, k.Notes.List().Count);
    }

    [Fact]
    public async Task Habits_compute_current_and_longest_streaks_accurately()
    {
        var added = await Ask("add habit Meditate");
        Assert.True(added.Ok);

        var h = k.Habits.Find("meditate")!;
        // Log 3 days ago, 2 days ago (gap 1 day ago), and today
        k.Habits.Log(h.Id, _clock.Now.AddDays(-5));
        k.Habits.Log(h.Id, _clock.Now.AddDays(-4));
        k.Habits.Log(h.Id, _clock.Now.AddDays(-3));
        k.Habits.Log(h.Id, _clock.Now.AddDays(-1));

        var before = k.Habits.Find(h.Id)!;
        Assert.Equal(1, before.CurrentStreak);
        Assert.Equal(3, before.LongestStreak);
        Assert.False(before.CompletedToday);

        var done = await Ask("habit done meditate");
        Assert.True(done.Ok);
        Assert.Contains("2 days", done.Text);

        var after = k.Habits.Find(h.Id)!;
        Assert.True(after.CompletedToday);
        Assert.Equal(2, after.CurrentStreak);
        Assert.Equal(3, after.LongestStreak);

        await Ask("undo");
        Assert.False(k.Habits.Find(h.Id)!.CompletedToday);
    }

    [Fact]
    public async Task Focus_timer_supports_pause_resume_completion_and_stats()
    {
        var start = await Ask("start a 25 minute focus session");
        Assert.True(start.Ok);
        Assert.True(k.Focus.Active);

        _clock.Now += TimeSpan.FromMinutes(10);
        var pause = await Ask("pause focus");
        Assert.True(pause.Ok);
        Assert.True(k.Focus.Paused);

        // Advancing time while paused must not complete the timer.
        _clock.Now += TimeSpan.FromMinutes(30);
        await k.Focus.Tick();
        Assert.True(k.Focus.Active);

        var resume = await Ask("resume focus");
        Assert.True(resume.Ok);
        Assert.False(k.Focus.Paused);

        _clock.Now += TimeSpan.FromMinutes(16);
        await k.Focus.Tick();
        Assert.False(k.Focus.Active);

        var stats = k.Focus.Stats();
        Assert.Equal(25, stats.TodayMinutes);
        Assert.Equal(1, stats.CompletedToday);
        Assert.Equal(1, stats.StreakDays);

        var report = await Ask("focus stats");
        Assert.Contains("25 min", report.Text);
    }

    [Theory]
    [InlineData("switch theme to emerald", "emerald")]
    [InlineData("cobalt theme", "cobalt")]
    [InlineData("theme violet karo", "violet")]
    [InlineData("switch theme to purple", "violet")]
    public async Task Theme_switcher_persists_valid_themes(string cmd, string expected)
    {
        var r = await Ask(cmd);
        Assert.True(r.Ok);
        Assert.Equal("theme.set", r.Intent);
        Assert.Equal(expected, k.Settings.Get("theme"));
    }

    [Fact]
    public async Task Daily_report_includes_focus_habits_and_pinned_notes()
    {
        k.Focus.Start(15, "Sprint");
        _clock.Now += TimeSpan.FromMinutes(16);
        await k.Focus.Tick();
        k.Habits.Add("Reading");
        k.Habits.Log("Reading");
        k.Notes.Add("Ship NEURA 1.2.0", "release", pinned: true);

        var (mdPath, htmlPath, summary) = DailyReport.Generate(k);
        var md = File.ReadAllText(mdPath);
        var html = File.ReadAllText(htmlPath);

        Assert.Contains("15 min", md);
        Assert.Contains("Reading", md);
        Assert.Contains("Ship NEURA 1.2.0", md);
        Assert.Contains("Focus today", html);
        Assert.Contains("15m focused", summary);
    }

    [Theory]
    [InlineData("note that my favorite color is crimson", "remember")]
    [InlineData("note: check build logs", "note.add")]
    [InlineData("show my notes", "note.list")]
    [InlineData("search notes for build", "note.search")]
    [InlineData("likho kal demo hai", "note.add")]
    [InlineData("my streaks", "habit.list")]
    [InlineData("pause focus", "focus.pause")]
    [InlineData("resume focus", "focus.resume")]
    [InlineData("focus stats", "focus.stats")]
    [InlineData("battery", "sys.quick")]
    [InlineData("uptime", "sys.quick")]
    [InlineData("clean clipboard", "clipboard.clean")]
    [InlineData("save clipboard", "clipboard.save")]
    [InlineData("100 USD to INR", "currency.convert")]
    [InlineData("5 km to miles", "unit.convert")]
    [InlineData("what time is it in London", "world.time")]
    [InlineData("morning mode", "routine")]
    [InlineData("evening mode", "routine")]
    public void New_intents_route_without_collisions(string input, string expected)
    {
        var intent = Router.Read(input);
        Assert.NotNull(intent);
        Assert.Equal(expected, intent!.Name);
    }
}

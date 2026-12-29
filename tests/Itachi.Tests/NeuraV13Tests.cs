using Itachi.Core;
using Itachi.Core.Mind;
using Itachi.Service;

namespace Itachi.Tests;

/// <summary>Tests for NEURA 1.3.0 features: Secret/PII Redactor, ClipboardHistory (FTS5), ProfileManager, FolderWatcherService, live motion toggle, and intents.</summary>
public class NeuraV13Tests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "neura-v13-" + Guid.NewGuid().ToString("n"));
    readonly FakeClock _clock;
    readonly Scripted _mind = new("local");
    readonly Kernel k;

    public NeuraV13Tests()
    {
        var d = new DateTime(2026, 12, 29, 12, 0, 0);
        _clock = new(new(d, TimeZoneInfo.Local.GetUtcOffset(d)));
        k = new(_dir, _clock, _ => [_mind]);
    }

    Task<Reply> Ask(string text) => k.Assistant.Ask(text, "cli", false);

    public void Dispose()
    {
        k.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void Redactor_masks_secrets_and_pii_and_restores_locally()
    {
        const string raw = "Send to boss@example.com with api_key=supersecret99 and token ghp_1234567890abcdefghijklmnop";
        var res = Redactor.Redact(raw);

        Assert.True(res.HasRedactions);
        Assert.DoesNotContain("boss@example.com", res.Text);
        Assert.DoesNotContain("supersecret99", res.Text);
        Assert.DoesNotContain("ghp_1234567890abcdefghijklmnop", res.Text);
        Assert.Equal(raw, res.Restore(res.Text));
        Assert.Contains("Redacted", res.Summary());
    }

    [Fact]
    public void Redactor_skip_pii_mode_preserves_emails_while_masking_keys()
    {
        const string raw = "owner@example.com AIzaSyA123456789012345678901234567890";
        var res = Redactor.Redact(raw, includePii: false);
        Assert.Contains("owner@example.com", res.Text);
        Assert.DoesNotContain("AIzaSyA", res.Text);
    }

    [Fact]
    public void Clipboard_history_dedupes_skips_secrets_searches_fts_and_transforms()
    {
        // Secrets must never be stored.
        Assert.Null(k.Clipboard.Save("sk-1234567890abcdefghijklmnop", "Terminal"));

        var j1 = k.Clipboard.Save("{\"name\":\"neura\",\"v\":1.3}", "VS Code");
        var j2 = k.Clipboard.Save("{\"name\":\"neura\",\"v\":1.3}", "VS Code");
        Assert.NotNull(j1);
        Assert.NotNull(j2);
        Assert.Equal(j1!.Id, j2!.Id);
        Assert.Equal("json", j1.ContentType);

        k.Clipboard.Save("TODO: ship spatial shimmer animation", "Notes");
        var hits = k.Clipboard.Search("shimmer");
        Assert.Single(hits);
        Assert.Empty(k.Clipboard.Search("\"broken*\" (fts)"));

        Assert.True(k.Clipboard.SetPin(j1.Id, true));
        Assert.Single(k.Clipboard.List(pinnedOnly: true));
        Assert.Equal(1, k.Clipboard.ClearUnpinned());
        Assert.Single(k.Clipboard.List());

        var (okJson, pretty, _) = ClipboardHistory.Transform(j1.Content, "prettify_json");
        Assert.True(okJson);
        Assert.Contains("\n  \"name\": \"neura\"", pretty);

        var (okUrls, urls, _) = ClipboardHistory.Transform("Visit https://github.com/pavankumar93915/NEURA-Desktop now", "extract_urls");
        Assert.True(okUrls);
        Assert.Contains("https://github.com/pavankumar93915/NEURA-Desktop", urls);

        var (okAct, actions, _) = ClipboardHistory.Transform("TODO: write docs\nrandom line", "extract_actions");
        Assert.True(okAct);
        Assert.Contains("- [ ] TODO: write docs", actions);
    }

    [Fact]
    public async Task Profile_manager_seeds_defaults_matches_window_and_supports_override()
    {
        var all = k.Profiles.All();
        Assert.Equal(4, all.Count);

        var coding = k.Profiles.Match("Visual Studio Code - Program.cs");
        Assert.NotNull(coding);
        Assert.Equal("Coding Assistant", coding!.Name);

        var switched = await Ask("switch profile to writing");
        Assert.True(switched.Ok);
        Assert.Equal("Writing & Comms", k.Profiles.Match("Visual Studio Code")?.Name);

        var auto = await Ask("auto profile");
        Assert.True(auto.Ok);
        Assert.Equal("Coding Assistant", k.Profiles.Match("Visual Studio Code")?.Name);
    }

    [Fact]
    public void Folder_watcher_detects_added_and_modified_files()
    {
        var watchDir = Path.Combine(_dir, "watch");
        Directory.CreateDirectory(watchDir);

        var w = k.Watches.Add("Inbox", watchDir, "*.md");
        Assert.Single(k.Watches.All());
        Assert.Empty(k.Watches.Poll());

        File.WriteAllText(Path.Combine(watchDir, "release.md"), "# NEURA 1.3.0");
        var hits = k.Watches.Poll();
        Assert.Single(hits);
        Assert.Single(hits[0].ChangedFiles);
        Assert.EndsWith("release.md", hits[0].ChangedFiles[0]);

        Assert.True(k.Watches.Toggle(w.Id, false));
        File.WriteAllText(Path.Combine(watchDir, "second.md"), "ignored while paused");
        Assert.Empty(k.Watches.Poll());
        Assert.True(k.Watches.Remove(w.Id));
        Assert.Empty(k.Watches.All());
    }

    [Fact]
    public async Task Motion_toggle_and_redact_intents_work_end_to_end()
    {
        var off = await Ask("reduced motion on");
        Assert.True(off.Ok);
        Assert.True(k.Settings.Flag("motion.reduced"));

        var on = await Ask("full motion");
        Assert.True(on.Ok);
        Assert.False(k.Settings.Flag("motion.reduced"));

        var red = await Ask("redact contact dev@example.com with sk-1234567890abcdefghijklmnop");
        Assert.True(red.Ok);
        Assert.Equal("redact.text", red.Intent);
        Assert.Contains("Redacted", red.Text);
    }

    [Theory]
    [InlineData("clipboard history", "clipboard.history")]
    [InlineData("search clipboard for json", "clipboard.history")]
    [InlineData("prettify clipboard json", "clipboard.transform")]
    [InlineData("extract urls from clipboard", "clipboard.transform")]
    [InlineData("redact clipboard", "clipboard.transform")]
    [InlineData("redact my key sk-1234567890abcdef", "redact.text")]
    [InlineData("switch profile to coding", "app.profile.set")]
    [InlineData("auto profile", "app.profile.set")]
    [InlineData("show profiles", "app.profile.list")]
    [InlineData("show watches", "watch.list")]
    [InlineData("watch folder C:\\Inbox", "watch.add")]
    [InlineData("reduced motion on", "motion.set")]
    [InlineData("full motion", "motion.set")]
    public void V13_intents_route_without_collisions(string input, string expected)
    {
        var intent = Router.Read(input);
        Assert.NotNull(intent);
        Assert.Equal(expected, intent!.Name);
    }

    [Fact]
    public void Daily_report_includes_pinned_clipboard_and_profile()
    {
        k.Profiles.SetOverride("Coding Assistant");
        var clip = k.Clipboard.Save("https://github.com/pavankumar93915/NEURA-Desktop", "Browser")!;
        k.Clipboard.SetPin(clip.Id, true);

        var (mdPath, _, _) = DailyReport.Generate(k);
        var md = File.ReadAllText(mdPath);
        Assert.Contains("Coding Assistant", md);
        Assert.Contains("Pinned Clipboard", md);
        Assert.Contains("NEURA-Desktop", md);
    }
}

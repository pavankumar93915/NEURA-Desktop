using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Itachi.Core;
using Itachi.Core.Mind;
using Itachi.Core.Store;

namespace Itachi.Service;

public sealed record ClipboardEntry(string Id, string Content, string ContentType, string SourceApp, bool Pinned, DateTimeOffset Created);
public sealed record AppProfile(string Id, string Name, string AppPattern, string Prompt, string Tone, string Mode, bool Enabled);
public sealed record FolderWatch(string Id, string Name, string Folder, string Pattern, string Action, string Target, bool Enabled, DateTimeOffset LastScan);
public sealed record WatchHit(FolderWatch Watch, IReadOnlyList<string> ChangedFiles);

/// <summary>Persistent SQLite FTS5 smart clipboard history with secret skipping, pinning, dedupe, and instant transforms.</summary>
public sealed partial class ClipboardHistory(Kernel k)
{
    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}]+")] private static partial Regex Sep();
    [GeneratedRegex(@"https?://[^\s<>""')\]]+")] private static partial Regex UrlRx();
    [GeneratedRegex(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b")] private static partial Regex EmailRx();
    [GeneratedRegex(@"^(?:def |class |import |from |using |namespace |public |private |function |const |let |var )", RegexOptions.Multiline)] private static partial Regex CodeRx();
    [GeneratedRegex(@"^\s*[-*#]\s+", RegexOptions.Multiline)] private static partial Regex MdRx();
    [GeneratedRegex(@"(?i)^(todo|action|fixme|next|follow up|due|remind|remember|\[\s*\])")] private static partial Regex ActionHeadRx();
    [GeneratedRegex(@"(?i)\b(need to|must|should|by (monday|tuesday|wednesday|thursday|friday|tomorrow))\b")] private static partial Regex ActionBodyRx();

    static string HashOf(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    static ClipboardEntry Map(Row r) => new(r.Str("id"), r.Str("content"), r.Str("content_type"), r.Str("source_app"), r.Bool("pinned"), r.Time("created"));

    public static string DetectType(string text)
    {
        var s = text.Trim();
        if (s.Length == 0) return "text";
        if ((s.StartsWith('{') && s.EndsWith('}')) || (s.StartsWith('[') && s.EndsWith(']')))
        {
            try { using var _ = JsonDocument.Parse(s); return "json"; }
            catch (JsonException) { }
        }
        if (Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && !s.Any(char.IsWhiteSpace))
            return "url";
        if (CodeRx().IsMatch(s)) return "code";
        if (MdRx().IsMatch(s)) return "markdown";
        return "text";
    }

    /// <summary>Saves a clipboard entry unless empty or detected as a secret/API key/card number.</summary>
    public ClipboardEntry? Save(string raw, string sourceApp = "", int maxItems = 200)
    {
        var text = raw.Trim();
        if (text.Length == 0 || Redactor.HasSecret(text)) return null;
        if (text.Length > 8000) text = text[..8000];
        var hash = HashOf(text);
        var ctype = DetectType(text);
        var now = k.Clock.Now;
        var src = sourceApp.Trim();
        ClipboardEntry? saved = null;

        k.Db.Tx(() =>
        {
            var existing = k.Db.Query("SELECT id FROM clipboard_history WHERE content_hash=$hash", new { hash }, r => r.Str("id")).FirstOrDefault();
            if (existing != null)
            {
                k.Db.Exec("UPDATE clipboard_history SET created=$now, source_app=CASE WHEN $src<>'' THEN $src ELSE source_app END WHERE id=$existing", new { existing, now, src });
                saved = k.Db.Query("SELECT * FROM clipboard_history WHERE id=$existing", new { existing }, Map).FirstOrDefault();
                return;
            }
            var id = Ids.New("clp");
            k.Db.Exec("INSERT INTO clipboard_history(id,content,content_type,content_hash,source_app,pinned,created) VALUES($id,$text,$ctype,$hash,$src,0,$now)",
                new { id, text, ctype, hash, src, now });
            k.Db.Exec("INSERT INTO clipboard_fts(id,content,source_app,content_type) VALUES($id,$text,$src,$ctype)",
                new { id, text, src, ctype });
            var stale = k.Db.Query(
                "SELECT id FROM clipboard_history WHERE pinned=0 AND id NOT IN (SELECT id FROM clipboard_history ORDER BY pinned DESC, created DESC LIMIT $max)",
                new { max = Math.Clamp(maxItems, 20, 1000) }, r => r.Str("id"));
            foreach (var old in stale)
            {
                k.Db.Exec("DELETE FROM clipboard_fts WHERE id=$old", new { old });
                k.Db.Exec("DELETE FROM clipboard_history WHERE id=$old", new { old });
            }
            saved = new(id, text, ctype, src, false, now);
        });

        if (saved != null) k.Events.Publish("clipboard.saved", new { saved.Id, saved.ContentType }, Origin.Owner, "clipboard");
        return saved;
    }

    public List<ClipboardEntry> List(int limit = 20, bool pinnedOnly = false, string? contentType = null)
    {
        var lim = Math.Clamp(limit, 1, 200);
        if (pinnedOnly)
            return k.Db.Query("SELECT * FROM clipboard_history WHERE pinned=1 ORDER BY created DESC LIMIT $lim", new { lim }, Map);
        if (!string.IsNullOrWhiteSpace(contentType))
            return k.Db.Query("SELECT * FROM clipboard_history WHERE content_type=$ct ORDER BY pinned DESC, created DESC LIMIT $lim", new { ct = contentType.Trim().ToLowerInvariant(), lim }, Map);
        return k.Db.Query("SELECT * FROM clipboard_history ORDER BY pinned DESC, created DESC LIMIT $lim", new { lim }, Map);
    }

    public List<ClipboardEntry> Search(string query, int limit = 15)
    {
        var terms = Sep().Replace(query.Trim().ToLowerInvariant(), " ").Trim()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length > 1).Take(10).Select(t => $"\"{t}\"*").ToArray();
        if (terms.Length == 0) return List(limit);
        return k.Db.Query(
            "SELECT c.* FROM clipboard_fts x JOIN clipboard_history c ON c.id=x.id WHERE clipboard_fts MATCH $q ORDER BY c.pinned DESC, bm25(clipboard_fts) LIMIT $lim",
            new { q = string.Join(" OR ", terms), lim = Math.Clamp(limit, 1, 100) }, Map);
    }

    public bool SetPin(string id, bool pinned) =>
        k.Db.Exec("UPDATE clipboard_history SET pinned=$pinned WHERE id=$id", new { id, pinned }) > 0;

    public bool Delete(string id)
    {
        int n = 0;
        k.Db.Tx(() =>
        {
            k.Db.Exec("DELETE FROM clipboard_fts WHERE id=$id", new { id });
            n = k.Db.Exec("DELETE FROM clipboard_history WHERE id=$id", new { id });
        });
        return n > 0;
    }

    public int ClearUnpinned()
    {
        int n = 0;
        k.Db.Tx(() =>
        {
            k.Db.Exec("DELETE FROM clipboard_fts WHERE id IN (SELECT id FROM clipboard_history WHERE pinned=0)");
            n = k.Db.Exec("DELETE FROM clipboard_history WHERE pinned=0");
        });
        return n;
    }

    /// <summary>Runs an instant local transform on clipboard text with no network or AI token cost.</summary>
    public static (bool Ok, string Output, string Label) Transform(string text, string operation)
    {
        var op = operation.Trim().ToLowerInvariant().Replace(' ', '_');
        try
        {
            return op switch
            {
                "prettify" or "prettify_json" or "format_json" or "pretty_json" =>
                    (true, JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(text), new JsonSerializerOptions { WriteIndented = true }), "Prettified JSON"),
                "minify" or "minify_json" =>
                    (true, JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(text)), "Minified JSON"),
                "redact" or "mask" or "redact_secrets" =>
                    Redactor.Redact(text) is var r ? (true, r.Text, r.Summary()) : (true, text, "Clean"),
                "clean_url" or "clean" =>
                    Converter.CleanUrl(text) is var (clean, removed, isUrl)
                        ? (isUrl, clean, isUrl ? $"Removed {removed} tracking param{(removed == 1 ? "" : "s")}" : "Not a URL")
                        : (false, text, "Not a URL"),
                "urls" or "extract_urls" =>
                    (true, string.Join("\n", UrlRx().Matches(text).Select(m => m.Value).Distinct(StringComparer.Ordinal)) is { Length: > 0 } urls ? urls : "No URLs found.", "Extracted URLs"),
                "emails" or "extract_emails" =>
                    (true, string.Join("\n", EmailRx().Matches(text).Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase)) is { Length: > 0 } emails ? emails : "No emails found.", "Extracted Emails"),
                "actions" or "extract_actions" or "todo" =>
                    ExtractActions(text),
                "bullets" or "to_bullets" =>
                    (true, string.Join("\n", text.Split('\n').Select(l => l.Trim(' ', '-', '*', '\t', '\r')).Where(l => l.Length > 0).Select(l => "- " + l)), "Converted to bullets"),
                "clean_markdown" or "markdown" =>
                    (true, Regex.Replace(Regex.Replace(text.Replace("\r\n", "\n"), @"[ \t]+\n", "\n"), @"\n{3,}", "\n\n").Trim(), "Cleaned Markdown"),
                _ => (false, $"Unknown transform “{operation}”. Try: prettify_json, minify_json, redact, clean_url, extract_urls, extract_emails, extract_actions, bullets, clean_markdown.", "Error"),
            };
        }
        catch (JsonException)
        {
            return (false, "That clipboard text isn't valid JSON.", "Invalid JSON");
        }
    }

    static (bool Ok, string Output, string Label) ExtractActions(string text)
    {
        var items = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            var clean = line.Trim(' ', '-', '*', '\t', '\r');
            if (clean.Length == 0) continue;
            if (ActionHeadRx().IsMatch(clean) || ActionBodyRx().IsMatch(clean))
                items.Add("- [ ] " + clean);
        }
        return (true, items.Count > 0 ? string.Join("\n", items) : "No action items detected.", $"Extracted {items.Count} action item{(items.Count == 1 ? "" : "s")}");
    }
}

/// <summary>Per-app assistant profiles that adapt tone, prompt focus, and preferred mode to the active window.</summary>
public sealed class ProfileManager(Kernel k)
{
    static readonly (string Id, string Name, string Pattern, string Prompt, string Tone, string Mode)[] Defaults =
    [
        ("prof_coding", "Coding Assistant", @"code|vscode|visual studio|rider|pycharm|cursor|jetbrains|neovim",
            "Prioritize concise, production-ready code, highlight edge cases, and suggest concrete tests.", "technical", "deep"),
        ("prof_research", "Research & Web", @"chrome|edge|firefox|brave|arc|safari",
            "Synthesize key takeaways clearly with crisp bullet points and explicit source grounding.", "balanced", "smart"),
        ("prof_terminal", "Terminal Guardian", @"powershell|cmd\.exe|terminal|bash|wsl|wt\.exe|alacritty",
            "Double-check every shell command for safety and prefer read-only inspection before changing anything.", "cautious", "smart"),
        ("prof_writing", "Writing & Comms", @"outlook|gmail|slack|teams|notion|word|notepad|docs",
            "Write natural, clear, concise prose matching the owner's voice with zero filler.", "friendly", "fast"),
    ];

    static AppProfile Map(Row r) => new(r.Str("id"), r.Str("name"), r.Str("app_pattern"), r.Str("prompt"), r.Str("tone"), r.Str("mode"), r.Bool("enabled"));

    public void EnsureDefaults()
    {
        if (Convert.ToInt32(k.Db.Scalar("SELECT COUNT(*) FROM app_profiles")) > 0) return;
        foreach (var (id, name, pattern, prompt, tone, mode) in Defaults)
            k.Db.Exec("INSERT OR IGNORE INTO app_profiles(id,name,app_pattern,prompt,tone,mode,enabled) VALUES($id,$name,$pattern,$prompt,$tone,$mode,1)",
                new { id, name, pattern, prompt, tone, mode });
    }

    public List<AppProfile> All()
    {
        EnsureDefaults();
        return k.Db.Query("SELECT * FROM app_profiles ORDER BY id", null, Map);
    }

    public void SetOverride(string? nameOrAuto)
    {
        var v = string.IsNullOrWhiteSpace(nameOrAuto) || nameOrAuto.Equals("auto", StringComparison.OrdinalIgnoreCase) ? "" : nameOrAuto.Trim();
        k.Settings.Set("profile.override", v, Origin.Owner);
        k.Events.Publish("profile.changed", new { profile = v.Length == 0 ? "auto" : v }, Origin.Owner, "profiles");
    }

    public AppProfile? Match(string? windowTitle = null)
    {
        var profiles = All().Where(p => p.Enabled).ToList();
        if (profiles.Count == 0) return null;

        var forced = k.Settings.Get("profile.override", "");
        if (!string.IsNullOrWhiteSpace(forced))
        {
            var hit = profiles.FirstOrDefault(p => p.Name.Contains(forced, StringComparison.OrdinalIgnoreCase) || p.Id.Equals(forced, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
        }

        var title = windowTitle;
        if (string.IsNullOrWhiteSpace(title) && OperatingSystem.IsWindows())
            try { title = Itachi.Hands.Desk.Working()?.Title; } catch { }
        if (string.IsNullOrWhiteSpace(title))
            title = k.Presence?.Activity.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(title)) return null;

        foreach (var p in profiles)
        {
            try { if (Regex.IsMatch(title, p.AppPattern, RegexOptions.IgnoreCase)) return p; }
            catch (ArgumentException) { if (title.Contains(p.AppPattern, StringComparison.OrdinalIgnoreCase)) return p; }
        }
        return null;
    }

    public string BuildContext(string? windowTitle = null)
    {
        var p = Match(windowTitle);
        if (p == null) return "";
        return $"Active app profile: {p.Name} (tone: {p.Tone}, mode: {p.Mode}). Focus: {p.Prompt}";
    }
}

/// <summary>Persistent folder watchers that detect newly added or modified files safely without blocking the UI.</summary>
public sealed class FolderWatcherService(Kernel k)
{
    readonly Lock _gate = new();
    readonly Dictionary<string, Dictionary<string, long>> _snapshots = new(StringComparer.Ordinal);

    static FolderWatch Map(Row r) => new(r.Str("id"), r.Str("name"), r.Str("folder"), r.Str("pattern"), r.Str("action"), r.Str("target"), r.Bool("enabled"), r.Time("last_scan"));

    public FolderWatch Add(string name, string folder, string pattern = "*", string action = "notify", string target = "")
    {
        var cleanName = name.Trim();
        var fullFolder = Path.GetFullPath(folder.Trim());
        if (cleanName.Length == 0) throw new ArgumentException("Watch name is required.");
        if (!Directory.Exists(fullFolder)) throw new DirectoryNotFoundException($"Folder not found: {fullFolder}");
        var pat = string.IsNullOrWhiteSpace(pattern) ? "*" : pattern.Trim();
        var id = Ids.New("wat");
        var now = k.Clock.Now;

        k.Db.Exec(
            "INSERT INTO folder_watches(id,name,folder,pattern,action,target,enabled,last_scan) VALUES($id,$cleanName,$fullFolder,$pat,$action,$target,1,$now) " +
            "ON CONFLICT(name) DO UPDATE SET folder=excluded.folder, pattern=excluded.pattern, action=excluded.action, target=excluded.target, enabled=1",
            new { id, cleanName, fullFolder, pat, action = action.Trim().ToLowerInvariant(), target = target.Trim(), now });

        var row = k.Db.Query("SELECT * FROM folder_watches WHERE name=$cleanName", new { cleanName }, Map).First();
        lock (_gate) _snapshots[row.Id] = Scan(row.Folder, row.Pattern);
        k.Events.Publish("watch.added", new { row.Id, row.Name, row.Folder }, Origin.Owner, "watches");
        return row;
    }

    public List<FolderWatch> All() => k.Db.Query("SELECT * FROM folder_watches ORDER BY name", null, Map);

    public bool Toggle(string nameOrId, bool enabled)
    {
        var n = k.Db.Exec("UPDATE folder_watches SET enabled=$enabled WHERE id=$q OR lower(name)=lower($q)", new { q = nameOrId.Trim(), enabled });
        return n > 0;
    }

    public bool Remove(string nameOrId)
    {
        var w = k.Db.Query("SELECT id FROM folder_watches WHERE id=$q OR lower(name)=lower($q)", new { q = nameOrId.Trim() }, r => r.Str("id")).FirstOrDefault();
        if (w == null) return false;
        lock (_gate) _snapshots.Remove(w);
        return k.Db.Exec("DELETE FROM folder_watches WHERE id=$w", new { w }) > 0;
    }

    static Dictionary<string, long> Scan(string folder, string pattern)
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(folder)) return map;
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, pattern, SearchOption.TopDirectoryOnly))
                try { map[file] = File.GetLastWriteTimeUtc(file).Ticks; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return map;
    }

    /// <summary>Polls all enabled folder watches and returns any files added or modified since the last scan.</summary>
    public List<WatchHit> Poll()
    {
        var hits = new List<WatchHit>();
        var now = k.Clock.Now;
        foreach (var w in All().Where(x => x.Enabled))
        {
            var current = Scan(w.Folder, w.Pattern);
            List<string> changed;
            lock (_gate)
            {
                if (!_snapshots.TryGetValue(w.Id, out var prev))
                {
                    _snapshots[w.Id] = current;
                    continue;
                }
                changed = [.. current.Where(kv => !prev.TryGetValue(kv.Key, out var old) || kv.Value > old).Select(kv => kv.Key).OrderBy(p => p, StringComparer.OrdinalIgnoreCase)];
                _snapshots[w.Id] = current;
            }
            if (changed.Count == 0) continue;
            k.Db.Exec("UPDATE folder_watches SET last_scan=$now WHERE id=$id", new { now, id = w.Id });
            k.Events.Publish("watch.triggered", new { w.Id, w.Name, count = changed.Count, files = changed.Take(5).Select(Path.GetFileName).ToArray() }, Origin.System, "watches");
            hits.Add(new(w, changed));
        }
        return hits;
    }
}

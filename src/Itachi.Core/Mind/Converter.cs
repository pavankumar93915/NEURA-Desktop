using System.Globalization;
using System.Text.RegularExpressions;

namespace Itachi.Core.Mind;

/// <summary>Deterministic offline unit and timezone converter, plus URL cleaner and currency request parser.</summary>
public static partial class Converter
{
    public sealed record UnitResult(string Summary, string Value, string Detail);
    public sealed record CurrencyAsk(double Amount, string From, string To);
    public sealed record TimeAsk(string Place, string Label, TimeZoneInfo Zone, DateTimeOffset? SourceAt, string? SourceLabel);

    static readonly Dictionary<string, (string Kind, double Factor, string Label)> Units = new(StringComparer.OrdinalIgnoreCase)
    {
        // length -> metres
        ["mm"] = ("length", 0.001, "mm"), ["millimeter"] = ("length", 0.001, "mm"), ["millimeters"] = ("length", 0.001, "mm"),
        ["cm"] = ("length", 0.01, "cm"), ["centimeter"] = ("length", 0.01, "cm"), ["centimeters"] = ("length", 0.01, "cm"),
        ["m"] = ("length", 1, "m"), ["meter"] = ("length", 1, "m"), ["meters"] = ("length", 1, "m"), ["metre"] = ("length", 1, "m"), ["metres"] = ("length", 1, "m"),
        ["km"] = ("length", 1000, "km"), ["kilometer"] = ("length", 1000, "km"), ["kilometers"] = ("length", 1000, "km"), ["kilometre"] = ("length", 1000, "km"), ["kilometres"] = ("length", 1000, "km"),
        ["in"] = ("length", 0.0254, "in"), ["inch"] = ("length", 0.0254, "in"), ["inches"] = ("length", 0.0254, "in"),
        ["ft"] = ("length", 0.3048, "ft"), ["foot"] = ("length", 0.3048, "ft"), ["feet"] = ("length", 0.3048, "ft"),
        ["yd"] = ("length", 0.9144, "yd"), ["yard"] = ("length", 0.9144, "yd"), ["yards"] = ("length", 0.9144, "yd"),
        ["mi"] = ("length", 1609.344, "mi"), ["mile"] = ("length", 1609.344, "mi"), ["miles"] = ("length", 1609.344, "mi"),

        // weight -> grams
        ["mg"] = ("weight", 0.001, "mg"), ["g"] = ("weight", 1, "g"), ["gram"] = ("weight", 1, "g"), ["grams"] = ("weight", 1, "g"),
        ["kg"] = ("weight", 1000, "kg"), ["kilo"] = ("weight", 1000, "kg"), ["kilos"] = ("weight", 1000, "kg"), ["kilogram"] = ("weight", 1000, "kg"), ["kilograms"] = ("weight", 1000, "kg"),
        ["oz"] = ("weight", 28.349523125, "oz"), ["ounce"] = ("weight", 28.349523125, "oz"), ["ounces"] = ("weight", 28.349523125, "oz"),
        ["lb"] = ("weight", 453.59237, "lb"), ["lbs"] = ("weight", 453.59237, "lb"), ["pound"] = ("weight", 453.59237, "lb"), ["pounds"] = ("weight", 453.59237, "lb"),

        // volume -> litres
        ["ml"] = ("volume", 0.001, "mL"), ["l"] = ("volume", 1, "L"), ["liter"] = ("volume", 1, "L"), ["liters"] = ("volume", 1, "L"), ["litre"] = ("volume", 1, "L"), ["litres"] = ("volume", 1, "L"),
        ["gal"] = ("volume", 3.785411784, "gal"), ["gallon"] = ("volume", 3.785411784, "gal"), ["gallons"] = ("volume", 3.785411784, "gal"),
        ["cup"] = ("volume", 0.2365882365, "cups"), ["cups"] = ("volume", 0.2365882365, "cups"),

        // data (binary-decimal consistent 1024 for computing) -> MB
        ["kb"] = ("data", 1.0 / 1024, "KB"), ["mb"] = ("data", 1, "MB"), ["gb"] = ("data", 1024, "GB"), ["tb"] = ("data", 1024 * 1024, "TB"),

        // speed -> m/s
        ["ms"] = ("speed", 1, "m/s"), ["m/s"] = ("speed", 1, "m/s"),
        ["kmh"] = ("speed", 1000.0 / 3600, "km/h"), ["km/h"] = ("speed", 1000.0 / 3600, "km/h"), ["kph"] = ("speed", 1000.0 / 3600, "km/h"),
        ["mph"] = ("speed", 1609.344 / 3600, "mph"),

        // time -> seconds
        ["sec"] = ("time", 1, "s"), ["secs"] = ("time", 1, "s"), ["second"] = ("time", 1, "s"), ["seconds"] = ("time", 1, "s"),
        ["min"] = ("time", 60, "min"), ["mins"] = ("time", 60, "min"), ["minute"] = ("time", 60, "min"), ["minutes"] = ("time", 60, "min"),
        ["hr"] = ("time", 3600, "hr"), ["hrs"] = ("time", 3600, "hr"), ["hour"] = ("time", 3600, "hr"), ["hours"] = ("time", 3600, "hr"),
        ["day"] = ("time", 86400, "days"), ["days"] = ("time", 86400, "days"),
    };

    static readonly Dictionary<string, string> Currencies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["usd"] = "USD", ["dollar"] = "USD", ["dollars"] = "USD", ["$"] = "USD",
        ["inr"] = "INR", ["rupee"] = "INR", ["rupees"] = "INR", ["rs"] = "INR", ["₹"] = "INR",
        ["eur"] = "EUR", ["euro"] = "EUR", ["euros"] = "EUR", ["€"] = "EUR",
        ["gbp"] = "GBP", ["pound"] = "GBP", ["pounds"] = "GBP", ["£"] = "GBP",
        ["jpy"] = "JPY", ["yen"] = "JPY", ["¥"] = "JPY",
        ["cad"] = "CAD", ["aud"] = "AUD", ["sgd"] = "SGD", ["aed"] = "AED", ["chf"] = "CHF",
        ["cny"] = "CNY", ["yuan"] = "CNY", ["krw"] = "KRW", ["brl"] = "BRL", ["mxn"] = "MXN",
        ["sar"] = "SAR", ["btc"] = "BTC",
    };

    static readonly Dictionary<string, (string Label, string[] Ids)> Zones = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ist"] = ("IST", ["India Standard Time", "Asia/Kolkata"]),
        ["india"] = ("India (IST)", ["India Standard Time", "Asia/Kolkata"]),
        ["delhi"] = ("Delhi (IST)", ["India Standard Time", "Asia/Kolkata"]),
        ["mumbai"] = ("Mumbai (IST)", ["India Standard Time", "Asia/Kolkata"]),
        ["bengaluru"] = ("Bengaluru (IST)", ["India Standard Time", "Asia/Kolkata"]),
        ["bangalore"] = ("Bengaluru (IST)", ["India Standard Time", "Asia/Kolkata"]),
        ["hyderabad"] = ("Hyderabad (IST)", ["India Standard Time", "Asia/Kolkata"]),
        ["utc"] = ("UTC", ["UTC", "Etc/UTC"]),
        ["gmt"] = ("GMT", ["GMT Standard Time", "Europe/London"]),
        ["london"] = ("London", ["GMT Standard Time", "Europe/London"]),
        ["uk"] = ("UK", ["GMT Standard Time", "Europe/London"]),
        ["bst"] = ("London", ["GMT Standard Time", "Europe/London"]),
        ["cet"] = ("CET", ["Central European Standard Time", "Europe/Berlin"]),
        ["berlin"] = ("Berlin", ["Central European Standard Time", "Europe/Berlin"]),
        ["paris"] = ("Paris", ["Romance Standard Time", "Europe/Paris"]),
        ["dubai"] = ("Dubai", ["Arabian Standard Time", "Asia/Dubai"]),
        ["gst"] = ("Dubai (GST)", ["Arabian Standard Time", "Asia/Dubai"]),
        ["singapore"] = ("Singapore", ["Singapore Standard Time", "Asia/Singapore"]),
        ["sgt"] = ("Singapore (SGT)", ["Singapore Standard Time", "Asia/Singapore"]),
        ["tokyo"] = ("Tokyo", ["Tokyo Standard Time", "Asia/Tokyo"]),
        ["japan"] = ("Japan (JST)", ["Tokyo Standard Time", "Asia/Tokyo"]),
        ["jst"] = ("JST", ["Tokyo Standard Time", "Asia/Tokyo"]),
        ["sydney"] = ("Sydney", ["AUS Eastern Standard Time", "Australia/Sydney"]),
        ["aest"] = ("Sydney (AEST)", ["AUS Eastern Standard Time", "Australia/Sydney"]),
        ["est"] = ("US Eastern", ["Eastern Standard Time", "America/New_York"]),
        ["edt"] = ("US Eastern", ["Eastern Standard Time", "America/New_York"]),
        ["new york"] = ("New York", ["Eastern Standard Time", "America/New_York"]),
        ["nyc"] = ("New York", ["Eastern Standard Time", "America/New_York"]),
        ["cst"] = ("US Central", ["Central Standard Time", "America/Chicago"]),
        ["chicago"] = ("Chicago", ["Central Standard Time", "America/Chicago"]),
        ["mst"] = ("US Mountain", ["Mountain Standard Time", "America/Denver"]),
        ["pst"] = ("US Pacific", ["Pacific Standard Time", "America/Los_Angeles"]),
        ["pdt"] = ("US Pacific", ["Pacific Standard Time", "America/Los_Angeles"]),
        ["los angeles"] = ("Los Angeles", ["Pacific Standard Time", "America/Los_Angeles"]),
        ["san francisco"] = ("San Francisco", ["Pacific Standard Time", "America/Los_Angeles"]),
        ["seattle"] = ("Seattle", ["Pacific Standard Time", "America/Los_Angeles"]),
        ["toronto"] = ("Toronto", ["Eastern Standard Time", "America/Toronto"]),
    };

    static readonly HashSet<string> TrackingParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "fbclid", "gclid", "dclid", "msclkid", "mc_eid", "mc_cid", "igshid", "si", "ref_src", "ref_url",
        "yclid", "vero_id", "oly_enc_id", "oly_anon_id", "_hsenc", "_hsmi", "s_kwcid", "mkt_tok",
    };

    [GeneratedRegex(@"^(?:convert\s+)?(?<v>-?\d+(?:\.\d+)?)\s*(?<a>°?[a-zA-Z/]+|\$|₹|€|£|¥)\s+(?:to|in|into|kitne|mein|me)\s+(?<b>°?[a-zA-Z/]+|\$|₹|€|£|¥)(?:\s+(?:hai|hota hai|hoti hai|mein|me))?\??[.!]*$", RegexOptions.IgnoreCase)]
    private static partial Regex ConvRx();

    [GeneratedRegex(@"^(?:what(?:'s| is) the )?(?:current )?time (?:in|at) (?<place>[a-zA-Z ]{2,25})\??[.!]*$|^(?<place>[a-zA-Z ]{2,25}) (?:mein|me) (?:kya |kitna )?time (?:hua |hai|ho raha hai)?\??[.!]*$", RegexOptions.IgnoreCase)]
    private static partial Regex WorldTimeRx();

    [GeneratedRegex(@"^(?:convert\s+)?(?<h>\d{1,2})(?::(?<m>\d{2}))?\s*(?<ap>am|pm)?\s+(?<from>[a-zA-Z ]{2,18}?)\s+(?:to|in)\s+(?<to>[a-zA-Z ]{2,18})\??[.!]*$", RegexOptions.IgnoreCase)]
    private static partial Regex TimeConvRx();

    public static UnitResult? Unit(string text)
    {
        var m = ConvRx().Match(text.Trim());
        if (!m.Success) return null;
        if (!double.TryParse(m.Groups["v"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
        var aRaw = m.Groups["a"].Value.Trim().ToLowerInvariant();
        var bRaw = m.Groups["b"].Value.Trim().ToLowerInvariant();

        static string? TempUnit(string s) => s.TrimStart('°') switch
        {
            "c" or "celsius" or "centigrade" => "C",
            "f" or "fahrenheit" => "F",
            "k" or "kelvin" => "K",
            _ => null,
        };

        if (TempUnit(aRaw) is { } tf && TempUnit(bRaw) is { } tt)
        {
            var c = tf switch { "F" => (v - 32) * 5 / 9, "K" => v - 273.15, _ => v };
            var outV = tt switch { "F" => c * 9 / 5 + 32, "K" => c + 273.15, _ => c };
            var s = Format(outV);
            var u1 = tf == "K" ? "K" : "°" + tf;
            var u2 = tt == "K" ? "K" : "°" + tt;
            return new($"{Format(v)} {u1} is {s} {u2}.", $"{s} {u2}", $"{Format(v)} {u1} → {s} {u2}");
        }

        if (!Units.TryGetValue(aRaw, out var ua) || !Units.TryGetValue(bRaw, out var ub) || ua.Kind != ub.Kind) return null;
        var result = v * ua.Factor / ub.Factor;
        var rs = Format(result);
        return new($"{Format(v)} {ua.Label} is {rs} {ub.Label}.", $"{rs} {ub.Label}", $"{Format(v)} {ua.Label} → {rs} {ub.Label}");
    }

    public static CurrencyAsk? Currency(string text)
    {
        var m = ConvRx().Match(text.Trim());
        if (!m.Success) return null;
        if (!double.TryParse(m.Groups["v"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0) return null;
        var aRaw = m.Groups["a"].Value.Trim();
        var bRaw = m.Groups["b"].Value.Trim();
        if (!Currencies.TryGetValue(aRaw, out var from) || !Currencies.TryGetValue(bRaw, out var to)) return null;
        if (from == to) return null;
        // Avoid ambiguity with weight "pound" when converting weight units (handled by Unit first).
        return new(v, from, to);
    }

    public static TimeZoneInfo? FindZone(string raw, out string label)
    {
        var k = raw.Trim().ToLowerInvariant();
        if (Zones.TryGetValue(k, out var z))
        {
            label = z.Label;
            foreach (var id in z.Ids)
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
                catch (TimeZoneNotFoundException) { }
                catch (InvalidTimeZoneException) { }
        }
        label = raw.Trim();
        return null;
    }

    public static TimeAsk? WorldTime(string text, DateTimeOffset now)
    {
        var t = text.Trim();
        var m1 = WorldTimeRx().Match(t);
        if (m1.Success)
        {
            var place = m1.Groups["place"].Value.Trim();
            var z = FindZone(place, out var label);
            if (z != null) return new(place, label, z, null, null);
        }
        var m2 = TimeConvRx().Match(t);
        if (m2.Success)
        {
            var zFrom = FindZone(m2.Groups["from"].Value, out var fromLabel);
            var zTo = FindZone(m2.Groups["to"].Value, out var toLabel);
            if (zFrom == null || zTo == null) return null;
            var h = int.Parse(m2.Groups["h"].Value);
            var min = m2.Groups["m"].Success ? int.Parse(m2.Groups["m"].Value) : 0;
            var ap = m2.Groups["ap"].Value.ToLowerInvariant();
            if (ap == "pm" && h < 12) h += 12;
            else if (ap == "am" && h == 12) h = 0;
            if (h > 23 || min > 59) return null;
            var localInFrom = TimeZoneInfo.ConvertTime(now, zFrom).Date + new TimeSpan(h, min, 0);
            var offset = zFrom.GetUtcOffset(localInFrom);
            return new(m2.Groups["to"].Value.Trim(), toLabel, zTo, new DateTimeOffset(localInFrom, offset), fromLabel);
        }
        return null;
    }

    public static string Format(double v) => Math.Abs(v) is > 0 and < 0.001 ? v.ToString("0.######", CultureInfo.InvariantCulture) : Math.Round(v, 4).ToString("#,##0.####", CultureInfo.InvariantCulture);

    /// <summary>Strips known tracking query parameters (utm_*, fbclid, gclid, etc.) from a URL while leaving everything else untouched.</summary>
    public static (string Clean, int Removed, bool IsUrl) CleanUrl(string raw)
    {
        var trimmed = raw.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return (trimmed, 0, false);
        if (string.IsNullOrEmpty(uri.Query) || uri.Query == "?") return (trimmed, 0, true);
        var parts = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        var keep = new List<string>();
        int removed = 0;
        foreach (var p in parts)
        {
            var eq = p.IndexOf('=');
            var key = Uri.UnescapeDataString(eq >= 0 ? p[..eq] : p);
            if (key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) || TrackingParams.Contains(key))
                removed++;
            else
                keep.Add(p);
        }
        if (removed == 0) return (trimmed, 0, true);
        var b = new UriBuilder(uri) { Query = string.Join("&", keep) };
        return (b.Uri.AbsoluteUri, removed, true);
    }

    /// <summary>Checks whether text looks like an API key, token, password, OTP, or card number so clipboard history skips it.</summary>
    public static bool LooksSecret(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return Regex.IsMatch(text, @"\b(sk-[A-Za-z0-9_-]{16,}|AIza[0-9A-Za-z_-]{20,}|ghp_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|xox[baprs]-[A-Za-z0-9-]{10,}|-----BEGIN [A-Z ]*PRIVATE KEY-----)\b")
            || Regex.IsMatch(text, @"(?i)(api[_-]?key|password|passcode|client[_-]?secret|access[_-]?token)\s*[:=]\s*\S{6,}")
            || Regex.IsMatch(text, @"^\d{4}[- ]?\d{4}[- ]?\d{4}[- ]?\d{3,4}$");
    }
}

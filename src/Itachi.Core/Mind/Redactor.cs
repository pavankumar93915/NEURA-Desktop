using System.Text.RegularExpressions;

namespace Itachi.Core.Mind;

public sealed record RedactionFinding(string Kind, string Placeholder, string Preview);

public sealed record RedactionResult(string Text, IReadOnlyList<RedactionFinding> Findings, IReadOnlyDictionary<string, string> Mapping)
{
    public int Count => Findings.Count;
    public bool HasRedactions => Findings.Count > 0;

    public string Summary()
    {
        if (Findings.Count == 0) return "Clean (no secrets or PII detected).";
        var parts = Findings.GroupBy(f => f.Kind)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Count()} {g.Key}");
        return $"Redacted {Findings.Count} item{(Findings.Count == 1 ? "" : "s")}: {string.Join(", ", parts)}.";
    }

    /// <summary>Restores placeholders back to their original values locally.</summary>
    public string Restore(string text)
    {
        var output = text;
        foreach (var (placeholder, original) in Mapping)
            output = output.Replace(placeholder, original, StringComparison.Ordinal);
        return output;
    }
}

/// <summary>Deterministic secret and PII detector and reversible placeholder redactor.</summary>
public static partial class Redactor
{
    static readonly (string Kind, Regex Rx, bool IsPii, int SecretGroup)[] Rules =
    [
        ("PRIVATE_KEY", PrivateKeyRx(), false, 0),
        ("GOOGLE_API_KEY", GoogleKeyRx(), false, 0),
        ("GITHUB_TOKEN", GitHubTokenRx(), false, 0),
        ("OPENAI_KEY", OpenAiKeyRx(), false, 0),
        ("AWS_ACCESS_KEY", AwsKeyRx(), false, 0),
        ("SLACK_TOKEN", SlackTokenRx(), false, 0),
        ("JWT", JwtRx(), false, 0),
        ("BEARER_TOKEN", BearerRx(), false, 1),
        ("ASSIGNED_SECRET", AssignedSecretRx(), false, 2),
        ("EMAIL", EmailRx(), true, 0),
        ("SSN", SsnRx(), true, 0),
        ("CREDIT_CARD", CardRx(), true, 0),
        ("PHONE", PhoneRx(), true, 0),
    ];

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----")]
    private static partial Regex PrivateKeyRx();
    [GeneratedRegex(@"\bAIza[0-9A-Za-z\-_]{20,45}\b")]
    private static partial Regex GoogleKeyRx();
    [GeneratedRegex(@"\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,})\b")]
    private static partial Regex GitHubTokenRx();
    [GeneratedRegex(@"\bsk-(?:proj-)?[A-Za-z0-9\-_]{16,}\b")]
    private static partial Regex OpenAiKeyRx();
    [GeneratedRegex(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b")]
    private static partial Regex AwsKeyRx();
    [GeneratedRegex(@"\bxox[baprs]-[0-9A-Za-z\-]{10,}\b")]
    private static partial Regex SlackTokenRx();
    [GeneratedRegex(@"\beyJ[A-Za-z0-9_\-]{8,}\.eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\b")]
    private static partial Regex JwtRx();
    [GeneratedRegex(@"(?i)\bBearer\s+([A-Za-z0-9\-._~+/]{20,}=*)")]
    private static partial Regex BearerRx();
    [GeneratedRegex(@"(?i)\b((?:api[_-]?key|password|passcode|client[_-]?secret|access[_-]?token|auth[_-]?token|secret)\s*[:=]\s*['""]?)([^\s'"",;}{]{6,})")]
    private static partial Regex AssignedSecretRx();
    [GeneratedRegex(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b")]
    private static partial Regex EmailRx();
    [GeneratedRegex(@"\b\d{3}-\d{2}-\d{4}\b")]
    private static partial Regex SsnRx();
    [GeneratedRegex(@"\b(?:\d[ \-]*?){13,16}\b")]
    private static partial Regex CardRx();
    [GeneratedRegex(@"(?<!\w)(?:\+?\d{1,3}[\s.\-]?)?(?:\(?\d{3}\)?[\s.\-])\d{3}[\s.\-]\d{4}(?!\w)")]
    private static partial Regex PhoneRx();

    static bool PassesLuhn(string raw)
    {
        var digits = raw.Where(char.IsAsciiDigit).Select(c => c - '0').ToArray();
        if (digits.Length is < 13 or > 19) return false;
        int sum = 0;
        int parity = digits.Length % 2;
        for (int i = 0; i < digits.Length; i++)
        {
            int d = digits[i];
            if (i % 2 == parity) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
        }
        return sum % 10 == 0;
    }

    static string Preview(string raw) =>
        raw.Length <= 6 ? new string('*', raw.Length) : $"{raw[..2]}{new string('*', Math.Min(6, raw.Length - 4))}{raw[^2..]}";

    /// <summary>Returns true if text contains any high-confidence secret, token, password assignment, or card number.</summary>
    public static bool HasSecret(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var (kind, rx, isPii, _) in Rules)
        {
            if (isPii && kind != "CREDIT_CARD") continue;
            var m = rx.Match(text);
            if (!m.Success) continue;
            if (kind == "CREDIT_CARD")
            {
                if (PassesLuhn(m.Value) || Regex.IsMatch(m.Value.Trim(), @"^\d{4}[- ]?\d{4}[- ]?\d{4}[- ]?\d{3,4}$"))
                    return true;
                continue;
            }
            return true;
        }
        return false;
    }

    /// <summary>Replaces detected secrets and (optionally) PII with deterministic placeholders.</summary>
    public static RedactionResult Redact(string text, bool includePii = true)
    {
        if (string.IsNullOrEmpty(text))
            return new(text, [], new Dictionary<string, string>(StringComparer.Ordinal));

        var counters = new Dictionary<string, int>(StringComparer.Ordinal);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var reverse = new Dictionary<string, string>(StringComparer.Ordinal);
        var findings = new List<RedactionFinding>();
        var output = text;

        foreach (var (kind, rx, isPii, secretGroup) in Rules)
        {
            if (!includePii && isPii) continue;

            output = rx.Replace(output, m =>
            {
                string prefix = "";
                string secret;
                if (secretGroup == 2)
                {
                    prefix = m.Groups[1].Value;
                    secret = m.Groups[2].Value;
                }
                else if (secretGroup == 1)
                {
                    secret = m.Groups[1].Value;
                    prefix = m.Value[..^secret.Length];
                }
                else
                {
                    secret = m.Value;
                }

                if (secret.StartsWith("{{REDACTED_", StringComparison.Ordinal)) return m.Value;
                if (kind == "CREDIT_CARD" && !PassesLuhn(secret)) return m.Value;

                if (!reverse.TryGetValue(secret, out var placeholder))
                {
                    var n = counters.GetValueOrDefault(kind) + 1;
                    counters[kind] = n;
                    placeholder = $"{{{{REDACTED_{kind}_{n}}}}}";
                    map[placeholder] = secret;
                    reverse[secret] = placeholder;
                }

                findings.Add(new(kind, placeholder, Preview(secret)));
                return prefix + placeholder;
            });
        }

        return new(output, findings, map);
    }
}

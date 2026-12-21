using System.Text.RegularExpressions;

namespace WebVpnHome.CoreRunner;

/// <summary>
/// Redacts secrets from any text before it reaches log files, RecentLog or error messages.
/// Covers registered runtime secrets (session tickets), "__RSA__..." credential intermediate values,
/// WebVPN ticket cookies, Cookie headers and password/credential/ticket key-value pairs.
/// </summary>
public sealed class LogSanitizer
{
    public const string Redacted = "[REDACTED]";

    private static readonly Regex RsaCredentialRegex = new(
        @"__RSA__[A-Za-z0-9+/=_-]*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TicketCookieRegex = new(
        @"(wengine_vpn_ticketwebvpn_hnust_edu_cn\s*[=:]\s*)([^\s;""',}\]]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex CookieHeaderLineRegex = new(
        @"(?im)^(\s*(?:set-)?cookie\s*:\s*).*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex CookieKeyValueRegex = new(
        @"(""?\b(?:set-)?cookie\b""?\s*[:=]\s*""?)([^""\r\n}\]]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SensitiveKeyValueRegex = new(
        @"(\b(?:password|passwd|pwd|credential|credentialValue|credential_value|ticket)\b""?\s*[:=]\s*""?)([^\s,;""'&}\]]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex BearerRegex = new(
        @"(\bBearer\s+)([A-Za-z0-9._~+/=-]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly object _gate = new();
    private readonly List<string> _secrets = new();

    /// <summary>Registers a concrete secret value (for example the current session ticket) for exact redaction.</summary>
    public void RegisterSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 4)
        {
            return;
        }

        lock (_gate)
        {
            if (!_secrets.Contains(secret, StringComparer.Ordinal))
            {
                _secrets.Add(secret);
            }
        }
    }

    /// <summary>Returns <paramref name="text"/> with all known secret patterns and registered secrets redacted.</summary>
    public string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var result = RsaCredentialRegex.Replace(text, Redacted);
        result = TicketCookieRegex.Replace(result, "$1" + Redacted);
        result = CookieHeaderLineRegex.Replace(result, "$1" + Redacted);
        result = CookieKeyValueRegex.Replace(result, "$1" + Redacted);
        result = SensitiveKeyValueRegex.Replace(result, "$1" + Redacted);
        result = BearerRegex.Replace(result, "$1" + Redacted);

        string[] secrets;
        lock (_gate)
        {
            secrets = _secrets.ToArray();
        }

        foreach (var secret in secrets.OrderByDescending(s => s.Length))
        {
            result = result.Replace(secret, Redacted, StringComparison.Ordinal);
        }

        return result;
    }
}

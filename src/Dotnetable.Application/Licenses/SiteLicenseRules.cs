using System.Net;
using System.Text.RegularExpressions;
using Dotnetable.Application.DTOs;

namespace Dotnetable.Application.Licenses;

/// <summary>
/// Normalises a site permit before it is stored, and reads a pasted eNamad or Samandehi tag
/// down to a link and an issuer code. The public footer receives those fields, not the raw tag.
/// </summary>
public static partial class SiteLicenseRules
{
    public const int TitleMax = 80;
    public const int LinkMax = 1000;
    public const int CodeMax = 128;

    public static string? NormalizeTitle(string? raw)
    {
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return text.Length <= TitleMax ? text : text[..TitleMax];
    }

    public static string? NormalizeLink(string? raw)
    {
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (!text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            text = "https://" + text;
        if (text.Length > LinkMax) return null;
        return AuthorSocialLinks.IsSafeUrl(text) ? text : null;
    }

    public static string? NormalizeCode(string? raw)
    {
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return text.Length <= CodeMax ? text : text[..CodeMax];
    }

    /// <summary>True for an absolute http(s) image or a site-relative path such as /img/enamad.png.</summary>
    public static bool IsPublicImage(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        var text = url.Trim();
        if (text.Contains('\\') || text.Contains('"') || text.Contains('\'')) return false;
        if (text.StartsWith('/') && !text.StartsWith("//")) return true;
        return AuthorSocialLinks.IsSafeUrl(text);
    }

    public static bool IsCurrent(DateOnly? expiresOn, DateOnly today) =>
        expiresOn is null || expiresOn.Value >= today;

    /// <summary>
    /// Pulls the click address and the issuer code out of a pasted badge tag.
    /// A bare http(s) address is accepted as the link. The image inside the tag is ignored;
    /// the admin uploads that file separately.
    /// </summary>
    public static (string? Link, string? Code) ReadTag(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (null, null);
        var text = WebUtility.HtmlDecode(raw.Trim());

        var link = FirstGroup(HrefPattern().Match(text))
            ?? FirstGroup(WindowOpenPattern().Match(text));

        if (link is null && AuthorSocialLinks.IsSafeUrl(text))
            link = text;

        link = NormalizeLink(link);

        var code = FirstGroup(CodeAttributePattern().Match(text));
        if (string.IsNullOrEmpty(code) && link is not null)
            code = QueryValue(link, "Code");

        return (link, NormalizeCode(code));
    }

    private static string? FirstGroup(Match match)
    {
        if (!match.Success) return null;
        for (var i = 1; i < match.Groups.Count; i++)
        {
            if (!match.Groups[i].Success) continue;
            var value = match.Groups[i].Value.Trim();
            if (value.Length > 0) return value;
        }

        return null;
    }

    private static string? QueryValue(string url, string name)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Query))
            return null;

        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var key = Uri.UnescapeDataString(part[..eq]);
            if (!key.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            var value = Uri.UnescapeDataString(part[(eq + 1)..]).Trim();
            return string.IsNullOrEmpty(value) ? null : value;
        }

        return null;
    }

    [GeneratedRegex(@"href\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HrefPattern();

    [GeneratedRegex(@"window\.open\(\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowOpenPattern();

    [GeneratedRegex(@"\bcode\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CodeAttributePattern();
}

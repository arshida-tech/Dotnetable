using System.Text.RegularExpressions;

namespace Dotnetable.Application.Email;

/// <summary>
/// Manual admin emails use the Contact Form template as the shell. The operator writes the subject
/// and the middle text; the header and the footer (© year, site name, site address) come from the
/// sending website.
/// </summary>
public static partial class ManualEmailShell
{
    /// <summary>Puts <paramref name="middleHtml"/> in the template's content cell and fills {{tokens}}.</summary>
    public static string Compose(string? templateHtml, string middleHtml, IReadOnlyDictionary<string, string> tokens)
    {
        if (IsFullDocument(middleHtml))
            return Render(middleHtml, tokens);

        var shell = TryReplaceMiddle(templateHtml, middleHtml, out var replaced)
            ? replaced
            : EmailTemplateDefaults.WrapContent(middleHtml);
        return Render(shell, tokens);
    }

    public static string Render(string template, IReadOnlyDictionary<string, string> tokens) =>
        TokenPattern().Replace(template, match =>
            tokens.TryGetValue(match.Groups[1].Value, out var value) ? value : match.Value);

    /// <summary>Website address as an absolute URL so the footer link opens.</summary>
    public static string NormalizeSiteUrl(string? address)
    {
        var value = (address ?? "").Trim();
        if (value.Length == 0) return "";
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return value;
        return "https://" + value.TrimStart('/');
    }

    private static bool IsFullDocument(string html) =>
        html.Contains("<html", StringComparison.OrdinalIgnoreCase)
        || html.Contains("<!doctype", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Replaces the body cell of the shared layout (the cell with <c>padding:32px</c>).
    /// The Contact Form intro ("New message from…") lives in that cell, so the operator's text
    /// takes its place and the header and footer stay.
    /// </summary>
    private static bool TryReplaceMiddle(string? templateHtml, string middleHtml, out string html)
    {
        html = "";
        if (string.IsNullOrWhiteSpace(templateHtml)) return false;

        // The content cell is "padding:32px;color:…". The page wrapper is "padding:32px 16px".
        const string marker = "padding:32px";
        var start = -1;
        var searchFrom = 0;
        while (searchFrom < templateHtml.Length)
        {
            var found = templateHtml.IndexOf(marker, searchFrom, StringComparison.OrdinalIgnoreCase);
            if (found < 0) break;
            var after = found + marker.Length;
            if (after < templateHtml.Length && templateHtml[after] == ' ')
            {
                searchFrom = after;
                continue;
            }
            start = found;
            break;
        }
        if (start < 0) return false;

        var openEnd = templateHtml.IndexOf('>', start);
        if (openEnd < 0) return false;

        var close = templateHtml.IndexOf("</td>", openEnd, StringComparison.OrdinalIgnoreCase);
        if (close < 0) return false;

        html = string.Concat(templateHtml.AsSpan(0, openEnd + 1), middleHtml, templateHtml.AsSpan(close));
        return true;
    }

    [GeneratedRegex(@"\{\{(\w+)\}\}")]
    private static partial Regex TokenPattern();
}

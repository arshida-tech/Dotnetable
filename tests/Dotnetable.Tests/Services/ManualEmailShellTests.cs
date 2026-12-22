using Dotnetable.Application.Email;
using FluentAssertions;
using Xunit;

namespace Dotnetable.Tests.Services;

public class ManualEmailShellTests
{
    [Fact]
    public void Compose_PutsMiddleInContactFormShell_AndFillsFooterFromSite()
    {
        var template = EmailTemplateDefaults.All
            .Single(d => d.Key == EmailTemplateKeys.ContactFormNotification).HtmlBody;
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SiteName"] = "آیرین",
            ["SiteUrl"] = "https://shop.example",
            ["Year"] = "2026",
            ["Name"] = "Sara",
        };

        var html = ManualEmailShell.Compose(template, "<p>سلام مشتری</p>", tokens);

        html.Should().Contain("<p>سلام مشتری</p>");
        html.Should().NotContain("New message from");
        html.Should().NotContain("{{Year}}");
        html.Should().NotContain("{{SiteName}}");
        html.Should().NotContain("{{SiteUrl}}");
        html.Should().Contain("آیرین");
        html.Should().Contain("https://shop.example");
        html.Should().Contain("2026");
        html.Should().Contain("&copy;");
    }

    [Fact]
    public void Compose_WithoutTemplate_StillBuildsTheSameFooter()
    {
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SiteName"] = "Dotnetable",
            ["SiteUrl"] = "https://dotnetable.test",
            ["Year"] = "2026",
        };

        var html = ManualEmailShell.Compose(null, "<p>Hello</p>", tokens);

        html.Should().Contain("<p>Hello</p>");
        html.Should().Contain("&copy; 2026 Dotnetable");
        html.Should().Contain("https://dotnetable.test");
    }

    [Fact]
    public void Compose_LeavesAFullDocumentAlone_ExceptTokens()
    {
        var tokens = new Dictionary<string, string> { ["SiteName"] = "Shop" };
        var html = ManualEmailShell.Compose(null, "<html><body>{{SiteName}}</body></html>", tokens);

        html.Should().Be("<html><body>Shop</body></html>");
    }

    [Theory]
    [InlineData("shop.example", "https://shop.example")]
    [InlineData("https://shop.example", "https://shop.example")]
    [InlineData("  http://shop.example/path  ", "http://shop.example/path")]
    [InlineData("", "")]
    public void NormalizeSiteUrl_AddsSchemeWhenMissing(string raw, string expected) =>
        ManualEmailShell.NormalizeSiteUrl(raw).Should().Be(expected);
}

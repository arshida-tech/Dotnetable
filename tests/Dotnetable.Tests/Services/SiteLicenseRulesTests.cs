using Dotnetable.Application.Licenses;
using FluentAssertions;
using Xunit;

namespace Dotnetable.Tests.Services;

public class SiteLicenseRulesTests
{
    [Fact]
    public void ReadTag_EnamadSnippet_ReadsLinkAndCode()
    {
        const string tag =
            """
            <a referrerpolicy="origin" target="_blank" href="https://trustseal.enamad.ir/?id=635462&amp;Code=jK6cQijy9fJLVbM2p1evxkqGYDTN4UfE"><img referrerpolicy="origin" src="/img/enamad.png" alt="" style="cursor:pointer" code="jK6cQijy9fJLVbM2p1evxkqGYDTN4UfE"></a>
            """;

        var (link, code) = SiteLicenseRules.ReadTag(tag);

        link.Should().Be("https://trustseal.enamad.ir/?id=635462&Code=jK6cQijy9fJLVbM2p1evxkqGYDTN4UfE");
        code.Should().Be("jK6cQijy9fJLVbM2p1evxkqGYDTN4UfE");
    }

    [Fact]
    public void ReadTag_SamandehiPopup_ReadsTheOpenedAddress()
    {
        const string tag =
            """
            <img referrerpolicy='origin' style='cursor:pointer' onclick='window.open("https://logo.samandehi.ir/Verify.aspx?id=abc", "Popup")' src='https://logo.samandehi.ir/logo.aspx?id=abc' />
            """;

        var (link, code) = SiteLicenseRules.ReadTag(tag);

        link.Should().Be("https://logo.samandehi.ir/Verify.aspx?id=abc");
        code.Should().BeNull();
    }

    [Fact]
    public void IsCurrent_HidesAPermitAfterItsLastDay()
    {
        var today = new DateOnly(2026, 12, 16);
        SiteLicenseRules.IsCurrent(today, today).Should().BeTrue();
        SiteLicenseRules.IsCurrent(today.AddDays(-1), today).Should().BeFalse();
        SiteLicenseRules.IsCurrent(null, today).Should().BeTrue();
    }
}

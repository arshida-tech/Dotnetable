using Dotnetable.Application.Interfaces;
using Dotnetable.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using Xunit;

namespace Dotnetable.Tests.Services;

public class ContactMobileOtpServiceTests
{
    private readonly Mock<ISmsSender> _sms = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly ContactMobileOtpService _otp;

    public ContactMobileOtpServiceTests()
    {
        _sms.Setup(s => s.IsConfiguredAsync(7, It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _sms.Setup(s => s.SendOtpAsync(7, "98", "09120000000", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _otp = new ContactMobileOtpService(_sms.Object, _cache);
    }

    [Theory]
    [InlineData("09120000000")]
    [InlineData("9120000000")]
    [InlineData("+98 912 000 0000")]
    [InlineData("۰۰۹۸۹۱۲۰۰۰۰۰۰۰")]
    public void CanonicalMobile_AcceptsIranianShapes(string raw)
    {
        ContactMobileOtpService.CanonicalMobile(raw).Should().Be("09120000000");
    }

    [Theory]
    [InlineData("")]
    [InlineData("02100000000")]
    [InlineData("12345")]
    public void CanonicalMobile_RejectsAnythingElse(string raw)
    {
        ContactMobileOtpService.CanonicalMobile(raw).Should().BeNull();
    }

    [Fact]
    public async Task Send_ThenConsume_AcceptsTheCodeOnce()
    {
        string? sent = null;
        _sms.Setup(s => s.SendOtpAsync(7, "98", "09120000000", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<int, string, string, string, CancellationToken>((_, _, _, code, _) => sent = code)
            .ReturnsAsync(true);

        var sentResult = await _otp.SendAsync(7, "98", "9120000000");
        sentResult.Status.Should().Be(ContactOtpSendStatus.Sent);
        sent.Should().MatchRegex("^[0-9]{6}$");

        var wrong = await _otp.ConsumeAsync(7, sentResult.ChallengeId, "09120000000", "000000");
        wrong.Should().Be(ContactOtpCheckStatus.InvalidCode);

        var otherMobile = await _otp.ConsumeAsync(7, sentResult.ChallengeId, "09121111111", sent);
        otherMobile.Should().Be(ContactOtpCheckStatus.MobileMismatch);

        var ok = await _otp.ConsumeAsync(7, sentResult.ChallengeId, "+989120000000", sent);
        ok.Should().Be(ContactOtpCheckStatus.Valid);

        var again = await _otp.ConsumeAsync(7, sentResult.ChallengeId, "09120000000", sent);
        again.Should().Be(ContactOtpCheckStatus.Missing);
    }

    [Fact]
    public async Task Send_SecondCallInsideAMinute_DoesNotTextAgain()
    {
        var first = await _otp.SendAsync(7, null, "09120000000");
        var second = await _otp.SendAsync(7, "98", "09120000000");

        second.Status.Should().Be(ContactOtpSendStatus.TooSoon);
        second.ChallengeId.Should().Be(first.ChallengeId);
        _sms.Verify(s => s.SendOtpAsync(7, "98", "09120000000", It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Consume_BurnsTheCodeAfterFiveMisses()
    {
        string? sent = null;
        _sms.Setup(s => s.SendOtpAsync(7, "98", "09120000000", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<int, string, string, string, CancellationToken>((_, _, _, code, _) => sent = code)
            .ReturnsAsync(true);
        var sentResult = await _otp.SendAsync(7, "98", "09120000000");

        for (var i = 0; i < 4; i++)
            (await _otp.ConsumeAsync(7, sentResult.ChallengeId, "09120000000", "111111"))
                .Should().Be(ContactOtpCheckStatus.InvalidCode);

        (await _otp.ConsumeAsync(7, sentResult.ChallengeId, "09120000000", "111111"))
            .Should().Be(ContactOtpCheckStatus.TooManyAttempts);

        (await _otp.ConsumeAsync(7, sentResult.ChallengeId, "09120000000", sent))
            .Should().Be(ContactOtpCheckStatus.Missing);
    }

    [Fact]
    public async Task Send_WhenTheGatewayRefuses_LeavesNoChallenge()
    {
        _sms.Setup(s => s.SendOtpAsync(7, "98", "09120000000", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var sent = await _otp.SendAsync(7, "98", "09120000000");
        sent.Status.Should().Be(ContactOtpSendStatus.DeliveryNotConfigured);

        (await _otp.ConsumeAsync(7, "anything", "09120000000", "123456"))
            .Should().Be(ContactOtpCheckStatus.Missing);
    }

    [Fact]
    public async Task Send_WhenSmsIsNotConfigured_DoesNotCallTheGateway()
    {
        _sms.Setup(s => s.IsConfiguredAsync(7, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var sent = await _otp.SendAsync(7, "98", "09120000000");
        sent.Status.Should().Be(ContactOtpSendStatus.DeliveryNotConfigured);
        _sms.Verify(s => s.SendOtpAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}

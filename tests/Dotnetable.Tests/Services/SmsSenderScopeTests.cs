using Dotnetable.Application;
using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Entities;
using Dotnetable.Infrastructure.Data;
using Dotnetable.Infrastructure.Sms;
using Dotnetable.Infrastructure.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Dotnetable.Tests.Services;

/// <summary>
/// SMS stays on the sending website's own gateway. Email (and WhatsApp) fall back to website 1 when a
/// site never configured its own, because a dropped notification is worse than a shared sender; a text
/// message is different — it goes out under the panel owner's sender line and billing, so borrowing
/// another site's gateway is never right.
/// </summary>
public class SmsSenderScopeTests : IDisposable
{
    private const int WebsiteId = 2;

    private readonly DbContextOptions<AppDbContext> _options;
    private readonly AppDbContext _context;
    private readonly SmsSender _sender;

    public SmsSenderScopeTests()
    {
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _context = new AppDbContext(_options);
        _sender = new SmsSender(
            new TestDbContextFactory(_options),
            new SmsProviderRegistry([new AlwaysReadyProvider()]),
            new MessageLogService(new TestDbContextFactory(_options), NullLogger<MessageLogService>.Instance),
            NullLogger<SmsSender>.Instance);
    }

    public void Dispose() => _context.Dispose();

    private static WebsiteSmsSetting Row(int websiteId) => new()
    {
        WebsiteID = websiteId, Provider = AlwaysReadyProvider.ProviderKey, Title = "Gateway",
        SettingsJSON = "{}", SenderNumber = "1000", IsActive = true, SortOrder = 0, CreatedAt = DateTime.UtcNow,
    };

    [Fact]
    public async Task A_Website_Without_Its_Own_Gateway_Does_Not_Borrow_Website_1s()
    {
        _context.WebsiteSmsSettings.Add(Row(AppConstants.MasterWebsiteId));
        await _context.SaveChangesAsync();

        (await _sender.IsConfiguredAsync(WebsiteId)).Should().BeFalse();
        (await _sender.SendAsync(WebsiteId, "98", "9120000000", "code 1234")).Should().BeFalse();
    }

    [Fact]
    public async Task A_Website_With_Its_Own_Gateway_Sends_Through_It()
    {
        _context.WebsiteSmsSettings.AddRange(Row(WebsiteId), Row(AppConstants.MasterWebsiteId));
        await _context.SaveChangesAsync();

        (await _sender.IsConfiguredAsync(WebsiteId)).Should().BeTrue();
        (await _sender.SendAsync(WebsiteId, "98", "9120000000", "code 1234")).Should().BeTrue();
        AlwaysReadyProvider.LastWebsiteId.Should().Be(WebsiteId);
    }

    [Fact]
    public async Task Otp_Uses_The_Pattern_Gateway_And_Plain_Text_Uses_The_Other()
    {
        var pattern = new RecordingPatternProvider();
        var sender = new SmsSender(
            new TestDbContextFactory(_options),
            new SmsProviderRegistry([pattern]),
            new MessageLogService(new TestDbContextFactory(_options), NullLogger<MessageLogService>.Instance),
            NullLogger<SmsSender>.Instance);

        _context.WebsiteSmsSettings.AddRange(
            new WebsiteSmsSetting
            {
                WebsiteID = WebsiteId, Provider = RecordingPatternProvider.ProviderKey, Title = "Pattern",
                SettingsJSON = """{"OtpMode":"pattern","PatternCode":"otp-1"}""",
                SenderNumber = "pattern-line", IsActive = true, SortOrder = 0, CreatedAt = DateTime.UtcNow,
            },
            new WebsiteSmsSetting
            {
                WebsiteID = WebsiteId, Provider = RecordingPatternProvider.ProviderKey, Title = "Plain",
                SettingsJSON = """{"OtpMode":"simple"}""",
                SenderNumber = "plain-line", IsActive = true, SortOrder = 1, CreatedAt = DateTime.UtcNow,
            });
        await _context.SaveChangesAsync();

        (await sender.SendAsync(WebsiteId, "98", "9120000000", "order shipped")).Should().BeTrue();
        pattern.LastSender.Should().Be("plain-line");
        pattern.LastPlainBody.Should().Be("order shipped");

        (await sender.SendOtpAsync(WebsiteId, "98", "9120000000", "445566")).Should().BeTrue();
        pattern.LastPatternSender.Should().Be("pattern-line");
        pattern.LastPatternCode.Should().Be("otp-1");
        pattern.LastOtp.Should().Be("445566");
    }

    [Fact]
    public async Task Otp_Uses_Simple_Text_When_No_Gateway_Is_A_Pattern()
    {
        var pattern = new RecordingPatternProvider();
        var sender = new SmsSender(
            new TestDbContextFactory(_options),
            new SmsProviderRegistry([pattern]),
            new MessageLogService(new TestDbContextFactory(_options), NullLogger<MessageLogService>.Instance),
            NullLogger<SmsSender>.Instance);

        _context.WebsiteSmsSettings.Add(new WebsiteSmsSetting
        {
            WebsiteID = WebsiteId, Provider = RecordingPatternProvider.ProviderKey, Title = "Plain",
            SettingsJSON = """{"OtpMode":"simple","OtpText":"code {code}"}""",
            SenderNumber = "plain-line", IsActive = true, CreatedAt = DateTime.UtcNow,
        });
        await _context.SaveChangesAsync();

        (await sender.SendOtpAsync(WebsiteId, "98", "9120000000", "112233")).Should().BeTrue();
        pattern.LastSender.Should().Be("plain-line");
        pattern.LastPlainBody.Should().Be("code 112233");
        pattern.LastPatternCode.Should().BeNull();
    }

    [Fact]
    public async Task An_Inactive_Own_Gateway_Is_Not_Used()
    {
        var row = Row(WebsiteId);
        row.IsActive = false;
        _context.WebsiteSmsSettings.Add(row);
        await _context.SaveChangesAsync();

        (await _sender.IsConfiguredAsync(WebsiteId)).Should().BeFalse();
    }

    private sealed class AlwaysReadyProvider : ISmsProvider
    {
        public const string ProviderKey = "test-gateway";

        /// <summary>Which website's settings the sender handed over — proves no cross-site borrowing.</summary>
        public static int LastWebsiteId { get; private set; }

        public string Key => ProviderKey;
        public string DisplayName => "Test gateway";
        public bool IsIranian => false;

        public bool IsConfigured(SmsSettingContext ctx) => true;

        public Task<SmsSendResult> SendAsync(SmsSettingContext ctx, string countryCode, string cellphone,
            string message, CancellationToken ct = default)
        {
            LastWebsiteId = ctx.WebsiteID;
            return Task.FromResult(SmsSendResult.Ok());
        }
    }

    /// <summary>Records which sender line received a plain text and which received a pattern OTP.</summary>
    private sealed class RecordingPatternProvider : ISmsProvider, ISmsPatternSender
    {
        public const string ProviderKey = "recording-pattern";

        public string? LastSender { get; private set; }
        public string? LastPlainBody { get; private set; }
        public string? LastPatternSender { get; private set; }
        public string? LastPatternCode { get; private set; }
        public string? LastOtp { get; private set; }

        public string Key => ProviderKey;
        public string DisplayName => "Recording pattern";
        public bool IsIranian => true;
        public bool IsConfigured(SmsSettingContext ctx) => true;

        public Task<SmsSendResult> SendAsync(SmsSettingContext ctx, string countryCode, string cellphone,
            string message, CancellationToken ct = default)
        {
            LastSender = ctx.SenderNumber;
            LastPlainBody = message;
            return Task.FromResult(SmsSendResult.Ok());
        }

        public Task<SmsSendResult> SendPatternAsync(SmsSettingContext ctx, string countryCode, string cellphone,
            string patternCode, string code, CancellationToken ct = default)
        {
            LastPatternSender = ctx.SenderNumber;
            LastPatternCode = patternCode;
            LastOtp = code;
            return Task.FromResult(SmsSendResult.Ok());
        }
    }
}

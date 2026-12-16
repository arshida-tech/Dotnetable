using System.Text.RegularExpressions;
using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Entities;
using Dotnetable.Domain.Enums;
using Dotnetable.Infrastructure.Payments;
using Dotnetable.Infrastructure.Security;
using Dotnetable.Infrastructure.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Dotnetable.Tests.Services;

public class SiteCreditServiceTests : IDisposable
{
    private readonly RelationalTestDb _db = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly Mock<IEmailService> _email = new();
    private readonly Mock<IFinancialLedgerService> _ledger = new();
    private readonly List<string> _bodies = new();
    private readonly SiteCreditService _credits;
    private readonly FakeGateway _gateway = new();

    public SiteCreditServiceTests()
    {
        _email.Setup(e => e.SendAsync(
                It.IsAny<int>(), It.IsAny<EmailAccountType>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<int, EmailAccountType, string, string, string, CancellationToken>((_, _, _, _, body, _) => _bodies.Add(body))
            .Returns(Task.CompletedTask);
        _ledger.Setup(l => l.PostGatewayFeeAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        using var db = _db.NewContext();
        db.Websites.AddRange(Site(1, "one.example", "master@example.com"), Site(2, "two.example", "two@example.com"));
        db.Members.Add(new Member
        {
            MemberID = 10, WebsiteID = 1, PolicyID = 1, Active = true, IsSiteAdmin = true,
            Username = "master", Password = "hash", Email = "master@example.com",
            CellphoneNumber = "1", CountryCode = "98", RegisterDate = new DateOnly(2026, 1, 1),
            Givenname = "A", Surname = "B", HashKey = Guid.NewGuid(),
        });
        db.PaymentGateways.Add(new PaymentGateway
        {
            PaymentGatewayID = 5, WebsiteID = 1, Name = "Fake", Provider = "Fake", IsActive = true,
        });
        db.SaveChanges();

        var factory = new TestDbContextFactory(_db.Options);
        var otp = new AdminOtpService(factory, _email.Object, _cache);
        var registry = new PaymentGatewayProviderRegistry(new[] { _gateway });
        _credits = new SiteCreditService(factory, registry, otp, _ledger.Object, _cache, NullLogger<SiteCreditService>.Instance);
    }

    [Fact]
    public async Task ManualGrant_RequiresTheMasterEmailCode_AndCreditsOnce()
    {
        var sent = await _credits.SendGrantCodeAsync(1, 2, 250_000, "Opening balance");
        sent.Ok.Should().BeTrue();
        var code = Regex.Match(_bodies.Single(), @"letter-spacing:6px[^>]*>(\d{6})").Groups[1].Value;

        var wrong = await _credits.ApplyGrantAsync(1, 10, sent.Challenge!.ChallengeId, "000000");
        wrong.Ok.Should().BeFalse();
        (await _credits.GetBalanceAsync(2)).Balance.Should().Be(0);

        var outsider = await _credits.ApplyGrantAsync(2, 10, sent.Challenge.ChallengeId, code);
        outsider.Ok.Should().BeFalse();

        var ok = await _credits.ApplyGrantAsync(1, 10, sent.Challenge.ChallengeId, code);
        ok.Ok.Should().BeTrue();
        ok.Balance.Should().Be(250_000);

        var again = await _credits.ApplyGrantAsync(1, 10, sent.Challenge.ChallengeId, code);
        again.Ok.Should().BeFalse();
        (await _credits.GetBalanceAsync(2)).Balance.Should().Be(250_000);
    }

    [Fact]
    public async Task Charge_Deducts_AndMayGoNegative()
    {
        await _credits.ChargeAsync(1, 10, 2, 80_000, SiteCreditServiceKeys.AnnualSupport, "Support 2026");
        var balance = await _credits.GetBalanceAsync(2);
        balance.Balance.Should().Be(-80_000);

        var rows = await _credits.GetEntriesAsync(2);
        rows.Should().ContainSingle();
        rows[0].Kind.Should().Be((byte)SiteCreditKind.ServiceCharge);
        rows[0].ServiceKey.Should().Be(SiteCreditServiceKeys.AnnualSupport);

        var refused = await _credits.ChargeAsync(2, 10, 2, 10, SiteCreditServiceKeys.SharedSms, "no");
        refused.Ok.Should().BeFalse();
    }

    [Fact]
    public async Task OnlineTopUp_CreditsTheSiteOnce_AndNotTheCustomerWallet()
    {
        var started = await _credits.StartTopUpAsync(2, 11, 40_000, 5, "https://two.example/admin/site-credit/return");
        started.Success.Should().BeTrue();
        started.Authority.Should().Be("AUTH-1");

        var wallet = new Mock<IClientWalletService>(MockBehavior.Strict);
        var online = new OnlinePaymentService(
            new TestDbContextFactory(_db.Options),
            new PaymentGatewayProviderRegistry(new[] { _gateway }),
            new Mock<IOrderService>().Object,
            _ledger.Object,
            wallet.Object,
            _credits,
            NullLogger<OnlinePaymentService>.Instance);

        var first = await online.CompleteAsync(1, new GatewayCallback("AUTH-1", "OK", new Dictionary<string, string>()));
        first.Paid.Should().BeTrue();
        var second = await online.CompleteAsync(1, new GatewayCallback("AUTH-1", "OK", new Dictionary<string, string>()));
        second.AlreadyVerified.Should().BeTrue();

        (await _credits.GetBalanceAsync(2)).Balance.Should().Be(40_000);
        var entries = await _credits.GetEntriesAsync(2);
        entries.Should().ContainSingle(e => e.Kind == (byte)SiteCreditKind.OnlineTopUp && e.Amount == 40_000);

        await using var db = _db.NewContext();
        (await db.ClientWalletTransactions.CountAsync()).Should().Be(0);
        wallet.VerifyNoOtherCalls();
    }

    public void Dispose()
    {
        _cache.Dispose();
        _db.Dispose();
    }

    private static Website Site(int id, string address, string email) => new()
    {
        WebsiteID = id,
        TradeName = "Site " + id,
        BrandName = "Site " + id,
        WebsiteAddress = address,
        AuthCode = Guid.NewGuid(),
        Active = true,
        Manager = "M",
        Mobile = "09120000000",
        Email = email,
        RegisterDate = new DateOnly(2026, 1, 1),
        DefaultLanguageCode = "en",
        DefaultCurrencyCode = "IRR",
    };

    private sealed class FakeGateway : IPaymentGatewayProvider
    {
        public string Key => "Fake";
        public string DisplayName => "Fake";
        public bool IsIranian => true;
        public GatewayAmountUnit AmountUnit => GatewayAmountUnit.Major;
        public bool SupportsIbanShares => false;
        public bool RefundsEntireCharge => false;
        public bool IsConfigured(PaymentGatewayContext ctx) => true;

        public Task<GatewayInitiateResult> InitiateAsync(PaymentGatewayContext ctx, GatewayPaymentRequest request, CancellationToken ct = default) =>
            Task.FromResult(GatewayInitiateResult.Ok("https://pay.example/go", "AUTH-1"));

        public Task<GatewayVerifyResult> VerifyAsync(PaymentGatewayContext ctx, GatewayCallback callback, CancellationToken ct = default) =>
            Task.FromResult(GatewayVerifyResult.Ok("REF-1", callback.ExpectedAmount));

        public Task<GatewayRefundResult> RefundAsync(PaymentGatewayContext ctx, GatewayRefundRequest request, CancellationToken ct = default) =>
            Task.FromResult(GatewayRefundResult.NotSupported);
    }
}

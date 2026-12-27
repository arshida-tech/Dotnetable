using Dotnetable.Application;
using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Entities;
using Dotnetable.Domain.Enums;
using Dotnetable.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Dotnetable.Infrastructure.Services;

public sealed class SiteCreditService : ISiteCreditService
{
    /// <summary>Inactive customer used so a website-1 payment can exist without a real shopper.</summary>
    public const string BillingClientEmail = "site-credit@billing.invalid";

    private const decimal MaxAmount = 1_000_000_000m;

    private readonly IDbContextFactory<AppDbContext> _db;
    private readonly IPaymentGatewayProviderRegistry _gateways;
    private readonly IAdminOtpService _otp;
    private readonly IFinancialLedgerService _ledger;
    private readonly IMemoryCache _cache;
    private readonly ILogger<SiteCreditService> _logger;

    public SiteCreditService(
        IDbContextFactory<AppDbContext> db,
        IPaymentGatewayProviderRegistry gateways,
        IAdminOtpService otp,
        IFinancialLedgerService ledger,
        IMemoryCache cache,
        ILogger<SiteCreditService> logger)
    {
        _db = db;
        _gateways = gateways;
        _otp = otp;
        _ledger = ledger;
        _cache = cache;
        _logger = logger;
    }

    public async Task<SiteCreditBalanceDto> GetBalanceAsync(int websiteId, CancellationToken ct = default)
    {
        await using var db = await _db.CreateDbContextAsync(ct);
        var site = await db.Websites.AsNoTracking()
            .Where(w => w.WebsiteID == websiteId)
            .Select(w => new { w.TradeName })
            .FirstOrDefaultAsync(ct);
        var account = await db.SiteCreditAccounts.AsNoTracking()
            .Where(a => a.WebsiteID == websiteId)
            .Select(a => new { a.CurrencyCode, a.Balance })
            .FirstOrDefaultAsync(ct);
        if (account is not null)
            return new SiteCreditBalanceDto(websiteId, site?.TradeName ?? "", account.CurrencyCode, account.Balance, true);

        var (code, _, _) = await PlatformCurrencyAsync(db, ct);
        return new SiteCreditBalanceDto(websiteId, site?.TradeName ?? "", code, 0, false);
    }

    public async Task<IReadOnlyList<SiteCreditEntryDto>> GetEntriesAsync(int websiteId, int take = 50, CancellationToken ct = default)
    {
        take = Math.Clamp(take, 1, 200);
        await using var db = await _db.CreateDbContextAsync(ct);
        return await db.SiteCreditEntries.AsNoTracking()
            .Where(e => e.WebsiteID == websiteId)
            .OrderByDescending(e => e.SiteCreditEntryID)
            .Take(take)
            .Select(e => new SiteCreditEntryDto(
                e.SiteCreditEntryID, e.CreatedAtUtc, e.Kind, e.Amount, e.BalanceAfter, e.ServiceKey, e.Description, e.PaymentID))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<SiteCreditAccountRowDto>> ListAccountsAsync(CancellationToken ct = default)
    {
        await using var db = await _db.CreateDbContextAsync(ct);
        var (code, _, _) = await PlatformCurrencyAsync(db, ct);
        var accounts = await db.SiteCreditAccounts.AsNoTracking()
            .ToDictionaryAsync(a => a.WebsiteID, ct);
        var sites = await db.Websites.AsNoTracking()
            .Where(w => w.WebsiteID != AppConstants.MasterWebsiteId)
            .OrderBy(w => w.TradeName)
            .Select(w => new { w.WebsiteID, w.TradeName, w.WebsiteAddress, w.Active })
            .ToListAsync(ct);

        return sites.Select(w =>
        {
            accounts.TryGetValue(w.WebsiteID, out var account);
            return new SiteCreditAccountRowDto(
                w.WebsiteID, w.TradeName, w.WebsiteAddress, w.Active,
                account?.CurrencyCode ?? code, account?.Balance ?? 0);
        }).ToList();
    }

    public async Task<GatewayInitiateResult> StartTopUpAsync(
        int websiteId, int memberId, decimal amount, int gatewayId, string returnUrl, CancellationToken ct = default)
    {
        if (websiteId <= 0 || websiteId == AppConstants.MasterWebsiteId)
            return GatewayInitiateResult.Fail("Website 1 does not top up its own account.");
        if (memberId <= 0)
            return GatewayInitiateResult.Fail("Sign in again before adding credit.");
        var moneyError = ValidateAmount(amount);
        if (moneyError is not null)
            return GatewayInitiateResult.Fail(moneyError);
        if (!Uri.TryCreate(returnUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return GatewayInitiateResult.Fail("The return address must be an absolute URL.");

        await using var db = await _db.CreateDbContextAsync(ct);
        var site = await db.Websites.AsNoTracking().FirstOrDefaultAsync(w => w.WebsiteID == websiteId && w.Active, ct);
        if (site is null)
            return GatewayInitiateResult.Fail("Website not found.");

        var (currency, _, currencyError) = await PlatformCurrencyAsync(db, ct);
        if (currencyError is not null)
            return GatewayInitiateResult.Fail(currencyError);

        var existing = await db.SiteCreditAccounts.AsNoTracking()
            .Where(a => a.WebsiteID == websiteId)
            .Select(a => a.CurrencyCode)
            .FirstOrDefaultAsync(ct);
        if (existing is not null && !string.Equals(existing, currency, StringComparison.OrdinalIgnoreCase))
            return GatewayInitiateResult.Fail("This account uses a different currency than website 1.");

        var gatewayRow = await db.PaymentGateways.AsNoTracking()
            .FirstOrDefaultAsync(g => g.PaymentGatewayID == gatewayId
                                      && g.WebsiteID == AppConstants.MasterWebsiteId
                                      && g.IsActive, ct);
        if (gatewayRow is null)
            return GatewayInitiateResult.Fail("Payment gateway not found on website 1.");

        var provider = _gateways.Find(gatewayRow.Provider);
        if (provider is null)
            return GatewayInitiateResult.Fail($"Unknown payment gateway '{gatewayRow.Provider}'.");
        var gatewayContext = ToContext(gatewayRow);
        if (!provider.IsConfigured(gatewayContext))
            return GatewayInitiateResult.Fail($"{provider.DisplayName} is not fully configured.");

        var clientId = await EnsureBillingClientIdAsync(db, ct);
        var payment = new Payment
        {
            WebsiteID = AppConstants.MasterWebsiteId,
            OrderID = null,
            WebsiteClientID = clientId,
            Method = (byte)PaymentMethod.OnlineGateway,
            PaymentGatewayID = gatewayRow.PaymentGatewayID,
            Amount = decimal.Round(amount, 4, MidpointRounding.AwayFromZero),
            CurrencyCode = currency,
            ExchangeRateToUsd = string.Equals(currency, "USD", StringComparison.OrdinalIgnoreCase) ? 1 : 0,
            AmountUsd = string.Equals(currency, "USD", StringComparison.OrdinalIgnoreCase) ? amount : 0,
            Status = (byte)PaymentStatus.Pending,
            CreatedByMemberID = memberId,
            CreatedAt = DateTime.UtcNow,
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync(ct);

        var topUp = new SiteCreditTopUp
        {
            PaymentID = payment.PaymentID,
            WebsiteID = websiteId,
            MemberID = memberId,
            Amount = payment.Amount,
            CurrencyCode = currency,
            Status = (byte)SiteCreditTopUpStatus.Pending,
            CreatedAtUtc = DateTime.UtcNow,
        };
        db.SiteCreditTopUps.Add(topUp);
        await db.SaveChangesAsync(ct);

        GatewayInitiateResult result;
        try
        {
            // The admin return page is the payer's destination. The gateway's own callback URL is left
            // unused here so the person lands back in their panel, where the verify call runs.
            result = await provider.InitiateAsync(gatewayContext, new GatewayPaymentRequest(
                PaymentId: payment.PaymentID,
                Amount: payment.Amount,
                CurrencyCode: currency,
                OrderNumber: $"SC-{payment.PaymentID}",
                ReturnUrl: returnUrl,
                Description: $"Site credit {site.TradeName}",
                PayerEmail: site.Email,
                PayerMobile: site.Mobile), ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Site credit top-up failed to start for payment {PaymentId}", payment.PaymentID);
            result = GatewayInitiateResult.Fail("The payment gateway could not be reached.");
        }

        if (!result.Success || string.IsNullOrWhiteSpace(result.Authority))
        {
            payment.Status = (byte)PaymentStatus.Failed;
            topUp.Status = (byte)SiteCreditTopUpStatus.Failed;
            await db.SaveChangesAsync(ct);
            return result.Success ? GatewayInitiateResult.Fail("The gateway did not return a payment reference.") : result;
        }

        payment.GatewayAuthority = result.Authority.Length <= 256 ? result.Authority : result.Authority[..256];
        await db.SaveChangesAsync(ct);
        return result;
    }

    public async Task<SiteCreditMutationResult> CompleteTopUpAsync(
        int callerWebsiteId, bool callerIsMaster, string? authority, CancellationToken ct = default)
    {
        await using var db = await _db.CreateDbContextAsync(ct);
        var topUp = await FindTopUpAsync(db, callerWebsiteId, callerIsMaster, authority, ct);
        if (topUp is null)
            return new SiteCreditMutationResult(false, "No pending top-up matches this return.", 0);
        if (!callerIsMaster && topUp.WebsiteID != callerWebsiteId)
            return new SiteCreditMutationResult(false, "This payment belongs to another website.", 0);
        if (topUp.Status == (byte)SiteCreditTopUpStatus.Credited)
        {
            var balance = await db.SiteCreditAccounts.AsNoTracking()
                .Where(a => a.WebsiteID == topUp.WebsiteID)
                .Select(a => a.Balance)
                .FirstOrDefaultAsync(ct);
            return new SiteCreditMutationResult(true, null, balance);
        }

        var payment = topUp.Payment;
        if (payment.Status != (byte)PaymentStatus.Paid)
        {
            if (payment.PaymentGateway is null)
                return new SiteCreditMutationResult(false, "The gateway for this payment no longer exists.", 0);
            var provider = _gateways.Find(payment.PaymentGateway.Provider);
            if (provider is null)
                return new SiteCreditMutationResult(false, $"Unknown payment gateway '{payment.PaymentGateway.Provider}'.", 0);

            var callback = new GatewayCallback(payment.GatewayAuthority, null, new Dictionary<string, string>())
            {
                CurrencyCode = payment.CurrencyCode,
                ExpectedAmount = payment.Amount,
            };
            var verified = await provider.VerifyAsync(ToContext(payment.PaymentGateway), callback, ct);
            if (!verified.Paid)
                return new SiteCreditMutationResult(false, verified.Error ?? "The gateway has not confirmed this payment.", 0);
            if (verified.PaidAmount is decimal charged && Math.Abs(charged - payment.Amount) > 0.01m)
                return new SiteCreditMutationResult(false, "The amount confirmed by the gateway does not match this top-up.", 0);

            payment.Status = (byte)PaymentStatus.Paid;
            payment.PaidAt = DateTime.UtcNow;
            payment.GatewayRefNumber = Truncate(verified.ReferenceNumber, 100);
            payment.TrackingCode = Truncate(verified.CardMask, 100);
            if (verified.GatewayFee is decimal fee && fee > 0 && fee <= payment.Amount)
            {
                payment.GatewayFee = decimal.Round(fee, 4, MidpointRounding.AwayFromZero);
                payment.GatewayFeeOnMerchant = verified.GatewayFeeOnMerchant;
            }
            await db.SaveChangesAsync(ct);
            try { await _ledger.PostGatewayFeeAsync(payment.PaymentID, ct); }
            catch (Exception ex) { _logger.LogWarning(ex, "Gateway fee ledger failed for site credit payment {PaymentId}", payment.PaymentID); }
        }

        await ApplyVerifiedPaymentAsync(payment.PaymentID, ct);
        var after = await db.SiteCreditAccounts.AsNoTracking()
            .Where(a => a.WebsiteID == topUp.WebsiteID)
            .Select(a => a.Balance)
            .FirstOrDefaultAsync(ct);
        return new SiteCreditMutationResult(true, null, after);
    }

    public async Task<bool> IsSiteCreditPaymentAsync(int paymentId, CancellationToken ct = default)
    {
        await using var db = await _db.CreateDbContextAsync(ct);
        return await db.SiteCreditTopUps.AsNoTracking().AnyAsync(t => t.PaymentID == paymentId, ct);
    }

    public async Task ApplyVerifiedPaymentAsync(int paymentId, CancellationToken ct = default)
    {
        await using var db = await _db.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var topUp = await db.SiteCreditTopUps.FirstOrDefaultAsync(t => t.PaymentID == paymentId, ct);
        if (topUp is null || topUp.Status == (byte)SiteCreditTopUpStatus.Credited)
        {
            await tx.CommitAsync(ct);
            return;
        }

        var payment = await db.Payments.FirstOrDefaultAsync(p => p.PaymentID == paymentId, ct);
        if (payment is null || payment.Status != (byte)PaymentStatus.Paid)
        {
            await tx.CommitAsync(ct);
            return;
        }

        await PostAsync(db, topUp.WebsiteID, topUp.Amount, SiteCreditKind.OnlineTopUp, null,
            "Online top-up", payment.PaymentID, topUp.MemberID, topUp.CurrencyCode, ct);
        topUp.Status = (byte)SiteCreditTopUpStatus.Credited;
        topUp.CreditedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<SiteCreditGrantSendResult> SendGrantCodeAsync(
        int actorWebsiteId, int targetWebsiteId, decimal amount, string description, CancellationToken ct = default)
    {
        if (actorWebsiteId != AppConstants.MasterWebsiteId)
            return new SiteCreditGrantSendResult(false, "Only website 1 can add credit.", null);
        var moneyError = ValidateAmount(amount);
        if (moneyError is not null)
            return new SiteCreditGrantSendResult(false, moneyError, null);
        var text = NormalizeDescription(description);
        if (text is null)
            return new SiteCreditGrantSendResult(false, "Write what this credit is for.", null);

        await using var db = await _db.CreateDbContextAsync(ct);
        var site = await db.Websites.AsNoTracking()
            .Where(w => w.WebsiteID == targetWebsiteId && w.WebsiteID != AppConstants.MasterWebsiteId)
            .Select(w => new { w.TradeName })
            .FirstOrDefaultAsync(ct);
        if (site is null)
            return new SiteCreditGrantSendResult(false, "Choose a website other than website 1.", null);
        var (currency, _, currencyError) = await PlatformCurrencyAsync(db, ct);
        if (currencyError is not null)
            return new SiteCreditGrantSendResult(false, currencyError, null);

        var rounded = decimal.Round(amount, 4, MidpointRounding.AwayFromZero);
        AdminOtpChallenge challenge;
        try
        {
            challenge = await _otp.SendAsync(new AdminOtpSendRequest(
                AdminOtpPurposes.SiteCreditGrant,
                AdminOtpAudience.MasterSiteAdmin,
                targetWebsiteId,
                "Add site credit",
                $"{site.TradeName}: {rounded.ToString("0.####")} {currency}. {text}"), ct);
        }
        catch (InvalidOperationException ex)
        {
            return new SiteCreditGrantSendResult(false, ex.Message, null);
        }

        var draftKey = DraftKey(challenge.ChallengeId);
        if (challenge.NewlySent || _cache.Get(draftKey) is not GrantDraft)
        {
            _cache.Set(draftKey, new GrantDraft(targetWebsiteId, site.TradeName, rounded, currency, text),
                new MemoryCacheEntryOptions { AbsoluteExpiration = challenge.ExpiresAtUtc });
        }

        var draft = _cache.Get(draftKey) as GrantDraft
            ?? new GrantDraft(targetWebsiteId, site.TradeName, rounded, currency, text);
        return new SiteCreditGrantSendResult(true, null, new SiteCreditGrantChallengeDto(
            challenge.ChallengeId, draft.WebsiteId, draft.WebsiteName, draft.Amount, draft.CurrencyCode, draft.Description,
            challenge.SentTo, challenge.ExpiresAtUtc, challenge.NewlySent));
    }

    public async Task<SiteCreditMutationResult> ApplyGrantAsync(
        int actorWebsiteId, int actorMemberId, string challengeId, string code, CancellationToken ct = default)
    {
        if (actorWebsiteId != AppConstants.MasterWebsiteId)
            return new SiteCreditMutationResult(false, "Only website 1 can add credit.", 0);
        if (actorMemberId <= 0)
            return new SiteCreditMutationResult(false, "Sign in again before adding credit.", 0);
        if (string.IsNullOrWhiteSpace(challengeId) || _cache.Get(DraftKey(challengeId)) is not GrantDraft draft)
            return new SiteCreditMutationResult(false, "Send a confirmation code first.", 0);

        var verified = await _otp.VerifyAsync(
            challengeId.Trim(), (code ?? "").Trim(), AdminOtpPurposes.SiteCreditGrant, draft.WebsiteId, ct);
        if (verified.Status != AdminOtpVerifyStatus.Valid)
            return new SiteCreditMutationResult(false, OtpMessage(verified.Status), 0);

        _cache.Remove(DraftKey(challengeId));
        await using var db = await _db.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var balance = await PostAsync(db, draft.WebsiteId, draft.Amount, SiteCreditKind.ManualGrant, null,
            draft.Description, null, actorMemberId, draft.CurrencyCode, ct);
        await tx.CommitAsync(ct);
        return new SiteCreditMutationResult(true, null, balance);
    }

    public async Task<SiteCreditMutationResult> ChargeAsync(
        int actorWebsiteId, int actorMemberId, int targetWebsiteId, decimal amount, string serviceKey, string description,
        CancellationToken ct = default)
    {
        if (actorWebsiteId != AppConstants.MasterWebsiteId)
            return new SiteCreditMutationResult(false, "Only website 1 can bill a site.", 0);
        if (actorMemberId <= 0)
            return new SiteCreditMutationResult(false, "Sign in again before billing a site.", 0);
        if (targetWebsiteId <= 0 || targetWebsiteId == AppConstants.MasterWebsiteId)
            return new SiteCreditMutationResult(false, "Choose a website other than website 1.", 0);
        var moneyError = ValidateAmount(amount);
        if (moneyError is not null)
            return new SiteCreditMutationResult(false, moneyError, 0);
        var key = (serviceKey ?? "").Trim().ToLowerInvariant();
        if (!SiteCreditServiceKeys.IsKnown(key))
            return new SiteCreditMutationResult(false, "Choose a service.", 0);
        var text = NormalizeDescription(description);
        if (text is null)
            return new SiteCreditMutationResult(false, "Write what this charge is for.", 0);

        await using var db = await _db.CreateDbContextAsync(ct);
        var exists = await db.Websites.AsNoTracking().AnyAsync(w => w.WebsiteID == targetWebsiteId, ct);
        if (!exists)
            return new SiteCreditMutationResult(false, "Website not found.", 0);
        var (currency, _, currencyError) = await PlatformCurrencyAsync(db, ct);
        if (currencyError is not null)
            return new SiteCreditMutationResult(false, currencyError, 0);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var balance = await PostAsync(db, targetWebsiteId, -amount, SiteCreditKind.ServiceCharge, key,
            text, null, actorMemberId, currency, ct);
        await tx.CommitAsync(ct);
        return new SiteCreditMutationResult(true, null, balance);
    }

    private async Task<decimal> PostAsync(
        AppDbContext db, int websiteId, decimal signedAmount, SiteCreditKind kind, string? serviceKey,
        string description, int? paymentId, int? memberId, string currency, CancellationToken ct)
    {
        var amount = decimal.Round(signedAmount, 4, MidpointRounding.AwayFromZero);
        var account = await db.SiteCreditAccounts.FirstOrDefaultAsync(a => a.WebsiteID == websiteId, ct);
        if (account is null)
        {
            account = new SiteCreditAccount
            {
                WebsiteID = websiteId,
                CurrencyCode = currency,
                Balance = 0,
                UpdatedAtUtc = DateTime.UtcNow,
            };
            db.SiteCreditAccounts.Add(account);
        }

        account.Balance = decimal.Round(account.Balance + amount, 4, MidpointRounding.AwayFromZero);
        account.UpdatedAtUtc = DateTime.UtcNow;
        db.SiteCreditEntries.Add(new SiteCreditEntry
        {
            WebsiteID = websiteId,
            Amount = amount,
            BalanceAfter = account.Balance,
            Kind = (byte)kind,
            ServiceKey = serviceKey,
            Description = description,
            PaymentID = paymentId,
            MemberID = memberId,
            CreatedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);
        return account.Balance;
    }

    private static async Task<SiteCreditTopUp?> FindTopUpAsync(
        AppDbContext db, int callerWebsiteId, bool callerIsMaster, string? authority, CancellationToken ct)
    {
        var query = db.SiteCreditTopUps
            .Include(t => t.Payment)
            .ThenInclude(p => p.PaymentGateway);
        if (!string.IsNullOrWhiteSpace(authority))
        {
            var token = authority.Trim();
            return await query.FirstOrDefaultAsync(t => t.Payment.GatewayAuthority == token, ct);
        }

        if (callerIsMaster || callerWebsiteId <= 0)
            return null;
        return await query
            .Where(t => t.WebsiteID == callerWebsiteId && t.Status == (byte)SiteCreditTopUpStatus.Pending)
            .OrderByDescending(t => t.SiteCreditTopUpID)
            .FirstOrDefaultAsync(ct);
    }

    private static async Task<int> EnsureBillingClientIdAsync(AppDbContext db, CancellationToken ct)
    {
        var existing = await db.WebsiteClients
            .Where(c => c.WebsiteID == AppConstants.MasterWebsiteId && c.Email == BillingClientEmail)
            .Select(c => (int?)c.WebsiteClientID)
            .FirstOrDefaultAsync(ct);
        if (existing is int id)
            return id;

        var client = new WebsiteClient
        {
            WebsiteID = AppConstants.MasterWebsiteId,
            Email = BillingClientEmail,
            Givenname = "Site",
            Surname = "Credit",
            Active = false,
            RegisterDate = DateOnly.FromDateTime(DateTime.UtcNow),
            HashKey = Guid.NewGuid(),
        };
        db.WebsiteClients.Add(client);
        await db.SaveChangesAsync(ct);
        return client.WebsiteClientID;
    }

    private static async Task<(string Code, byte Digits, string? Error)> PlatformCurrencyAsync(AppDbContext db, CancellationToken ct)
    {
        var code = await db.Websites.AsNoTracking()
            .Where(w => w.WebsiteID == AppConstants.MasterWebsiteId)
            .Select(w => w.DefaultCurrencyCode)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(code))
            return ("", 0, "Website 1 has no default currency.");
        code = code.Trim().ToUpperInvariant();
        var digits = await db.Currencies.AsNoTracking()
            .Where(c => c.CurrencyCode == code)
            .Select(c => (byte?)c.DecimalDigits)
            .FirstOrDefaultAsync(ct) ?? (byte)0;
        return (code, digits, null);
    }

    private static string? ValidateAmount(decimal amount)
    {
        if (amount <= 0)
            return "Amount must be greater than zero.";
        if (amount > MaxAmount)
            return "Amount is too large.";
        return null;
    }

    private static string? NormalizeDescription(string? description)
    {
        var text = (description ?? "").Trim();
        if (text.Length == 0)
            return null;
        return text.Length <= 300 ? text : text[..300];
    }

    private static string OtpMessage(AdminOtpVerifyStatus status) => status switch
    {
        AdminOtpVerifyStatus.Expired => "That code has expired. Send a new one.",
        AdminOtpVerifyStatus.TooManyAttempts => "Too many wrong codes. Send a new one.",
        AdminOtpVerifyStatus.NotFound => "Send a confirmation code first.",
        _ => "The confirmation code is wrong.",
    };

    private static string DraftKey(string challengeId) => "site-credit-grant:" + challengeId;

    internal static PaymentGatewayContext ToContext(PaymentGateway row) => new()
    {
        PaymentGatewayID = row.PaymentGatewayID,
        WebsiteID = row.WebsiteID,
        Provider = row.Provider,
        SettingsJson = string.IsNullOrWhiteSpace(row.SettingsJSON) ? "{}" : row.SettingsJSON,
        MerchantId = row.MerchantID,
        ApiKey = row.ApiKey,
        ApiSecret = row.ApiSecret,
        IsSandbox = row.IsSandbox,
        CallbackUrl = row.CallbackUrl,
    };

    private static string? Truncate(string? value, int max) =>
        string.IsNullOrEmpty(value) ? null : (value.Length <= max ? value : value[..max]);

    private sealed record GrantDraft(int WebsiteId, string WebsiteName, decimal Amount, string CurrencyCode, string Description);
}

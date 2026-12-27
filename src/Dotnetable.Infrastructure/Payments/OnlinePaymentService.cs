using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Entities;
using Dotnetable.Domain.Enums;
using Dotnetable.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Dotnetable.Infrastructure.Payments;

/// <summary>Resolves a registered <see cref="IPaymentGatewayProvider"/> by its key.</summary>
public sealed class PaymentGatewayProviderRegistry : IPaymentGatewayProviderRegistry
{
    private readonly IReadOnlyList<IPaymentGatewayProvider> _providers;

    public PaymentGatewayProviderRegistry(IEnumerable<IPaymentGatewayProvider> providers) =>
        _providers = providers.ToList();

    public IReadOnlyList<IPaymentGatewayProvider> All => _providers;

    public IPaymentGatewayProvider? Find(string? key) =>
        string.IsNullOrWhiteSpace(key)
            ? null
            : _providers.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
}

/// <inheritdoc cref="IOnlinePaymentService" />
public sealed class OnlinePaymentService : IOnlinePaymentService
{
    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly IPaymentGatewayProviderRegistry _registry;
    private readonly IOrderService _orders;
    private readonly IFinancialLedgerService _ledger;
    private readonly IClientWalletService _wallet;
    private readonly ISiteCreditService _siteCredit;
    private readonly ILogger<OnlinePaymentService> _logger;

    public OnlinePaymentService(
        IDbContextFactory<AppDbContext> contextFactory,
        IPaymentGatewayProviderRegistry registry,
        IOrderService orders,
        IFinancialLedgerService ledger,
        IClientWalletService wallet,
        ISiteCreditService siteCredit,
        ILogger<OnlinePaymentService> logger)
    {
        _contextFactory = contextFactory;
        _registry = registry;
        _orders = orders;
        _ledger = ledger;
        _wallet = wallet;
        _siteCredit = siteCredit;
        _logger = logger;
    }

    public async Task<IReadOnlyList<PaymentGatewayInfo>> GetAvailableAsync(int websiteId, CancellationToken ct = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(ct);

        var rows = await context.PaymentGateways.AsNoTracking()
            .Where(g => g.WebsiteID == websiteId && g.IsActive)
            .OrderBy(g => g.SortOrder).ThenBy(g => g.PaymentGatewayID)
            .ToListAsync(ct);

        // A gateway missing its credentials is never offered: letting a customer pick it would send
        // them to a dead end mid-checkout.
        return rows
            .Select(row => (Row: row, Provider: _registry.Find(row.Provider)))
            .Where(x => x.Provider is not null && x.Provider.IsConfigured(ToContext(x.Row)))
            .Select(x => ToInfo(x.Row, x.Provider!))
            .ToList();
    }

    public async Task<GatewayInitiateResult> StartAsync(int websiteId, int clientId, int orderId, int gatewayId,
        string returnUrl, GatewayCard? card = null, CancellationToken ct = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(ct);

        var order = await context.Orders
            .Include(o => o.WebsiteClient)
            .FirstOrDefaultAsync(o => o.OrderID == orderId
                                      && o.WebsiteID == websiteId
                                      && o.WebsiteClientID == clientId, ct);

        if (order is null)
            return GatewayInitiateResult.Fail("Order not found.");

        if (order.Status != (byte)OrderStatus.PendingPayment)
            return GatewayInitiateResult.Fail("This order is not awaiting payment.");

        var gatewayRow = await context.PaymentGateways.AsNoTracking()
            .FirstOrDefaultAsync(g => g.PaymentGatewayID == gatewayId && g.WebsiteID == websiteId && g.IsActive, ct);

        if (gatewayRow is null)
            return GatewayInitiateResult.Fail("Payment gateway not found.");

        var provider = _registry.Find(gatewayRow.Provider);
        if (provider is null)
            return GatewayInitiateResult.Fail($"Unknown payment gateway '{gatewayRow.Provider}'.");

        var gatewayContext = ToContext(gatewayRow);
        if (!provider.IsConfigured(gatewayContext))
            return GatewayInitiateResult.Fail($"{provider.DisplayName} is not fully configured.");

        // The Payment row is created before the gateway call so an attempt that the payer abandons
        // still leaves a trace an admin can reconcile against the PSP's own dashboard.
        var payment = new Payment
        {
            WebsiteID = websiteId,
            OrderID = order.OrderID,
            WebsiteClientID = clientId,
            Method = (byte)PaymentMethod.OnlineGateway,
            PaymentGatewayID = gatewayRow.PaymentGatewayID,
            Amount = order.GrandTotal,
            CurrencyCode = order.CurrencyCode,
            ExchangeRateToUsd = order.ExchangeRateToUsd,
            AmountUsd = order.GrandTotalUsd,
            Status = (byte)PaymentStatus.Pending,
            CreatedAt = DateTime.UtcNow,
        };
        var reserved = await PaymentAttempt.RunAsync<bool>(_contextFactory, async db =>
        {
            if (!await db.Orders.AnyAsync(o => o.OrderID == orderId && o.WebsiteID == websiteId
                && o.WebsiteClientID == clientId && o.Status == (byte)OrderStatus.PendingPayment
                && o.GrandTotal == payment.Amount && o.GrandTotal > 0, ct)
                || await PaymentAttempt.IsBusyAsync(db, orderId, ct)) return false;
            payment.PaymentID = 0;
            db.Payments.Add(payment);
            await db.SaveChangesAsync(ct);
            return true;
        }, ok => ok, ct);
        if (!reserved) return GatewayInitiateResult.Fail("Payment is already in progress or the invoice has closed.");
        context.Attach(payment);

        var effectiveReturnUrl = string.IsNullOrWhiteSpace(gatewayRow.CallbackUrl) ? returnUrl : gatewayRow.CallbackUrl;

        var result = await provider.InitiateAsync(gatewayContext, new GatewayPaymentRequest(
            PaymentId: payment.PaymentID,
            Amount: order.GrandTotal,
            CurrencyCode: order.CurrencyCode,
            OrderNumber: order.OrderNumber,
            ReturnUrl: effectiveReturnUrl,
            Description: $"Order {order.OrderNumber}",
            PayerEmail: order.WebsiteClient?.Email,
            PayerMobile: order.WebsiteClient?.Cellphone,
            Card: card), ct);

        if (!result.Success || string.IsNullOrWhiteSpace(result.Authority))
        {
            payment.Status = (byte)PaymentStatus.Failed;
            await context.SaveChangesAsync(ct);
            _logger.LogWarning("Gateway {Provider} refused to start payment {PaymentId}: {Error}",
                provider.Key, payment.PaymentID, result.Error);
            return result;
        }

        // The authority is how the callback finds this row again — nothing else identifies it.
        payment.GatewayAuthority = result.Authority;
        await context.SaveChangesAsync(ct);

        return result;
    }

    public async Task<GatewayInitiateResult> StartWalletTopUpAsync(
        int websiteId, int clientId, decimal amount, string? currencyCode, int gatewayId, string returnUrl,
        CancellationToken ct = default)
    {
        if (amount <= 0)
            return GatewayInitiateResult.Fail("Amount must be greater than zero.");
        if (amount > 1_000_000_000m)
            return GatewayInitiateResult.Fail("Amount is too large.");

        await using var context = await _contextFactory.CreateDbContextAsync(ct);
        var website = await context.Websites.AsNoTracking().FirstOrDefaultAsync(w => w.WebsiteID == websiteId, ct);
        if (website is null)
            return GatewayInitiateResult.Fail("Website not found.");

        var code = string.IsNullOrWhiteSpace(currencyCode)
            ? website.DefaultCurrencyCode
            : currencyCode.Trim().ToUpperInvariant();
        if (code.Length > 3)
            code = code[..3];

        var enabled = await _wallet.GetEnabledWalletCurrenciesAsync(websiteId, ct);
        if (enabled.Count > 0 && enabled.All(c => !string.Equals(c.CurrencyCode, code, StringComparison.OrdinalIgnoreCase)))
            return GatewayInitiateResult.Fail("This currency is not enabled for the wallet.");

        var client = await context.WebsiteClients.AsNoTracking()
            .FirstOrDefaultAsync(c => c.WebsiteClientID == clientId && c.WebsiteID == websiteId, ct);
        if (client is null)
            return GatewayInitiateResult.Fail("Customer not found.");

        var gatewayRow = await context.PaymentGateways.AsNoTracking()
            .FirstOrDefaultAsync(g => g.PaymentGatewayID == gatewayId && g.WebsiteID == websiteId && g.IsActive, ct);
        if (gatewayRow is null)
            return GatewayInitiateResult.Fail("Payment gateway not found.");

        var provider = _registry.Find(gatewayRow.Provider);
        if (provider is null)
            return GatewayInitiateResult.Fail($"Unknown payment gateway '{gatewayRow.Provider}'.");
        var gatewayContext = ToContext(gatewayRow);
        if (!provider.IsConfigured(gatewayContext))
            return GatewayInitiateResult.Fail($"{provider.DisplayName} is not fully configured.");

        var payment = new Payment
        {
            WebsiteID = websiteId,
            OrderID = null,
            WebsiteClientID = clientId,
            Method = (byte)PaymentMethod.OnlineGateway,
            PaymentGatewayID = gatewayRow.PaymentGatewayID,
            Amount = amount,
            CurrencyCode = code,
            ExchangeRateToUsd = 1,
            AmountUsd = string.Equals(code, "USD", StringComparison.OrdinalIgnoreCase) ? amount : 0,
            Status = (byte)PaymentStatus.Pending,
            CreatedAt = DateTime.UtcNow,
        };
        context.Payments.Add(payment);
        await context.SaveChangesAsync(ct);

        var effectiveReturnUrl = string.IsNullOrWhiteSpace(gatewayRow.CallbackUrl) ? returnUrl : gatewayRow.CallbackUrl;
        var result = await provider.InitiateAsync(gatewayContext, new GatewayPaymentRequest(
            PaymentId: payment.PaymentID,
            Amount: amount,
            CurrencyCode: code,
            OrderNumber: $"W-{payment.PaymentID}",
            ReturnUrl: effectiveReturnUrl,
            Description: "Wallet top-up",
            PayerEmail: client.Email,
            PayerMobile: client.Cellphone), ct);

        if (!result.Success || string.IsNullOrWhiteSpace(result.Authority))
        {
            payment.Status = (byte)PaymentStatus.Failed;
            await context.SaveChangesAsync(ct);
            return result;
        }

        payment.GatewayAuthority = result.Authority;
        await context.SaveChangesAsync(ct);
        return result;
    }

    public async Task<GatewayVerifyResult> CompleteAsync(int websiteId, GatewayCallback callback,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(callback.Authority))
            return GatewayVerifyResult.Fail("The gateway response did not identify a payment.");

        await using var context = await _contextFactory.CreateDbContextAsync(ct);

        var payment = await context.Payments
            .Include(p => p.PaymentGateway)
            .FirstOrDefaultAsync(p => p.WebsiteID == websiteId && p.GatewayAuthority == callback.Authority, ct);

        if (payment is null)
            return await CompleteQuizAttemptAsync(context, websiteId, callback, ct);

        // Callbacks are retried by PSPs and re-opened by users pressing back. Answering from the
        // stored state rather than re-verifying is what stops a second callback from crediting the
        // order twice.
        if (payment.Status == (byte)PaymentStatus.Paid)
        {
            await CreditWalletTopUpAsync(context, payment, ct);
            return new GatewayVerifyResult(true, payment.GatewayRefNumber, null, null, null, AlreadyVerified: true);
        }
        if (payment.Status == (byte)PaymentStatus.Refunded)
            return GatewayVerifyResult.Fail("Payment has already been refunded.");

        if (payment.PaymentGateway is null)
            return GatewayVerifyResult.Fail("The gateway for this payment no longer exists.");

        var provider = _registry.Find(payment.PaymentGateway.Provider);
        if (provider is null)
            return GatewayVerifyResult.Fail($"Unknown payment gateway '{payment.PaymentGateway.Provider}'.");

        var result = await provider.VerifyAsync(ToContext(payment.PaymentGateway),
            callback with { CurrencyCode = payment.CurrencyCode, ExpectedAmount = payment.Amount }, ct);

        if (!result.Paid)
        {
            await FailPendingAsync(payment.PaymentID, ct);
            return result;
        }

        // The gateway confirmed a payment; check it is the payment we asked for. A mismatch means
        // either a gateway bug or a tampered amount, and either way the order must not be marked
        // paid on the strength of it.
        if (result.PaidAmount is decimal charged && Math.Abs(charged - payment.Amount) > 0.01m)
        {
            _logger.LogError(
                "Gateway {Provider} confirmed {Charged} for payment {PaymentId}, which is for {Expected}. " +
                "The order has not been marked paid.",
                provider.Key, charged, payment.PaymentID, payment.Amount);

            await FailPendingAsync(payment.PaymentID, ct);
            return GatewayVerifyResult.Fail("The amount confirmed by the gateway does not match this order.");
        }

        void Capture(Payment row)
        {
            row.Status = (byte)PaymentStatus.Paid;
            row.GatewayRefNumber = Truncate(result.ReferenceNumber, 100);
            row.TrackingCode = Truncate(result.CardMask, 100);
            row.PaidAt = DateTime.UtcNow;
            ApplyGatewayFee(row, result);
        }

        if (payment.OrderID is int orderId)
        {
            // The PSP call may outlive another callback or the admin closing the invoice.
            return await PaymentAttempt.RunAsync<GatewayVerifyResult>(_contextFactory, async db =>
            {
                var row = await db.Payments.Include(p => p.Order)
                    .SingleAsync(p => p.PaymentID == payment.PaymentID && p.WebsiteID == websiteId, ct);
                if (row.Status == (byte)PaymentStatus.Paid)
                    return result with { AlreadyVerified = true };
                if (row.Status == (byte)PaymentStatus.Refunded || row.Order == null
                    || row.Order.Status != (byte)OrderStatus.PendingPayment
                    || row.Order.WebsiteID != websiteId || row.Order.WebsiteClientID != row.WebsiteClientID
                    || row.Order.GrandTotal != row.Amount || row.Order.CurrencyCode != row.CurrencyCode
                    || await db.Payments.AnyAsync(p => p.OrderID == orderId && p.Status == (byte)PaymentStatus.Paid, ct))
                {
                    _logger.LogError("Verified payment {PaymentId} for closed or changed order {OrderId} requires reconciliation. PSP reference {Reference}",
                        row.PaymentID, orderId, result.ReferenceNumber);
                    return GatewayVerifyResult.Fail("Payment requires manual review. Contact the store before paying again.");
                }
                Capture(row);
                await db.SaveChangesAsync(ct);
                if (!await _orders.TransitionStatusAsync(orderId, OrderStatus.Paid, memberId: null,
                    note: $"Paid online via {provider.DisplayName} (ref {result.ReferenceNumber}).", ct))
                    return GatewayVerifyResult.Fail("Could not confirm the order. Contact the store.");
                await _ledger.PostOrderPaidBreakdownAsync(orderId, row.PaymentID, null, ct);
                return result;
            }, r => r.Paid, ct);
        }

        Capture(payment);
        await context.SaveChangesAsync(ct);
        try { await _ledger.PostGatewayFeeAsync(payment.PaymentID, ct); }
        catch (Exception ex) { _logger.LogWarning(ex, "Gateway fee ledger failed for payment {PaymentId}", payment.PaymentID); }
        await CreditWalletTopUpAsync(context, payment, ct);

        var quizAttempt = await context.QuizAttempts.FirstOrDefaultAsync(a => a.PaymentID == payment.PaymentID, ct);
        if (quizAttempt is not null)
        {
            MarkQuizAttemptPaid(quizAttempt, result.ReferenceNumber);
            await context.SaveChangesAsync(ct);
        }

        return result;
    }

    private Task<bool> FailPendingAsync(int paymentId, CancellationToken ct) =>
        PaymentAttempt.RunAsync<bool>(_contextFactory, async db =>
        {
            var row = await db.Payments.SingleAsync(p => p.PaymentID == paymentId, ct);
            if (row.Status != (byte)PaymentStatus.Pending) return false;
            row.Status = (byte)PaymentStatus.Failed;
            await db.SaveChangesAsync(ct);
            return true;
        }, ok => ok, ct);

    /// <summary>
    /// Credits a verified online payment that has no order. A quiz fee uses the same shape and is left alone.
    /// A second callback finds the wallet row already stored on the payment.
    /// </summary>
    private async Task CreditWalletTopUpAsync(AppDbContext context, Payment payment, CancellationToken ct)
    {
        if (payment.OrderID is not null || payment.Method != (byte)PaymentMethod.OnlineGateway)
            return;
        if (payment.Status != (byte)PaymentStatus.Paid)
            return;
        if (await _siteCredit.IsSiteCreditPaymentAsync(payment.PaymentID, ct))
        {
            await _siteCredit.ApplyVerifiedPaymentAsync(payment.PaymentID, ct);
            return;
        }
        if (await context.QuizAttempts.AnyAsync(a => a.PaymentID == payment.PaymentID, ct))
            return;
        if (payment.ClientWalletTransactionID is not null)
            return;

        var existing = await context.ClientWalletTransactions.AsNoTracking()
            .Where(t => t.WebsiteID == payment.WebsiteID
                        && t.SourceType == (byte)ClientWalletSourceType.Payment
                        && t.SourceId == payment.PaymentID
                        && t.Type == (byte)ClientWalletTransactionType.CustomerDeposit)
            .Select(t => (int?)t.ClientWalletTransactionID)
            .FirstOrDefaultAsync(ct);
        if (existing is int found)
        {
            payment.ClientWalletTransactionID = found;
            await context.SaveChangesAsync(ct);
            return;
        }

        try
        {
            var tx = await _wallet.ApplyAsync(
                payment.WebsiteID, payment.WebsiteClientID,
                (byte)ClientWalletTransactionType.CustomerDeposit, payment.Amount,
                (byte)ClientWalletSourceType.Payment, payment.PaymentID,
                "Wallet top-up", null, payment.CurrencyCode, ct);
            payment.ClientWalletTransactionID = tx.ClientWalletTransactionID;
            await context.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Wallet top-up credit failed for payment {PaymentId}", payment.PaymentID);
        }
    }

    /// <summary>
    /// A test's private-answer fee is not an order. When the gateway sends the payer to the shared
    /// callback, the sitting is found by the authority stored on it.
    /// </summary>
    private async Task<GatewayVerifyResult> CompleteQuizAttemptAsync(
        AppDbContext context, int websiteId, GatewayCallback callback, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(callback.Authority))
            return GatewayVerifyResult.Fail("No pending payment matches this gateway response.");

        var attempt = await context.QuizAttempts
            .Include(a => a.PaymentGateway)
            .Include(a => a.Payment)
            .FirstOrDefaultAsync(a => a.WebsiteID == websiteId && a.GatewayAuthority == callback.Authority, ct);
        if (attempt is null)
            return GatewayVerifyResult.Fail("No pending payment matches this gateway response.");

        if (attempt.PrivateReviewStatus is (byte)QuizPrivateReviewStatus.PaidAwaitingAnswer
            or (byte)QuizPrivateReviewStatus.Delivered)
            return new GatewayVerifyResult(true, attempt.GatewayRef, null, null, null, AlreadyVerified: true);

        if (attempt.PaymentGateway is null)
            return GatewayVerifyResult.Fail("The gateway for this payment no longer exists.");

        var provider = _registry.Find(attempt.PaymentGateway.Provider);
        if (provider is null)
            return GatewayVerifyResult.Fail($"Unknown payment gateway '{attempt.PaymentGateway.Provider}'.");

        var result = await provider.VerifyAsync(ToContext(attempt.PaymentGateway),
            callback with { CurrencyCode = attempt.Payment?.CurrencyCode, ExpectedAmount = attempt.Payment?.Amount ?? attempt.PrivateReviewFee }, ct);
        if (!result.Paid)
            return result;

        if (result.PaidAmount is decimal charged && Math.Abs(charged - attempt.PrivateReviewFee) > 0.01m)
            return GatewayVerifyResult.Fail("The amount confirmed by the gateway does not match this request.");

        MarkQuizAttemptPaid(attempt, result.ReferenceNumber);
        if (attempt.Payment is not null)
            ApplyGatewayFee(attempt.Payment, result);
        await context.SaveChangesAsync(ct);
        if (attempt.Payment is { PaymentID: > 0, OrderID: null })
        {
            try { await _ledger.PostGatewayFeeAsync(attempt.Payment.PaymentID, ct); }
            catch (Exception ex) { _logger.LogWarning(ex, "Gateway fee ledger failed for payment {PaymentId}", attempt.Payment.PaymentID); }
        }
        return result;
    }

    private static void MarkQuizAttemptPaid(QuizAttempt attempt, string? reference)
    {
        if (attempt.PrivateReviewStatus is (byte)QuizPrivateReviewStatus.PaidAwaitingAnswer
            or (byte)QuizPrivateReviewStatus.Delivered)
            return;

        attempt.PrivateReviewStatus = (byte)QuizPrivateReviewStatus.PaidAwaitingAnswer;
        attempt.PaidAt ??= DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(reference))
            attempt.GatewayRef = reference.Length <= 100 ? reference : reference[..100];
        if (attempt.Payment is not null && attempt.Payment.Status != (byte)PaymentStatus.Paid)
        {
            attempt.Payment.Status = (byte)PaymentStatus.Paid;
            attempt.Payment.PaidAt = DateTime.UtcNow;
            attempt.Payment.GatewayRefNumber = attempt.GatewayRef;
        }
    }

    private static PaymentGatewayContext ToContext(PaymentGateway row) => new()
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

    private static PaymentGatewayInfo ToInfo(PaymentGateway row, IPaymentGatewayProvider provider) => new()
    {
        PaymentGatewayID = row.PaymentGatewayID,
        Provider = row.Provider,
        ProviderDisplayName = provider.DisplayName,
        Name = row.Name,
        IsSandbox = row.IsSandbox,
        IsActive = row.IsActive,
        SortOrder = row.SortOrder,
        IsConfigured = true,
    };

    private static void ApplyGatewayFee(Payment payment, GatewayVerifyResult result)
    {
        if (result.GatewayFee is not decimal fee || fee <= 0 || fee > payment.Amount) return;
        payment.GatewayFee = decimal.Round(fee, 4, MidpointRounding.AwayFromZero);
        payment.GatewayFeeOnMerchant = result.GatewayFeeOnMerchant;
    }

    private static string? Truncate(string? value, int max) =>
        string.IsNullOrEmpty(value) ? null : (value.Length <= max ? value : value[..max]);
}

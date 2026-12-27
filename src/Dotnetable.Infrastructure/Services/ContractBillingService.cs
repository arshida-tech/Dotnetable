using Dotnetable.Application;
using Dotnetable.Application.Authorization;
using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Entities;
using Dotnetable.Domain.Enums;
using Dotnetable.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dotnetable.Infrastructure.Services;

public sealed class ContractBillingService(
    IDbContextFactory<AppDbContext> factory, IAgencyContractService contracts,
    IPaymentGatewayProviderRegistry gateways, IAdminNotificationService notifications,
    ILogger<ContractBillingService> logger) : IContractBillingService
{
    private const int Master = AppConstants.MasterWebsiteId;
    private const byte Pending = (byte)PaymentStatus.Pending;
    private const byte Paid = (byte)PaymentStatus.Paid;
    private const string Unavailable = "This invoice is unavailable or has no outstanding balance.";

    private static Task<bool> IsMember(AppDbContext db, int site, int member, CancellationToken ct) =>
        db.Members.AnyAsync(m => m.WebsiteID == site && m.MemberID == member && m.Active, ct);

    // Only offer hosted gateways which verify using the authority saved at initiation.
    private IPaymentGatewayProvider? Provider(PaymentGateway gateway, string currency)
    {
        if (gateway.WebsiteID != Master || gateway.Provider is not
            ("Zarinpal" or "Zibal" or "IdPay" or "NextPay" or "PayIr" or "Stripe" or "PayPal")) return null;
        var provider = gateways.Find(gateway.Provider);
        if (provider is null || !provider.IsConfigured(SiteCreditService.ToContext(gateway))) return null;
        if (provider.IsIranian != (currency is "IRR" or "IRT")) return null;
        return provider;
    }

    public async Task<ContractInvoice?> InvoiceAsync(int contractId, int websiteId, int memberId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        if (!await IsMember(db, websiteId, memberId, ct)) return null;
        var contract = await db.AgencyContracts.AsNoTracking().Include(c => c.ClientWebsite)
            .SingleOrDefaultAsync(c => c.AgencyContractID == contractId && (websiteId == Master || c.ClientWebsiteID == websiteId)
                && c.Status != (byte)AgencyContractStatus.Draft && c.Status != (byte)AgencyContractStatus.Cancelled, ct);
        if (contract is null) return null;
        var issuer = await db.Websites.AsNoTracking().SingleAsync(w => w.WebsiteID == Master, ct);
        var invoice = await db.VatInvoices.AsNoTracking().FirstOrDefaultAsync(v => v.WebsiteID == Master
            && v.AgencyContractID == contractId && v.Direction == (byte)VatInvoiceDirection.Issued, ct);
        var available = await db.PaymentGateways.AsNoTracking().Where(g => g.WebsiteID == Master && g.IsActive)
            .OrderBy(g => g.SortOrder).ToListAsync(ct);
        var online = available.Where(g => Provider(g, contract.SaleCurrencyCode) != null)
            .Select(g => new ContractPaymentOption(g.PaymentGatewayID, g.Name)).ToList();
        var accounts = await db.BankAccounts.AsNoTracking()
            .Where(a => a.WebsiteID == Master && a.IsActive && a.IsForOfflinePayment)
            .Select(a => new { a.BankAccountID, a.Title, a.OwnerName, a.IBAN, a.AccountNumber, a.CardNumber }).ToListAsync(ct);
        var bank = accounts.Select(a => new ContractPaymentOption(a.BankAccountID,
            string.Join(" · ", new[] { a.Title, a.OwnerName, a.IBAN, a.AccountNumber, a.CardNumber }
                .Where(x => !string.IsNullOrWhiteSpace(x))))).ToList();
        var history = await db.AgencyContractPayments.AsNoTracking()
            .Where(p => p.Installment.AgencyContractID == contractId)
            .OrderByDescending(p => p.AgencyContractPaymentID)
            .Select(p => new ContractPaymentItem(p.AgencyContractPaymentID, p.AgencyContractInstallmentID,
                p.Amount, (PaymentStatus)p.Status, p.CreatedAt, p.Gateway != null ? p.Gateway.Name : p.BankAccount!.Title,
                p.Reference, p.BankAccountID != null, p.PaymentGatewayID != null && p.ReviewedAt != null)).ToListAsync(ct);
        // Non-tax contracts use their immutable contract number as the commercial invoice number.
        return new(invoice?.InvoiceNumber ?? contract.ContractNumber,
            invoice?.OurName ?? issuer.SellerLegalName ?? issuer.TradeName, issuer.WebsiteAddress,
            invoice?.OtherName ?? contract.ClientWebsite.TradeName, contract.StartDate, online, bank, history);
    }

    private static async Task<AgencyContractInstallment?> Payable(AppDbContext db, int site, int member, int id, CancellationToken ct)
    {
        if (site == Master || !await IsMember(db, site, member, ct)) return null;
        var row = await db.AgencyContractInstallments.Include(i => i.AgencyContract).ThenInclude(c => c.ClientWebsite)
            .SingleOrDefaultAsync(i => i.AgencyContractInstallmentID == id && i.AgencyContract.ClientWebsiteID == site
                && i.AgencyContract.Status == (byte)AgencyContractStatus.Active
                && (i.Status == (byte)AgencyInstallmentStatus.Open || i.Status == (byte)AgencyInstallmentStatus.Partial), ct);
        if (row is null || row.Amount <= row.PaidAmount) return null;
        return await PendingPayments(db).AnyAsync(p => p.AgencyContractInstallmentID == id, ct) ? null : row;
    }

    internal static IQueryable<AgencyContractPayment> PendingPayments(AppDbContext db)
    {
        var cutoff = DateTime.UtcNow.AddMinutes(-20);
        return db.AgencyContractPayments.Where(p => p.Status == Pending
            && (p.BankAccountID != null || p.ReviewedAt != null || p.CreatedAt > cutoff));
    }

    private static Task LockInstallmentAsync(AppDbContext db, int id, CancellationToken ct) =>
        db.AgencyContractInstallments.Where(i => i.AgencyContractInstallmentID == id)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.PaidAmount, i => i.PaidAmount), ct);

    // Serialize the short reservation against other tabs, without holding a lock during PSP calls.
    private static Task<bool> ReserveAsync(AppDbContext db, AgencyContractPayment payment, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var id = payment.AgencyContractInstallmentID;
            await LockInstallmentAsync(db, id, ct);
            var current = await db.AgencyContractInstallments.AsNoTracking().Include(i => i.AgencyContract)
                .SingleAsync(i => i.AgencyContractInstallmentID == id, ct);
            if (current.AgencyContract.Status != (byte)AgencyContractStatus.Active
                || (current.Status != (byte)AgencyInstallmentStatus.Open && current.Status != (byte)AgencyInstallmentStatus.Partial)
                || current.Amount - current.PaidAmount != payment.Amount
                || await PendingPayments(db).AnyAsync(p => p.AgencyContractInstallmentID == id, ct)) return false;
            db.AgencyContractPayments.Add(payment);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return true;
        });

    private static AgencyContractPayment Attempt(AgencyContractInstallment row, int member) => new()
    {
        AgencyContractInstallmentID = row.AgencyContractInstallmentID, CreatedByMemberID = member,
        CreatedAt = DateTime.UtcNow, ReturnKey = Guid.NewGuid(), Amount = row.Amount - row.PaidAmount,
        CurrencyCode = row.AgencyContract.SaleCurrencyCode, Status = Pending
    };

    public async Task<GatewayInitiateResult> StartAsync(int websiteId, int memberId, int installmentId, int gatewayId,
        string returnBase, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await Payable(db, websiteId, memberId, installmentId, ct);
        if (row is null) return GatewayInitiateResult.Fail(Unavailable);
        var gateway = await db.PaymentGateways.SingleOrDefaultAsync(g => g.WebsiteID == Master
            && g.PaymentGatewayID == gatewayId && g.IsActive, ct);
        if (gateway is null || Provider(gateway, row.AgencyContract.SaleCurrencyCode) is not { } provider)
            return GatewayInitiateResult.Fail("Gateway unavailable for this currency.");
        var payment = Attempt(row, memberId);
        payment.PaymentGatewayID = gatewayId;
        if (!await ReserveAsync(db, payment, ct)) return GatewayInitiateResult.Fail(Unavailable);
        var client = row.AgencyContract.ClientWebsite;
        var request = new GatewayPaymentRequest(payment.AgencyContractPaymentID, payment.Amount, payment.CurrencyCode,
            $"AC-P-{payment.AgencyContractPaymentID}", $"{returnBase.TrimEnd('/')}/{payment.ReturnKey:N}",
            $"Invoice {row.AgencyContract.ContractNumber}", client.Email, client.Mobile);
        GatewayInitiateResult result;
        try
        {
            result = await provider.InitiateAsync(SiteCreditService.ToContext(gateway), request, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Gateway initiation failed for invoice payment {Payment}", payment.AgencyContractPaymentID);
            result = GatewayInitiateResult.Fail("Gateway unavailable.");
        }
        if (!result.Success || string.IsNullOrWhiteSpace(result.Authority) || result.Authority.Length > 256
            || result.Method != "GET" || !Uri.TryCreate(result.RedirectUrl, UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps)
        {
            payment.Status = (byte)PaymentStatus.Failed;
            await db.SaveChangesAsync(ct);
            return GatewayInitiateResult.Fail(result.Error ?? "Invalid gateway redirect.");
        }
        payment.Authority = result.Authority;
        await db.SaveChangesAsync(ct);
        return result;
    }

    public async Task<ContractPaymentResult> VerifyAsync(Guid key, string? status, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var p = await db.AgencyContractPayments.AsNoTracking().Include(x => x.Installment).Include(x => x.Gateway)
            .SingleOrDefaultAsync(x => x.ReturnKey == key && x.PaymentGatewayID != null, ct);
        if (p?.Gateway is null || string.IsNullOrEmpty(p.Authority)) return new(false, Unavailable);
        var id = p.Installment.AgencyContractID;
        if (p.Status == Paid) return new(true, null, id);
        if (p.Status == Pending && p.ReviewedAt != null)
            return await ApplyAsync(p.AgencyContractPaymentID, null, true, ct);
        if (p.Status != Pending || Provider(p.Gateway, p.CurrencyCode) is not { } provider)
            return new(false, Unavailable, id);
        var values = new Dictionary<string, string>
        {
            ["Status"] = status ?? "",
            ["order_id"] = $"AC-P-{p.AgencyContractPaymentID}",
            ["amount"] = (p.CurrencyCode == "IRT" ? p.Amount * 10 : p.Amount).ToString("0", System.Globalization.CultureInfo.InvariantCulture)
        };
        var callback = new GatewayCallback(p.Authority, status, values) { ExpectedAmount = p.Amount, CurrencyCode = p.CurrencyCode };
        var verified = await provider.VerifyAsync(SiteCreditService.ToContext(p.Gateway), callback, ct);
        if (!verified.Paid || verified.PaidAmount is decimal amount && amount != p.Amount)
            return new(false, "Payment was not confirmed for the requested amount.", id);
        // Record bank confirmation independently. A closed fiscal period must never invite another charge.
        var reference = verified.ReferenceNumber;
        if (reference?.Length > 150) reference = reference[..150];
        await db.AgencyContractPayments.Where(x => x.ReturnKey == key && x.Status == Pending && x.ReviewedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.ReviewedAt, DateTime.UtcNow)
                .SetProperty(x => x.Reference, reference), ct);
        var result = await ApplyAsync(p.AgencyContractPaymentID, null, true, ct);
        if (!result.Success && result.ContractId > 0)
        {
            var contract = await db.AgencyContracts.AsNoTracking().SingleAsync(c => c.AgencyContractID == id, ct);
            await NotifyAsync(contract, true, "Gateway confirmed payment. Accounting review required.", ct);
        }
        return result;
    }

    public async Task<ContractPaymentResult> RetryPostingAsync(int reviewerId, int paymentId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        if (!await IsMember(db, Master, reviewerId, ct)) return new(false, Unavailable);
        return await ApplyAsync(paymentId, null, true, ct);
    }

    public async Task<ContractPaymentResult> SubmitAsync(int websiteId, int memberId, int installmentId, int accountId,
        string reference, byte[] image, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var row = await Payable(db, websiteId, memberId, installmentId, ct);
        if (row is null) return new(false, Unavailable);
        if (!await db.BankAccounts.AnyAsync(a => a.WebsiteID == Master && a.BankAccountID == accountId
                && a.IsActive && a.IsForOfflinePayment, ct)) return new(false, "Bank account unavailable.");
        if (string.IsNullOrWhiteSpace(reference) || reference.Length > 100 || image.Length is 0 or > 5242880)
            return new(false, "Enter a bank reference and attach a JPEG or PNG up to 5 MB.");
        using var codec = SKCodec.Create(new MemoryStream(image));
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png)
            || (long)codec.Info.Width * codec.Info.Height > 16000000)
            return new(false, "Invalid receipt image.");
        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null) return new(false, "Invalid receipt image.");
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 88);
        var payment = Attempt(row, memberId);
        payment.BankAccountID = accountId;
        payment.Reference = reference.Trim();
        payment.ReceiptJpeg = jpeg.ToArray();
        if (!await ReserveAsync(db, payment, ct)) return new(false, Unavailable);
        await NotifyAsync(row.AgencyContract, true, "Bank receipt awaiting review", ct);
        return new(true, null, row.AgencyContractID);
    }

    public async Task<byte[]?> ReceiptAsync(int reviewerId, int paymentId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        if (!await IsMember(db, Master, reviewerId, ct)) return null;
        return await db.AgencyContractPayments.Where(p => p.AgencyContractPaymentID == paymentId && p.BankAccountID != null)
            .Select(p => p.ReceiptJpeg).SingleOrDefaultAsync(ct);
    }

    public async Task<ContractPaymentResult> ReviewAsync(int reviewerId, int paymentId, bool approve, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        if (!await IsMember(db, Master, reviewerId, ct)) return new(false, Unavailable);
        return await ApplyAsync(paymentId, reviewerId, approve, ct);
    }

    private async Task<ContractPaymentResult> ApplyAsync(int paymentId, int? reviewerId, bool approve, CancellationToken ct)
    {
        await using var strategyDb = await factory.CreateDbContextAsync(ct);
        AgencyContract? changed = null;
        var result = await strategyDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            using var ambient = AmbientDbContext.Use(db);
            // Claim a pending payment exactly once. Ledger, journal and balance commit with the claim.
            var status = approve ? Paid : (byte)PaymentStatus.Rejected;
            var claimed = await db.AgencyContractPayments.Where(p => p.AgencyContractPaymentID == paymentId
                    && p.Status == Pending && (reviewerId.HasValue ? p.BankAccountID != null
                        : p.PaymentGatewayID != null && p.ReviewedAt != null))
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.Status, status), ct);
            if (claimed == 0) return new ContractPaymentResult(false, "Payment already processed or unavailable.");
            var payment = await db.AgencyContractPayments.SingleAsync(p => p.AgencyContractPaymentID == paymentId, ct);
            var id = payment.AgencyContractInstallmentID;
            await LockInstallmentAsync(db, id, ct);
            var row = await db.AgencyContractInstallments.Include(i => i.AgencyContract)
                .SingleAsync(i => i.AgencyContractInstallmentID == id, ct);
            if (approve)
            {
                if (row.Amount - row.PaidAmount != payment.Amount || payment.CurrencyCode != row.AgencyContract.SaleCurrencyCode)
                    return new ContractPaymentResult(false, "Balance changed. Reconcile this payment with site 1.", row.AgencyContractID);
                var paidOn = DateOnly.FromDateTime(payment.ReviewedAt is DateTime confirmed
                    ? DateTime.SpecifyKind(confirmed, DateTimeKind.Utc).ToLocalTime() : DateTime.Today);
                var posted = await contracts.RecordPaymentAsync(id, payment.Amount, paidOn,
                    null, reviewerId ?? 0, ct);
                if (!posted.Success) return new ContractPaymentResult(false, posted.Error, row.AgencyContractID);
            }
            payment.ReviewedAt ??= DateTime.UtcNow;
            payment.ReviewedByMemberID = reviewerId;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            changed = row.AgencyContract;
            return new ContractPaymentResult(true, null, row.AgencyContractID);
        });
        if (result.Success && changed != null)
            await NotifyAsync(changed, false, approve ? "Invoice payment confirmed" : "Bank receipt rejected", ct);
        return result;
    }

    private async Task NotifyAsync(AgencyContract contract, bool review, string title, CancellationToken ct)
    {
        try
        {
            var url = $"/finance/contracts/{contract.AgencyContractID}";
            var message = $"{contract.ContractNumber} · {contract.Title}";
            if (review)
                await notifications.NotifyRoleAsync(Master, [RoleKeys.PaymentsVerify], AdminNotificationType.AgencyContractPayment,
                    title, message, url, contract.AgencyContractID, ct);
            else
                await notifications.NotifySiteAdminsAsync(contract.ClientWebsiteID, AdminNotificationType.AgencyContractPayment,
                    title, message, url, contract.AgencyContractID, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Invoice notification failed for {ContractId}", contract.AgencyContractID);
        }
    }
}

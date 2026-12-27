using Dotnetable.Domain.Entities;
using Dotnetable.Application.Authorization;
using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Dotnetable.Hosting;

namespace Dotnetable.API.Controllers;

/// <summary>Customer-facing payment actions: pay an order with wallet balance, or submit an
/// already-uploaded bank-transfer receipt for manual admin verification.</summary>
[Authorize(Policy = RoleKeys.ClientPurchase)]
[EnableRateLimiting(RateLimiting.CheckoutPolicy)]
public class PaymentsController : BaseController
{
    private readonly IPaymentService _paymentService;
    private readonly IWebsiteService _websiteService;
    private readonly IBankAccountService _bankAccounts;
    private readonly IFileService _files;
    private readonly IStorageSettingService _storageSettings;
    private readonly IOnlinePaymentService _online;

    public PaymentsController(
        IPaymentService paymentService, IWebsiteService websiteService, IBankAccountService bankAccounts,
        IFileService files, IStorageSettingService storageSettings, IOnlinePaymentService online)
    {
        _paymentService = paymentService;
        _websiteService = websiteService;
        _bankAccounts = bankAccounts;
        _files = files;
        _storageSettings = storageSettings;
        _online = online;
    }

    /// <summary>Uploads a bank-transfer receipt image into the media library and returns its file id,
    /// for use with <see cref="SubmitReceipt"/>. Uses the website's first active storage backend.</summary>
    [HttpPost("receipt-upload")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> UploadReceipt(IFormFile file, CancellationToken ct = default)
    {
        var website = await ResolveWebsiteAsync(_websiteService, ct);
        if (website is null) return NotFound(new { message = "Website could not be resolved." });
        var (id, error) = await SaveReceiptAsync(website, CurrentClientId, file, ct);
        return id is null ? BadRequest(new { message = error }) : Ok(new { fileId = id });
    }

    private async Task<(int? FileId, string? Error)> SaveReceiptAsync(Website website, int clientId, IFormFile file, CancellationToken ct)
    {
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (file.Length is <= 0 or > 10000000 || ext is not (".png" or ".jpg" or ".jpeg" or ".webp"))
            return (null, "Upload a PNG, JPEG or WebP receipt up to 10 MB.");

        var storages = await _storageSettings.GetActiveForWebsiteAsync(website.WebsiteID, ct);
        var storage = storages.FirstOrDefault();
        if (storage is null) return (null, "No storage backend is configured for this website.");

        await using var stream = file.OpenReadStream();
        try
        {
            var record = await _files.UploadAsync(new FileUploadRequest
            {
                WebsiteID = website.WebsiteID,
                StorageSettingID = storage.WebsiteStorageSettingsID,
                Content = stream,
                OriginalFileName = "receipt" + ext,
                MimeType = ext switch { ".png" => "image/png", ".webp" => "image/webp", _ => "image/jpeg" },
                KeepOriginalFormat = true,
                Title = $"Payment receipt #{clientId}",
            }, ct);
            return (record.FileRecordID, null);
        }
        catch (InvalidOperationException) { return (null, "Receipt image could not be saved. Check file size and format."); }
    }

    /// <summary>The website's own bank accounts customers may transfer to for manual/offline payment.</summary>
    [HttpGet("bank-accounts")]
    public async Task<IActionResult> GetOfflineBankAccounts(CancellationToken ct = default)
    {
        var website = await ResolveWebsiteAsync(_websiteService, ct);
        if (website is null) return NotFound(new { message = "Website could not be resolved." });

        var accounts = await _bankAccounts.GetOfflinePaymentAccountsAsync(website.WebsiteID, ct);
        return Ok(Destinations(accounts));
    }

    private static PaymentDestination[] Destinations(IEnumerable<BankAccount> accounts) =>
        accounts.Where(a => !string.IsNullOrWhiteSpace(a.CardNumber) || !string.IsNullOrWhiteSpace(a.IBAN)
            || !string.IsNullOrWhiteSpace(a.AccountNumber))
            .Select(a => new PaymentDestination(a.BankAccountID, a.Bank.Name, a.Title, a.OwnerName,
                a.AccountNumber, a.IBAN, a.CardNumber)).ToArray();

    [AllowAnonymous, HttpGet("quick/{key:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Quick(Guid key, [FromServices] IQuickPaymentService links, CancellationToken ct)
    {
        var site = await ResolveWebsiteAsync(_websiteService, ct);
        if (site == null || await links.FindAsync(site.WebsiteID, key, ct) is not { } target) return NotFound();
        if (!target.Invoice.CanPay) return Ok(new QuickPaymentPage(target.Invoice, [], []));
        var banks = Destinations(await _bankAccounts.GetOfflinePaymentAccountsAsync(site.WebsiteID, ct));
        var gateways = await _online.GetAvailableAsync(site.WebsiteID, ct);
        return Ok(new QuickPaymentPage(target.Invoice, banks,
            gateways.Select(g => new GatewayChoice(g.PaymentGatewayID, g.Name)).ToArray()));
    }

    [AllowAnonymous, HttpPost("quick/{key:guid}/online/{gatewayId:int}")]
    public async Task<IActionResult> QuickOnline(Guid key, int gatewayId, [FromServices] IQuickPaymentService links, CancellationToken ct)
    {
        var site = await ResolveWebsiteAsync(_websiteService, ct);
        if (site == null || await links.FindAsync(site.WebsiteID, key, ct) is not { } target) return NotFound();
        var url = QuickPaymentUrl.Build(site.WebsiteAddress, key);
        if (url == null || !target.Invoice.CanPay) return BadRequest(new { message = "Invoice unavailable." });
        var result = await _online.StartAsync(site.WebsiteID, target.ClientId, target.OrderId, gatewayId, url + "/return", null, ct);
        return result.Success
            ? Ok(result with { Authority = null })
            : BadRequest(new { message = result.Error });
    }

    [AllowAnonymous, HttpPost("quick/{key:guid}/receipt/{accountId:int}")]
    [RequestSizeLimit(10 * 1024 * 1024)]
    public async Task<IActionResult> QuickReceipt(Guid key, int accountId, IFormFile file,
        [FromServices] IQuickPaymentService links, CancellationToken ct)
    {
        var site = await ResolveWebsiteAsync(_websiteService, ct);
        if (site == null || await links.FindAsync(site.WebsiteID, key, ct) is not { } target) return NotFound();
        if (!target.Invoice.CanPay) return BadRequest(new { message = "Invoice unavailable." });
        var banks = Destinations(await _bankAccounts.GetOfflinePaymentAccountsAsync(site.WebsiteID, ct));
        if (!banks.Any(b => b.BankAccountID == accountId)) return BadRequest(new { message = "Invalid destination." });
        var (id, error) = await SaveReceiptAsync(site, target.ClientId, file, ct);
        if (id == null) return BadRequest(new { message = error });
        var result = await _paymentService.SubmitBankReceiptAsync(site.WebsiteID, target.ClientId, target.OrderId, accountId, id.Value, ct);
        return result.Success ? Ok(new { received = true }) : BadRequest(new { message = result.Error });
    }

    public sealed record WalletPaymentRequest(int OrderId);

    [HttpPost("wallet")]
    public async Task<IActionResult> PayWithWallet([FromBody] WalletPaymentRequest request, CancellationToken ct = default)
    {
        var website = await ResolveWebsiteAsync(_websiteService, ct);
        if (website is null) return NotFound(new { message = "Website could not be resolved." });

        var (success, error, payment) = await _paymentService.PayWithWalletAsync(website.WebsiteID, CurrentClientId, request.OrderId, ct);
        return success ? Ok(new { paymentId = payment!.PaymentID }) : BadRequest(new { message = error });
    }

    public sealed record ReceiptPaymentRequest(int OrderId, int BankAccountId, int ReceiptFileId);

    /// <summary>The receipt image must already be uploaded via the media library (returns a FileRecord id) before calling this.</summary>
    [HttpPost("receipt")]
    public async Task<IActionResult> SubmitReceipt([FromBody] ReceiptPaymentRequest request, CancellationToken ct = default)
    {
        var website = await ResolveWebsiteAsync(_websiteService, ct);
        if (website is null) return NotFound(new { message = "Website could not be resolved." });

        var (success, error, payment) = await _paymentService.SubmitBankReceiptAsync(
            website.WebsiteID, CurrentClientId, request.OrderId, request.BankAccountId, request.ReceiptFileId, ct);
        return success ? Ok(new { paymentId = payment!.PaymentID }) : BadRequest(new { message = error });
    }

    /// <summary>Online gateways this website can take payment through, for the checkout picker.</summary>
    [HttpGet("gateways")]
    public async Task<IActionResult> GetGateways(CancellationToken ct = default)
    {
        var website = await ResolveWebsiteAsync(_websiteService, ct);
        if (website is null) return NotFound(new { message = "Website could not be resolved." });

        var gateways = await _online.GetAvailableAsync(website.WebsiteID, ct);
        return Ok(gateways.Select(g => new
        {
            g.PaymentGatewayID,
            g.Name,
            g.Provider,
            g.ProviderDisplayName,
            g.IsSandbox,
        }));
    }

    public sealed record StartOnlinePaymentRequest(
        int OrderId, int GatewayId, string ReturnUrl,
        string? CardNumber = null, string? ExpireMonth = null, string? ExpireYear = null,
        string? Cvv = null, string? CardHolder = null);

    /// <summary>
    /// Starts an online payment and returns the gateway URL to send the payer to. The order is not
    /// touched here — only the verified callback can mark it paid.
    /// </summary>
    [HttpPost("online/start")]
    public async Task<IActionResult> StartOnline([FromBody] StartOnlinePaymentRequest request, CancellationToken ct = default)
    {
        var website = await ResolveWebsiteAsync(_websiteService, ct);
        if (website is null) return NotFound(new { message = "Website could not be resolved." });

        // The return URL comes from the storefront, and an open redirect here would let a phishing
        // page borrow the shop's checkout flow. Only the site's own address is accepted.
        if (!IsOwnSiteUrl(website, request.ReturnUrl))
            return BadRequest(new { message = "The return URL must belong to this website." });

        GatewayCard? card = string.IsNullOrWhiteSpace(request.CardNumber) ? null
            : new GatewayCard(request.CardNumber, request.ExpireMonth ?? "", request.ExpireYear ?? "",
                request.Cvv ?? "", request.CardHolder);
        var result = await _online.StartAsync(
            website.WebsiteID, CurrentClientId, request.OrderId, request.GatewayId, request.ReturnUrl, card, ct);

        return result.Success
            ? Ok(new { redirectUrl = result.RedirectUrl, method = result.Method, fields = result.Fields })
            : BadRequest(new { message = result.Error });
    }

    /// <summary>
    /// Completes a payment from the gateway's return. Anonymous because the payer arrives via the
    /// PSP and may not carry their bearer token; safety comes from the server-to-server verify, not
    /// from who calls this.
    /// </summary>
    [HttpPost("online/callback")]
    [HttpGet("online/callback")]
    [AllowAnonymous]
    public async Task<IActionResult> OnlineCallback(CancellationToken ct = default)
    {
        var website = await ResolveWebsiteAsync(_websiteService, ct);
        if (website is null) return NotFound(new { message = "Website could not be resolved." });

        // PSPs differ on GET vs POST and on field names, so both are collected and the provider picks.
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in Request.Query)
            values[key] = value.ToString();

        if (Request.HasFormContentType)
        {
            foreach (var (key, value) in await Request.ReadFormAsync(ct))
                values[key] = value.ToString();
        }

        var callback = new GatewayCallback(
            Authority: Find(values, "Authority", "authority", "trackId", "token", "trans_id", "id", "session_id", "refId", "refid", "providerId", "ResNum", "Xid", "paymentToken", "trackingCode"),
            Status: Find(values, "Status", "status", "result"),
            Values: values);

        var result = await _online.CompleteAsync(website.WebsiteID, callback, ct);

        return result.Paid
            ? Ok(new { paid = true, referenceNumber = result.ReferenceNumber })
            : BadRequest(new { paid = false, message = result.Error });
    }

    private static string? Find(IReadOnlyDictionary<string, string> values, params string[] names)
    {
        foreach (var name in names)
        {
            if (values.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value))
                return value;
        }
        return null;
    }

    /// <summary>True when <paramref name="url"/> is an absolute URL on this website's own host.</summary>
    private static bool IsOwnSiteUrl(Website website, string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;

        var configured = website.WebsiteAddress?.Trim();
        if (string.IsNullOrWhiteSpace(configured)) return false;

        // WebsiteAddress is stored as a bare host in some installs and a full URL in others.
        var host = Uri.TryCreate(configured, UriKind.Absolute, out var configuredUri)
            ? configuredUri.Host
            : configured;

        return string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase);
    }

    [HttpGet("{orderId:int}/status")]
    public async Task<IActionResult> GetStatus(int orderId, CancellationToken ct = default)
    {
        var payment = await _paymentService.GetLatestForOrderAsync(orderId, CurrentClientId, ct);
        return payment is null ? NotFound() : Ok(new { payment.PaymentID, payment.Status, payment.Method, payment.PaidAt });
    }

    private int CurrentClientId =>
        int.TryParse(User.FindFirst(ClientClaims.ClientId)?.Value, out var id)
            ? id
            : throw new InvalidOperationException("Token does not carry a client id.");
}

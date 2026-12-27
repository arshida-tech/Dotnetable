using Dotnetable.Application.Authorization;
using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dotnetable.API.Controllers;

/// <summary>The signed-in customer's own order history/detail.</summary>
[Authorize(Policy = RoleKeys.ClientPurchase)]
public class OrdersController : BaseController
{
    private readonly IOrderService _orderService;
    private readonly IWebsiteService _website;
    private readonly IVatInvoiceService _vatInvoices;
    private readonly IAdminNotificationService _notifications;
    private readonly IPaymentService _payments;

    public OrdersController(
        IOrderService orderService,
        IWebsiteService websiteService,
        IVatInvoiceService vatInvoices,
        IAdminNotificationService notifications,
        IPaymentService payments)
    {
        _orderService = orderService;
        _website = websiteService;
        _vatInvoices = vatInvoices;
        _notifications = notifications;
        _payments = payments;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] int page = 1, [FromQuery] int pageSize = 10, CancellationToken ct = default)
    {
        var result = await _orderService.GetClientHistoryAsync(CurrentClientId, new GridQuery { PageIndex = page, PageSize = pageSize }, ct);
        return Ok(result);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct = default)
    {
        var order = await _orderService.GetByIdAsync(id, CurrentClientId, ct);
        if (order == null) return NotFound();
        // EF fixes up both sides of each navigation. Send a finite customer-facing graph.
        return Ok(new
        {
            order.OrderID, order.OrderNumber, order.ParentOrderID, order.WebsiteID, order.WebsiteClientID,
            order.Status, order.CurrencyCode, order.CreatedAt, order.PaidAt, order.ReservationExpiresAt,
            order.SubTotal, order.DiscountTotal, order.ShippingTotal, order.TaxTotal, order.PricesIncludeTax,
            order.GrandTotal, order.GrandTotalUsd, order.WalletCredits, order.Supplements, order.CombinedTotal,
            order.AddressSnapshot, order.WebsiteClientAddressID, order.PreparationStatus, order.ShippingStatus,
            order.ShippingTrackingCode, order.ShippedAt, order.ShippingMethodID,
            ShippingMethod = order.ShippingMethod == null ? null : new { order.ShippingMethod.Title },
            order.PartnerKey, order.PartnerKind, order.PartnerReference, order.PartnerPayload,
            OrderItems = order.OrderItems.Select(i => new
            {
                i.OrderItemID, i.OrderID, i.ProductVariantID, i.TitleSnapshot, i.LineDescription, i.SkuSnapshot,
                i.Quantity, i.UnitPrice, i.TotalPrice, i.DiscountAmount, i.TaxAmount, i.CreditedQuantity,
                i.CreditedAmount, i.RemainingQuantity, i.VendorID, i.VendorProductID,
                Vendor = i.Vendor == null ? null : new { i.Vendor.Name }
            }),
            Payments = order.Payments.Select(p => new
            {
                p.PaymentID, p.Method, p.Amount, p.CurrencyCode, p.Status, p.CreatedAt, p.PaidAt
            })
        });
    }

    /// <summary>The VAT invoice issued for this customer's order.</summary>
    [HttpGet("{id:int}/invoice")]
    public async Task<IActionResult> Invoice(int id, CancellationToken ct = default)
    {
        var invoice = await _vatInvoices.GetIssuedForClientAsync(id, CurrentClientId, ct);
        return invoice is null ? NotFound(new { message = "VAT invoice has not been issued." }) : Ok(invoice);
    }

    public sealed class RefundOrderRequest
    {
        public decimal RefundAmount { get; set; }
        public decimal PenaltyAmount { get; set; }
        public string? Reason { get; set; }
    }

    /// <summary>
    /// Returns <see cref="RefundOrderRequest.RefundAmount"/> to the customer's wallet and keeps
    /// <see cref="RefundOrderRequest.PenaltyAmount"/> as the cancellation fee. Issues a sales-return invoice.
    /// </summary>
    [HttpPost("{id:int}/refund")]
    public async Task<IActionResult> Refund(int id, [FromBody] RefundOrderRequest? body, CancellationToken ct = default)
    {
        if (body is null)
            return BadRequest(new { message = "Refund is required." });
        if (await ResolveWebsiteAsync(_website, ct) is not { } website)
            return BadRequest(new { message = "Unknown or missing website." });

        var (ok, error, result) = await _payments.RequestCustomerRefundAsync(
            website.WebsiteID, CurrentClientId, id, body.RefundAmount, body.PenaltyAmount, body.Reason, ct);
        if (!ok || result is null)
            return BadRequest(new { message = error });
        return Ok(new
        {
            refunded = result.Refunded,
            penalty = result.Penalty,
            creditNoteNumber = result.CreditNoteNumber,
        });
    }

    /// <summary>
    /// Records a sale for any connected system. The caller's own JSON document is stored and returned
    /// with the order. Stock is not reserved.
    /// </summary>
    [HttpPost("partner")]
    public async Task<IActionResult> RecordPartner([FromBody] PartnerSaleWrite? write, CancellationToken ct = default)
    {
        if (write is null)
            return BadRequest(new { message = "Order is required." });
        if (await ResolveWebsiteAsync(_website, ct) is not { } website)
            return BadRequest(new { message = "Unknown or missing website." });

        var result = await _orderService.RecordPartnerSaleAsync(website.WebsiteID, CurrentClientId, write, ct);
        return result.Success
            ? Ok(new { orderId = result.OrderId, orderNumber = result.OrderNumber })
            : BadRequest(new { message = result.Error });
    }

    /// <summary>
    /// Travel caller of <see cref="RecordPartner"/>. Kind is flight or hotel. The order is a partner
    /// sale with partner <c>travel</c>.
    /// </summary>
    [HttpPost("travel")]
    public async Task<IActionResult> RecordTravel([FromBody] TravelOrderWrite? write, CancellationToken ct = default)
    {
        if (write is null)
            return BadRequest(new { message = "Order is required." });
        if (await ResolveWebsiteAsync(_website, ct) is not { } website)
            return BadRequest(new { message = "Unknown or missing website." });

        var result = await _orderService.RecordTravelAsync(website.WebsiteID, CurrentClientId, write, ct);
        return result.Success
            ? Ok(new { orderId = result.OrderId, orderNumber = result.OrderNumber })
            : BadRequest(new { message = result.Error });
    }

    /// <summary>Finds this customer's latest sale recorded by a connected system under its own reference.</summary>
    [HttpGet("by-reference")]
    public async Task<IActionResult> ByReference([FromQuery] string? partner, [FromQuery] string? reference, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(partner) || string.IsNullOrWhiteSpace(reference))
            return BadRequest(new { message = "Partner and reference are required." });
        if (await ResolveWebsiteAsync(_website, ct) is not { } website)
            return BadRequest(new { message = "Unknown or missing website." });

        var order = await _orderService.GetByPartnerReferenceAsync(website.WebsiteID, CurrentClientId, partner, reference, ct);
        return order is null ? NotFound() : Ok(order);
    }

    /// <summary>Replaces the connected system's reference, invoice text, note, or document on a sale it recorded.</summary>
    [HttpPut("{id:int}/partner")]
    public async Task<IActionResult> UpdatePartner(int id, [FromBody] PartnerSaleUpdate? write, CancellationToken ct = default)
    {
        if (write is null)
            return BadRequest(new { message = "Update is required." });
        if (await ResolveWebsiteAsync(_website, ct) is not { } website)
            return BadRequest(new { message = "Unknown or missing website." });

        var result = await _orderService.UpdatePartnerSaleAsync(website.WebsiteID, CurrentClientId, id, write, ct);
        if (result.Success)
            return Ok(new { orderId = result.OrderId, orderNumber = result.OrderNumber });
        return result.Error == "Order not found."
            ? NotFound()
            : BadRequest(new { message = result.Error });
    }

    /// <summary>Notifies site admins when delivery in the connected system fails after the buyer has paid.</summary>
    [HttpPost("{id:int}/issue-alert")]
    public async Task<IActionResult> IssueAlert(int id, [FromBody] TravelIssueAlertWrite? write, CancellationToken ct = default)
    {
        if (write is null || string.IsNullOrWhiteSpace(write.Message))
            return BadRequest(new { message = "Message is required." });
        if (await ResolveWebsiteAsync(_website, ct) is not { } website)
            return BadRequest(new { message = "Unknown or missing website." });

        var order = await _orderService.GetByIdAsync(id, CurrentClientId, ct);
        if (order is null || order.WebsiteID != website.WebsiteID)
            return NotFound();

        var title = string.IsNullOrWhiteSpace(write.Title) ? "اشکال تحویل سفارش" : write.Title.Trim();
        if (title.Length > 160)
            title = title[..160];
        var message = write.Message.Trim();
        if (message.Length > 900)
            message = message[..900];

        await _notifications.NotifySiteAdminsAsync(
            website.WebsiteID,
            AdminNotificationType.NewOrder,
            title,
            message,
            $"/orders/{id}",
            id,
            ct);
        return Ok(new { sent = true });
    }

    private int CurrentClientId =>
        int.TryParse(User.FindFirst(ClientClaims.ClientId)?.Value, out var id)
            ? id
            : throw new InvalidOperationException("Token does not carry a client id.");
}

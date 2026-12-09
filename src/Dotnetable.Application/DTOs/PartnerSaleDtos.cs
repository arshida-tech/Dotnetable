using System.Text.Json;

namespace Dotnetable.Application.DTOs;

/// <summary>
/// A sale recorded by a connected system (travel, a clinic, a course, or any other caller).
/// Money, tax, and the invoice line are stored here. <see cref="Payload"/> is that system's own
/// document and is not interpreted.
/// </summary>
public sealed class PartnerSaleWrite
{
    /// <summary>Calling system. 2–40 letters, digits, hyphen, or underscore. Example: <c>travel</c>, <c>clinic</c>.</summary>
    public string? Partner { get; set; }

    /// <summary>What this system is selling. Same character rules as <see cref="Partner"/>.</summary>
    public string? Kind { get; set; }

    /// <summary>Optional extra axis defined by that system, such as <c>domestic</c> or <c>online</c>.</summary>
    public string? Scope { get; set; }

    /// <summary>Optional catalog SKU. When empty, one is built from partner, kind, and scope.</summary>
    public string? Sku { get; set; }

    public string? Title { get; set; }

    /// <summary>Invoice line text frozen at sale time.</summary>
    public string? Description { get; set; }

    /// <summary>Unit price the buyer pays, in <see cref="CurrencyCode"/> when that rate exists. Tax is already inside this price.</summary>
    public decimal Amount { get; set; }

    /// <summary>Supplier cost per unit in the same currency. Falls back to <see cref="Amount"/> when omitted.</summary>
    public decimal? Cost { get; set; }

    /// <summary>Tax already known for the whole line. When omitted, the website tax rates are applied.</summary>
    public decimal? Tax { get; set; }

    /// <summary>Units. Omitted means 1.</summary>
    public int? Quantity { get; set; }

    public string? CurrencyCode { get; set; }

    /// <summary>That system's own order or reserve code.</summary>
    public string? Reference { get; set; }

    /// <summary>Buyer national identifier. Stored without a check digit.</summary>
    public string? NationalId { get; set; }

    public string? Note { get; set; }

    /// <summary>JSON object or array the calling system owns. At most 8000 characters.</summary>
    public JsonElement Payload { get; set; }
}

/// <summary>Updates the connected system's own reference, note, invoice text, or document on a sale it recorded.</summary>
public sealed class PartnerSaleUpdate
{
    public string? Reference { get; set; }

    public string? Description { get; set; }

    public string? Note { get; set; }

    /// <summary>JSON object or array. Null clears the stored document. Omit the property to leave it.</summary>
    public JsonElement Payload { get; set; }
}

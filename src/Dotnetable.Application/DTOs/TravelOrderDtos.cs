namespace Dotnetable.Application.DTOs;

/// <summary>
/// Travel caller of <see cref="PartnerSaleWrite"/>. Kind is <c>flight</c> or <c>hotel</c>,
/// and scope is <c>domestic</c> or <c>foreign</c>. The sale is stored as a partner sale
/// with partner <c>travel</c>, not as a separate order type.
/// </summary>
public sealed class TravelOrderWrite
{
    /// <summary><c>flight</c> or <c>hotel</c>.</summary>
    public string? Kind { get; set; }

    /// <summary><c>domestic</c> or <c>foreign</c>. Selects the hidden service product.</summary>
    public string? Scope { get; set; }

    public string? Title { get; set; }

    /// <summary>Invoice line text: route or hotel, date, and passengers.</summary>
    public string? Description { get; set; }

    /// <summary>Amount the buyer pays, in <see cref="CurrencyCode"/> when that rate exists.</summary>
    public decimal Amount { get; set; }

    /// <summary>Supplier cost in the same currency. Falls back to <see cref="Amount"/> when omitted.</summary>
    public decimal? Cost { get; set; }

    /// <summary>Tax already known for this sale. When omitted, the website tax rates are applied to <see cref="Amount"/>.</summary>
    public decimal? Tax { get; set; }

    public string? CurrencyCode { get; set; }

    /// <summary>Provider order or reserve code.</summary>
    public string? Reference { get; set; }

    /// <summary>Buyer national identifier. Stored without a check digit.</summary>
    public string? NationalId { get; set; }

    public string? Note { get; set; }
}

/// <summary>Tells the site admins that delivery failed in the connected system after the buyer paid.</summary>
public sealed class TravelIssueAlertWrite
{
    public string? Title { get; set; }
    public string? Message { get; set; }
}

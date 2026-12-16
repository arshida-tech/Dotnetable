using Dotnetable.Domain.Enums;

namespace Dotnetable.Domain.Entities;

/// <summary>
/// Links an online payment taken by website 1 to the subsidiary website whose credit should increase.
/// The payment row itself stays on website 1 because that site owns the gateway.
/// </summary>
public class SiteCreditTopUp
{
    public int SiteCreditTopUpID { get; set; }

    public int PaymentID { get; set; }

    public int WebsiteID { get; set; }

    public int MemberID { get; set; }

    public decimal Amount { get; set; }

    public string CurrencyCode { get; set; } = null!;

    public byte Status { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime? CreditedAtUtc { get; set; }

    public virtual Member Member { get; set; } = null!;

    public virtual Payment Payment { get; set; } = null!;

    public virtual Website Website { get; set; } = null!;
}

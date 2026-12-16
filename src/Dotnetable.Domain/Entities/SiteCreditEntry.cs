using Dotnetable.Domain.Enums;

namespace Dotnetable.Domain.Entities;

/// <summary>One line on a website's account with website 1. Amount is signed: credit positive, charge negative.</summary>
public class SiteCreditEntry
{
    public int SiteCreditEntryID { get; set; }

    public int WebsiteID { get; set; }

    public decimal Amount { get; set; }

    public decimal BalanceAfter { get; set; }

    public byte Kind { get; set; }

    /// <summary>Set on a <see cref="SiteCreditKind.ServiceCharge"/>, for example <c>annual-support</c>.</summary>
    public string? ServiceKey { get; set; }

    public string Description { get; set; } = null!;

    public int? PaymentID { get; set; }

    public int? MemberID { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public virtual Member? Member { get; set; }

    public virtual Payment? Payment { get; set; }

    public virtual Website Website { get; set; } = null!;
}

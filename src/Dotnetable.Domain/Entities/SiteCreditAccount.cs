namespace Dotnetable.Domain.Entities;

/// <summary>
/// Running balance a website holds with website 1. Positive means prepaid credit.
/// Negative means the site owes website 1 for services already billed.
/// </summary>
public class SiteCreditAccount
{
    public int SiteCreditAccountID { get; set; }

    public int WebsiteID { get; set; }

    /// <summary>Currency of website 1. Every site on this installation shares it.</summary>
    public string CurrencyCode { get; set; } = null!;

    public decimal Balance { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public virtual Currency CurrencyCodeNavigation { get; set; } = null!;

    public virtual Website Website { get; set; } = null!;
}

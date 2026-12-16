namespace Dotnetable.Domain.Entities;

/// <summary>
/// A site permit shown in the public footer (eNamad, Samandehi, and similar badges).
/// Title and expiry stay in the admin. The public site info sends the
/// link, image, type, issuer code and display priority.
/// </summary>
public partial class WebsiteLicense
{
    public int WebsiteLicenseID { get; set; }

    public int WebsiteID { get; set; }

    /// <summary>One of <see cref="Enums.SiteLicenseType"/>.</summary>
    public byte LicenseType { get; set; }

    public string Title { get; set; } = null!;

    /// <summary>Address the badge opens. Absolute http or https.</summary>
    public string Link { get; set; } = null!;

    /// <summary>Issuer code printed on the public badge image. eNamad reads this attribute.</summary>
    public string? Code { get; set; }

    public int ImageFileID { get; set; }

    /// <summary>Lower numbers are shown first in the footer.</summary>
    public int Priority { get; set; }

    /// <summary>Last calendar day the badge may be published. Null means it does not expire.</summary>
    public DateOnly? ExpiresOn { get; set; }

    public virtual Website Website { get; set; } = null!;

    public virtual FileRecord ImageFile { get; set; } = null!;
}

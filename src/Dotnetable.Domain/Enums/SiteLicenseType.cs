namespace Dotnetable.Domain.Enums;

/// <summary>
/// Kind of a public trust badge stored on <see cref="Entities.WebsiteLicense"/>.
/// The storefront uses this only to label the badge. The published payload is
/// link, image, type, issuer code and display priority.
/// </summary>
public enum SiteLicenseType : byte
{
    /// <summary>eNamad electronic trust seal.</summary>
    Enamad = 1,

    /// <summary>Samandehi (media organizing) permit.</summary>
    Samandehi = 2,

    /// <summary>Any other permit that is a link plus an image.</summary>
    Other = 3,
}

namespace Dotnetable.Application.Interfaces;

/// <summary>Moves one website — rows and stored files — between Dotnetable installations.</summary>
public interface ISitePackageService
{
    /// <summary>
    /// Writes a zip of the website's rows and file bytes. The returned token downloads it once
    /// from <c>/websites/package/download/{token}</c>.
    /// </summary>
    Task<SitePackageExportResult> ExportAsync(int websiteId, CancellationToken ct = default);

    SitePackageDownload? OpenDownload(string token);

    /// <summary>
    /// Adds the package rows to <paramref name="targetWebsiteId"/> when <paramref name="createWebsite"/> is false.
    /// When <paramref name="createWebsite"/> is true, creates a website from the packaged name, address,
    /// and settings, then imports every row into that new website.
    /// </summary>
    Task<SitePackageImportResult> ImportAsync(Stream package, bool createWebsite, int? targetWebsiteId, CancellationToken ct = default);

    /// <summary>
    /// Deletes the website's own rows and stored files. The website record stays.
    /// <paramref name="keepMemberId"/> is left in place when that member belongs to this website,
    /// so the signed-in admin is not locked out.
    /// </summary>
    Task<SitePackagePurgeResult> PurgeAsync(int websiteId, int? keepMemberId, CancellationToken ct = default);
}

public sealed record SitePackageExportResult(
    string Token,
    string FileName,
    long Bytes,
    int EntityRows,
    int FilesPacked,
    IReadOnlyList<string> Warnings);

public sealed record SitePackageDownload(string PhysicalPath, string FileName);

public sealed record SitePackageImportResult(
    int TargetWebsiteId,
    string TargetAddress,
    int EntityRows,
    int FilesRestored,
    IReadOnlyList<string> Warnings,
    bool CreatedWebsite);

public sealed record SitePackagePurgeResult(
    int WebsiteId,
    int RowsDeleted,
    int FilesDeleted,
    IReadOnlyList<string> Warnings);

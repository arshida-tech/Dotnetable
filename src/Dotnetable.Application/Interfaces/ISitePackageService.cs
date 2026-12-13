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
    /// Loads a package onto an existing website, or creates a website first when
    /// <see cref="SitePackageImportRequest.CreateNew"/> is set. Existing-site imports replace that
    /// site's rows so identifiers and slugs do not collide.
    /// </summary>
    Task<SitePackageImportResult> ImportAsync(SitePackageImportRequest request, Stream package, CancellationToken ct = default);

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

public sealed record SitePackageImportRequest(
    int TargetWebsiteId,
    bool CreateNew,
    string? NewTradeName,
    string? NewWebsiteAddress,
    bool ReplaceExisting);

public sealed record SitePackageImportResult(
    int TargetWebsiteId,
    string TargetAddress,
    int EntityRows,
    int FilesRestored,
    IReadOnlyList<string> Warnings);

public sealed record SitePackagePurgeResult(
    int WebsiteId,
    int RowsDeleted,
    int FilesDeleted,
    IReadOnlyList<string> Warnings);

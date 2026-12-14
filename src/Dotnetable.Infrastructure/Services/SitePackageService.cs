using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Entities;
using Dotnetable.Domain.Enums;
using Dotnetable.Infrastructure.Data;
using Dotnetable.Infrastructure.Security;
using Dotnetable.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace Dotnetable.Infrastructure.Services;

/// <summary>
/// Zip of one website: every row that belongs to it (and the rows those rows cannot live without),
/// plus the bytes of its stored files. Import writes them under a new set of identifiers on any
/// other Dotnetable database. Shared lookups such as currencies and countries are matched, not copied.
/// </summary>
public sealed class SitePackageService : ISitePackageService
{
    public const string FormatName = "dotnetable-site-package";
    public const int FormatVersion = 1;
    private const long MaxBlobBytes = 200L * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = null,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    private static readonly HashSet<string> PreservedWebsiteColumns = new(StringComparer.Ordinal)
    {
        nameof(Website.WebsiteID),
        nameof(Website.WebsiteAddress),
        nameof(Website.AuthCode),
        nameof(Website.CatalogAgentKey),
        nameof(Website.IsPlatform),
        nameof(Website.RegisterDate),
        nameof(Website.Active),
    };

    private readonly IDbContextFactory<AppDbContext> _dbFactory;
    private readonly IMemoryCache _cache;
    private readonly IFileStorageProviderRegistry _storage;
    private readonly IHttpClientFactory _http;
    private readonly IConfiguration _config;
    private readonly string _contentRoot;

    public SitePackageService(
        IDbContextFactory<AppDbContext> dbFactory,
        IMemoryCache cache,
        IFileStorageProviderRegistry storage,
        IHttpClientFactory http,
        IConfiguration config,
        string contentRoot)
    {
        _dbFactory = dbFactory;
        _cache = cache;
        _storage = storage;
        _http = http;
        _config = config;
        _contentRoot = contentRoot ?? "";
    }

    public async Task<SitePackageExportResult> ExportAsync(int websiteId, CancellationToken ct = default)
    {
        if (websiteId <= 0)
            throw new InvalidOperationException("Choose a website to export.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
        var index = ModelIndex.Build(db.Model);
        var website = await db.Websites.AsNoTracking().FirstOrDefaultAsync(w => w.WebsiteID == websiteId, ct)
            ?? throw new InvalidOperationException("Website was not found.");

        var warnings = new List<string>();
        var bag = await CollectAsync(db, index, websiteId, warnings, ct);
        var path = Path.Combine(Path.GetTempPath(), "dotnetable-site-" + Guid.NewGuid().ToString("N") + ".zip");
        var filesPacked = 0;
        try
        {
            await using (var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entityCounts = new List<object>();
                foreach (var (name, rows) in bag.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    var payload = rows.Select(r =>
                    {
                        var copy = new Dictionary<string, object?>(r.Values, StringComparer.Ordinal)
                        {
                            ["$shared"] = r.Shared,
                        };
                        return copy;
                    }).ToList();
                    WriteJson(zip, "data/" + name + ".json", payload);
                    entityCounts.Add(new { name, rows = rows.Count, shared = rows.Count(r => r.Shared) });
                }

                filesPacked = await WriteBlobsAsync(db, zip, bag, warnings, ct);
                WriteJson(zip, "manifest.json", new
                {
                    format = FormatName,
                    version = FormatVersion,
                    exportedAtUtc = DateTime.UtcNow,
                    sourceWebsiteId = websiteId,
                    sourceTradeName = website.TradeName,
                    sourceAddress = website.WebsiteAddress,
                    entities = entityCounts,
                    filesPacked,
                });
            }

            var info = new FileInfo(path);
            var token = Guid.NewGuid().ToString("N");
            var fileName = FileSlug(website.TradeName) + "-" + websiteId + "-" + DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".zip";
            _cache.Set(DownloadKey(token), new SitePackageDownload(path, fileName), TimeSpan.FromMinutes(30));
            return new SitePackageExportResult(token, fileName, info.Length, bag.Sum(p => p.Value.Count), filesPacked, warnings);
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    public SitePackageDownload? OpenDownload(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || !_cache.TryGetValue(DownloadKey(token.Trim()), out SitePackageDownload? ticket) || ticket is null)
            return null;
        _cache.Remove(DownloadKey(token.Trim()));
        return File.Exists(ticket.PhysicalPath) ? ticket : null;
    }

    public async Task<SitePackageImportResult> ImportAsync(Stream package, bool createWebsite, int? targetWebsiteId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var temp = Path.Combine(Path.GetTempPath(), "dotnetable-site-in-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                await package.CopyToAsync(file, ct);

            await using var zipStream = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read);
            var manifest = ReadManifest(zip);
            var sourceWebsiteId = manifest.SourceWebsiteId;
            if (sourceWebsiteId <= 0)
                throw new InvalidOperationException("The package has no source website.");

            await using var db = await _dbFactory.CreateDbContextAsync(ct);
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
            var index = ModelIndex.Build(db.Model);
            var rows = ReadRows(zip, index);
            var adopted = AdoptedWebsiteIds(index, rows, sourceWebsiteId);

            Website? existing = null;
            var addressTaken = false;
            if (createWebsite)
            {
                var address = PackageWebsiteAddress(rows, sourceWebsiteId);
                var addresses = await db.Websites.AsNoTracking().Select(w => w.WebsiteAddress).ToListAsync(ct);
                addressTaken = addresses.Any(a => string.Equals((a ?? "").Trim(), address, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                if (targetWebsiteId is not int chosen || chosen <= 0)
                    throw new InvalidOperationException("Choose a website to import into.");
                existing = await db.Websites.AsNoTracking().FirstOrDefaultAsync(w => w.WebsiteID == chosen, ct)
                    ?? throw new InvalidOperationException("Website was not found.");
            }

            // EnableRetryOnFailure rejects a transaction started outside the execution strategy.
            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async token =>
            {
                var warnings = new List<string>();
                if (addressTaken)
                    Warn(warnings, "Another website already uses this address. The new website was still created.");
                db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(token);
                var target = await InsertSharedAndWebsiteAsync(
                    db, index, rows, sourceWebsiteId, adopted, createWebsite, existing, warnings, token);
                var filesRestored = await RestoreFilesAsync(db, zip, index, rows, target.WebsiteID, warnings, token);
                await tx.CommitAsync(token);
                return new SitePackageImportResult(
                    target.WebsiteID,
                    target.WebsiteAddress,
                    rows.Sum(p => p.Value.Count(r => !r.Shared)),
                    filesRestored,
                    warnings,
                    createWebsite);
            }, ct);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    public async Task<SitePackagePurgeResult> PurgeAsync(int websiteId, int? keepMemberId, CancellationToken ct = default)
    {
        if (websiteId <= 0)
            throw new InvalidOperationException("Choose a website to delete.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
        var index = ModelIndex.Build(db.Model);
        if (!await db.Websites.AnyAsync(w => w.WebsiteID == websiteId, ct))
            throw new InvalidOperationException("Website was not found.");

        var warnings = new List<string>();
        var jobs = new List<BlobJob>();
        var strategy = db.Database.CreateExecutionStrategy();
        var deleted = await strategy.ExecuteAsync(async token =>
        {
            jobs = new List<BlobJob>();
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var count = await DeleteOwnedAsync(db, index, websiteId, keepMemberId, jobs, deleteFiles: false, token);
            await tx.CommitAsync(token);
            return count;
        }, ct);
        var files = await DeleteBlobJobsAsync(jobs, warnings, ct);
        return new SitePackagePurgeResult(websiteId, deleted, files, warnings);
    }

    private async Task<Dictionary<string, List<BagRow>>> CollectAsync(
        AppDbContext db, ModelIndex index, int websiteId, List<string> warnings, CancellationToken ct)
    {
        var bag = new Dictionary<string, List<BagRow>>(StringComparer.Ordinal);
        var keys = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        var blocked = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        void Add(TableShape shape, object entity, bool shared)
        {
            var pk = PkKey(db, shape.Key, entity);
            if (blocked.TryGetValue(shape.Name, out var denied) && denied.Contains(pk))
                return;
            if (!keys.TryGetValue(shape.Name, out var set))
                keys[shape.Name] = set = new HashSet<string>(StringComparer.Ordinal);
            if (set.Contains(pk))
                return;
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var column in shape.Columns)
                values[column.Name] = Read(db, entity, column);
            // A link to this site (client website, vendor link, created-by) must not drag in
            // the other site's users. Only rows that actually belong here are copied.
            if (!shared && !shape.IsSharedType && BelongsToOtherSite(shape, values, websiteId))
            {
                if (!blocked.TryGetValue(shape.Name, out denied))
                    blocked[shape.Name] = denied = new HashSet<string>(StringComparer.Ordinal);
                denied.Add(pk);
                return;
            }

            set.Add(pk);
            if (!bag.TryGetValue(shape.Name, out var list))
                bag[shape.Name] = list = new List<BagRow>();
            list.Add(new BagRow(pk, shared || IsSharedRow(shape, values), values));
        }

        var websiteShape = index.ByName[nameof(Website)];
        var website = await db.Websites.AsNoTracking().FirstAsync(w => w.WebsiteID == websiteId, ct);
        Add(websiteShape, website, shared: false);

        foreach (var shape in index.Tables)
        {
            if (shape.IsSharedType || shape.Name == nameof(Website) || shape.WebsiteLinks.Count == 0)
                continue;
            var loaded = await MaterializeAsync(WhereAnyEquals(db, shape, shape.WebsiteLinks, websiteId), ct);
            foreach (var entity in loaded)
                Add(shape, entity, shared: false);
        }

        var allowedSites = new HashSet<int> { websiteId };
        for (var pass = 0; pass < 24; pass++)
        {
            var added = 0;
            added += await PullPrincipalsAsync(db, index, bag, keys, blocked, Add, ct);
            added += await PullLinkedAsync(db, index, bag, keys, allowedSites, websiteId, Add, ct);
            added += await PullSharedDependentsAsync(db, index, bag, keys, Add, ct);
            if (added == 0)
                break;
            if (pass == 23)
                Warn(warnings, "Export stopped after 24 relationship passes. Some linked rows may be missing.");
        }

        return bag;
    }

    private async Task<int> PullPrincipalsAsync(
        AppDbContext db,
        ModelIndex index,
        Dictionary<string, List<BagRow>> bag,
        Dictionary<string, HashSet<string>> keys,
        Dictionary<string, HashSet<string>> blocked,
        Action<TableShape, object, bool> add,
        CancellationToken ct)
    {
        var wanted = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (name, rows) in bag)
        {
            var shape = index.ByName[name];
            foreach (var row in rows)
            {
                foreach (var fk in shape.ForeignKeys)
                {
                    if (fk.PrincipalEntityType.ClrType == typeof(Website))
                        continue;
                    var principalName = fk.PrincipalEntityType.ClrType.Name;
                    var key = FkKey(fk, row.Values);
                    if (key is null)
                        continue;
                    if (keys.TryGetValue(principalName, out var have) && have.Contains(key))
                        continue;
                    if (blocked.TryGetValue(principalName, out var deny) && deny.Contains(key))
                        continue;
                    if (!wanted.TryGetValue(principalName, out var set))
                        wanted[principalName] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add(key);
                }
            }
        }

        var added = 0;
        foreach (var (name, keySet) in wanted)
        {
            if (!index.ByName.TryGetValue(name, out var shape))
                continue;
            foreach (var entity in await LoadByKeysAsync(db, shape, keySet, ct))
            {
                var before = bag.TryGetValue(name, out var list) ? list.Count : 0;
                var values = Snapshot(db, shape, entity);
                add(shape, entity, shape.IsSharedType || IsSharedRow(shape, values));
                var after = bag.TryGetValue(name, out list) ? list.Count : 0;
                if (after > before)
                    added++;
            }
        }

        return added;
    }

    private async Task<int> PullLinkedAsync(
        AppDbContext db,
        ModelIndex index,
        Dictionary<string, List<BagRow>> bag,
        Dictionary<string, HashSet<string>> keys,
        HashSet<int> allowedSites,
        int sourceWebsiteId,
        Action<TableShape, object, bool> add,
        CancellationToken ct)
    {
        var added = 0;
        foreach (var shape in index.Tables)
        {
            if (shape.IsSharedType || shape.Ownership.Count == 0)
                continue;
            var first = shape.Ownership[0];
            var principalName = first.PrincipalEntityType.ClrType.Name;
            if (!keys.TryGetValue(principalName, out var parentKeys) || parentKeys.Count == 0)
                continue;

            foreach (var entity in await LoadByFkAsync(db, shape, first, parentKeys, ct))
            {
                var values = Snapshot(db, shape, entity);
                if (!OwnershipSatisfied(shape, values, keys))
                    continue;
                if (!WebsiteAllowed(shape, values, sourceWebsiteId, allowedSites))
                    continue;
                var pk = PkKey(db, shape.Key, entity);
                if (keys.TryGetValue(shape.Name, out var have) && have.Contains(pk))
                    continue;
                add(shape, entity, false);
                added++;
            }
        }

        return added;
    }

    private async Task<int> PullSharedDependentsAsync(
        AppDbContext db,
        ModelIndex index,
        Dictionary<string, List<BagRow>> bag,
        Dictionary<string, HashSet<string>> keys,
        Action<TableShape, object, bool> add,
        CancellationToken ct)
    {
        var added = 0;
        foreach (var shape in index.Tables.Where(t => t.IsSharedType))
        {
            var fk = shape.ForeignKeys.FirstOrDefault(f =>
                f.IsRequired
                && index.ByName.TryGetValue(f.PrincipalEntityType.ClrType.Name, out var principal)
                && principal.IsSharedType);
            if (fk is null)
                continue;
            var principalName = fk.PrincipalEntityType.ClrType.Name;
            if (!keys.TryGetValue(principalName, out var parentKeys) || parentKeys.Count == 0)
                continue;
            foreach (var entity in await LoadByFkAsync(db, shape, fk, parentKeys, ct))
            {
                var pk = PkKey(db, shape.Key, entity);
                if (keys.TryGetValue(shape.Name, out var have) && have.Contains(pk))
                    continue;
                add(shape, entity, true);
                added++;
            }
        }

        return added;
    }

    private async Task<int> WriteBlobsAsync(
        AppDbContext db, ZipArchive zip, Dictionary<string, List<BagRow>> bag, List<string> warnings, CancellationToken ct)
    {
        if (!bag.TryGetValue(nameof(FileRecord), out var files))
            return 0;

        var settings = await db.WebsiteStorageSettings.AsNoTracking().ToListAsync(ct);
        var byId = settings.ToDictionary(s => s.WebsiteStorageSettingsID);
        var packed = 0;
        var client = _http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(45);

        foreach (var file in files.Where(f => !f.Shared))
        {
            var recordId = file.Pk;
            var settingId = AsInt(file.Values.GetValueOrDefault(nameof(FileRecord.WebsiteStorageSettingsID)));
            byId.TryGetValue(settingId ?? 0, out var setting);
            var websiteId = AsInt(file.Values.GetValueOrDefault(nameof(FileRecord.WebsiteID))) ?? 0;
            var slots = new (string Slot, string? Path, string? Url)[]
            {
                ("main", AsString(file.Values.GetValueOrDefault(nameof(FileRecord.StoragePath))), AsString(file.Values.GetValueOrDefault(nameof(FileRecord.CNDUrl)))),
                ("thumb", AsString(file.Values.GetValueOrDefault(nameof(FileRecord.ThumbnailStorage))), AsString(file.Values.GetValueOrDefault(nameof(FileRecord.ThumbnailCDN)))),
                ("raw", AsString(file.Values.GetValueOrDefault(nameof(FileRecord.RawStoragePath))), AsString(file.Values.GetValueOrDefault(nameof(FileRecord.RawCdnUrl)))),
                ("rawthumb", AsString(file.Values.GetValueOrDefault(nameof(FileRecord.RawThumbnailStorage))), AsString(file.Values.GetValueOrDefault(nameof(FileRecord.RawThumbnailCDN)))),
            };

            foreach (var slot in slots.Where(s => !string.IsNullOrWhiteSpace(s.Path) || !string.IsNullOrWhiteSpace(s.Url)))
            {
                byte[]? bytes = null;
                if (setting is not null)
                    bytes = TryReadLocal(setting, websiteId, slot.Path);
                if (bytes is null)
                    bytes = await TryReadHttpAsync(client, slot.Url, ct);
                if (bytes is null || bytes.Length == 0 || bytes.Length > MaxBlobBytes)
                {
                    if (!string.IsNullOrWhiteSpace(slot.Url) || !string.IsNullOrWhiteSpace(slot.Path))
                        Warn(warnings, "File " + recordId + " (" + slot.Slot + ") was not packed. The original address is kept in the data.");
                    continue;
                }

                var entry = zip.CreateEntry("blobs/" + recordId + "/" + slot.Slot, CompressionLevel.Optimal);
                await using var target = entry.Open();
                await target.WriteAsync(bytes, ct);
                packed++;
            }
        }

        return packed;
    }

    private byte[]? TryReadLocal(WebsiteStorageSetting setting, int websiteId, string? storagePath)
    {
        if ((StorageProviderType)setting.StorageProvider != StorageProviderType.LocalHost || string.IsNullOrWhiteSpace(storagePath))
            return null;
        LocalStorageSettings parsed;
        try
        {
            parsed = LocalStorageProvider.Parse(string.IsNullOrWhiteSpace(setting.StorageSettingsJSON) ? "{}" : setting.StorageSettingsJSON);
        }
        catch
        {
            return null;
        }

        var root = LocalStorageProvider.ResolveRoot(_contentRoot, parsed);
        var name = Path.GetFileName(storagePath.Replace('\\', '/'));
        var candidates = new[]
        {
            Path.Combine(root, websiteId.ToString(CultureInfo.InvariantCulture), name),
            Path.Combine(root, storagePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar)),
        };
        foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(path))
                continue;
            var length = new FileInfo(path).Length;
            if (length <= 0 || length > MaxBlobBytes)
                return null;
            return File.ReadAllBytes(path);
        }

        return null;
    }

    private async Task<byte[]?> TryReadHttpAsync(HttpClient client, string? url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;
        var absolute = url.Trim();
        if (absolute.StartsWith('/'))
        {
            var api = (_config["Api:BaseUrl"] ?? "").TrimEnd('/');
            if (api.Length == 0)
                return null;
            absolute = api + absolute;
        }

        if (!absolute.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !absolute.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            using var response = await client.GetAsync(absolute, ct);
            if (!response.IsSuccessStatusCode)
                return null;
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            return bytes.LongLength > MaxBlobBytes ? null : bytes;
        }
        catch
        {
            return null;
        }
    }

    private async Task<Website> InsertSharedAndWebsiteAsync(
        AppDbContext db,
        ModelIndex index,
        Dictionary<string, List<JsonRow>> rows,
        int sourceWebsiteId,
        HashSet<int> adopted,
        bool create,
        Website? existing,
        List<string> warnings,
        CancellationToken ct)
    {
        var existingId = existing?.WebsiteID;
        db.ChangeTracker.Clear();
        if (!create && existingId is int reloadId)
            existing = await db.Websites.FirstAsync(w => w.WebsiteID == reloadId, ct);

        var maps = new Dictionary<string, Dictionary<string, Dictionary<string, object?>>>(StringComparer.Ordinal);
        var knownWebsites = (await db.Websites.Select(w => w.WebsiteID).ToListAsync(ct)).ToHashSet();
        var pending = new List<PendingLink>();
        var fileRows = new List<(string OldPk, object Entity)>();
        Website? tracked = existing;

        foreach (var name in Topo(index, rows))
        {
            if (!rows.TryGetValue(name, out var tableRows) || !index.ByName.TryGetValue(name, out var shape))
                continue;
            if (name == nameof(Website))
            {
                tracked = await WriteWebsiteAsync(db, shape, tableRows, sourceWebsiteId, adopted, create, existing, maps, pending, warnings, ct);
                knownWebsites.Add(tracked.WebsiteID);
                continue;
            }

            var orderedRows = name == nameof(Member)
                ? tableRows.OrderBy(r => int.TryParse(r.Pk, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : int.MaxValue).ToList()
                : tableRows;
            foreach (var level in SelfLevels(shape, orderedRows))
            {
                var added = new List<(string OldPk, object Entity)>();
                foreach (var row in level)
                {
                    if (row.Shared)
                    {
                        var found = await MatchSharedAsync(db, shape, row, maps, ct);
                        if (found is not null)
                        {
                            Remember(db, maps, shape, row.Pk, found);
                            continue;
                        }
                    }

                    var instance = Activator.CreateInstance(shape.Type.ClrType)
                        ?? throw new InvalidOperationException("Could not create " + name + ".");
                    WriteColumns(db, shape, row, instance, maps, knownWebsites, pending, tracked, warnings);
                    if (!row.Shared && tracked is not null)
                    {
                        var match = name == nameof(Member)
                            ? await MatchMemberByUsernameAsync(db, instance, tracked.WebsiteID, ct)
                            : await MatchOwnedAsync(db, shape, instance, tracked.WebsiteID, ct);
                        if (match is not null)
                        {
                            Remember(db, maps, shape, row.Pk, match);
                            continue;
                        }
                    }

                    if (!row.Shared)
                        await ReleaseTakenUniquesAsync(db, shape, instance, warnings, ct);

                    DynamicLinq.Add(db, shape.Type, instance);
                    added.Add((row.Pk, instance));
                    if (name == nameof(FileRecord))
                        fileRows.Add((row.Pk, instance));
                }

                await SaveImportAsync(db, ct);
                foreach (var (oldPk, entity) in added)
                    Remember(db, maps, shape, oldPk, entity);
            }
        }

        ApplyPending(db, maps, pending, tracked?.WebsiteID, warnings);
        if (tracked is not null)
            await SaveImportAsync(db, ct);

        // File restore reads the tracked rows after identifiers exist. Stash them on the context bag via maps only.
        _ = fileRows;
        return tracked ?? throw new InvalidOperationException("The package has no website row.");
    }

    private async Task<Website> WriteWebsiteAsync(
        AppDbContext db,
        TableShape shape,
        List<JsonRow> rows,
        int sourceWebsiteId,
        HashSet<int> adopted,
        bool create,
        Website? existing,
        Dictionary<string, Dictionary<string, Dictionary<string, object?>>> maps,
        List<PendingLink> pending,
        List<string> warnings,
        CancellationToken ct)
    {
        var row = rows.FirstOrDefault(r => r.Pk == sourceWebsiteId.ToString(CultureInfo.InvariantCulture)) ?? rows[0];
        Website site;
        if (create)
        {
            site = new Website();
            db.Add(site);
            var known = (await db.Websites.Select(w => w.WebsiteID).ToListAsync(ct)).ToHashSet();
            WriteColumns(db, shape, row, site, maps, known, pending, site, warnings);
            if (site.AuthCode == Guid.Empty || await db.Websites.AnyAsync(w => w.AuthCode == site.AuthCode, ct))
            {
                site.AuthCode = Guid.NewGuid();
                Warn(warnings, "The packaged auth code is already in use, so the new website received a new one.");
            }
        }
        else
        {
            site = existing ?? throw new InvalidOperationException("Target website was not found.");
        }

        await SaveImportAsync(db, ct);
        foreach (var id in adopted)
        {
            Map(maps, nameof(Website), id.ToString(CultureInfo.InvariantCulture), new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [nameof(Website.WebsiteID)] = site.WebsiteID,
            });
        }

        return site;
    }

    private static void WriteColumns(
        AppDbContext db,
        TableShape shape,
        JsonRow row,
        object instance,
        Dictionary<string, Dictionary<string, Dictionary<string, object?>>> maps,
        HashSet<int> knownWebsites,
        List<PendingLink> pending,
        object? websiteEntity,
        List<string> warnings)
    {
        var writingWebsite = shape.Name == nameof(Website);
        foreach (var column in shape.Columns)
        {
            if (SkipWrite(column))
                continue;
            if (writingWebsite && (column.IsPrimaryKey() || PreservedWebsiteColumns.Contains(column.Name)) && websiteEntity is Website existing && ReferenceEquals(instance, existing) && db.Entry(existing).State != EntityState.Added)
                continue;
            if (!row.Values.TryGetValue(column.Name, out var element))
                continue;

            var fk = shape.ForeignKeys.FirstOrDefault(f => f.Properties.Any(p => p.Name == column.Name));
            if (fk is not null && !ReferenceEquals(fk.Properties[0], column) && fk.Properties[0].Name != column.Name)
            {
                // Composite FK columns are applied together when the first property is visited.
            }

            if (fk is not null && fk.Properties[0].Name == column.Name)
            {
                ApplyFk(db, fk, row, instance, maps, knownWebsites, pending, row.Shared, websiteEntity is Website site ? site.WebsiteID : null, warnings);
                continue;
            }

            if (fk is not null)
                continue;

            var typed = FromJson(element, column.ClrType);
            Set(db, instance, column, typed);
        }
    }

    private static void ApplyFk(
        AppDbContext db,
        IForeignKey fk,
        JsonRow row,
        object instance,
        Dictionary<string, Dictionary<string, Dictionary<string, object?>>> maps,
        HashSet<int> knownWebsites,
        List<PendingLink> pending,
        bool sharedRow,
        int? websiteId,
        List<string> warnings)
    {
        var oldKey = FkKey(fk, row.Values);
        var principalName = fk.PrincipalEntityType.ClrType.Name;
        if (oldKey is null)
        {
            foreach (var prop in fk.Properties)
                Set(db, instance, prop, null);
            return;
        }

        if (maps.TryGetValue(principalName, out var table) && table.TryGetValue(oldKey, out var parts))
        {
            for (var i = 0; i < fk.Properties.Count; i++)
                Set(db, instance, fk.Properties[i], parts[fk.PrincipalKey.Properties[i].Name]);
            return;
        }

        if (principalName == nameof(Website))
        {
            var oldId = AsInt(FromJson(row.Values[fk.Properties[0].Name], fk.Properties[0].ClrType));
            if (!sharedRow && oldId is int id && knownWebsites.Contains(id))
            {
                Set(db, instance, fk.Properties[0], id);
                return;
            }

            if (fk.Properties[0].IsNullable)
            {
                Set(db, instance, fk.Properties[0], null);
                Warn(warnings, "Dropped a link to website " + oldId + " because that site is not on this server.");
                return;
            }
        }

        if (fk.Properties.Any(p => p.IsNullable))
        {
            foreach (var prop in fk.Properties)
                Set(db, instance, prop, null);
            pending.Add(new PendingLink(instance, fk, oldKey, sharedRow));
            return;
        }

        // A required log pointed at a user of another website. That user stays out of the
        // package; the row keeps the first user of the site being imported.
        if (!sharedRow && principalName == nameof(Member) && UseFirstMember(db, fk, instance, websiteId, oldKey, warnings))
            return;

        throw new InvalidOperationException(
            "Cannot import " + fk.DeclaringEntityType.ClrType.Name + " because " + principalName + " " + oldKey + " is missing.");
    }

    private static void ApplyPending(
        AppDbContext db,
        Dictionary<string, Dictionary<string, Dictionary<string, object?>>> maps,
        List<PendingLink> pending,
        int? websiteId,
        List<string> warnings)
    {
        foreach (var link in pending)
        {
            var principalName = link.Fk.PrincipalEntityType.ClrType.Name;
            if (!maps.TryGetValue(principalName, out var table) || !table.TryGetValue(link.OldKey, out var parts))
            {
                if (!link.SharedRow
                    && principalName == nameof(Member)
                    && UseFirstMember(db, link.Fk, link.Entity, websiteId, link.OldKey, warnings))
                    continue;

                Warn(warnings, "Left a link to " + principalName + " empty because it was not in the package.");
                continue;
            }

            for (var i = 0; i < link.Fk.Properties.Count; i++)
                Set(db, link.Entity, link.Fk.Properties[i], parts[link.Fk.PrincipalKey.Properties[i].Name]);
        }
    }

    /// <summary>
    /// Points a member link at the earliest user of the imported website.
    /// Users of other websites are not copied across.
    /// </summary>
    private static bool UseFirstMember(
        AppDbContext db,
        IForeignKey fk,
        object instance,
        int? websiteId,
        string oldKey,
        List<string> warnings)
    {
        if (websiteId is not int siteId || fk.Properties.Count == 0)
            return false;

        var first = db.Members.AsNoTracking()
            .Where(m => m.WebsiteID == siteId)
            .OrderBy(m => m.MemberID)
            .Select(m => (int?)m.MemberID)
            .FirstOrDefault();
        if (first is not int memberId)
            return false;

        Set(db, instance, fk.Properties[0], memberId);
        Warn(warnings, fk.DeclaringEntityType.ClrType.Name + " pointed at user " + oldKey + " from another website. That user was not copied; the link now uses the first user of this website.");
        return true;
    }

    private async Task<int> RestoreFilesAsync(
        AppDbContext db,
        ZipArchive zip,
        ModelIndex index,
        Dictionary<string, List<JsonRow>> rows,
        int targetWebsiteId,
        List<string> warnings,
        CancellationToken ct)
    {
        if (!rows.TryGetValue(nameof(FileRecord), out var files))
            return 0;

        var setting = await db.WebsiteStorageSettings
            .Where(s => s.WebsiteID == targetWebsiteId && s.Active)
            .OrderBy(s => s.WebsiteStorageSettingsID)
            .FirstOrDefaultAsync(ct);
        if (setting is null)
        {
            Warn(warnings, "No active storage setting was imported, so file bytes stayed at their original addresses.");
            return 0;
        }

        IFileStorageProvider provider;
        try
        {
            provider = _storage.Get((StorageProviderType)setting.StorageProvider);
        }
        catch (Exception ex)
        {
            Warn(warnings, "Storage provider is not available (" + ex.Message + "). File addresses were left unchanged.");
            return 0;
        }

        var ctx = new StorageSettingContext
        {
            WebsiteStorageSettingsID = setting.WebsiteStorageSettingsID,
            WebsiteID = targetWebsiteId,
            Provider = (StorageProviderType)setting.StorageProvider,
            SettingsJson = setting.StorageSettingsJSON,
            MaxFileSizeKB = setting.MaxFileSizeKB,
            AllowedExtensions = setting.AllowedExtensions,
            AutoGenerateThumbnails = setting.AutoGenerateThumbnails,
        };

        var shape = index.ByName[nameof(FileRecord)];
        var restored = 0;
        var tracked = db.ChangeTracker.Entries().Where(e => e.Entity is FileRecord).Select(e => (FileRecord)e.Entity).ToList();
        if (tracked.Count == 0)
            tracked = await db.FileRecords.Where(f => f.WebsiteID == targetWebsiteId).ToListAsync(ct);

        foreach (var file in files.Where(f => !f.Shared))
        {
            var slots = new[] { "main", "thumb", "raw", "rawthumb" };
            FileRecord? match = null;
            foreach (var slot in slots)
            {
                var entry = zip.GetEntry("blobs/" + file.Pk + "/" + slot);
                if (entry is null)
                    continue;
                await using var blob = entry.Open();
                using var buffer = new MemoryStream();
                await blob.CopyToAsync(buffer, ct);
                if (buffer.Length == 0)
                    continue;
                buffer.Position = 0;
                var storedName = AsString(file.Values.GetValueOrDefault(nameof(FileRecord.StoredFileName))) ?? file.Pk;
                var name = slot == "main" ? storedName : slot + "-" + storedName;
                var mime = AsString(file.Values.GetValueOrDefault(nameof(FileRecord.MimeType))) ?? "application/octet-stream";
                StorageUploadResult uploaded;
                try
                {
                    uploaded = await provider.UploadAsync(ctx, buffer, name, mime, null, ct);
                }
                catch (Exception ex)
                {
                    Warn(warnings, "Could not store file " + file.Pk + " (" + slot + "): " + ex.Message);
                    continue;
                }

                match ??= tracked.FirstOrDefault(f => f.StoredFileName == storedName && f.WebsiteID == targetWebsiteId);
                if (match is null)
                    continue;
                if (slot == "main")
                {
                    match.StoragePath = uploaded.StoragePath;
                    match.CNDUrl = uploaded.CdnUrl;
                    match.CDNFileCode = uploaded.CdnFileCode;
                }
                else if (slot == "thumb")
                {
                    match.ThumbnailStorage = uploaded.StoragePath;
                    match.ThumbnailCDN = uploaded.CdnUrl;
                }
                else if (slot == "raw")
                {
                    match.RawStoragePath = uploaded.StoragePath;
                    match.RawCdnUrl = uploaded.CdnUrl;
                }
                else
                {
                    match.RawThumbnailStorage = uploaded.StoragePath;
                    match.RawThumbnailCDN = uploaded.CdnUrl;
                }

                restored++;
            }
        }

        if (restored > 0)
            await SaveImportAsync(db, ct);
        _ = shape;
        return restored;
    }

    private async Task<int> DeleteOwnedAsync(
        AppDbContext db,
        ModelIndex index,
        int websiteId,
        int? keepMemberId,
        List<BlobJob> blobJobs,
        bool deleteFiles,
        CancellationToken ct)
    {
        var warnings = new List<string>();
        var bag = await CollectAsync(db, index, websiteId, warnings, ct);
        int? keepPolicyId = null;
        if (keepMemberId is int memberId)
        {
            keepPolicyId = await db.Members.AsNoTracking()
                .Where(m => m.MemberID == memberId && m.WebsiteID == websiteId)
                .Select(m => (int?)m.PolicyID)
                .FirstOrDefaultAsync(ct);
        }

        var doomed = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (name, rows) in bag)
        {
            var shape = index.ByName[name];
            if (shape.IsSharedType || name == nameof(Website))
                continue;
            foreach (var row in rows)
            {
                if (row.Shared || !BelongsToSite(shape, row, websiteId))
                    continue;
                if (name == nameof(Member) && keepMemberId is int keep && row.Pk == keep.ToString(CultureInfo.InvariantCulture))
                    continue;
                if (name == nameof(Policy) && keepPolicyId is int policy && row.Pk == policy.ToString(CultureInfo.InvariantCulture))
                    continue;
                Doom(doomed, name, row.Pk);
            }
        }

        var grew = true;
        while (grew)
        {
            grew = false;
            foreach (var (name, rows) in bag)
            {
                var shape = index.ByName[name];
                if (shape.IsSharedType || name == nameof(Website))
                    continue;
                foreach (var row in rows)
                {
                    if (row.Shared || (doomed.TryGetValue(name, out var have) && have.Contains(row.Pk)))
                        continue;
                    if (shape.HasWebsiteColumn && AsInt(row.Values.GetValueOrDefault(nameof(Website.WebsiteID))) is int home && home != websiteId)
                        continue;
                    if (name == nameof(Member) && keepMemberId is int keep && row.Pk == keep.ToString(CultureInfo.InvariantCulture))
                        continue;
                    if (name == nameof(Policy) && keepPolicyId is int policy && row.Pk == policy.ToString(CultureInfo.InvariantCulture))
                        continue;
                    foreach (var fk in shape.Ownership)
                    {
                        var principal = fk.PrincipalEntityType.ClrType.Name;
                        var key = FkKey(fk, row.Values);
                        if (key is not null && doomed.TryGetValue(principal, out var parents) && parents.Contains(key))
                        {
                            Doom(doomed, name, row.Pk);
                            grew = true;
                            break;
                        }
                    }
                }
            }
        }

        if (keepMemberId is int kept)
            await ClearKeptMemberLinksAsync(db, index, kept, doomed, ct);

        var settings = await db.WebsiteStorageSettings.AsNoTracking()
            .Where(s => s.WebsiteID == websiteId)
            .ToListAsync(ct);
        var settingById = settings.ToDictionary(s => s.WebsiteStorageSettingsID);
        var loaded = new Dictionary<string, List<object>>(StringComparer.Ordinal);
        foreach (var (name, ids) in doomed)
        {
            if (ids.Count == 0 || !index.ByName.TryGetValue(name, out var shape))
                continue;
            var entities = await LoadByKeysAsync(db, shape, ids, ct);
            loaded[name] = entities;
            if (name == nameof(FileRecord))
            {
                foreach (var entity in entities.OfType<FileRecord>())
                {
                    if (!settingById.TryGetValue(entity.WebsiteStorageSettingsID, out var setting))
                        continue;
                    foreach (var path in new[] { entity.StoragePath, entity.ThumbnailStorage, entity.RawStoragePath, entity.RawThumbnailStorage })
                    {
                        if (!string.IsNullOrWhiteSpace(path))
                            blobJobs.Add(new BlobJob((StorageProviderType)entity.StorageProvider, setting.StorageSettingsJSON, websiteId, path));
                    }
                }
            }

            foreach (var entity in entities)
            {
                foreach (var fk in shape.ForeignKeys)
                {
                    if (fk.Properties.Any(p => !p.IsNullable))
                        continue;
                    foreach (var prop in fk.Properties)
                        Set(db, entity, prop, null);
                }
            }
        }

        await db.SaveChangesAsync(ct);
        var deleted = 0;
        var order = Topo(index, bag.ToDictionary(
            p => p.Key,
            p => p.Value.Select(r => new JsonRow(r.Pk, r.Shared, new Dictionary<string, JsonElement>())).ToList(),
            StringComparer.Ordinal)).Reverse().ToList();
        foreach (var name in order)
        {
            if (!loaded.TryGetValue(name, out var entities))
                continue;
            foreach (var entity in entities)
                DynamicLinq.Remove(db, index.ByName[name].Type, entity);
            deleted += await db.SaveChangesAsync(ct);
        }

        if (deleteFiles)
            await DeleteBlobJobsAsync(blobJobs, new List<string>(), ct);
        return deleted;
    }

    private static async Task ClearKeptMemberLinksAsync(
        AppDbContext db, ModelIndex index, int memberId, Dictionary<string, HashSet<string>> doomed, CancellationToken ct)
    {
        var member = await db.Members.FirstOrDefaultAsync(m => m.MemberID == memberId, ct);
        if (member is null || !index.ByName.TryGetValue(nameof(Member), out var shape))
            return;
        foreach (var fk in shape.ForeignKeys)
        {
            if (fk.Properties.Any(p => !p.IsNullable))
                continue;
            var principal = fk.PrincipalEntityType.ClrType.Name;
            var values = Snapshot(db, shape, member);
            var key = FkKey(fk, values);
            if (key is null || !doomed.TryGetValue(principal, out var parents) || !parents.Contains(key))
                continue;
            foreach (var prop in fk.Properties)
                Set(db, member, prop, null);
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task<int> DeleteBlobJobsAsync(List<BlobJob> jobs, List<string> warnings, CancellationToken ct)
    {
        var deleted = 0;
        foreach (var job in jobs)
        {
            try
            {
                var provider = _storage.Get(job.Provider);
                await provider.DeleteAsync(new StorageSettingContext
                {
                    WebsiteID = job.WebsiteId,
                    Provider = job.Provider,
                    SettingsJson = job.SettingsJson,
                }, job.Path, ct);
                deleted++;
            }
            catch (Exception ex)
            {
                Warn(warnings, "Could not delete stored file " + job.Path + ": " + ex.Message);
            }
        }

        jobs.Clear();
        return deleted;
    }

    private static string PackageWebsiteAddress(Dictionary<string, List<JsonRow>> rows, int sourceWebsiteId)
    {
        if (!rows.TryGetValue(nameof(Website), out var list) || list.Count == 0)
            throw new InvalidOperationException("The package has no website row.");
        var row = list.FirstOrDefault(r => r.Pk == sourceWebsiteId.ToString(CultureInfo.InvariantCulture)) ?? list[0];
        if (!row.Values.TryGetValue(nameof(Website.WebsiteAddress), out var element))
            throw new InvalidOperationException("The package website has no address.");
        var address = (FromJson(element, typeof(string)) as string ?? "").Trim();
        if (address.Length == 0)
            throw new InvalidOperationException("The package website has no address.");
        return address;
    }

    /// <summary>
    /// A second website package is imported into a database that already holds the first copy.
    /// Identifiers are new, but some columns are unique across the whole server (Google category id,
    /// contract number, feed token, refresh-token hash). Those copies cannot be inserted as-is.
    /// Nullable copies are cleared. Text and tokens are given a new unused value.
    /// </summary>
    private static async Task ReleaseTakenUniquesAsync(
        AppDbContext db, TableShape shape, object instance, List<string> warnings, CancellationToken ct)
    {
        var keyNames = shape.Key.Properties.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var index in shape.Type.GetIndexes().Where(i => i.IsUnique))
        {
            var columns = index.Properties.OfType<IProperty>().ToList();
            if (columns.Count == 0 || columns.All(p => keyNames.Contains(p.Name)))
                continue;
            if (columns.Any(p => Read(db, instance, p) is null))
                continue;
            if (!IndexApplies(index, name => shape.Columns.FirstOrDefault(c => c.Name == name) is { } column ? Read(db, instance, column) : null))
                continue;

            var natural = columns.Where(p => !IsForeignKey(shape, p)).ToList();
            if (natural.Count == 0)
                continue;
            if (!await UniqueTakenAsync(db, shape, index, instance, ct))
                continue;

            var label = RowLabel(db, shape, instance);
            if (natural.All(p => p.IsNullable))
            {
                foreach (var prop in natural)
                    Set(db, instance, prop, null);
                Warn(warnings, shape.Name + " " + label + ": " + string.Join(", ", natural.Select(p => p.Name))
                    + " is already used on this server, so the imported copy left it empty.");
                continue;
            }

            var text = natural.FirstOrDefault(p => p.ClrType == typeof(string));
            if (text is not null)
            {
                var current = Read(db, instance, text) as string ?? "";
                var next = await UnusedTextAsync(db, shape, index, instance, text, current, ct);
                Set(db, instance, text, next);
                Warn(warnings, shape.Name + " " + label + ": " + text.Name + " \"" + current + "\" is already used, so the imported copy uses \"" + next + "\".");
                continue;
            }

            var guid = natural.FirstOrDefault(p => p.ClrType == typeof(Guid));
            if (guid is not null)
            {
                Guid created;
                do
                    created = Guid.NewGuid();
                while (await UniqueTakenAsync(db, shape, index, instance, ct, guid, created));
                Set(db, instance, guid, created);
                Warn(warnings, shape.Name + " " + label + ": " + guid.Name + " was already used, so the imported copy received a new one.");
            }
        }
    }

    private static bool IsForeignKey(TableShape shape, IProperty prop) =>
        shape.ForeignKeys.Any(fk => fk.Properties.Contains(prop));

    private static bool IndexApplies(IIndex index, Func<string, object?> read)
    {
        var filter = index.FindAnnotation("Relational:Filter")?.Value as string;
        if (string.IsNullOrWhiteSpace(filter))
            return true;

        var parts = filter.Split(" AND ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            var match = Regex.Match(
                part,
                @"(?:\[|""|`)?(?<col>[A-Za-z_][A-Za-z0-9_]*)(?:\]|""|`)?\s+IS\s+(?<not>NOT\s+)?NULL",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success)
                return false;
            var isNull = read(match.Groups["col"].Value) is null;
            var expectNull = !match.Groups["not"].Success;
            if (isNull != expectNull)
                return false;
        }

        return true;
    }

    private static async Task<bool> UniqueTakenAsync(
        AppDbContext db,
        TableShape shape,
        IIndex index,
        object instance,
        CancellationToken ct,
        IProperty? overrideProp = null,
        object? overrideValue = null)
    {
        object? ValueOf(IProperty prop) =>
            overrideProp is not null && prop.Name == overrideProp.Name ? overrideValue : Read(db, instance, prop);

        foreach (var entry in db.ChangeTracker.Entries())
        {
            if (ReferenceEquals(entry.Entity, instance))
                continue;
            if (entry.Metadata != shape.Type)
                continue;
            if (entry.State is EntityState.Detached or EntityState.Deleted)
                continue;
            var same = true;
            foreach (var prop in index.Properties.OfType<IProperty>())
            {
                if (!ValuesEqual(ValueOf(prop), Read(db, entry.Entity, prop)))
                {
                    same = false;
                    break;
                }
            }

            if (same)
                return true;
        }

        var param = System.Linq.Expressions.Expression.Parameter(shape.Type.ClrType, "e");
        System.Linq.Expressions.Expression? body = null;
        foreach (var prop in index.Properties.OfType<IProperty>())
        {
            var current = ConvertValue(ValueOf(prop), prop.ClrType);
            if (current is null)
                return false;
            var left = EfProperty(prop, param);
            var right = System.Linq.Expressions.Expression.Constant(current, prop.ClrType);
            var eq = System.Linq.Expressions.Expression.Equal(left, right);
            body = body is null ? eq : System.Linq.Expressions.Expression.AndAlso(body, eq);
        }

        if (body is null)
            return false;
        var query = DynamicLinq.Where(
            DynamicLinq.AsNoTracking(DynamicLinq.Set(db, shape.Type)),
            System.Linq.Expressions.Expression.Lambda(body, param));
        var found = (await DynamicLinq.ToListAsync(query, ct)).FirstOrDefault();
        return found is not null;
    }

    private static async Task<string> UnusedTextAsync(
        AppDbContext db,
        TableShape shape,
        IIndex index,
        object instance,
        IProperty prop,
        string current,
        CancellationToken ct)
    {
        var max = prop.GetMaxLength() ?? 64;
        var secret = prop.Name.Contains("Token", StringComparison.OrdinalIgnoreCase)
            || prop.Name.Contains("Hash", StringComparison.OrdinalIgnoreCase)
            || prop.Name.Contains("Secret", StringComparison.OrdinalIgnoreCase);
        for (var n = 2; n < 1000; n++)
        {
            var candidate = secret
                ? Guid.NewGuid().ToString("N")
                : Suffixed(current, n, max);
            if (secret && candidate.Length > max)
                candidate = candidate[..max];
            if (!await UniqueTakenAsync(db, shape, index, instance, ct, prop, candidate))
                return candidate;
        }

        return secret ? Guid.NewGuid().ToString("N")[..Math.Min(max, 32)] : Suffixed(current, 1000, max);
    }

    private static string Suffixed(string current, int n, int max)
    {
        var suffix = "-" + n.ToString(CultureInfo.InvariantCulture);
        var stem = current ?? "";
        if (stem.Length + suffix.Length > max)
            stem = stem[..Math.Max(0, max - suffix.Length)];
        return stem + suffix;
    }

    private static bool ValuesEqual(object? left, object? right)
    {
        left = left is JsonElement element ? FromJson(element, element.ValueKind == JsonValueKind.Number ? typeof(long) : typeof(string)) : left;
        if (left is null || right is null)
            return left is null && right is null;
        return string.Equals(Convert.ToString(left, CultureInfo.InvariantCulture), Convert.ToString(right, CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private static string RowLabel(AppDbContext db, TableShape shape, object instance)
    {
        foreach (var name in new[] { "Name", "Title", "Slug", "ContractNumber", "Username", "Email" })
        {
            var column = shape.Columns.FirstOrDefault(c => c.Name == name && c.ClrType == typeof(string));
            if (column is null)
                continue;
            var text = Read(db, instance, column) as string;
            if (!string.IsNullOrWhiteSpace(text))
                return "\"" + text.Trim() + "\"";
        }

        return "";
    }

    private static async Task SaveImportAsync(AppDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            var names = ex.Entries.Select(e => e.Metadata.ClrType.Name).Distinct().ToList();
            var where = names.Count == 0 ? "imported rows" : string.Join(", ", names);
            var detail = ex.InnerException?.Message ?? ex.Message;
            throw new InvalidOperationException("Could not save " + where + ". " + detail, ex);
        }
    }

    private static async Task<object?> MatchOwnedAsync(
        AppDbContext db, TableShape shape, object instance, int targetWebsiteId, CancellationToken ct)
    {
        var keyNames = shape.Key.Properties.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var index in shape.Type.GetIndexes().Where(i => i.IsUnique && i.Properties.Any(p => !keyNames.Contains(p.Name))))
        {
            var param = System.Linq.Expressions.Expression.Parameter(shape.Type.ClrType, "e");
            System.Linq.Expressions.Expression? body = null;
            var usable = true;
            foreach (var part in index.Properties)
            {
                var column = shape.Columns.FirstOrDefault(c => c.Name == part.Name);
                if (column is null)
                {
                    usable = false;
                    break;
                }

                var current = ConvertValue(Read(db, instance, column), column.ClrType);
                if (current is null)
                {
                    usable = false;
                    break;
                }

                var left = EfProperty(column, param);
                var right = System.Linq.Expressions.Expression.Constant(current, column.ClrType);
                var eq = System.Linq.Expressions.Expression.Equal(left, right);
                body = body is null ? eq : System.Linq.Expressions.Expression.AndAlso(body, eq);
            }

            if (!usable || body is null)
                continue;

            var query = DynamicLinq.Where(
                DynamicLinq.AsNoTracking(DynamicLinq.Set(db, shape.Type)),
                System.Linq.Expressions.Expression.Lambda(body, param));
            var found = (await DynamicLinq.ToListAsync(query, ct)).FirstOrDefault();
            if (found is not null && BelongsToTarget(db, shape, found, targetWebsiteId))
                return found;
        }

        return null;
    }

    private static bool BelongsToTarget(AppDbContext db, TableShape shape, object found, int targetWebsiteId)
    {
        if (shape.HasWebsiteColumn)
        {
            var column = shape.Columns.FirstOrDefault(c => c.Name == nameof(Website.WebsiteID));
            return column is not null && AsInt(Read(db, found, column)) == targetWebsiteId;
        }

        if (shape.WebsiteLinks.Count == 0)
            return true;

        foreach (var link in shape.WebsiteLinks)
        {
            if (AsInt(Read(db, found, link)) == targetWebsiteId)
                return true;
        }

        return false;
    }

    private static HashSet<int> AdoptedWebsiteIds(ModelIndex index, Dictionary<string, List<JsonRow>> rows, int sourceWebsiteId)
    {
        var ids = new HashSet<int> { sourceWebsiteId };
        foreach (var (name, table) in rows)
        {
            if (!index.ByName.TryGetValue(name, out var shape) || !shape.HasWebsiteColumn)
                continue;
            foreach (var row in table)
            {
                if (row.Shared || !row.Values.TryGetValue(nameof(Website.WebsiteID), out var element))
                    continue;
                var id = AsInt(FromJson(element, typeof(int)));
                if (id is int value && value > 0)
                    ids.Add(value);
            }
        }

        return ids;
    }

    private static async Task<object?> MatchSharedAsync(
        AppDbContext db,
        TableShape shape,
        JsonRow row,
        Dictionary<string, Dictionary<string, Dictionary<string, object?>>> maps,
        CancellationToken ct)
    {
        var pk = shape.Key;
        if (pk.Properties.Count == 1 && pk.Properties[0].ValueGenerated != ValueGenerated.OnAdd)
        {
            var value = FromJson(row.Values[pk.Properties[0].Name], pk.Properties[0].ClrType);
            if (value is not null)
            {
                var found = await db.FindAsync(shape.Type.ClrType, new[] { value }, ct);
                if (found is not null)
                    return found;
            }
        }

        var keyNames = shape.Key.Properties.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var index in shape.Type.GetIndexes().Where(i => i.IsUnique && i.Properties.Any(p => !keyNames.Contains(p.Name))))
        {
            var match = await FirstByIndexAsync(db, shape, index, row, maps, ct);
            if (match is not null)
                return match;
        }

        return null;
    }

    private static async Task<object?> FirstByIndexAsync(
        AppDbContext db,
        TableShape shape,
        IIndex index,
        JsonRow row,
        Dictionary<string, Dictionary<string, Dictionary<string, object?>>> maps,
        CancellationToken ct)
    {
        var param = System.Linq.Expressions.Expression.Parameter(shape.Type.ClrType, "e");
        System.Linq.Expressions.Expression? body = null;
        foreach (var prop in index.Properties)
        {
            if (!row.Values.TryGetValue(prop.Name, out var element))
                return null;
            var value = FromJson(element, prop.ClrType);
            var fk = shape.ForeignKeys.FirstOrDefault(f => f.Properties.Contains(prop));
            if (fk is not null)
            {
                var oldKey = FkKey(fk, row.Values);
                var principal = fk.PrincipalEntityType.ClrType.Name;
                if (oldKey is not null && maps.TryGetValue(principal, out var table) && table.TryGetValue(oldKey, out var parts))
                {
                    var partIndex = 0;
                    for (var i = 0; i < fk.Properties.Count; i++)
                    {
                        if (fk.Properties[i].Name == prop.Name)
                            partIndex = i;
                    }

                    var part = parts[fk.PrincipalKey.Properties[partIndex].Name];
                    value = part is null ? null : ConvertValue(part, prop.ClrType);
                }
            }

            if (value is null)
                return null;
            var ef = typeof(EF).GetMethod(nameof(EF.Property), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)!
                .MakeGenericMethod(prop.ClrType);
            var left = System.Linq.Expressions.Expression.Call(ef, param, System.Linq.Expressions.Expression.Constant(prop.Name));
            var right = System.Linq.Expressions.Expression.Constant(value, prop.ClrType);
            var eq = System.Linq.Expressions.Expression.Equal(left, right);
            body = body is null ? eq : System.Linq.Expressions.Expression.AndAlso(body, eq);
        }

        if (body is null)
            return null;
        var query = DynamicLinq.Where(DynamicLinq.AsNoTracking(DynamicLinq.Set(db, shape.Type)), System.Linq.Expressions.Expression.Lambda(body, param));
        var list = await DynamicLinq.ToListAsync(query, ct);
        return list.FirstOrDefault();
    }

    private static IEnumerable<string> Topo(ModelIndex index, Dictionary<string, List<JsonRow>> rows)
    {
        var names = rows.Keys.ToHashSet(StringComparer.Ordinal);
        var deps = names.ToDictionary(n => n, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!index.ByName.TryGetValue(name, out var shape))
                continue;
            foreach (var fk in shape.ForeignKeys.Where(f => f.IsRequired && f.PrincipalEntityType != shape.Type))
            {
                var principal = fk.PrincipalEntityType.ClrType.Name;
                if (names.Contains(principal))
                    deps[name].Add(principal);
            }
        }

        var ready = new Queue<string>(deps.Where(p => p.Value.Count == 0).Select(p => p.Key).OrderBy(n => n, StringComparer.Ordinal));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (ready.Count > 0)
        {
            var name = ready.Dequeue();
            if (!seen.Add(name))
                continue;
            yield return name;
            foreach (var (other, principals) in deps)
            {
                if (principals.Remove(name) && principals.Count == 0)
                    ready.Enqueue(other);
            }
        }

        foreach (var name in names.Where(n => !seen.Contains(n)).OrderBy(n => n, StringComparer.Ordinal))
            yield return name;
    }

    private static IEnumerable<List<JsonRow>> SelfLevels(TableShape shape, List<JsonRow> rows)
    {
        var self = shape.ForeignKeys.FirstOrDefault(f => f.PrincipalEntityType == shape.Type && f.Properties.Count == 1);
        if (self is null)
        {
            yield return rows;
            yield break;
        }

        var remaining = rows.ToList();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var own = remaining.Select(r => r.Pk).ToHashSet(StringComparer.Ordinal);
        while (remaining.Count > 0)
        {
            var level = remaining.Where(r =>
            {
                var parent = FkKey(self, r.Values);
                return parent is null || !own.Contains(parent) || placed.Contains(parent);
            }).ToList();
            if (level.Count == 0)
            {
                yield return remaining;
                yield break;
            }

            yield return level;
            foreach (var row in level)
            {
                placed.Add(row.Pk);
                remaining.Remove(row);
            }
        }
    }

    private static async Task<Member?> MatchMemberByUsernameAsync(
        AppDbContext db, object instance, int websiteId, CancellationToken ct)
    {
        if (instance is not Member member || string.IsNullOrWhiteSpace(member.Username))
            return null;
        var username = member.Username.Trim();
        return await db.Members.FirstOrDefaultAsync(
            m => m.WebsiteID == websiteId && m.Username == username, ct);
    }

    private static bool BelongsToOtherSite(TableShape shape, IReadOnlyDictionary<string, object?> values, int websiteId)
    {
        if (!shape.HasWebsiteColumn)
            return false;
        var id = AsInt(values.GetValueOrDefault(nameof(Website.WebsiteID)));
        return id is int site && site > 0 && site != websiteId;
    }

    private static bool BelongsToSite(TableShape shape, BagRow row, int websiteId)
    {
        foreach (var link in shape.WebsiteLinks)
        {
            if (AsInt(row.Values.GetValueOrDefault(link.Name)) == websiteId)
                return true;
        }

        return shape.HasWebsiteColumn && AsInt(row.Values.GetValueOrDefault(nameof(Website.WebsiteID))) == websiteId;
    }

    private static bool IsSharedRow(TableShape shape, IReadOnlyDictionary<string, object?> values) =>
        shape.IsSharedType || (shape.HasWebsiteColumn && values.GetValueOrDefault(nameof(Website.WebsiteID)) is null);

    private static bool OwnershipSatisfied(TableShape shape, IReadOnlyDictionary<string, object?> values, Dictionary<string, HashSet<string>> keys)
    {
        foreach (var fk in shape.Ownership)
        {
            var key = FkKey(fk, values);
            var principal = fk.PrincipalEntityType.ClrType.Name;
            if (key is null || !keys.TryGetValue(principal, out var have) || !have.Contains(key))
                return false;
        }

        return true;
    }

    private static bool WebsiteAllowed(TableShape shape, IReadOnlyDictionary<string, object?> values, int sourceWebsiteId, HashSet<int> allowed)
    {
        if (!shape.HasWebsiteColumn)
            return true;
        var id = AsInt(values.GetValueOrDefault(nameof(Website.WebsiteID)));
        if (id is null)
            return true;
        return id == sourceWebsiteId || allowed.Contains(id.Value);
    }

    private static Dictionary<string, object?> Snapshot(AppDbContext db, TableShape shape, object entity)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var column in shape.Columns)
            values[column.Name] = Read(db, entity, column);
        return values;
    }

    private static void Remember(
        AppDbContext db,
        Dictionary<string, Dictionary<string, Dictionary<string, object?>>> maps,
        TableShape shape,
        string oldPk,
        object entity)
    {
        var parts = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in shape.Key.Properties)
            parts[prop.Name] = Read(db, entity, prop);
        Map(maps, shape.Name, oldPk, parts);
    }

    private static void Map(
        Dictionary<string, Dictionary<string, Dictionary<string, object?>>> maps,
        string type,
        string oldPk,
        Dictionary<string, object?> parts)
    {
        if (!maps.TryGetValue(type, out var table))
            maps[type] = table = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        table[oldPk] = parts;
    }

    private static void Doom(Dictionary<string, HashSet<string>> doomed, string name, string pk)
    {
        if (!doomed.TryGetValue(name, out var set))
            doomed[name] = set = new HashSet<string>(StringComparer.Ordinal);
        set.Add(pk);
    }

    private static Manifest ReadManifest(ZipArchive zip)
    {
        var entry = zip.GetEntry("manifest.json") ?? throw new InvalidOperationException("The package has no manifest.");
        using var stream = entry.Open();
        var manifest = JsonSerializer.Deserialize<Manifest>(stream, Json)
            ?? throw new InvalidOperationException("The package manifest could not be read.");
        if (!string.Equals(manifest.Format, FormatName, StringComparison.Ordinal) || manifest.Version != FormatVersion)
            throw new InvalidOperationException("This package was made by a different Dotnetable export version.");
        return manifest;
    }

    private static Dictionary<string, List<JsonRow>> ReadRows(ZipArchive zip, ModelIndex index)
    {
        var rows = new Dictionary<string, List<JsonRow>>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith("data/", StringComparison.Ordinal) || !entry.FullName.EndsWith(".json", StringComparison.Ordinal))
                continue;
            if (entry.FullName.Contains("..", StringComparison.Ordinal))
                throw new InvalidOperationException("The package contains an unsafe path.");
            var name = Path.GetFileNameWithoutExtension(entry.Name);
            if (!index.ByName.TryGetValue(name, out var shape))
                continue;
            using var stream = entry.Open();
            var payload = JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(stream, Json) ?? new();
            var list = new List<JsonRow>(payload.Count);
            foreach (var item in payload)
            {
                var shared = item.TryGetValue("$shared", out var flag) && flag.ValueKind == JsonValueKind.True;
                item.Remove("$shared");
                var pk = PkFromJson(shape.Key, item);
                list.Add(new JsonRow(pk, shared, item));
            }

            rows[name] = list;
        }

        if (!rows.ContainsKey(nameof(Website)))
            throw new InvalidOperationException("The package has no website row.");
        return rows;
    }

    private static void WriteJson(ZipArchive zip, string name, object value)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        JsonSerializer.Serialize(stream, value, Json);
    }

    private static IQueryable WhereAnyEquals(AppDbContext db, TableShape shape, IReadOnlyList<IProperty> props, int websiteId)
    {
        var source = DynamicLinq.AsNoTracking(DynamicLinq.Set(db, shape.Type));
        var param = System.Linq.Expressions.Expression.Parameter(shape.Type.ClrType, "e");
        System.Linq.Expressions.Expression? body = null;
        foreach (var prop in props)
        {
            var left = EfProperty(prop, param);
            System.Linq.Expressions.Expression right = System.Linq.Expressions.Expression.Constant(websiteId);
            if (left.Type != typeof(int))
                right = System.Linq.Expressions.Expression.Convert(right, left.Type);
            var eq = System.Linq.Expressions.Expression.Equal(left, right);
            body = body is null ? eq : System.Linq.Expressions.Expression.OrElse(body, eq);
        }

        body ??= System.Linq.Expressions.Expression.Constant(false);
        return DynamicLinq.Where(source, System.Linq.Expressions.Expression.Lambda(body, param));
    }

    private static async Task<List<object>> LoadByKeysAsync(AppDbContext db, TableShape shape, IEnumerable<string> keyTexts, CancellationToken ct)
    {
        var list = new List<object>();
        var keys = keyTexts.ToList();
        if (shape.Key.Properties.Count == 1)
        {
            var prop = shape.Key.Properties[0];
            foreach (var chunk in Chunk(keys, 200))
            {
                var values = chunk.Select(k => ParseKeyPart(k, prop.ClrType)).Where(v => v is not null).Cast<object>().ToList();
                if (values.Count == 0)
                    continue;
                var query = DynamicLinq.Where(DynamicLinq.Set(db, shape.Type), Contains(shape.Type.ClrType, prop, values));
                list.AddRange(await DynamicLinq.ToListAsync(query, ct));
            }

            return list;
        }

        foreach (var key in keys)
        {
            var found = await DynamicLinq.FindAsync(db, shape.Type, KeyValues(shape.Key, key), ct);
            if (found is not null)
                list.Add(found);
        }

        return list;
    }

    private static async Task<List<object>> LoadByFkAsync(
        AppDbContext db, TableShape shape, IForeignKey fk, IReadOnlyCollection<string> parentKeys, CancellationToken ct)
    {
        var list = new List<object>();
        if (fk.Properties.Count != 1)
            return list;
        var prop = fk.Properties[0];
        foreach (var chunk in Chunk(parentKeys.ToList(), 200))
        {
            var values = chunk.Select(k => ParseKeyPart(k, prop.ClrType)).Where(v => v is not null).Cast<object>().ToList();
            if (values.Count == 0)
                continue;
            var query = DynamicLinq.AsNoTracking(DynamicLinq.Set(db, shape.Type));
            query = DynamicLinq.Where(query, Contains(shape.Type.ClrType, prop, values));
            list.AddRange(await DynamicLinq.ToListAsync(query, ct));
        }

        return list;
    }

    private static System.Linq.Expressions.LambdaExpression Contains(Type clr, IProperty prop, List<object> values)
    {
        var param = System.Linq.Expressions.Expression.Parameter(clr, "e");
        var left = EfProperty(prop, param);
        var listType = typeof(List<>).MakeGenericType(prop.ClrType);
        var typed = (System.Collections.IList)Activator.CreateInstance(listType, values.Count)!;
        foreach (var value in values)
            typed.Add(ConvertValue(value, prop.ClrType)!);
        var contains = listType.GetMethod("Contains", new[] { prop.ClrType })!;
        var body = System.Linq.Expressions.Expression.Call(System.Linq.Expressions.Expression.Constant(typed), contains, left);
        return System.Linq.Expressions.Expression.Lambda(body, param);
    }

    private static System.Linq.Expressions.Expression EfProperty(IProperty prop, System.Linq.Expressions.ParameterExpression param)
    {
        var ef = typeof(EF).GetMethod(nameof(EF.Property), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)!
            .MakeGenericMethod(prop.ClrType);
        return System.Linq.Expressions.Expression.Call(ef, param, System.Linq.Expressions.Expression.Constant(prop.Name));
    }

    private static async Task<List<object>> MaterializeAsync(IQueryable query, CancellationToken ct) =>
        await DynamicLinq.ToListAsync(query, ct);

    private static async Task<bool> AnyAsync(IQueryable query, CancellationToken ct)
    {
        var method = typeof(EntityFrameworkQueryableExtensions).GetMethods()
            .Single(m => m.Name == nameof(EntityFrameworkQueryableExtensions.AnyAsync)
                && m.IsGenericMethodDefinition
                && m.GetParameters().Length == 2
                && m.GetParameters()[1].ParameterType == typeof(CancellationToken));
        var task = (Task<bool>)method.MakeGenericMethod(query.ElementType).Invoke(null, new object[] { query, ct })!;
        return await task;
    }

    private static bool SkipWrite(IProperty prop) =>
        (prop.IsPrimaryKey() && prop.ValueGenerated == ValueGenerated.OnAdd)
        || prop.GetBeforeSaveBehavior() == PropertySaveBehavior.Ignore
        || (prop.IsConcurrencyToken && prop.ValueGenerated != ValueGenerated.Never);

    private static object? Read(AppDbContext db, object entity, IProperty prop)
    {
        // Join rows such as PostTags are Dictionary<string, object>. Their CLR "property" is the
        // indexer, and GetValue without the key throws "Parameter count mismatch."
        if (entity is IDictionary<string, object> bag)
            return Reveal(db, bag.TryGetValue(prop.Name, out var value) ? value : null);
        if (prop.PropertyInfo is { } info && info.GetIndexParameters().Length == 0)
            return Reveal(db, info.GetValue(entity));
        return Reveal(db, db.Entry(entity).Property(prop.Name).CurrentValue);
    }

    /// <summary>
    /// Setting secrets are encrypted with the admin key from appsettings (Internal:ProtectionKey, or
    /// Internal:SyncSecret). The package carries the clear value. Import writes that clear value
    /// through the destination context, whose converter encrypts it with the destination key.
    /// </summary>
    private static object? Reveal(AppDbContext db, object? value)
    {
        if (value is not string text || db.SettingProtectionKey is not byte[] key)
            return value;
        if (!text.StartsWith(SettingProtector.Prefix, StringComparison.Ordinal))
            return value;
        return SettingProtector.Unprotect(text, key);
    }

    private static void Set(AppDbContext db, object entity, IProperty prop, object? value)
    {
        var typed = Reveal(db, value is null ? null : ConvertValue(value, prop.ClrType));
        if (entity is IDictionary<string, object> bag)
        {
            if (typed is null)
                bag.Remove(prop.Name);
            else
                bag[prop.Name] = typed;
            return;
        }

        if (prop.PropertyInfo is { } info && info.GetIndexParameters().Length == 0)
        {
            info.SetValue(entity, typed);
            return;
        }

        db.Entry(entity).Property(prop.Name).CurrentValue = typed;
    }

    private static string PkKey(AppDbContext db, IKey key, object entity) =>
        JoinKey(key.Properties.Select(p => FormatKeyPart(Read(db, entity, p))));

    private static string PkFromJson(IKey key, IReadOnlyDictionary<string, JsonElement> values) =>
        JoinKey(key.Properties.Select(p => FormatKeyPart(FromJson(values[p.Name], p.ClrType))));

    private static string? FkKey(IForeignKey fk, IReadOnlyDictionary<string, object?> values)
    {
        var parts = new string[fk.Properties.Count];
        for (var i = 0; i < fk.Properties.Count; i++)
        {
            if (!values.TryGetValue(fk.Properties[i].Name, out var raw) || raw is null)
                return null;
            parts[i] = FormatKeyPart(raw);
        }

        return JoinKey(parts);
    }

    private static string? FkKey(IForeignKey fk, IReadOnlyDictionary<string, JsonElement> values)
    {
        var parts = new string[fk.Properties.Count];
        for (var i = 0; i < fk.Properties.Count; i++)
        {
            if (!values.TryGetValue(fk.Properties[i].Name, out var raw) || raw.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                return null;
            var clr = FromJson(raw, fk.Properties[i].ClrType);
            if (clr is null)
                return null;
            parts[i] = FormatKeyPart(clr);
        }

        return JoinKey(parts);
    }

    private static object?[] KeyValues(IKey key, string keyText)
    {
        var parts = key.Properties.Count == 1 ? new[] { keyText } : keyText.Split('\u001f');
        var values = new object?[key.Properties.Count];
        for (var i = 0; i < key.Properties.Count; i++)
            values[i] = ParseKeyPart(parts[i], key.Properties[i].ClrType);
        return values;
    }

    private static string JoinKey(IEnumerable<string> parts) => string.Join('\u001f', parts);

    private static string FormatKeyPart(object? value) =>
        Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

    private static object? ParseKeyPart(string text, Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(string))
            return text;
        if (text.Length == 0)
            return null;
        if (underlying == typeof(Guid))
            return Guid.Parse(text);
        if (underlying == typeof(DateTime))
            return DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        if (underlying == typeof(DateOnly))
            return DateOnly.Parse(text, CultureInfo.InvariantCulture);
        if (underlying.IsEnum)
            return Enum.Parse(underlying, text);
        return Convert.ChangeType(text, underlying, CultureInfo.InvariantCulture);
    }

    private static object? FromJson(JsonElement element, Type type)
    {
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(string))
            return element.GetString();
        if (underlying == typeof(bool))
            return element.GetBoolean();
        if (underlying == typeof(Guid))
            return element.GetGuid();
        if (underlying == typeof(DateTime))
            return element.GetDateTime();
        if (underlying == typeof(DateTimeOffset))
            return element.GetDateTimeOffset();
        if (underlying == typeof(DateOnly))
            return DateOnly.Parse(element.GetString()!, CultureInfo.InvariantCulture);
        if (underlying == typeof(TimeOnly))
            return TimeOnly.Parse(element.GetString()!, CultureInfo.InvariantCulture);
        if (underlying == typeof(byte[]))
            return element.ValueKind == JsonValueKind.String
                ? Convert.FromBase64String(element.GetString()!)
                : element.GetBytesFromBase64();
        if (underlying.IsEnum)
            return Enum.ToObject(underlying, element.GetInt64());
        if (underlying == typeof(byte))
            return element.GetByte();
        if (underlying == typeof(short))
            return element.GetInt16();
        if (underlying == typeof(int))
            return element.GetInt32();
        if (underlying == typeof(long))
            return element.GetInt64();
        if (underlying == typeof(decimal))
            return element.GetDecimal();
        if (underlying == typeof(double))
            return element.GetDouble();
        if (underlying == typeof(float))
            return element.GetSingle();
        return element.Deserialize(underlying, Json);
    }

    private static object? ConvertValue(object? value, Type type)
    {
        if (value is null)
            return null;
        if (value is JsonElement element)
            return FromJson(element, type);
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying.IsInstanceOfType(value))
            return value;
        if (underlying.IsEnum)
            return Enum.ToObject(underlying, Convert.ToInt64(value, CultureInfo.InvariantCulture));
        if (underlying == typeof(Guid))
            return value is Guid guid ? guid : Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!);
        if (underlying == typeof(DateOnly))
            return value is DateOnly date ? date : DateOnly.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture);
        if (underlying == typeof(DateTime))
            return value is DateTime when ? when : DateTime.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        if (underlying == typeof(byte[]))
            return value is byte[] bytes ? bytes : Convert.FromBase64String(Convert.ToString(value, CultureInfo.InvariantCulture)!);
        return Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
    }

    private static int? AsInt(object? value) => value switch
    {
        null => null,
        int i => i,
        short s => s,
        long l => checked((int)l),
        byte b => b,
        JsonElement e when e.ValueKind == JsonValueKind.Number => e.GetInt32(),
        JsonElement e when e.ValueKind == JsonValueKind.Null => null,
        _ => int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null,
    };

    private static string? AsString(object? value) => value as string ?? (value is JsonElement e ? e.GetString() : null);

    private static void Warn(List<string> warnings, string message)
    {
        if (warnings.Count < 40)
            warnings.Add(message);
        else if (warnings.Count == 40)
            warnings.Add("Further warnings were omitted.");
    }

    private static string FileSlug(string? name)
    {
        var slug = Regex.Replace((name ?? "").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return slug.Length == 0 ? "website" : slug;
    }

    private static string DownloadKey(string token) => "site-package-file:" + token;

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // The temp zip is the caller's only copy until download. A failed cleanup is leftover disk, not a failed export.
        }
    }

    private static IEnumerable<List<T>> Chunk<T>(List<T> items, int size)
    {
        for (var i = 0; i < items.Count; i += size)
        {
            var count = Math.Min(size, items.Count - i);
            var slice = new List<T>(count);
            for (var j = 0; j < count; j++)
                slice.Add(items[i + j]);
            yield return slice;
        }
    }

    private sealed class Manifest
    {
        public string Format { get; set; } = "";
        public int Version { get; set; }
        public int SourceWebsiteId { get; set; }
    }

    private sealed record BagRow(string Pk, bool Shared, Dictionary<string, object?> Values);

    private sealed record JsonRow(string Pk, bool Shared, Dictionary<string, JsonElement> Values);

    private sealed record PendingLink(object Entity, IForeignKey Fk, string OldKey, bool SharedRow);

    private sealed record BlobJob(StorageProviderType Provider, string SettingsJson, int WebsiteId, string Path);

    private sealed class TableShape
    {
        public required IEntityType Type { get; init; }
        public string Name => Type.HasSharedClrType ? (Type.GetTableName() ?? Type.Name) : Type.ClrType.Name;
        public required IKey Key { get; init; }
        public required List<IProperty> Columns { get; init; }
        public required List<IProperty> WebsiteLinks { get; init; }
        public required List<IForeignKey> ForeignKeys { get; init; }
        public required List<IForeignKey> Ownership { get; init; }
        public bool IsSharedType { get; init; }
        public bool HasWebsiteColumn { get; init; }
    }

    private sealed class ModelIndex
    {
        public required Dictionary<string, TableShape> ByName { get; init; }
        public required List<TableShape> Tables { get; init; }

        public static ModelIndex Build(IModel model)
        {
            var entities = model.GetEntityTypes()
                .Where(t => !t.IsOwned() && t.FindPrimaryKey() is not null && t.ClrType != typeof(object) && t.ClrType.Name.Length > 0)
                .ToList();
            var shared = entities
                .Where(t => t.ClrType != typeof(Website) && t.FindProperty(nameof(Website.WebsiteID)) is null)
                .Select(t => t.ClrType)
                .ToHashSet();
            var changed = true;
            while (changed)
            {
                changed = false;
                foreach (var type in shared.ToList())
                {
                    var entity = entities.First(t => t.ClrType == type);
                    var anchored = entity.GetForeignKeys().Any(fk =>
                        fk.IsRequired
                        && fk.PrincipalEntityType.ClrType != type
                        && !shared.Contains(fk.PrincipalEntityType.ClrType));
                    if (!anchored)
                        continue;
                    shared.Remove(type);
                    changed = true;
                }
            }

            var tables = new List<TableShape>();
            foreach (var entity in entities)
            {
                var isShared = shared.Contains(entity.ClrType);
                var websiteLinks = entity.GetForeignKeys()
                    .Where(fk => fk.PrincipalEntityType.ClrType == typeof(Website))
                    .SelectMany(fk => fk.Properties)
                    .Distinct()
                    .ToList();
                var websiteColumn = entity.FindProperty(nameof(Website.WebsiteID));
                if (websiteColumn is not null && websiteLinks.All(p => p.Name != websiteColumn.Name))
                    websiteLinks.Add(websiteColumn);

                var ownership = entity.GetForeignKeys()
                    .Where(fk => fk.IsRequired
                        && fk.PrincipalEntityType.ClrType != typeof(Website)
                        && !shared.Contains(fk.PrincipalEntityType.ClrType)
                        && fk.PrincipalEntityType != entity)
                    .GroupBy(fk => fk.PrincipalEntityType)
                    .Select(g => g.First())
                    .ToList();

                tables.Add(new TableShape
                {
                    Type = entity,
                    Key = entity.FindPrimaryKey()!,
                    Columns = entity.GetProperties().Where(p => !p.IsShadowProperty() || p.IsForeignKey()).ToList(),
                    WebsiteLinks = websiteLinks,
                    ForeignKeys = entity.GetForeignKeys().ToList(),
                    Ownership = isShared ? new List<IForeignKey>() : ownership,
                    IsSharedType = isShared,
                    HasWebsiteColumn = websiteColumn is not null,
                });
            }

            return new ModelIndex
            {
                Tables = tables,
                ByName = tables.ToDictionary(t => t.Name, StringComparer.Ordinal),
            };
        }
    }

    private static class DynamicLinq
    {
        public static IQueryable Set(AppDbContext db, IEntityType entity)
        {
            if (entity.HasSharedClrType)
            {
                var named = typeof(DbContext).GetMethods()
                    .Single(m => m.Name == nameof(DbContext.Set)
                        && m.IsGenericMethodDefinition
                        && m.GetParameters().Length == 1
                        && m.GetParameters()[0].ParameterType == typeof(string));
                return (IQueryable)named.MakeGenericMethod(entity.ClrType).Invoke(db, new object[] { entity.Name })!;
            }

            var method = typeof(DbContext).GetMethods()
                .Single(m => m.Name == nameof(DbContext.Set)
                    && m.IsGenericMethodDefinition
                    && m.GetParameters().Length == 0);
            return (IQueryable)method.MakeGenericMethod(entity.ClrType).Invoke(db, null)!;
        }

        public static IQueryable AsNoTracking(IQueryable source)
        {
            var method = typeof(EntityFrameworkQueryableExtensions).GetMethods()
                .Single(m => m.Name == nameof(EntityFrameworkQueryableExtensions.AsNoTracking)
                    && m.IsGenericMethodDefinition
                    && m.GetParameters().Length == 1);
            return (IQueryable)method.MakeGenericMethod(source.ElementType).Invoke(null, new object[] { source })!;
        }

        public static IQueryable Where(IQueryable source, System.Linq.Expressions.LambdaExpression predicate)
        {
            var method = typeof(Queryable).GetMethods()
                .Single(m => m.Name == nameof(Queryable.Where)
                    && m.IsGenericMethodDefinition
                    && m.GetParameters().Length == 2
                    && m.GetParameters()[1].ParameterType.GetGenericArguments()[0].GetGenericArguments().Length == 2);
            return (IQueryable)method.MakeGenericMethod(source.ElementType).Invoke(null, new object[] { source, predicate })!;
        }

        public static async Task<List<object>> ToListAsync(IQueryable source, CancellationToken ct)
        {
            var method = typeof(EntityFrameworkQueryableExtensions).GetMethods()
                .Single(m => m.Name == nameof(EntityFrameworkQueryableExtensions.ToListAsync)
                    && m.IsGenericMethodDefinition
                    && m.GetParameters().Length == 2
                    && m.GetParameters()[1].ParameterType == typeof(CancellationToken));
            var task = (Task)method.MakeGenericMethod(source.ElementType).Invoke(null, new object[] { source, ct })!;
            await task.ConfigureAwait(false);
            var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
            var list = new List<object>();
            foreach (var item in (System.Collections.IEnumerable)result)
                list.Add(item);
            return list;
        }

        public static void Add(AppDbContext db, IEntityType entity, object instance)
        {
            if (!entity.HasSharedClrType)
            {
                db.Add(instance);
                return;
            }

            var set = Set(db, entity);
            var add = set.GetType().GetMethod(nameof(DbSet<>.Add), new[] { entity.ClrType })
                ?? throw new MissingMethodException(set.GetType().Name, "Add");
            add.Invoke(set, new[] { instance });
        }

        public static void Remove(AppDbContext db, IEntityType entity, object instance)
        {
            if (!entity.HasSharedClrType)
            {
                db.Remove(instance);
                return;
            }

            var set = Set(db, entity);
            var remove = set.GetType().GetMethod(nameof(DbSet<>.Remove), new[] { entity.ClrType })
                ?? throw new MissingMethodException(set.GetType().Name, "Remove");
            remove.Invoke(set, new[] { instance });
        }

        public static async Task<object?> FindAsync(AppDbContext db, IEntityType entity, object?[] keys, CancellationToken ct)
        {
            if (!entity.HasSharedClrType)
                return await db.FindAsync(entity.ClrType, keys, ct).ConfigureAwait(false);

            var set = Set(db, entity);
            var method = set.GetType().GetMethods().Single(m =>
                m.Name == nameof(DbSet<object>.FindAsync)
                && m.GetParameters().Length == 2
                && m.GetParameters()[0].ParameterType == typeof(object[])
                && m.GetParameters()[1].ParameterType == typeof(CancellationToken));
            var invoked = method.Invoke(set, new object?[] { keys, ct })!;
            var task = (Task)invoked.GetType().GetMethod(nameof(ValueTask.AsTask))!.Invoke(invoked, null)!;
            await task.ConfigureAwait(false);
            return task.GetType().GetProperty("Result")!.GetValue(task);
        }
    }
}

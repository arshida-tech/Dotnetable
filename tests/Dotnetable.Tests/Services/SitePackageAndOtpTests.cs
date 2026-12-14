using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Entities;
using Dotnetable.Domain.Enums;
using Dotnetable.Infrastructure.Data;
using Dotnetable.Infrastructure.Security;
using Dotnetable.Infrastructure.Services;
using Dotnetable.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Moq;
using Xunit;

namespace Dotnetable.Tests.Services;

public class AdminOtpServiceTests : IDisposable
{
    private readonly RelationalTestDb _db = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly Mock<IEmailService> _email = new();
    private readonly List<(int WebsiteId, string To, string Body)> _sent = new();

    public AdminOtpServiceTests()
    {
        _email.Setup(e => e.SendAsync(
                It.IsAny<int>(), It.IsAny<EmailAccountType>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<int, EmailAccountType, string, string, string, CancellationToken>((site, _, to, _, body, _) => _sent.Add((site, to, body)))
            .Returns(Task.CompletedTask);

        using var db = _db.NewContext();
        db.Websites.AddRange(Site(1, "one.example", "master@example.com"), Site(2, "two.example", "two@example.com"));
        db.Policies.AddRange(
            new Policy { PolicyID = 1, WebsiteID = 1, Title = "Master", Active = true },
            new Policy { PolicyID = 2, WebsiteID = 2, Title = "Two", Active = true });
        db.Members.AddRange(
            Member(10, 1, 1, "master@example.com", siteAdmin: true),
            Member(11, 2, 2, "owner-two@example.com", siteAdmin: true));
        db.SaveChanges();
    }

    [Fact]
    public async Task Master_Audience_Mails_Website_1_And_A_Code_Works_Once()
    {
        var service = NewService();
        var challenge = await service.SendAsync(new AdminOtpSendRequest(
            AdminOtpPurposes.SitePackagePurge, AdminOtpAudience.MasterSiteAdmin, 2, "Delete website data", "Two"));

        challenge.NewlySent.Should().BeTrue();
        _sent.Should().ContainSingle();
        _sent[0].WebsiteId.Should().Be(1);
        _sent[0].To.Should().Be("master@example.com");
        var code = Regex.Match(_sent[0].Body, @"\d{6}").Value;

        var wrongPurpose = await service.VerifyAsync(challenge.ChallengeId, code, "other-purpose", 2);
        wrongPurpose.Status.Should().Be(AdminOtpVerifyStatus.Invalid);

        var ok = await service.VerifyAsync(challenge.ChallengeId, code, AdminOtpPurposes.SitePackagePurge, 2);
        ok.Status.Should().Be(AdminOtpVerifyStatus.Valid);

        var again = await service.VerifyAsync(challenge.ChallengeId, code, AdminOtpPurposes.SitePackagePurge, 2);
        again.Status.Should().Be(AdminOtpVerifyStatus.NotFound);
    }

    [Fact]
    public async Task Site_Audience_Mails_That_Website()
    {
        var service = NewService();
        await service.SendAsync(new AdminOtpSendRequest(
            "member-approve", AdminOtpAudience.SiteAdmin, 2, "Approve a member"));

        _sent.Should().ContainSingle();
        _sent[0].WebsiteId.Should().Be(2);
        _sent[0].To.Should().Be("owner-two@example.com");
    }

    public void Dispose()
    {
        _cache.Dispose();
        _db.Dispose();
    }

    private AdminOtpService NewService() => new(new TestDbContextFactory(_db.Options), _email.Object, _cache);

    private static Website Site(int id, string address, string email) => new()
    {
        WebsiteID = id,
        TradeName = "Site " + id,
        BrandName = "Site " + id,
        WebsiteAddress = address,
        AuthCode = Guid.NewGuid(),
        Active = true,
        Manager = "M",
        Mobile = "1",
        Email = email,
        RegisterDate = new DateOnly(2026, 1, 1),
        DefaultLanguageCode = "en",
        DefaultCurrencyCode = "USD",
    };

    private static Member Member(int id, int websiteId, int policyId, string email, bool siteAdmin) => new()
    {
        MemberID = id,
        WebsiteID = websiteId,
        PolicyID = policyId,
        Active = true,
        IsSiteAdmin = siteAdmin,
        Username = "user" + id,
        Password = "hash",
        Email = email,
        CellphoneNumber = "1",
        CountryCode = "98",
        RegisterDate = new DateOnly(2026, 1, 1),
        Givenname = "A",
        Surname = "B",
        HashKey = Guid.NewGuid(),
    };
}

public class SitePackageServiceTests : IDisposable
{
    private readonly string _root;
    private readonly RelationalTestDb _db = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly SitePackageService _packages;

    public SitePackageServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "dn-pkg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "1"));
        File.WriteAllText(Path.Combine(_root, "1", "hello.txt"), "hello-file");
        _packages = new SitePackageService(
            new TestDbContextFactory(_db.Options),
            _cache,
            new FileStorageProviderRegistry(new IFileStorageProvider[] { new LocalStorageProvider(_root) }),
            new StubHttp(),
            new ConfigurationBuilder().Build(),
            _root);
        Seed();
    }

    [Fact]
    public async Task Export_Import_And_Purge_RoundTrip_Posts_Comments_And_Files()
    {
        var exported = await _packages.ExportAsync(1);
        exported.FilesPacked.Should().BeGreaterThan(0);
        var ticket = _packages.OpenDownload(exported.Token);
        ticket.Should().NotBeNull();

        await using (var stream = File.OpenRead(ticket!.PhysicalPath))
        {
            var imported = await _packages.ImportAsync(stream, createWebsite: false, targetWebsiteId: 1);
            imported.CreatedWebsite.Should().BeFalse();
            imported.TargetWebsiteId.Should().Be(1);
            imported.TargetAddress.Should().Be("one.example");
            imported.FilesRestored.Should().BeGreaterThan(0);
        }

        await using var db = _db.NewContext();
        var site = await db.Websites.AsNoTracking().SingleAsync(w => w.WebsiteID == 1);
        site.WebsiteAddress.Should().Be("one.example");
        site.TradeName.Should().Be("One");

        var posts = await db.Posts.AsNoTracking().Where(p => p.WebsiteID == 1 && p.Title == "Hello post").ToListAsync();
        posts.Should().HaveCount(2);
        var post = posts.OrderByDescending(p => p.PostID).First();
        post.Slug.Should().Be("hello");
        var translation = await db.PostTranslations.AsNoTracking().SingleAsync(t => t.PostID == post.PostID);
        translation.Title.Should().Be("Hello fa");
        var comment = await db.ContentComments.AsNoTracking().SingleAsync(c => c.PostID == post.PostID && c.WebsiteID == 1);
        comment.Body.Should().Be("Nice");
        var linked = await db.Posts.Include(p => p.Tags).SingleAsync(p => p.PostID == post.PostID);
        linked.Tags.Should().ContainSingle(t => t.Name == "News");

        (await db.Posts.CountAsync(p => p.WebsiteID == 2)).Should().Be(1);
        var copied = await db.FileRecords.AsNoTracking().Where(f => f.WebsiteID == 1).OrderByDescending(f => f.FileRecordID).FirstAsync();
        var copiedPath = Path.Combine(_root, "1", copied.StoredFileName);
        File.Exists(copiedPath).Should().BeTrue();
        File.ReadAllText(copiedPath).Should().Be("hello-file");

        var purged = await _packages.PurgeAsync(1, keepMemberId: 10);
        purged.RowsDeleted.Should().BeGreaterThan(0);
        await using var after = _db.NewContext();
        (await after.Posts.CountAsync(p => p.WebsiteID == 1)).Should().Be(0);
        (await after.Tags.CountAsync(t => t.WebsiteID == 1)).Should().Be(0);
        (await after.ContentComments.CountAsync(c => c.WebsiteID == 1)).Should().Be(0);
        (await after.FileRecords.CountAsync(f => f.WebsiteID == 1)).Should().Be(0);
        (await after.Members.CountAsync(m => m.MemberID == 10)).Should().Be(1);
        (await after.Websites.CountAsync(w => w.WebsiteID == 1)).Should().Be(1);
        File.Exists(Path.Combine(_root, "1", "hello.txt")).Should().BeFalse();
        (await after.Posts.CountAsync(p => p.WebsiteID == 2)).Should().Be(1);
    }

    [Fact]
    public async Task Import_Creates_Website_When_Address_Is_Missing()
    {
        var exported = await _packages.ExportAsync(1);
        var ticket = _packages.OpenDownload(exported.Token);
        await using (var db = _db.NewContext())
        {
            var site = await db.Websites.SingleAsync(w => w.WebsiteID == 1);
            site.WebsiteAddress = "moved.example";
            await db.SaveChangesAsync();
        }

        SitePackageImportResult imported;
        await using (var stream = File.OpenRead(ticket!.PhysicalPath))
            imported = await _packages.ImportAsync(stream, createWebsite: true, targetWebsiteId: null);

        imported.CreatedWebsite.Should().BeTrue();
        imported.TargetAddress.Should().Be("one.example");
        imported.TargetWebsiteId.Should().NotBe(1);

        await using var check = _db.NewContext();
        var created = await check.Websites.AsNoTracking().SingleAsync(w => w.WebsiteID == imported.TargetWebsiteId);
        created.TradeName.Should().Be("One");
        created.BrandName.Should().Be("One");
        created.Email.Should().Be("one@example.com");
        created.DefaultCurrencyCode.Should().Be("USD");
        (await check.Posts.CountAsync(p => p.WebsiteID == 1 && p.Title == "Hello post")).Should().Be(1);
        var post = await check.Posts.AsNoTracking().SingleAsync(p => p.WebsiteID == created.WebsiteID);
        post.Title.Should().Be("Hello post");
        (await check.PostTranslations.CountAsync(t => t.PostID == post.PostID && t.Title == "Hello fa")).Should().Be(1);
        (await check.ContentComments.CountAsync(c => c.WebsiteID == created.WebsiteID && c.Body == "Nice")).Should().Be(1);
        (await check.Members.CountAsync(m => m.WebsiteID == created.WebsiteID && m.Username == "editor")).Should().Be(1);
        var file = await check.FileRecords.AsNoTracking().SingleAsync(f => f.WebsiteID == created.WebsiteID);
        File.ReadAllText(Path.Combine(_root, created.WebsiteID.ToString(), file.StoredFileName)).Should().Be("hello-file");
    }

    [Fact]
    public async Task Import_Adds_Rows_To_The_Chosen_Website()
    {
        var exported = await _packages.ExportAsync(1);
        var ticket = _packages.OpenDownload(exported.Token);
        SitePackageImportResult imported;
        await using (var stream = File.OpenRead(ticket!.PhysicalPath))
            imported = await _packages.ImportAsync(stream, createWebsite: false, targetWebsiteId: 2);

        imported.CreatedWebsite.Should().BeFalse();
        imported.TargetWebsiteId.Should().Be(2);
        imported.TargetAddress.Should().Be("two.example");

        await using var check = _db.NewContext();
        var site = await check.Websites.AsNoTracking().SingleAsync(w => w.WebsiteID == 2);
        site.TradeName.Should().Be("Two");
        site.WebsiteAddress.Should().Be("two.example");
        (await check.Posts.CountAsync(p => p.WebsiteID == 1 && p.Title == "Hello post")).Should().Be(1);
        (await check.Posts.CountAsync(p => p.WebsiteID == 2 && p.Title == "Hello post")).Should().Be(1);
        (await check.Posts.CountAsync(p => p.WebsiteID == 2 && p.Title == "Other site")).Should().Be(1);
    }

    [Fact]
    public async Task Import_SecondCopy_ReleasesGlobalUniques_AlreadyUsedByTheFirstSite()
    {
        await using (var db = _db.NewContext())
        {
            db.ProductCategories.Add(new ProductCategory
            {
                WebsiteID = 1,
                Name = "Animals",
                Slug = "animals",
                IsActive = true,
                SortOrder = 1,
                GoogleProductCategoryId = 10,
            });
            db.MarketplaceChannels.Add(new MarketplaceChannel
            {
                WebsiteID = 1,
                Provider = "GenericFeed",
                Title = "Shop feed",
                SettingsJSON = "{}",
                FeedToken = "feed-token-1",
                IncludeAllProducts = true,
                IsActive = true,
                CreatedAt = new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc),
            });
            await db.SaveChangesAsync();
        }

        var exported = await _packages.ExportAsync(1);
        var ticket = _packages.OpenDownload(exported.Token);
        SitePackageImportResult imported;
        await using (var stream = File.OpenRead(ticket!.PhysicalPath))
            imported = await _packages.ImportAsync(stream, createWebsite: true, targetWebsiteId: null);

        imported.CreatedWebsite.Should().BeTrue();
        imported.Warnings.Should().Contain(w => w.Contains("GoogleProductCategoryId", StringComparison.Ordinal));
        imported.Warnings.Should().Contain(w => w.Contains("FeedToken", StringComparison.Ordinal));

        await using var check = _db.NewContext();
        var copy = await check.ProductCategories.AsNoTracking().SingleAsync(c => c.WebsiteID == imported.TargetWebsiteId);
        copy.Name.Should().Be("Animals");
        copy.Slug.Should().Be("animals");
        copy.GoogleProductCategoryId.Should().BeNull();
        (await check.ProductCategories.CountAsync(c => c.WebsiteID == 1 && c.GoogleProductCategoryId == 10)).Should().Be(1);

        var feed = await check.MarketplaceChannels.AsNoTracking().SingleAsync(c => c.WebsiteID == imported.TargetWebsiteId);
        feed.Title.Should().Be("Shop feed");
        feed.FeedToken.Should().NotBe("feed-token-1");
        (await check.MarketplaceChannels.CountAsync(c => c.FeedToken == "feed-token-1")).Should().Be(1);
    }

    [Fact]
    public async Task Export_Omits_Users_From_Other_Websites_And_Reimport_Does_Not_Duplicate_Them()
    {
        await using (var db = _db.NewContext())
        {
            db.Policies.Add(new Policy { PolicyID = 6, WebsiteID = 2, Title = "Two editors", Active = true });
            db.Members.AddRange(
                new Member
                {
                    MemberID = 15, WebsiteID = 1, PolicyID = 5, Active = true,
                    Username = "later", Password = "stored-hash", Email = "later@example.com",
                    CellphoneNumber = "3", CountryCode = "98", RegisterDate = new DateOnly(2026, 2, 1),
                    Givenname = "La", Surname = "Ter", HashKey = Guid.NewGuid(),
                },
                new Member
                {
                    MemberID = 20, WebsiteID = 2, PolicyID = 6, Active = true, IsSiteAdmin = true,
                    Username = "outsider", Password = "stored-hash", Email = "outsider@example.com",
                    CellphoneNumber = "2", CountryCode = "98", RegisterDate = new DateOnly(2026, 1, 1),
                    Givenname = "Out", Surname = "Sider", HashKey = Guid.NewGuid(),
                });
            db.Posts.Add(new Post
            {
                PostID = 70, WebsiteID = 1, PostTypeID = 3, AuthorMemberID = 20,
                Slug = "by-outsider", Title = "By outsider", Status = 1, IsActive = true,
                CreatedAt = new DateTime(2026, 1, 6, 0, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2026, 1, 6, 0, 0, 0, DateTimeKind.Utc),
            });
            db.AdminNotifications.Add(new AdminNotification
            {
                AdminNotificationID = 50,
                MemberID = 20,
                WebsiteID = 1,
                NotificationType = 1,
                Title = "Foreign alert",
                Message = "From another site",
                IsRead = false,
                CreatedAt = new DateTime(2026, 1, 6, 0, 0, 0, DateTimeKind.Utc),
            });
            await db.SaveChangesAsync();
        }

        var exported = await _packages.ExportAsync(1);
        var ticket = _packages.OpenDownload(exported.Token);
        SitePackageImportResult imported;
        await using (var stream = File.OpenRead(ticket!.PhysicalPath))
            imported = await _packages.ImportAsync(stream, createWebsite: true, targetWebsiteId: null);

        imported.Warnings.Should().Contain(w => w.Contains("first user of this website", StringComparison.Ordinal));
        imported.Warnings.Should().NotContain(w => w.Contains("outsider", StringComparison.OrdinalIgnoreCase));

        await using (var check = _db.NewContext())
        {
            var members = await check.Members.AsNoTracking().Where(m => m.WebsiteID == imported.TargetWebsiteId).OrderBy(m => m.MemberID).ToListAsync();
            members.Select(m => m.Username).Should().Equal("editor", "later");
            (await check.Members.CountAsync(m => m.Username == "outsider")).Should().Be(1);
            (await check.Members.CountAsync(m => m.WebsiteID == 2 && m.Username == "outsider")).Should().Be(1);

            var post = await check.Posts.AsNoTracking().SingleAsync(p => p.WebsiteID == imported.TargetWebsiteId && p.Title == "By outsider");
            post.AuthorMemberID.Should().Be(members[0].MemberID);
            (await check.Posts.AsNoTracking().SingleAsync(p => p.PostID == 70)).AuthorMemberID.Should().Be(20);

            var note = await check.AdminNotifications.AsNoTracking().SingleAsync(n => n.WebsiteID == imported.TargetWebsiteId && n.Title == "Foreign alert");
            note.MemberID.Should().Be(members[0].MemberID);
        }

        await using (var stream = File.OpenRead(ticket.PhysicalPath))
            await _packages.ImportAsync(stream, createWebsite: false, targetWebsiteId: imported.TargetWebsiteId);

        await using var again = _db.NewContext();
        (await again.Members.CountAsync(m => m.WebsiteID == imported.TargetWebsiteId)).Should().Be(2);
        (await again.Members.CountAsync(m => m.Username == "outsider")).Should().Be(1);
    }

    public void Dispose()
    {
        _cache.Dispose();
        _db.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { /* temp */ }
    }

    private void Seed()
    {
        using var db = _db.NewContext();
        db.Currencies.Add(new Currency { CurrencyCode = "USD", Name = "US Dollar", Symbol = "$", DecimalDigits = 2, IsActive = true });
        db.Websites.AddRange(Site(1, "one.example", "One"), Site(2, "two.example", "Two"));
        db.Policies.Add(new Policy { PolicyID = 5, WebsiteID = 1, Title = "Editors", Active = true });
        db.Members.Add(new Member
        {
            MemberID = 10, WebsiteID = 1, PolicyID = 5, Active = true, IsSiteAdmin = true,
            Username = "editor", Password = "stored-hash", Email = "editor@example.com",
            CellphoneNumber = "1", CountryCode = "98", RegisterDate = new DateOnly(2026, 1, 1),
            Givenname = "Ed", Surname = "Itor", HashKey = Guid.NewGuid(),
        });
        db.PostTypes.Add(new PostType { PostTypeID = 3, WebsiteID = 1, Name = "Blog", Slug = "blog" });
        db.Posts.Add(new Post
        {
            PostID = 7, WebsiteID = 1, PostTypeID = 3, AuthorMemberID = 10,
            Slug = "hello", Title = "Hello post", Status = 1, IsActive = true,
            CreatedAt = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
        });
        db.Tags.Add(new Tag { TagID = 11, WebsiteID = 1, Name = "News", Slug = "news" });
        db.Posts.Add(new Post
        {
            PostID = 8, WebsiteID = 2, PostTypeID = 3, Slug = "other", Title = "Other site",
            Status = 1, IsActive = true,
            CreatedAt = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
            UpdatedAt = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
        });
        db.PostTranslations.Add(new PostTranslation
        {
            PostTranslationID = 4, PostID = 7, LanguageCode = "fa", Title = "Hello fa", Slug = "hello-fa",
        });
        db.ContentComments.Add(new ContentComment
        {
            ContentCommentID = 9, WebsiteID = 1, PostID = 7, AuthorName = "Guest", Body = "Nice",
            Status = 2, CreatedAt = new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc),
        });
        db.WebsiteStorageSettings.Add(new WebsiteStorageSetting
        {
            WebsiteStorageSettingsID = 6,
            WebsiteID = 1,
            StorageProvider = (short)StorageProviderType.LocalHost,
            StorageSettingsJSON = JsonSerializer.Serialize(new LocalStorageSettings { BasePath = _root, PublicBaseUrl = "" }),
            Active = true,
            MaxFileSizeKB = 1024,
        });
        db.FileRecords.Add(new FileRecord
        {
            FileRecordID = 12,
            WebsiteID = 1,
            WebsiteStorageSettingsID = 6,
            StorageProvider = (short)StorageProviderType.LocalHost,
            StoragePath = "1/hello.txt",
            CNDUrl = "/api/files/1/hello.txt",
            OriginalFileName = "hello.txt",
            StoredFileName = "hello.txt",
            MimeType = "text/plain",
            FileSizeKB = 1,
            UploadDate = new DateTime(2026, 1, 4, 0, 0, 0, DateTimeKind.Utc),
        });
        db.Posts.Local.Single(p => p.PostID == 7).Tags.Add(db.Tags.Local.Single(t => t.TagID == 11));
        db.SaveChanges();
    }

    private static Website Site(int id, string address, string name) => new()
    {
        WebsiteID = id,
        TradeName = name,
        BrandName = name,
        WebsiteAddress = address,
        AuthCode = Guid.NewGuid(),
        Active = true,
        Manager = "M",
        Mobile = "1",
        Email = name.ToLowerInvariant() + "@example.com",
        RegisterDate = new DateOnly(2026, 1, 1),
        DefaultLanguageCode = "en",
        DefaultCurrencyCode = "USD",
    };

    private sealed class StubHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}

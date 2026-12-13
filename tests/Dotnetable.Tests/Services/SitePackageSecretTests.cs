using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Entities;
using Dotnetable.Infrastructure.Data;
using Dotnetable.Infrastructure.Security;
using Dotnetable.Infrastructure.Services;
using Dotnetable.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Dotnetable.Tests.Services;

public class SitePackageSecretTests
{
    [Fact]
    public async Task Export_CarriesClearSecrets_And_Import_EncryptsWithDestinationKey()
    {
        var sourceKey = SettingProtector.DeriveKey(null, "source-admin-key-0123456789abcd")!;
        var destinationKey = SettingProtector.DeriveKey(null, "destination-admin-key-0123456789")!;
        var source = Open(sourceKey);
        var destination = Open(destinationKey);
        await using (var db = new AppDbContext(source.Options))
        {
            await db.Database.EnsureCreatedAsync();
            db.Currencies.Add(new Currency { CurrencyCode = "USD", Name = "US Dollar", Symbol = "$", DecimalDigits = 2, IsActive = true });
            db.Websites.Add(Site());
            db.EmailAccounts.Add(new EmailAccount
            {
                EmailAccountID = 4,
                WebsiteID = 1,
                AccountType = 0,
                Name = "No reply",
                EmailAddress = "noreply@one.example",
                Password = "mailbox-secret",
                MailServer = "smtp.one.example",
                SMTPPort = 587,
                EnableSSL = true,
                MailName = "One",
                IsDefault = true,
                Active = true,
            });
            db.WebsiteSmsSettings.Add(new WebsiteSmsSetting
            {
                WebsiteSmsSettingID = 8,
                WebsiteID = 1,
                Provider = "Kavenegar",
                Title = "live",
                SettingsJSON = "{\"apiKey\":\"secret-value\"}",
                IsActive = true,
                CreatedAt = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
            });
            await db.SaveChangesAsync();
        }

        var sourcePassword = Scalar(source.Connection, "SELECT Password FROM EmailAccounts");
        var sourceSms = Scalar(source.Connection, "SELECT SettingsJSON FROM WebsiteSmsSettings");
        sourcePassword.Should().StartWith(SettingProtector.Prefix);
        sourceSms.Should().StartWith(SettingProtector.Prefix);
        sourcePassword.Should().NotContain("mailbox-secret");

        var sourcePackages = Service(source.Options);
        var exported = await sourcePackages.ExportAsync(1);
        var ticket = sourcePackages.OpenDownload(exported.Token);
        var bytes = await File.ReadAllBytesAsync(ticket!.PhysicalPath);
        var package = ReadRows(bytes);
        package["EmailAccount"].Single()["Password"].GetString().Should().Be("mailbox-secret");
        package["WebsiteSmsSetting"].Single()["SettingsJSON"].GetString().Should().Be("{\"apiKey\":\"secret-value\"}");

        await using (var db = new AppDbContext(destination.Options))
            await db.Database.EnsureCreatedAsync();

        await using (var stream = new MemoryStream(bytes))
        {
            var imported = await Service(destination.Options).ImportAsync(stream, createWebsite: true, targetWebsiteId: null);
            imported.CreatedWebsite.Should().BeTrue();
        }

        var destinationPassword = Scalar(destination.Connection, "SELECT Password FROM EmailAccounts");
        var destinationSms = Scalar(destination.Connection, "SELECT SettingsJSON FROM WebsiteSmsSettings");
        destinationPassword.Should().StartWith(SettingProtector.Prefix);
        destinationSms.Should().StartWith(SettingProtector.Prefix);
        destinationPassword.Should().NotBe(sourcePassword);
        destinationSms.Should().NotBe(sourceSms);
        SettingProtector.Unprotect(destinationPassword, destinationKey).Should().Be("mailbox-secret");
        SettingProtector.Unprotect(destinationSms, destinationKey).Should().Be("{\"apiKey\":\"secret-value\"}");
        var wrongKey = () => SettingProtector.Unprotect(destinationPassword, sourceKey);
        wrongKey.Should().Throw<InvalidOperationException>();

        await using var check = new AppDbContext(destination.Options);
        var account = await check.EmailAccounts.SingleAsync();
        account.Password.Should().Be("mailbox-secret");
        (await check.WebsiteSmsSettings.SingleAsync()).SettingsJSON.Should().Be("{\"apiKey\":\"secret-value\"}");
        source.Connection.Dispose();
        destination.Connection.Dispose();
    }

    private static SitePackageService Service(DbContextOptions<AppDbContext> options) => new(
        new TestDbContextFactory(options),
        new MemoryCache(new MemoryCacheOptions()),
        new FileStorageProviderRegistry(Array.Empty<IFileStorageProvider>()),
        new StubHttp(),
        new ConfigurationBuilder().Build(),
        Path.GetTempPath());

    private static (SqliteConnection Connection, DbContextOptions<AppDbContext> Options) Open(byte[] key)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = ":memory:",
            Mode = SqliteOpenMode.Memory,
            ForeignKeys = false,
        }.ToString());
        connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .UseSettingProtection(key)
            .Options;
        return (connection, options);
    }

    private static string Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (string)command.ExecuteScalar()!;
    }

    private static Dictionary<string, List<Dictionary<string, JsonElement>>> ReadRows(byte[] zipBytes)
    {
        using var stream = new MemoryStream(zipBytes);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var rows = new Dictionary<string, List<Dictionary<string, JsonElement>>>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith("data/", StringComparison.Ordinal) || !entry.FullName.EndsWith(".json", StringComparison.Ordinal))
                continue;
            using var json = entry.Open();
            rows[Path.GetFileNameWithoutExtension(entry.Name)] =
                JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(json) ?? new();
        }

        return rows;
    }

    private static Website Site() => new()
    {
        WebsiteID = 1,
        TradeName = "One",
        BrandName = "One",
        WebsiteAddress = "one.example",
        AuthCode = Guid.NewGuid(),
        Active = true,
        Manager = "M",
        Mobile = "1",
        Email = "one@example.com",
        RegisterDate = new DateOnly(2026, 1, 1),
        DefaultLanguageCode = "en",
        DefaultCurrencyCode = "USD",
    };

    private sealed class StubHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}

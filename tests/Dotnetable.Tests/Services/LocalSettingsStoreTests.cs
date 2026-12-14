using Dotnetable.Infrastructure.Data;
using FluentAssertions;
using Xunit;

namespace Dotnetable.Tests.Services;

public class LocalSettingsStoreTests
{
    [Fact]
    public void ReadsConnectionString_WhenFileContainsComments()
    {
        var path = Path.Combine(Path.GetTempPath(), "dn-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, """
                {
                  // old connection, kept for reference
                  // "ConnectionString": "Server=localhost;Database=__unconfigured;"
                  "Database": {
                    "Provider": "SqlServer",
                    "ConnectionString": "Server=db.example;Database=shop;User Id=app;Password=secret;TrustServerCertificate=True;"
                  }
                }
                """);

            var store = new LocalSettingsStore(path, "SqlServer", defaultConnectionString: null);

            store.IsConfigured.Should().BeTrue();
            store.Provider.Should().Be("SqlServer");
            store.ConnectionString.Should().Be("Server=db.example;Database=shop;User Id=app;Password=secret;TrustServerCertificate=True;");
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}

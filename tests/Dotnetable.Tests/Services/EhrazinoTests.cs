using Dotnetable.Domain.Entities;
using Dotnetable.Infrastructure.Data;
using Dotnetable.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;
using static Dotnetable.Infrastructure.Services.EhrazinoService;

namespace Dotnetable.Tests.Services;

public class EhrazinoTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Current = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    private sealed class Provider : HttpMessageHandler, IHttpClientFactory
    {
        public int Calls;
        public int ShahkarCalls;
        public bool Match = true;
        public HttpClient CreateClient(string name) => new(this, false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Assert.Equal("Bearer ehr_live_testonly", request.Headers.Authorization!.ToString());
            var body = await request.Content!.ReadAsStringAsync(ct);
            Assert.Contains("09120000000", body);
            bool smsOnly = request.RequestUri!.AbsolutePath == "/api/v1/sms-otp/";
            Assert.Equal(!smsOnly, body.Contains("nationalCode"));
            if (!smsOnly) ShahkarCalls++;
            var json = !body.Contains("verification_id")
                ? """{"ok":true,"data":{"otp_sent":true,"verification_id":"ticket","expires_in":120}}"""
                : smsOnly ? """{"ok":true,"data":{"verified":true}}"""
                : Match ? """{"ok":true,"data":{"matched":true}}""" : """{"ok":true,"data":{"matched":false}}""";
            return new HttpResponseMessage { Content = new StringContent(json) };
        }
    }

    [Fact]
    public async Task IsolatesSitesAndBindsProofToProfile()
    {
        var path = Path.GetTempFileName();
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            {
                ["Ehrazino:DatabasePath"] = path,
                ["Ehrazino:MasterKey"] = Convert.ToBase64String(new byte[32])
            }).Build();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
            using var db = new AppDbContext(options);
            var user = new WebsiteClient { WebsiteID = 1, WebsiteClientID = 5, Active = true,
                Cellphone = "09120000000", NationalId = "0013542419" };
            db.WebsiteClients.Add(user);
            await db.SaveChangesAsync();
            var provider = new Provider();
            var clock = new Clock();
            var service = new EhrazinoService(config, provider, new TestDbContextFactory(options), clock);
            service.Configure(1, "ehr_live_testonly", 1);
            Assert.False(ValidCode("1111111111"));
            Assert.Equal(Result.Disabled, await service.CheckAsync(2,5,false,null,default));
            Assert.Equal(Result.Invalid, await service.CheckAsync(1,5,false,"12345",default));
            Assert.Equal(Result.Sent, await service.CheckAsync(1,5,false,null,default));
            for (int site = 2; site <= 4; site++)
            {
                service.Configure(site, "ehr_live_testonly", 5);
                db.WebsiteClients.Add(new WebsiteClient { WebsiteID = site, WebsiteClientID = site, Active = true,
                    Cellphone = "+989120000000", NationalId = user.NationalId });
            }
            await db.SaveChangesAsync();
            Assert.Equal(Result.Limited, await service.CheckAsync(2,2,false,null,default));
            Assert.Equal(Result.Limited, await service.CheckAsync(1,5,false,null,default));
            Assert.Equal(Result.Verified, await service.CheckAsync(1,5,false,"12345",default));
            Assert.Equal(Result.Verified, await service.CheckAsync(1,5,true,null,default));
            user.Cellphone = "09120000001";
            await db.SaveChangesAsync();
            Assert.Equal(Result.Pending, await service.CheckAsync(1,5,true,null,default));
            Assert.Equal(2, provider.Calls);
            clock.Current = clock.Current.AddDays(6);
            Assert.Equal(Result.Pending, await service.CheckAsync(2,2,true,null,default));
            Assert.Equal(Result.Sent, await service.CheckAsync(2,2,false,null,default));
            Assert.Equal(Result.Pending, await service.CheckAsync(2,2,true,null,default));
            Assert.Equal(Result.Verified, await service.CheckAsync(2,2,false,"12345",default));
            Assert.Equal(2, provider.ShahkarCalls);
            clock.Current = clock.Current.AddDays(1);
            provider.Match = false;
            Assert.Equal(Result.Sent, await service.CheckAsync(3,3,false,null,default));
            Assert.Equal(Result.Invalid, await service.CheckAsync(3,3,false,"12345",default));
            Assert.Equal(Result.Sent, await service.CheckAsync(4,4,false,null,default));
            Assert.Equal(5, provider.ShahkarCalls);
            user.Cellphone = "09120000000";
            user.HashKey = Guid.NewGuid();
            await db.SaveChangesAsync();
            clock.Current = clock.Current.AddYears(2);
            service = new EhrazinoService(config, provider, new TestDbContextFactory(options), clock);
            Assert.Equal(Result.Verified, await service.CheckAsync(1,5,false,null,default));
            Assert.Equal(Result.Verified, await service.CheckAsync(2,2,true,null,default));
            Assert.Equal(7, provider.Calls);
        }
        finally
        {
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 5 }.ToString());
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
            File.Delete(path);
        }
    }
}

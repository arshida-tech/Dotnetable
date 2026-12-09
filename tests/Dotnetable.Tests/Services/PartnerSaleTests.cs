using System.Text.Json;
using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Entities;
using Dotnetable.Domain.Enums;
using Dotnetable.Infrastructure.Data;
using Dotnetable.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Dotnetable.Tests.Services;

public class PartnerSaleTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly OrderService _orders;
    private readonly int _websiteId;
    private readonly int _clientId;

    public PartnerSaleTests()
    {
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = ":memory:",
            Mode = SqliteOpenMode.Memory,
            ForeignKeys = true,
        }.ToString());
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using (var created = new AppDbContext(_options))
            created.Database.EnsureCreated();

        using (var seed = new AppDbContext(_options))
        {
            seed.Currencies.Add(new Currency { CurrencyCode = "USD", Name = "US Dollar", Symbol = "$", DecimalDigits = 2, IsActive = true });
            seed.SaveChanges();
            var website = new Website
            {
                TradeName = "Site", BrandName = "Site", WebsiteAddress = "site.test",
                AuthCode = Guid.NewGuid(), Active = true, Manager = "Mgr", Mobile = "1",
                Email = "mgr@site.test", RegisterDate = DateOnly.FromDateTime(DateTime.UtcNow),
                DefaultLanguageCode = "en", DefaultCurrencyCode = "USD",
            };
            seed.Websites.Add(website);
            seed.SaveChanges();
            var client = new WebsiteClient
            {
                WebsiteID = website.WebsiteID,
                Email = "buyer@site.test",
                Active = true,
                RegisterDate = DateOnly.FromDateTime(DateTime.UtcNow),
                HashKey = Guid.NewGuid(),
                Givenname = "Ali",
                Surname = "Rezaei",
            };
            seed.WebsiteClients.Add(client);
            seed.SaveChanges();
            _websiteId = website.WebsiteID;
            _clientId = client.WebsiteClientID;
        }

        var currency = new Mock<ICurrencyConversionService>();
        currency.Setup(c => c.GetActiveRateAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(("USD", 1m));
        var credit = new Mock<IVendorCreditService>();
        credit.Setup(c => c.SettleHostOrderAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var notifications = new Mock<IAdminNotificationService>();
        notifications.Setup(n => n.NotifySiteAdminsAsync(
                It.IsAny<int>(), It.IsAny<AdminNotificationType>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _orders = new OrderService(
            new TestDbContextFactory(_options),
            Mock.Of<IInventoryService>(),
            Mock.Of<IVendorProductService>(),
            Mock.Of<IShippingService>(),
            Mock.Of<ITaxService>(),
            Mock.Of<ICouponService>(),
            currency.Object,
            Mock.Of<ICartService>(),
            notifications.Object,
            credit.Object,
            Mock.Of<IDigitalDeliveryService>(),
            Mock.Of<IEmailService>(),
            Mock.Of<ISmsSender>(),
            Mock.Of<IWhatsAppSender>(),
            Mock.Of<IFinancialLedgerService>(),
            Mock.Of<IStockDocumentService>(),
            Mock.Of<IWarehouseService>(),
            NullLogger<OrderService>.Instance);
    }

    [Fact]
    public async Task PartnerSale_StoresTheCallerDocument_AndBuildsAHiddenService()
    {
        using var payload = JsonDocument.Parse("{\"room\":\"B\",\"minutes\":20}");
        var result = await _orders.RecordPartnerSaleAsync(_websiteId, _clientId, new PartnerSaleWrite
        {
            Partner = "Clinic",
            Kind = "visit",
            Scope = "online",
            Title = "ویزیت",
            Description = "نوبت",
            Amount = 10,
            Cost = 4,
            Tax = 0,
            Quantity = 2,
            Reference = "APT-9",
            Payload = payload.RootElement.Clone(),
        });

        result.Success.Should().BeTrue(result.Error);
        using var read = new AppDbContext(_options);
        var order = await read.Orders.Include(o => o.OrderItems).SingleAsync(o => o.OrderID == result.OrderId);
        order.PartnerKey.Should().Be("clinic");
        order.PartnerKind.Should().Be("visit");
        order.PartnerReference.Should().Be("APT-9");
        order.PartnerPayload.Should().Be("{\"room\":\"B\",\"minutes\":20}");
        order.GrandTotal.Should().Be(20);
        order.OrderItems.Single().SkuSnapshot.Should().Be("SVC-CLINIC-VISIT-ONLINE");
        order.OrderItems.Single().Quantity.Should().Be(2);

        var product = await read.Products.SingleAsync(p => p.WebsiteID == _websiteId);
        product.IsCatalogOnly.Should().BeTrue();
        product.RequiresShipping.Should().BeFalse();
        product.ShortDescription.Should().Contain("فاکتور");

        var found = await _orders.GetByPartnerReferenceAsync(_websiteId, _clientId, "clinic", "APT-9");
        found!.OrderID.Should().Be(order.OrderID);
        found.PartnerPayload.Should().Contain("room");
    }

    [Fact]
    public async Task TravelSale_IsTheSamePartnerOrder_WithTheTravelSku()
    {
        var result = await _orders.RecordTravelAsync(_websiteId, _clientId, new TravelOrderWrite
        {
            Kind = "flight",
            Scope = "domestic",
            Amount = 100,
            Tax = 5,
            Reference = "PNR1",
        });

        result.Success.Should().BeTrue(result.Error);
        using var read = new AppDbContext(_options);
        var order = await read.Orders.Include(o => o.OrderItems).SingleAsync();
        order.PartnerKey.Should().Be("travel");
        order.PartnerKind.Should().Be("flight");
        order.OrderItems.Single().SkuSnapshot.Should().Be("TRAVEL-FLIGHT-IR");
        order.TaxTotal.Should().Be(5);
        order.Note.Should().NotContain("بلیت");
    }

    [Fact]
    public async Task TravelSale_RejectsAKindThatIsNotFlightOrHotel()
    {
        var result = await _orders.RecordTravelAsync(_websiteId, _clientId, new TravelOrderWrite { Kind = "train", Amount = 1 });
        result.Success.Should().BeFalse();
        result.Error.Should().Be("Kind must be flight or hotel.");
    }

    [Fact]
    public async Task PartnerSale_RejectsAPayloadThatIsNotAnObjectOrArray()
    {
        using var payload = JsonDocument.Parse("\"ticket\"");
        var result = await _orders.RecordPartnerSaleAsync(_websiteId, _clientId, new PartnerSaleWrite
        {
            Partner = "clinic",
            Kind = "visit",
            Amount = 1,
            Payload = payload.RootElement.Clone(),
        });
        result.Success.Should().BeFalse();
        result.Error.Should().Be("Payload must be a JSON object or array.");
    }

    [Fact]
    public async Task Update_RewritesOnlyAConnectedSale()
    {
        using var payload = JsonDocument.Parse("{\"done\":false}");
        var recorded = await _orders.RecordPartnerSaleAsync(_websiteId, _clientId, new PartnerSaleWrite
        {
            Partner = "lms",
            Kind = "course",
            Title = "دوره",
            Amount = 30,
            Tax = 0,
            Payload = payload.RootElement.Clone(),
        });
        recorded.Success.Should().BeTrue(recorded.Error);

        using var next = JsonDocument.Parse("{\"done\":true}");
        var updated = await _orders.UpdatePartnerSaleAsync(_websiteId, _clientId, recorded.OrderId!.Value, new PartnerSaleUpdate
        {
            Reference = "ENR-1",
            Description = "دسترسی داده شد",
            Payload = next.RootElement.Clone(),
        });
        updated.Success.Should().BeTrue(updated.Error);

        int plainId;
        using (var seed = new AppDbContext(_options))
        {
            var plain = new Order
            {
                WebsiteID = _websiteId,
                OrderNumber = "plain-1",
                WebsiteClientID = _clientId,
                Status = 1,
                CurrencyCode = "USD",
                ExchangeRateToUsd = 1,
                CreatedAt = DateTime.UtcNow,
            };
            seed.Orders.Add(plain);
            seed.SaveChanges();
            plainId = plain.OrderID;
        }

        var blocked = await _orders.UpdatePartnerSaleAsync(_websiteId, _clientId, plainId, new PartnerSaleUpdate { Reference = "NO" });
        blocked.Success.Should().BeFalse();

        using var read = new AppDbContext(_options);
        var order = await read.Orders.Include(o => o.OrderItems).SingleAsync(o => o.OrderID == recorded.OrderId);
        order.PartnerReference.Should().Be("ENR-1");
        order.PartnerPayload.Should().Be("{\"done\":true}");
        order.OrderItems.Single().LineDescription.Should().Be("دسترسی داده شد");
    }

    public void Dispose() => _connection.Dispose();
}

using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Entities;
using Dotnetable.Infrastructure.Data;
using Dotnetable.Infrastructure.Services;
using Dotnetable.Infrastructure.Payments;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Dotnetable.Tests.Services;

public class ClientWalletManualOpsTests : IDisposable
{
    private readonly RelationalTestDb _db;
    private readonly AppDbContext _context;
    private readonly ClientWalletService _wallets;
    private readonly ClientWalletWithdrawalService _withdrawals;
    private readonly PaymentService _payments;

    public ClientWalletManualOpsTests()
    {
        // Relational: the wallet balance now moves with a conditional UPDATE, which the InMemory
        // provider cannot execute at all. See RelationalTestDb.
        _db = new RelationalTestDb();
        _context = _db.NewContext();
        // Services open a context per call now; the factory points at the same database so the
        // fixture can still seed and assert through its own _context.
        var factory = new TestDbContextFactory(_db.Options);

        var currency = new CurrencyConversionService(factory);
        _wallets = new ClientWalletService(factory, currency);
        _withdrawals = new ClientWalletWithdrawalService(
            factory, _wallets, new Mock<IAdminNotificationService>().Object, currency);
        var orders = new Mock<IOrderService>();
        orders.Setup(o => o.TransitionStatusAsync(It.IsAny<int>(), OrderStatus.Paid, null, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _payments = new PaymentService(
            factory, _wallets, orders.Object,
            new Mock<IAdminNotificationService>().Object,
            new Mock<IFinancialLedgerService>().Object,
            new Mock<IStockDocumentService>().Object);
        Seed();
    }

    private void Seed()
    {
        _context.Currencies.Add(new Currency
        {
            CurrencyCode = "IRR",
            Name = "Rial",
            Symbol = "﷼",
            DecimalDigits = 0,
            IsActive = true,
        });
        _context.Websites.Add(new Website
        {
            WebsiteID = 1,
            TradeName = "Shop",
            BrandName = "Shop",
            WebsiteAddress = "shop.local",
            AuthCode = Guid.NewGuid(),
            Active = true,
            Manager = "Mgr",
            Mobile = "100",
            Email = "admin@shop.local",
            RegisterDate = DateOnly.FromDateTime(DateTime.Today),
            DefaultLanguageCode = "fa",
            DefaultCurrencyCode = "IRR",
        });
        _context.WebsiteClients.Add(new WebsiteClient
        {
            WebsiteClientID = 100,
            WebsiteID = 1,
            Cellphone = "09120000000",
            CountryCode = "98",
            Email = "cust@shop.local",
            Givenname = "Ali",
            Surname = "Customer",
            Active = true,
            RegisterDate = DateOnly.FromDateTime(DateTime.UtcNow),
            HashKey = Guid.NewGuid(),
            ClientLevel = 1,
            Password = "x",
        });
        _context.Members.Add(new Member
        {
            MemberID = 10,
            WebsiteID = 1,
            Username = "admin",
            Password = "x",
            Email = "admin@shop.local",
            CellphoneNumber = "09121111111",
            CountryCode = "98",
            Givenname = "Admin",
            Surname = "User",
            Active = true,
            RegisterDate = DateOnly.FromDateTime(DateTime.Today),
            HashKey = Guid.NewGuid(),
            PolicyID = 1,
        });
        _context.ClientBankAccounts.Add(new ClientBankAccount
        {
            ClientBankAccountID = 7,
            WebsiteID = 1,
            WebsiteClientID = 100,
            OwnerName = "Ali Customer",
            IBAN = "IR000000000000000000000001",
            IsActive = true,
            IsDefault = true,
            CreatedAt = DateTime.UtcNow,
        });
        _context.BankAccounts.Add(new BankAccount
        {
            BankAccountID = 3,
            BankID = 1,
            WebsiteID = 1,
            Title = "Shop IRR",
            AccountNumber = "123",
            IsActive = true,
            CreatedByMemberId = 10,
        });
        _context.WebsiteWalletCurrencies.Add(new WebsiteWalletCurrency
        {
            WebsiteID = 1,
            CurrencyCode = "IRR",
            IsDefault = true,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        });
        _context.ClientWallets.Add(new ClientWallet
        {
            ClientWalletID = 1,
            WebsiteID = 1,
            WebsiteClientID = 100,
            CurrencyCode = "IRR",
            Balance = 0,
            BalanceUsd = 0,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            RowVersion = new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 },
        });
        _context.SaveChanges();
    }

    private static OrderService CreateOrders(TestDbContextFactory factory) =>
        new OrderService(factory, Mock.Of<IInventoryService>(), Mock.Of<IVendorProductService>(),
            Mock.Of<IShippingService>(), Mock.Of<ITaxService>(), Mock.Of<ICouponService>(),
            new CurrencyConversionService(factory), Mock.Of<ICartService>(), Mock.Of<IAdminNotificationService>(),
            Mock.Of<IVendorCreditService>(), Mock.Of<IDigitalDeliveryService>(), Mock.Of<IEmailService>(),
            Mock.Of<ISmsSender>(), Mock.Of<IWhatsAppSender>(), Mock.Of<IFinancialLedgerService>(),
            Mock.Of<IStockDocumentService>(), Mock.Of<IWarehouseService>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<OrderService>.Instance);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QuickLink_OnlyOneReceipt_RequiresReview_AndAllowsRetryAfterRejection(bool card)
    {
        var factory = new TestDbContextFactory(_db.Options);
        var orders = CreateOrders(factory);
        var links = new QuickPaymentService(factory, orders);
        var payments = new PaymentService(factory, _wallets, orders, Mock.Of<IAdminNotificationService>(),
            Mock.Of<IFinancialLedgerService>(), Mock.Of<IStockDocumentService>());
        (await links.CreateAsync(1, 100, 10, "Work", null, 0)).Success.Should().BeFalse();
        (await links.CreateAsync(1, 900, 10, "Work", null, 100)).Success.Should().BeFalse();
        var result = await links.CreateAsync(1, 100, 10, "Repair", "Service call", 140000);
        result.Success.Should().BeTrue(result.Error);
        var order = await _context.Orders.AsNoTracking().SingleAsync();
        var key = order.PaymentLinkKey!.Value;
        QuickPaymentUrl.Build("shop.local", key).Should().Be($"https://shop.local/pay/{key:N}");
        (await links.FindAsync(2, key)).Should().BeNull();
        (await links.FindAsync(1, Guid.NewGuid())).Should().BeNull();
        var page = (await links.FindAsync(1, key))!.Invoice;
        page.CanPay.Should().BeTrue();
        page.Details.Should().Be("Service call");
        page.Amount.Should().Be(140000);
        var account = await _context.BankAccounts.SingleAsync();
        account.CardNumber = card ? "1234" : null;
        account.AccountNumber = card ? null : "9876";
        FileRecord Receipt(string name) => new()
        {
            OriginalFileName = name, StoredFileName = name, WebsiteID = 1, MimeType = "image/jpeg",
            Title = "Payment receipt #100", FileCategory = (byte)Dotnetable.Domain.Enums.FileCategory.Image
        };
        var first = Receipt("one.jpg");
        var second = Receipt("two.jpg");
        _context.AddRange(first, second);
        await _context.SaveChangesAsync();
        var id = order.OrderID;
        (await payments.SubmitBankReceiptAsync(1, 100, id, 3, first.FileRecordID)).Success.Should().BeFalse();
        account.IsForOfflinePayment = true;
        await _context.SaveChangesAsync();
        (await payments.SubmitBankReceiptAsync(1, 100, id, 3, 900)).Success.Should().BeFalse();
        var receipt = await payments.SubmitBankReceiptAsync(1, 100, id, 3, first.FileRecordID);
        receipt.Success.Should().BeTrue(receipt.Error);
        (await links.FindAsync(1, key))!.Invoice.Reviewing.Should().BeTrue();
        var api = new Dotnetable.API.Controllers.OrdersController(orders, Mock.Of<IWebsiteService>(),
            Mock.Of<IVatInvoiceService>(), Mock.Of<IAdminNotificationService>(), payments);
        api.ControllerContext.HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                [new System.Security.Claims.Claim(Dotnetable.Application.Authorization.ClientClaims.ClientId, "100")]))
        };
        var response = (Microsoft.AspNetCore.Mvc.OkObjectResult)await api.GetById(id);
        var json = System.Text.Json.JsonSerializer.Serialize(response.Value);
        json.Should().NotContain("PaymentLinkKey").And.NotContain("Password");
        System.Text.Json.JsonSerializer.Deserialize<Order>(json)!.Payments.Single().Status.Should().Be((byte)PaymentStatus.Pending);
        (await payments.SubmitBankReceiptAsync(1, 100, id, 3, second.FileRecordID)).Success.Should().BeFalse();
        (await payments.VerifyAsync(receipt.Payment!.PaymentID, 10, false, null)).Should().BeTrue();
        (await links.FindAsync(1, key))!.Invoice.Rejected.Should().BeTrue();
        (await payments.SubmitBankReceiptAsync(1, 100, id, 3, first.FileRecordID)).Success.Should().BeFalse();
        var retry = await payments.SubmitBankReceiptAsync(1, 100, id, 3, second.FileRecordID);
        (await payments.VerifyAsync(retry.Payment!.PaymentID, 10, true, null)).Should().BeTrue();
        (await payments.VerifyAsync(retry.Payment.PaymentID, 10, true, null)).Should().BeFalse();
        (await links.FindAsync(1, key))!.Invoice.Status.Should().Be(OrderStatus.Paid);
        (await links.FindAsync(1, key))!.Invoice.CanPay.Should().BeFalse();
    }

    [Fact]
    public async Task QuickLink_UsesStoredPrice_AndOnlyVerifiedGatewayCallbackPaysOrder()
    {
        var factory = new TestDbContextFactory(_db.Options);
        var orders = CreateOrders(factory);
        var links = new QuickPaymentService(factory, orders);
        var result = await links.CreateAsync(1, 100, 10, "Installation", null, 75000);
        var id = result.OrderId!.Value;
        _context.PaymentGateways.Add(new PaymentGateway { PaymentGatewayID = 5, WebsiteID = 1,
            Name = "Test", Provider = "Test", IsActive = true });
        await _context.SaveChangesAsync();
        var key = (await _context.Orders.AsNoTracking().SingleAsync()).PaymentLinkKey!.Value;
        var provider = new Mock<IPaymentGatewayProvider>();
        provider.SetupGet(p => p.Key).Returns("Test");
        provider.Setup(p => p.IsConfigured(It.IsAny<PaymentGatewayContext>())).Returns(true);
        provider.Setup(p => p.InitiateAsync(It.IsAny<PaymentGatewayContext>(),
            It.Is<GatewayPaymentRequest>(r => r.Amount == 75000 && r.CurrencyCode == "IRR"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GatewayInitiateResult.Ok("https://gateway.test", "abc"));
        provider.Setup(p => p.VerifyAsync(It.IsAny<PaymentGatewayContext>(), It.IsAny<GatewayCallback>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GatewayVerifyResult.Ok("ref", 75000));
        var online = new OnlinePaymentService(factory, new PaymentGatewayProviderRegistry([provider.Object]),
            orders, Mock.Of<IFinancialLedgerService>(), _wallets, Mock.Of<ISiteCreditService>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<OnlinePaymentService>.Instance);
        var url = QuickPaymentUrl.Build("shop.local", key) + "/return";
        (await online.StartAsync(1, 100, id, 5, url)).Success.Should().BeTrue();
        (await links.FindAsync(1, key))!.Invoice.CanPay.Should().BeFalse();
        (await online.StartAsync(1, 100, id, 5, url)).Success.Should().BeFalse();
        (await links.FindAsync(1, key))!.Invoice.Status.Should().Be(OrderStatus.PendingPayment);
        var callback = new GatewayCallback("abc", "OK", new Dictionary<string, string>());
        (await online.CompleteAsync(1, callback)).Paid.Should().BeTrue();
        (await online.CompleteAsync(1, callback)).AlreadyVerified.Should().BeTrue();
        (await links.FindAsync(1, key))!.Invoice.Status.Should().Be(OrderStatus.Paid);
        (await online.StartAsync(1, 100, id, 5, url)).Success.Should().BeFalse();
    }

    [Fact]
    public async Task Supplement_BillsOnlyNewItems_AndKeepsParentPaid()
    {
        var factory = new TestDbContextFactory(_db.Options);
        var orders = CreateOrders(factory);
        var service = new OrderAdjustmentService(factory, orders, _wallets, Mock.Of<IFinancialLedgerService>(),
            Mock.Of<IStockDocumentService>(), Mock.Of<IWarehouseService>(), Mock.Of<IInventoryService>(),
            Mock.Of<IVendorProductService>());
        var original = new Order
        {
            WebsiteID = 1, WebsiteClientID = 100, CurrencyCode = "IRR", OrderNumber = "SALE1",
            SubTotal = 200, GrandTotal = 200, PaidAt = DateTime.UtcNow, Status = (byte)OrderStatus.Paid
        };
        var variant = new ProductVariant
        {
            WebsiteID = 1, IsActive = true, Sku = "B", ReferencePrice = 30, Title = "B",
            Product = new Product { WebsiteID = 1, IsActive = true, Title = "Book", Slug = "book" }
        };
        _context.AddRange(original, variant);
        await _context.SaveChangesAsync();
        var result = await service.AddAsync(1, original.OrderID, 10, variant.ProductVariantID, null, 2);
        result.Success.Should().BeTrue(result.Error);
        var child = await orders.GetByIdAsync(result.OrderId!.Value, 100);
        child!.GrandTotal.Should().Be(60);
        child.Status.Should().Be((byte)OrderStatus.PendingPayment);
        child.ParentOrderID.Should().Be(original.OrderID);
        (await orders.GetByIdAsync(child.OrderID, 101)).Should().BeNull();
        var parent = await orders.GetByIdAsync(original.OrderID, 100);
        parent!.Status.Should().Be((byte)OrderStatus.Paid);
        parent.CombinedTotal.Should().Be(260);
        await _payments.RecordWalletDepositAsync(1, 100, 60, "IRR", 3, "Deposit", "TX", null, 10);
        var paid = await _payments.PayWithWalletAsync(1, 100, child.OrderID);
        paid.Payment!.Amount.Should().Be(60);
    }

    [Fact]
    public async Task CreditOrderLine_UsesFrozenNetPrice_AndRejectsDuplicateOrForeignRequests()
    {
        var factory = new TestDbContextFactory(_db.Options);
        var service = new OrderAdjustmentService(factory, Mock.Of<IOrderService>(), _wallets,
            Mock.Of<IFinancialLedgerService>(), Mock.Of<IStockDocumentService>(), Mock.Of<IWarehouseService>(),
            Mock.Of<IInventoryService>(), Mock.Of<IVendorProductService>());
        var order = new Order
        {
            WebsiteID = 1, WebsiteClientID = 100, CurrencyCode = "IRR", OrderNumber = "SALE1",
            SubTotal = 200, DiscountTotal = 40, ShippingTotal = 20, GrandTotal = 180,
            PaidAt = DateTime.UtcNow, Status = (byte)OrderStatus.Paid,
            OrderItems = [new() { WebsiteID = 1, SourceWebsiteID = 1, TitleSnapshot = "Book",
                SkuSnapshot = "B", Quantity = 2, UnitPrice = 100, TotalPrice = 200 }],
            Payments = [new() { WebsiteID = 1, WebsiteClientID = 100, CurrencyCode = "IRR",
                Amount = 180, Status = (byte)PaymentStatus.Paid }]
        };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();
        var item = order.OrderItems.Single().OrderItemID;
        (await service.CreditAsync(2, order.OrderID, 10, item, 1, 0)).Should().NotBeNull();
        (await service.CreditAsync(1, order.OrderID, 10, item, 3, 0)).Should().NotBeNull();
        (await service.CreditAsync(1, order.OrderID, 10, item, 1, 0)).Should().BeNull();
        (await service.CreditAsync(1, order.OrderID, 10, item, 1, 0)).Should().NotBeNull();
        _context.ChangeTracker.Clear();
        (await _context.ClientWallets.SingleAsync()).Balance.Should().Be(80);
        (await _context.PaymentRefunds.SingleAsync()).Amount.Should().Be(80);
        var saved = await _context.Orders.Include(o => o.OrderItems).SingleAsync();
        saved.OrderItems.Single().RemainingQuantity.Should().Be(1);
        saved.GrandTotal.Should().Be(180);
        saved.Supplements.Add(new(2, "SALE2", (byte)OrderStatus.PendingPayment, 35));
        saved.CombinedTotal.Should().Be(135);

        var ledger = new Mock<IFinancialLedgerService>();
        ledger.Setup(l => l.PostCustomerRefundAsync(order.OrderID, It.IsAny<int>(), 80,
            It.IsAny<string?>(), 10, It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("Ledger unavailable"));
        var failing = new OrderAdjustmentService(factory, Mock.Of<IOrderService>(), _wallets,
            ledger.Object, Mock.Of<IStockDocumentService>(), Mock.Of<IWarehouseService>(),
            Mock.Of<IInventoryService>(), Mock.Of<IVendorProductService>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.CreditAsync(1, order.OrderID, 10, item, 1, 1));
        _context.ChangeTracker.Clear();
        (await _context.ClientWallets.SingleAsync()).Balance.Should().Be(80);
        (await _context.OrderItems.SingleAsync()).RemainingQuantity.Should().Be(1);
        (await _context.PaymentRefunds.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task RecordWalletDeposit_CreditsWallet_AndMarksAdminPayment()
    {
        var (ok, err, payment) = await _payments.RecordWalletDepositAsync(
            1, 100, 250_000, "IRR", 3, "Card-to-card from customer", "TRX-1", null, 10);

        ok.Should().BeTrue(err);
        payment.Should().NotBeNull();
        payment!.OrderID.Should().BeNull();
        payment.CreatedByMemberID.Should().Be(10);
        payment.Status.Should().Be((byte)PaymentStatus.Paid);
        payment.ClientWalletTransactionID.Should().NotBeNull();
        payment.GatewayRefNumber.Should().Be("Card-to-card from customer");

        var balance = await _wallets.GetBalanceAsync(1, 100, "IRR");
        balance.Should().Be(250_000);

        var history = await _wallets.GetHistoryAsync(1, 100, new GridQuery { PageSize = 10 }, "IRR");
        history.Items.Should().ContainSingle(t =>
            t.Type == (byte)ClientWalletTransactionType.AdminDeposit
            && t.Amount == 250_000
            && t.CreatedByMemberID == 10);
    }

    [Fact]
    public async Task RecordWalletDeposit_RequiresDescription()
    {
        var (ok, err, _) = await _payments.RecordWalletDepositAsync(
            1, 100, 10, "IRR", null, "  ", null, null, 10);
        ok.Should().BeFalse();
        err.Should().Contain("description");
    }

    [Fact]
    public async Task RecordAdminPayout_DebitsWallet_AndLabelsAdminCreated()
    {
        await _wallets.ApplyAsync(1, 100, (byte)ClientWalletTransactionType.AdminAdjustment, 500_000,
            (byte)ClientWalletSourceType.AdminManual, null, "seed", 10, "IRR");

        var (ok, err, w) = await _withdrawals.RecordAdminPayoutAsync(
            1, 100, 7, 100_000, "IRR", "Paid to customer IBAN", "REF-9", 10);

        ok.Should().BeTrue(err);
        w.Should().NotBeNull();
        w!.Status.Should().Be((byte)ClientWalletWithdrawalStatus.Paid);
        w.CreatedByMemberID.Should().Be(10);
        w.Note.Should().Be("Paid to customer IBAN");
        w.PaymentRefNumber.Should().Be("REF-9");

        (await _wallets.GetBalanceAsync(1, 100, "IRR")).Should().Be(400_000);
    }

    [Fact]
    public async Task RecordAdminPayout_RejectsInsufficientBalance()
    {
        var (ok, err, _) = await _withdrawals.RecordAdminPayoutAsync(
            1, 100, 7, 10, "IRR", "No money", null, 10);
        ok.Should().BeFalse();
        err.Should().Contain("Insufficient");
    }

    [Fact]
    public async Task GetPagedWallets_ReturnsClientBalance()
    {
        await _wallets.ApplyAsync(1, 100, (byte)ClientWalletTransactionType.AdminDeposit, 12,
            (byte)ClientWalletSourceType.AdminManual, null, "x", 10, "IRR");

        var page = await _wallets.GetPagedAsync(1, new GridQuery { PageSize = 20 });
        page.Items.Should().Contain(w => w.WebsiteClientID == 100 && w.Balance == 12);
    }

    public void Dispose()
    {
        _context.Dispose();
        _db.Dispose();
    }
}

using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Entities;
using Dotnetable.Domain.Enums;
using Dotnetable.Infrastructure.Services;
using Dotnetable.Tests.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Dotnetable.Tests.Contracts;

public class AgencyContractBillingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Invoice_ScopesCustomerAndIssuer_RejectsWrongAmounts_AndPostsEachPaymentOnce(bool taxInvoice)
    {
        using var database = new RelationalTestDb();
        var factory = new TestDbContextFactory(database.Options);
        await using var db = factory.CreateDbContext();
        var today = DateOnly.FromDateTime(DateTime.Today);
        db.Currencies.Add(new Currency { CurrencyCode = "IRR", Name = "Rial", Symbol = "IRR" });
        foreach (var siteId in new[] { 1, 2, 3 })
        {
            db.Websites.Add(new Website
            {
                WebsiteID = siteId, TradeName = $"Site {siteId}", WebsiteAddress = $"{siteId}.example",
                Manager = "Admin", Mobile = "123", Email = $"admin@{siteId}.example",
                DefaultLanguageCode = "fa", BrandName = "Test", DefaultCurrencyCode = "IRR"
            });
            db.Members.Add(new Member
            {
                MemberID = siteId, WebsiteID = siteId, Username = $"admin{siteId}", Active = true, Password = "x",
                Email = $"admin@{siteId}.example", CellphoneNumber = $"0912000000{siteId}", CountryCode = "98",
                RegisterDate = today, Givenname = "Admin", Surname = "User", HashKey = Guid.NewGuid(), IsSiteAdmin = true
            });
            db.PaymentGateways.Add(new PaymentGateway { PaymentGatewayID = siteId, WebsiteID = siteId,
                Provider = "Zarinpal", Name = $"Gateway {siteId}", IsActive = true });
            db.BankAccounts.Add(new BankAccount { BankAccountID = siteId, WebsiteID = siteId,
                Title = $"Account {siteId}", IsActive = true, IsForOfflinePayment = true });
        }
        await db.SaveChangesAsync();
        var coa = new ChartOfAccountService(factory);
        var journals = new JournalService(factory);
        var gl = new GlProjector(factory, coa, journals, NullLogger<GlProjector>.Instance);
        var notifications = new Mock<IAdminNotificationService>();
        var service = new AgencyContractService(factory, new FinancialLedgerService(factory, gl, journals, coa),
            gl, coa, journals, Mock.Of<ICurrencyConversionService>(), notifications.Object, Mock.Of<ISmsSender>(),
            new TaxService(factory), NullLogger<AgencyContractService>.Instance);
        var provider = new Mock<IPaymentGatewayProvider>();
        provider.SetupGet(p => p.IsIranian).Returns(true);
        provider.Setup(p => p.IsConfigured(It.IsAny<PaymentGatewayContext>())).Returns(true);
        provider.Setup(p => p.InitiateAsync(It.Is<PaymentGatewayContext>(c => c.WebsiteID == 1),
            It.Is<GatewayPaymentRequest>(r => r.Amount == 200 && r.CurrencyCode == "IRR"),
            It.IsAny<CancellationToken>())).ReturnsAsync(GatewayInitiateResult.Ok("https://psp.example/pay", "abc"));
        provider.SetupSequence(p => p.VerifyAsync(It.Is<PaymentGatewayContext>(c => c.WebsiteID == 1),
                It.Is<GatewayCallback>(v => v.Authority == "abc" && v.ExpectedAmount == 200), It.IsAny<CancellationToken>()))
            .ReturnsAsync(GatewayVerifyResult.Ok("wrong", 1))
            .ReturnsAsync(GatewayVerifyResult.Ok("confirmed", 200));
        var registry = new Mock<IPaymentGatewayProviderRegistry>();
        registry.Setup(r => r.Find("Zarinpal")).Returns(provider.Object);
        var billing = new ContractBillingService(factory, service, registry.Object, notifications.Object,
            NullLogger<ContractBillingService>.Instance);
        var draft = await service.SaveDraftAsync(new AgencyContractSaveRequest
        {
            ClientWebsiteID = 2, Kind = (byte)AgencyContractKind.Hosting, Title = "Hosting", StartDate = today,
            EndDate = today.AddYears(1), SaleAmount = 500, SaleCurrencyCode = "IRR", CostCurrencyCode = "IRR",
            ChargeInstallmentInterest = false, ReportToTax = taxInvoice,
            Installments = [new() { DueDate = today, Amount = 200 }, new() { DueDate = today.AddMonths(1), Amount = 300 }]
        }, 1);
        Assert.True(draft.Success, draft.Error);
        var id = draft.AgencyContractId;
        Assert.Null(await billing.InvoiceAsync(id, 2, 2));
        var activated = await service.ActivateAsync(id, 1, false);
        Assert.True(activated.Success, activated.Error);
        var invoice = await billing.InvoiceAsync(id, 2, 2);
        Assert.NotNull(invoice);
        Assert.Equal("Site 1", invoice.Issuer);
        Assert.Equal(taxInvoice ? 1 : 0, await db.VatInvoices.CountAsync(v =>
            v.WebsiteID == 1 && v.AgencyContractID == id && v.InvoiceNumber == invoice.Number));
        Assert.Equal(1, Assert.Single(invoice.Gateways).Id);
        Assert.Equal(1, Assert.Single(invoice.Accounts).Id);
        Assert.Null(await billing.InvoiceAsync(id, 3, 3));
        Assert.Null(await billing.InvoiceAsync(id, 2, 3));
        var rows = (await service.GetAsync(id, 2, false))!.Installments;
        var first = rows[0].AgencyContractInstallmentID;
        var second = rows[1].AgencyContractInstallmentID;
        const string callback = "https://panel.example/contract-payment/return";
        Assert.False((await billing.StartAsync(3, 3, first, 1, callback)).Success);
        Assert.False((await billing.StartAsync(2, 2, first, 2, callback)).Success);
        Assert.True((await billing.StartAsync(2, 2, first, 1, callback)).Success);
        var token = await db.AgencyContractPayments.Select(p => p.ReturnKey).SingleAsync();
        Assert.False((await billing.VerifyAsync(token, "OK")).Success);
        Assert.Equal(500m, (await service.GetAsync(id, 2, false))!.RemainingAmount);
        var attempt = Assert.Single((await billing.InvoiceAsync(id, 1, 1))!.Payments);
        Assert.False((await billing.RetryPostingAsync(1, attempt.Id)).Success);
        if (taxInvoice)
        {
            await db.FiscalPeriods.ExecuteUpdateAsync(s => s.SetProperty(p => p.IsClosed, true));
            Assert.False((await billing.VerifyAsync(token, "OK")).Success);
            Assert.True(Assert.Single((await billing.InvoiceAsync(id, 2, 2))!.Payments).GatewayConfirmed);
            await db.AgencyContractPayments.ExecuteUpdateAsync(s => s.SetProperty(p => p.CreatedAt, DateTime.UtcNow.AddHours(-2)));
            Assert.False((await billing.StartAsync(2, 2, first, 1, callback)).Success);
            await db.FiscalPeriods.ExecuteUpdateAsync(s => s.SetProperty(p => p.IsClosed, false));
            Assert.False((await billing.RetryPostingAsync(2, attempt.Id)).Success);
        }
        var online = taxInvoice ? await billing.RetryPostingAsync(1, attempt.Id) : await billing.VerifyAsync(token, "OK");
        Assert.True(online.Success, online.Error);
        Assert.True((await billing.VerifyAsync(token, "OK")).Success);
        Assert.Equal(300m, (await service.GetAsync(id, 2, false))!.RemainingAmount);

        var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        Assert.False((await billing.SubmitAsync(2, 2, second, 2, "bank", image)).Success);
        Assert.False((await billing.SubmitAsync(2, 2, second, 1, "bank", [1,2,3])).Success);
        var submitted = await billing.SubmitAsync(2, 2, second, 1, "bank", image);
        Assert.True(submitted.Success, submitted.Error);
        Assert.False((await billing.SubmitAsync(2, 2, second, 1, "bank", image)).Success);
        var receipt = (await billing.InvoiceAsync(id, 1, 1))!.Payments.First();
        Assert.Equal(PaymentStatus.Pending, receipt.Status);
        Assert.False((await service.RecordPaymentAsync(second, 300, today, null, 1)).Success);
        var queue = new AgencyContractFilter { Attention = "receipts" };
        Assert.Equal(id, Assert.Single(await service.ListAsync(queue, 1, true)).AgencyContractID);
        Assert.Empty(await service.ListAsync(queue, 3, false));
        Assert.Null(await billing.ReceiptAsync(2, receipt.Id));
        Assert.NotNull(await billing.ReceiptAsync(1, receipt.Id));
        Assert.False((await billing.ReviewAsync(2, receipt.Id, true)).Success);
        Assert.True((await billing.ReviewAsync(1, receipt.Id, false)).Success);
        Assert.Empty(await service.ListAsync(queue, 1, true));
        Assert.Equal(300m, (await service.GetAsync(id, 2, false))!.RemainingAmount);
        Assert.True((await billing.SubmitAsync(2, 2, second, 1, "corrected", image)).Success);
        var corrected = (await billing.InvoiceAsync(id, 1, 1))!.Payments.First();
        await db.FiscalPeriods.ExecuteUpdateAsync(s => s.SetProperty(p => p.IsClosed, true));
        Assert.False((await billing.ReviewAsync(1, corrected.Id, true)).Success);
        Assert.Equal(PaymentStatus.Pending, (await billing.InvoiceAsync(id, 1, 1))!.Payments.First().Status);
        await db.FiscalPeriods.ExecuteUpdateAsync(s => s.SetProperty(p => p.IsClosed, false));
        var accepted = await billing.ReviewAsync(1, corrected.Id, true);
        Assert.True(accepted.Success, accepted.Error);
        Assert.False((await billing.ReviewAsync(1, corrected.Id, true)).Success);
        Assert.Equal(0m, (await service.GetAsync(id, 2, false))!.RemainingAmount);
        Assert.Equal(3, await db.JournalEntries.CountAsync(j => j.IsPosted));
    }
}

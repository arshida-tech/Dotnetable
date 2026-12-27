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

public class AgencyContractWorkflowTests
{
    [Fact]
    public async Task Expiry_OnlyOnSixDates_SmsThroughMasterOnlyOnLastTwoDays()
    {
        using var database = new RelationalTestDb();
        var factory = new TestDbContextFactory(database.Options);
        await using var db = factory.CreateDbContext();
        var today = DateOnly.FromDateTime(DateTime.Today);
        db.Websites.Add(new Website
        {
            WebsiteID = 2, TradeName = "Client", WebsiteAddress = "client.example", Manager = "Owner",
            Mobile = "09120000000", Email = "admin@client.example", DefaultLanguageCode = "fa",
            BrandName = "Client", DefaultCurrencyCode = "USD"
        });
        foreach (var days in Enumerable.Range(-1, 34))
        {
            db.AgencyContracts.Add(new AgencyContract
            {
                ClientWebsiteID = 2, ContractNumber = $"AC-{days}", Title = $"Hosting {days}",
                Kind = (byte)AgencyContractKind.Hosting, Status = (byte)AgencyContractStatus.Active,
                StartDate = today.AddDays(days).AddYears(-1), EndDate = today.AddDays(days),
                SaleCurrencyCode = "USD", CostCurrencyCode = "USD", RenewalPriceSetAt = DateTime.UtcNow,
                RenewalSaleAmount = 100, RenewalSaleCurrencyCode = "USD"
            });
        }
        await db.SaveChangesAsync();
        var notifications = new Mock<IAdminNotificationService>();
        var sms = new Mock<ISmsSender>();
        sms.Setup(s => s.SendAsync(1, It.IsAny<string>(), "09120000000", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var service = new AgencyContractService(factory, Mock.Of<IFinancialLedgerService>(), Mock.Of<IGlProjector>(),
            Mock.Of<IChartOfAccountService>(), Mock.Of<IJournalService>(), Mock.Of<ICurrencyConversionService>(),
            notifications.Object, sms.Object, Mock.Of<ITaxService>(), NullLogger<AgencyContractService>.Instance);
        await service.SweepRemindersAsync();
        await service.SweepRemindersAsync();
        var sent = await db.AgencyContractReminders.Include(r => r.AgencyContract).ToListAsync();
        int[] Days(AgencyReminderKind kind) => sent.Where(r => r.Kind == (byte)kind)
            .Select(r => r.AgencyContract.EndDate.DayNumber - today.DayNumber).OrderDescending().ToArray();
        Assert.Equal(new[] { 30, 23, 16, 9, 2, 1 }, Days(AgencyReminderKind.ContractExpiring));
        Assert.Equal(new[] { 2, 1 }, Days(AgencyReminderKind.ContractExpirySms));
        Assert.Equal(12, notifications.Invocations.Count);
        Assert.Equal(2, sms.Invocations.Count);
    }

    [Fact]
    public async Task SeparateUpfrontCharges_PostOnceAndRemindBothSitesOnlyForAnnualServices()
    {
        using var database = new RelationalTestDb();
        var factory = new TestDbContextFactory(database.Options);
        await using var db = factory.CreateDbContext();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var end = today.AddDays(30);
        var start = end.AddYears(-1);
        db.Currencies.Add(new Currency { CurrencyCode = "USD", Name = "Dollar", Symbol = "$" });
        foreach (var id in new[] { 1, 2 })
            db.Websites.Add(new Website
            {
                WebsiteID = id, TradeName = $"Site {id}", WebsiteAddress = $"{id}.example",
                Manager = "Admin", Mobile = "123", Email = $"admin@{id}.example",
                DefaultLanguageCode = "en", BrandName = "Test", DefaultCurrencyCode = "USD"
            });
        await db.SaveChangesAsync();
        var coa = new ChartOfAccountService(factory);
        var journals = new JournalService(factory);
        var gl = new GlProjector(factory, coa, journals, NullLogger<GlProjector>.Instance);
        var notifications = new Mock<IAdminNotificationService>();
        var service = new AgencyContractService(factory, new FinancialLedgerService(factory, gl, journals, coa),
            gl, coa, journals, Mock.Of<ICurrencyConversionService>(), notifications.Object, Mock.Of<ISmsSender>(),
            Mock.Of<ITaxService>(), NullLogger<AgencyContractService>.Instance);

        foreach (var (kind, price) in new[] { (AgencyContractKind.WebsiteBuild, 500m),
                     (AgencyContractKind.Maintenance, 200m), (AgencyContractKind.Hosting, 100m) })
        {
            var save = await service.SaveDraftAsync(new AgencyContractSaveRequest
            {
                ClientWebsiteID = 2, Kind = (byte)kind, Title = kind.ToString(), StartDate = start, EndDate = end,
                SaleAmount = price, CostAmount = 10, SaleCurrencyCode = "USD", CostCurrencyCode = "USD",
                ReportToTax = false
            }, 0);
            Assert.True(save.Success, save.Error);
            var active = await service.ActivateAsync(save.AgencyContractId, 0, true);
            Assert.True(active.Success, active.Error);
            var row = Assert.Single((await service.GetAsync(save.AgencyContractId, 1, true))!.Installments);
            Assert.Equal(start, row.DueDate);
            var paid = await service.RecordPaymentAsync(row.AgencyContractInstallmentID, price, today, null, 0);
            Assert.True(paid.Success, paid.Error);
            Assert.False((await service.RecordPaymentAsync(row.AgencyContractInstallmentID, price, today, null, 0)).Success);
        }

        var lines = await db.JournalEntryLines.Include(l => l.ChartOfAccount).Include(l => l.JournalEntry).ToListAsync();
        Assert.All(lines, l => Assert.True(l.JournalEntry.IsPosted));
        decimal Balance(string code) => lines.Where(l => l.ChartOfAccount.Code == code).Sum(l => l.Debit - l.Credit);
        Assert.Equal(-800m, Balance("4500"));
        Assert.Equal(30m, Balance("5700"));
        Assert.Equal(770m, Balance("1100"));
        Assert.Equal(0m, Balance("1300"));

        var hosting = await db.AgencyContracts.AsNoTracking().SingleAsync(c => c.Kind == (byte)AgencyContractKind.Hosting);
        var nextPrice = await service.SetRenewalPriceAsync(new AgencyRenewalPriceRequest
        {
            AgencyContractID = hosting.AgencyContractID, SaleAmount = 125, SaleCurrencyCode = "USD",
            CostAmount = 12, CostCurrencyCode = "USD"
        }, 0);
        Assert.True(nextPrice.Success, nextPrice.Error);
        await service.SweepRemindersAsync();
        await service.SweepRemindersAsync();
        var expiry = notifications.Invocations.Where(i => i.Arguments.Contains(AdminNotificationType.AgencyContractExpiring)).ToList();
        Assert.Equal(2, expiry.Count(i => Equals(i.Arguments[0], 2)));
        Assert.Equal(2, expiry.Count(i => Equals(i.Arguments[0], 1)));
        Assert.Equal(2, expiry.Count(i => i.Arguments.OfType<string>().Any(s => s.Contains("125 USD"))));

        var renewed = await service.RenewAsync(hosting.AgencyContractID, 0);
        Assert.True(renewed.Success, renewed.Error);
        var next = await service.GetAsync(renewed.AgencyContractId, 1, true);
        Assert.NotNull(next);
        Assert.Equal(end, next.StartDate);
        Assert.Equal(end.AddYears(1), next.EndDate);
        Assert.Equal(end, Assert.Single(next.Installments).DueDate);
        Assert.Equal(125m, next.SaleAmount);
        Assert.False((await service.RenewAsync(hosting.AgencyContractID, 0)).Success);
        var nextPayment = await service.RecordPaymentAsync(next.Installments.Single().AgencyContractInstallmentID, 125, today, null, 0);
        Assert.True(nextPayment.Success, nextPayment.Error);
        await db.AgencyContracts.Where(c => c.AgencyContractID == hosting.AgencyContractID)
            .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.EndDate, today.AddDays(1)));
        notifications.Invocations.Clear();
        await service.SweepRemindersAsync();
        Assert.Empty(notifications.Invocations);
        Assert.False(await db.AgencyContractReminders.AnyAsync(r => r.Kind == (byte)AgencyReminderKind.ContractExpirySms));

        foreach (var period in await db.FiscalPeriods.ToListAsync()) period.IsClosed = true;
        await db.SaveChangesAsync();
        var draft = await service.SaveDraftAsync(new AgencyContractSaveRequest
        {
            ClientWebsiteID = 2, Kind = (byte)AgencyContractKind.Hosting, Title = "Closed",
            StartDate = start, EndDate = end, SaleAmount = 100, SaleCurrencyCode = "USD", CostCurrencyCode = "USD"
        }, 0);
        Assert.True(draft.Success, draft.Error);
        var blocked = await service.ActivateAsync(draft.AgencyContractId, 0, false);
        Assert.False(blocked.Success);
        Assert.Contains("closed", blocked.Error);
    }
}

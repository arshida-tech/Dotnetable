using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Enums;
using Dotnetable.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Dotnetable.Infrastructure.Services;

public sealed class QuickPaymentService(IDbContextFactory<AppDbContext> factory, IOrderService orders) : IQuickPaymentService
{
    public async Task<AdminCreateOrderResult> CreateAsync(int websiteId, int clientId, int memberId,
        string title, string? details, decimal amount, CancellationToken ct = default)
    {
        if (memberId <= 0 || string.IsNullOrWhiteSpace(title) || title.Length > 300 || details?.Length > 1000)
            return new(false, "Enter a title and up to 1000 characters of details.", null, null);
        await using var db = await factory.CreateDbContextAsync(ct);
        var site = await db.Websites.AsNoTracking().SingleOrDefaultAsync(w => w.WebsiteID == websiteId && w.Active, ct);
        if (site == null || QuickPaymentUrl.Build(site.WebsiteAddress, Guid.NewGuid()) == null)
            return new(false, "Configure the store address first.", null, null);
        var digits = await db.Currencies.Where(c => c.CurrencyCode == site.DefaultCurrencyCode)
            .Select(c => (int?)c.DecimalDigits).SingleOrDefaultAsync(ct) ?? 2;
        if (amount <= 0 || amount >= 100000000000000m || amount != decimal.Round(amount, Math.Min(4, digits)))
            return new(false, "Enter a positive amount in the store currency with valid precision.", null, null);
        return await orders.AdminCreateAsync(new()
        {
            WebsiteId = websiteId, WebsiteClientId = clientId, CurrencyCode = site.DefaultCurrencyCode,
            SalesChannel = OrderSalesChannel.Online, CreatePaymentLink = true,
            Lines = [new() { CustomTitle = title.Trim(), CustomSku = "QUICK", ChargedUnitPrice = amount,
                Description = details?.Trim(), Quantity = 1 }]
        }, memberId, ct);
    }

    public async Task<PaymentTarget?> FindAsync(int websiteId, Guid key, CancellationToken ct = default)
    {
        if (key == Guid.Empty) return null;
        await using var db = await factory.CreateDbContextAsync(ct);
        var order = await db.Orders.AsNoTracking().Include(o => o.OrderItems).Include(o => o.Payments)
            .SingleOrDefaultAsync(o => o.WebsiteID == websiteId && o.PaymentLinkKey == key, ct);
        if (order == null || order.OrderItems.Count != 1) return null;
        var line = order.OrderItems.Single();
        var transfers = order.Payments.Where(p => p.Method == (byte)PaymentMethod.BankTransfer)
            .OrderByDescending(p => p.PaymentID).ToList();
        return new(order.WebsiteClientID, order.OrderID, new(order.OrderNumber, line.TitleSnapshot,
            line.LineDescription, order.GrandTotal, order.CurrencyCode, (OrderStatus)order.Status,
            transfers.Any(p => p.Status == (byte)PaymentStatus.Pending),
            transfers.FirstOrDefault()?.Status == (byte)PaymentStatus.Rejected,
            order.Payments.Any(p => p.Method == (byte)PaymentMethod.OnlineGateway
                && p.Status == (byte)PaymentStatus.Pending && p.CreatedAt >= DateTime.UtcNow.AddMinutes(-15))));
    }
}

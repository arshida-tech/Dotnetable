using System.Data;
using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Entities;
using Dotnetable.Domain.Enums;
using Dotnetable.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Dotnetable.Infrastructure.Services;

public sealed class OrderAdjustmentService(
    IDbContextFactory<AppDbContext> factory, IOrderService orders, IClientWalletService wallet,
    IFinancialLedgerService ledger, IStockDocumentService stock, IWarehouseService warehouses,
    IInventoryService inventory, IVendorProductService listings) : IOrderAdjustmentService
{
    public async Task<AdminCreateOrderResult> AddAsync(int websiteId, int orderId, int memberId,
        int variantId, int? listingId, int quantity, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var client = await db.Orders.Where(o => o.WebsiteID == websiteId && o.OrderID == orderId)
            .Select(o => o.WebsiteClientID).SingleOrDefaultAsync(ct);
        if (client <= 0 || memberId <= 0) return new(false, "Order unavailable.", null, null);
        return await orders.AdminCreateAsync(new()
        {
            WebsiteId = websiteId, WebsiteClientId = client, ParentOrderId = orderId,
            Lines = [new() { ProductVariantId = variantId, VendorProductId = listingId, Quantity = quantity }]
        }, memberId, ct);
    }

    public async Task<string?> CreditAsync(int websiteId, int orderId, int memberId, int itemId,
        int quantity, int expectedCredited, CancellationToken ct = default)
    {
        await using var source = await factory.CreateDbContextAsync(ct);
        return await source.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            using var ambient = AmbientDbContext.Use(db);
            var order = await db.Orders.Include(o => o.OrderItems).ThenInclude(i => i.ProductVariant).ThenInclude(v => v!.Product)
                .Include(o => o.Payments).ThenInclude(p => p.PaymentRefunds)
                .SingleOrDefaultAsync(o => o.OrderID == orderId && o.WebsiteID == websiteId, ct);
            var item = order?.OrderItems.SingleOrDefault(i => i.OrderItemID == itemId && i.WebsiteID == websiteId);
            if (memberId <= 0 || order?.PaidAt == null || item == null ||
                order.Status is < (byte)OrderStatus.Paid or > (byte)OrderStatus.Completed)
                return "Paid order line unavailable.";
            if (item.CreditedQuantity != expectedCredited) return "Line changed. Refresh the order.";
            var amount = OrderCredit.Amount(order, item, quantity);
            if (amount <= 0) return "Invalid quantity or credit amount.";
            if (await db.CustomerReturnRequestLines.AnyAsync(l => l.OrderItemID == itemId
                && l.ReturnRequest.Status != (byte)CustomerReturnStatus.Rejected
                && l.ReturnRequest.Status != (byte)CustomerReturnStatus.Cancelled, ct))
                return "This line has a return request. Review it before issuing credit.";

            var payments = order.Payments.Where(p => p.Status == (byte)PaymentStatus.Paid
                && p.WebsiteID == websiteId && p.WebsiteClientID == order.WebsiteClientID
                && p.CurrencyCode == order.CurrencyCode).OrderBy(p => p.PaymentID).ToList();
            static decimal Available(Payment p) => Math.Max(0, p.Amount - p.PaymentRefunds.Sum(r => r.Amount));
            if (payments.Sum(Available) < amount) return "Insufficient refundable balance.";
            var note = $"Order {order.OrderNumber}, line #{itemId} × {quantity}, wallet +{amount} {order.CurrencyCode}";
            var error = await ReduceStockAsync(db, item, quantity, memberId, note, ct);
            if (error != null) return error;
            item.CreditedQuantity += quantity;
            item.CreditedAmount += amount;
            if (item.RemainingQuantity == 0)
            {
                var asset = await db.OrderDigitalAssets.SingleOrDefaultAsync(a => a.OrderItemID == itemId, ct);
                if (asset != null) asset.IsActive = false;
            }
            var previous = order.Status;
            if (order.WalletCredits == order.GrandTotal) order.Status = (byte)OrderStatus.Refunded;
            db.OrderStatusHistories.Add(new()
            {
                OrderID = orderId, FromStatus = previous, ToStatus = order.Status, Note = note,
                CreatedAt = DateTime.UtcNow, CreatedByMemberID = memberId
            });
            await db.SaveChangesAsync(ct);
            foreach (var payment in payments)
            {
                var available = Available(payment);
                var part = Math.Min(available, amount);
                if (part <= 0) continue;
                var entry = await wallet.ApplyAsync(websiteId, order.WebsiteClientID,
                    (byte)ClientWalletTransactionType.RefundCredit, part, (byte)ClientWalletSourceType.PaymentRefund,
                    payment.PaymentID, note, memberId, order.CurrencyCode, ct);
                db.PaymentRefunds.Add(new()
                {
                    PaymentID = payment.PaymentID, Amount = part, Reason = note,
                    Status = (byte)PaymentRefundStatus.Completed, ClientWalletTransactionID = entry.ClientWalletTransactionID,
                    CreatedByMemberID = memberId, CreatedAt = DateTime.UtcNow, RefundedAt = DateTime.UtcNow
                });
                if (part == available) payment.Status = (byte)PaymentStatus.Refunded;
                await db.SaveChangesAsync(ct);
                await ledger.PostCustomerRefundAsync(orderId, payment.PaymentID, part, note, memberId, ct);
                amount -= part;
                if (amount == 0) break;
            }
            await tx.CommitAsync(ct);
            return (string?)null;
        });
    }

    private async Task<string?> ReduceStockAsync(AppDbContext db, OrderItem item, int qty,
        int memberId, string note, CancellationToken ct)
    {
        if (item.ProductVariantID is not int variant || item.VendorProductID is not int listing) return null;
        var product = item.ProductVariant?.Product;
        if (product is null) return "Product unavailable.";
        if (!product.RequiresShipping && product.ProductType != (byte)ProductType.Physical)
        {
            await listings.RestockAsync(listing, qty, ct);
            return null;
        }
        var docs = await db.StockDocuments.Include(d => d.StockDocumentLines)
            .Where(d => d.OrderID == item.OrderID && d.DocumentType == (byte)StockDocumentType.Outbound
                && d.Status != (byte)StockDocumentStatus.Rejected && d.Status != (byte)StockDocumentStatus.Cancelled)
            .ToListAsync(ct);
        if (docs.Count == 0 && await stock.WebsiteHasWarehouseAsync(item.WebsiteID, ct)
            && await db.OrderWarehouseReservations.AnyAsync(h => h.OrderID == item.OrderID && h.ProductVariantID == variant, ct))
            return "Check the missing warehouse pick before issuing credit.";
        if (!docs.Any(d => d.Status != (byte)StockDocumentStatus.Posted))
        {
            var result = await stock.CreateCustomerReturnAsync(item.OrderID, null,
                [new() { ProductVariantID = variant, Quantity = qty, UnitCost = item.UnitCost }], note, memberId, ct);
            return result.Success ? null : result.Error ?? "Could not register return.";
        }

        // Goods still in the warehouse. Reduce the pick and release its exact holds.
        var left = qty;
        foreach (var doc in docs.Where(d => d.Status != (byte)StockDocumentStatus.Posted))
        {
            foreach (var line in doc.StockDocumentLines.Where(l => l.ProductVariantID == variant).ToList())
            {
                var take = Math.Min(left, line.Quantity);
                if (take == 0) continue;
                line.Quantity -= take;
                if (line.Quantity == 0) db.StockDocumentLines.Remove(line);
                if (doc.StockDocumentLines.All(l => l.Quantity == 0)) doc.Status = (byte)StockDocumentStatus.Cancelled;
                var hold = await db.OrderWarehouseReservations.SingleOrDefaultAsync(h => h.OrderID == item.OrderID
                    && h.ProductVariantID == variant && h.WarehouseID == doc.FromWarehouseID, ct);
                if (hold != null)
                {
                    if (hold.Quantity < take) return "Check warehouse reservations.";
                    hold.Quantity -= take;
                    if (hold.Quantity == 0) db.OrderWarehouseReservations.Remove(hold);
                }
                if (doc.FromWarehouseID is int warehouse)
                    await warehouses.ReleaseReservationAsync(warehouse, variant, take, ct);
                left -= take;
            }
        }
        if (left != 0) return "Review partially shipped items before crediting.";
        await inventory.ReleaseReservationAsync(item.SourceWebsiteID, variant, qty, ct);
        await listings.RestockAsync(listing, qty, ct);
        return null;
    }
}

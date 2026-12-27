using Dotnetable.Application.DTOs;
using Dotnetable.Domain.Entities;

namespace Dotnetable.Application.Interfaces;

public interface IOrderAdjustmentService
{
    Task<AdminCreateOrderResult> AddAsync(int websiteId, int orderId, int memberId,
        int variantId, int? listingId, int quantity, CancellationToken ct = default);
    Task<string?> CreditAsync(int websiteId, int orderId, int memberId, int itemId,
        int quantity, int expectedCredited, CancellationToken ct = default);
}

public static class OrderCredit
{
    // Allocate the original merchandise total cumulatively so rounding never accumulates.
    public static decimal Amount(Order order, OrderItem item, int quantity)
    {
        if (quantity <= 0 || quantity > item.RemainingQuantity || order.SubTotal <= 0)
            return 0;
        var basis = Math.Max(0, order.GrandTotal - order.ShippingTotal);
        var before = order.OrderItems.Where(i => i.OrderItemID < item.OrderItemID).Sum(i => i.TotalPrice);
        decimal Allocate(decimal subtotal) => Math.Round(basis * subtotal / order.SubTotal, 4, MidpointRounding.AwayFromZero);
        var through = item.TotalPrice * (item.CreditedQuantity + quantity) / item.Quantity;
        return Allocate(before + through) - Allocate(before) - item.CreditedAmount;
    }
}

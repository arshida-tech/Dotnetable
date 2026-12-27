using System.Data;
using Dotnetable.Application.Interfaces;
using Dotnetable.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Dotnetable.Infrastructure.Payments;

internal static class PaymentAttempt
{
    // Do not hold database locks across calls to a PSP. Reserve the order first.
    public static async Task<T> RunAsync<T>(IDbContextFactory<AppDbContext> factory,
        Func<AppDbContext, Task<T>> action, Func<T, bool> success, CancellationToken ct)
    {
        await using var source = await factory.CreateDbContextAsync(ct);
        return await source.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var tx = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
            using var ambient = AmbientDbContext.Use(db);
            var result = await action(db);
            if (tx != null && success(result)) await tx.CommitAsync(ct);
            return result;
        });
    }

    public static Task<bool> IsBusyAsync(AppDbContext db, int orderId, CancellationToken ct)
    {
        var recent = DateTime.UtcNow.AddMinutes(-15);
        return db.Payments.AnyAsync(p => p.OrderID == orderId &&
            (p.Status == (byte)PaymentStatus.Paid || (p.Status == (byte)PaymentStatus.Pending &&
                (p.Method == (byte)PaymentMethod.BankTransfer || p.CreatedAt >= recent))), ct);
    }
}

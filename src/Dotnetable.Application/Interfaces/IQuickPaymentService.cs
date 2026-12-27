using Dotnetable.Application.DTOs;

namespace Dotnetable.Application.Interfaces;

public interface IQuickPaymentService
{
    Task<AdminCreateOrderResult> CreateAsync(int websiteId, int clientId, int memberId,
        string title, string? details, decimal amount, CancellationToken ct = default);
    Task<PaymentTarget?> FindAsync(int websiteId, Guid key, CancellationToken ct = default);
}

public sealed record PaymentTarget(int ClientId, int OrderId, QuickInvoice Invoice);
public sealed record QuickInvoice(string Number, string Title, string? Details, decimal Amount,
    string Currency, OrderStatus Status, bool Reviewing, bool Rejected, bool GatewayPending)
{
    public bool CanPay => Status == OrderStatus.PendingPayment && !Reviewing && !GatewayPending;
}

public sealed record PaymentDestination(int BankAccountID, string BankName, string Title,
    string? OwnerName, string? AccountNumber, string? IBAN, string? CardNumber);
public sealed record GatewayChoice(int PaymentGatewayID, string Name);
public sealed record QuickPaymentPage(QuickInvoice Invoice, IReadOnlyList<PaymentDestination> Accounts,
    IReadOnlyList<GatewayChoice> Gateways);

public static class QuickPaymentUrl
{
    public static string? Build(string? address, Guid key)
    {
        if (string.IsNullOrWhiteSpace(address) || key == Guid.Empty) return null;
        address = address.Trim();
        if (!address.Contains("://")) address = "https://" + address;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" && uri.UserInfo.Length == 0
            ? new Uri(uri, $"/pay/{key:N}").AbsoluteUri : null;
    }
}

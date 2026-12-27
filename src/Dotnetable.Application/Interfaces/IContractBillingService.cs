using Dotnetable.Application.DTOs;

namespace Dotnetable.Application.Interfaces;

public record ContractPaymentOption(int Id, string Label);
public record ContractPaymentItem(int Id, int InstallmentId, decimal Amount, PaymentStatus Status,
    DateTime CreatedAt, string Method, string? Reference, bool IsReceipt, bool GatewayConfirmed);
public record ContractInvoice(string Number, string Issuer, string Address, string Customer, DateOnly IssuedOn,
    IReadOnlyList<ContractPaymentOption> Gateways, IReadOnlyList<ContractPaymentOption> Accounts,
    IReadOnlyList<ContractPaymentItem> Payments);
public record ContractPaymentResult(bool Success, string? Error = null, int ContractId = 0);

public interface IContractBillingService
{
    Task<ContractInvoice?> InvoiceAsync(int contractId, int websiteId, int memberId, CancellationToken ct = default);
    Task<GatewayInitiateResult> StartAsync(int websiteId, int memberId, int installmentId, int gatewayId,
        string returnBase, CancellationToken ct = default);
    Task<ContractPaymentResult> VerifyAsync(Guid key, string? status, CancellationToken ct = default);
    Task<ContractPaymentResult> RetryPostingAsync(int reviewerId, int paymentId, CancellationToken ct = default);
    Task<ContractPaymentResult> SubmitAsync(int websiteId, int memberId, int installmentId, int accountId,
        string reference, byte[] image, CancellationToken ct = default);
    Task<byte[]?> ReceiptAsync(int reviewerId, int paymentId, CancellationToken ct = default);
    Task<ContractPaymentResult> ReviewAsync(int reviewerId, int paymentId, bool approve, CancellationToken ct = default);
}

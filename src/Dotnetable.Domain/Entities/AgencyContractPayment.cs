namespace Dotnetable.Domain.Entities;

/// <summary>A payment attempt against one agency invoice installment, separate from customer wallets.</summary>
public sealed class AgencyContractPayment
{
    public int AgencyContractPaymentID { get; set; }
    public int AgencyContractInstallmentID { get; set; }
    public AgencyContractInstallment Installment { get; set; } = null!;
    public int? PaymentGatewayID { get; set; }
    public PaymentGateway? Gateway { get; set; }
    public int? BankAccountID { get; set; }
    public BankAccount? BankAccount { get; set; }
    public int CreatedByMemberID { get; set; }
    public int? ReviewedByMemberID { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = "";
    public byte Status { get; set; }
    public Guid ReturnKey { get; set; }
    public string? Authority { get; set; }
    public string? Reference { get; set; }
    public byte[]? ReceiptJpeg { get; set; }
}

namespace Dotnetable.Application.DTOs;

/// <summary>Known services website 1 bills a site for. Charge calls must use one of these keys.</summary>
public static class SiteCreditServiceKeys
{
    public const string AnnualSupport = "annual-support";
    public const string SharedSms = "shared-sms";
    public const string Other = "other";

    public static readonly IReadOnlyList<SiteCreditServiceOption> All =
    [
        new(AnnualSupport, "Annual support"),
        new(SharedSms, "Shared SMS"),
        new(Other, "Other service"),
    ];

    public static bool IsKnown(string? key) =>
        !string.IsNullOrWhiteSpace(key) && All.Any(x => string.Equals(x.Key, key, StringComparison.Ordinal));
}

public sealed record SiteCreditServiceOption(string Key, string Label);

public sealed record SiteCreditBalanceDto(
    int WebsiteId,
    string WebsiteName,
    string CurrencyCode,
    decimal Balance,
    bool HasAccount);

public sealed record SiteCreditEntryDto(
    int SiteCreditEntryId,
    DateTime CreatedAtUtc,
    byte Kind,
    decimal Amount,
    decimal BalanceAfter,
    string? ServiceKey,
    string Description,
    int? PaymentId);

public sealed record SiteCreditAccountRowDto(
    int WebsiteId,
    string TradeName,
    string WebsiteAddress,
    bool Active,
    string CurrencyCode,
    decimal Balance);

public sealed record SiteCreditMutationResult(bool Ok, string? Error, decimal Balance);

/// <summary>A confirmation code was mailed to website 1's managers. The amount is fixed until the code expires.</summary>
public sealed record SiteCreditGrantChallengeDto(
    string ChallengeId,
    int WebsiteId,
    string WebsiteName,
    decimal Amount,
    string CurrencyCode,
    string Description,
    IReadOnlyList<string> SentTo,
    DateTime ExpiresAtUtc,
    bool NewlySent);

public sealed record SiteCreditGrantSendResult(bool Ok, string? Error, SiteCreditGrantChallengeDto? Challenge);

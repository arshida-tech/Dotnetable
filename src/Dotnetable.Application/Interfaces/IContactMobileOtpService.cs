namespace Dotnetable.Application.Interfaces;

/// <summary>
/// One-time SMS code for a contact form that must prove the visitor owns the mobile number.
/// The code is not a customer account and is not stored in the database.
/// </summary>
public interface IContactMobileOtpService
{
    /// <summary>Sends a code to <paramref name="cellphone"/>. A second send inside the cooldown
    /// returns the live challenge instead of texting again.</summary>
    Task<ContactOtpSendResult> SendAsync(int websiteId, string? countryCode, string? cellphone, CancellationToken ct = default);

    /// <summary>Checks the code for this website and mobile, then deletes it when it matches.
    /// A wrong code stays live until the attempt budget is spent.</summary>
    Task<ContactOtpCheckStatus> ConsumeAsync(int websiteId, string? challengeId, string? cellphone, string? code, CancellationToken ct = default);
}

public enum ContactOtpSendStatus
{
    Sent,
    InvalidMobile,
    TooSoon,
    DeliveryNotConfigured,
}

public enum ContactOtpCheckStatus
{
    Valid,
    Missing,
    InvalidCode,
    Expired,
    TooManyAttempts,
    MobileMismatch,
}

public sealed record ContactOtpSendResult(
    ContactOtpSendStatus Status,
    string? ChallengeId,
    string CellphoneNumber,
    int ExpiresInSeconds,
    int RetryAfterSeconds);

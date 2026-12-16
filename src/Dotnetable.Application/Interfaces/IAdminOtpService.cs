namespace Dotnetable.Application.Interfaces;

/// <summary>Who receives a one-time admin confirmation code.</summary>
public enum AdminOtpAudience
{
    /// <summary>Active site admins of <see cref="AdminOtpSendRequest.WebsiteId"/>.</summary>
    SiteAdmin = 0,

    /// <summary>Active site admins of website 1, whatever site the action is about.</summary>
    MasterSiteAdmin = 1,
}

/// <summary>Stable purpose keys. A code issued for one purpose cannot confirm another.</summary>
public static class AdminOtpPurposes
{
    public const string SitePackagePurge = "site-package-purge";

    /// <summary>Manual increase of a website's credit with website 1.</summary>
    public const string SiteCreditGrant = "site-credit-grant";
}

/// <summary>Asks <see cref="IAdminOtpService"/> to mail a fresh code.</summary>
/// <param name="Purpose">Short key, <c>a-z</c>, digits, and hyphens, 1–64 characters. See <see cref="AdminOtpPurposes"/>.</param>
/// <param name="Audience">Which admins receive the message.</param>
/// <param name="WebsiteId">The site the action applies to. Master audience still mails website 1.</param>
/// <param name="ActionTitle">One line shown in the email, such as "Delete website data".</param>
/// <param name="ActionDetail">Optional second line (site name, domain). The code is added by the service.</param>
public sealed record AdminOtpSendRequest(
    string Purpose,
    AdminOtpAudience Audience,
    int WebsiteId,
    string ActionTitle,
    string? ActionDetail = null);

/// <summary>A code that was sent, or one that is still waiting out its resend cooldown.</summary>
/// <param name="NewlySent">False when a live code was reused because the last send was under a minute ago.</param>
public sealed record AdminOtpChallenge(
    string ChallengeId,
    string Purpose,
    AdminOtpAudience Audience,
    int WebsiteId,
    IReadOnlyList<string> SentTo,
    DateTime ExpiresAtUtc,
    bool NewlySent);

public enum AdminOtpVerifyStatus
{
    Valid = 0,
    Invalid = 1,
    Expired = 2,
    TooManyAttempts = 3,
    NotFound = 4,
}

public sealed record AdminOtpVerifyResult(
    AdminOtpVerifyStatus Status,
    string? Purpose,
    int? WebsiteId);

/// <summary>
/// One confirmation-code flow for admin actions. Callers pass a purpose and an audience
/// (this site's admins, or website 1's admins) instead of building a new mail-and-check path.
/// Codes expire after ten minutes, allow five guesses, and are single use.
/// </summary>
public interface IAdminOtpService
{
    Task<AdminOtpChallenge> SendAsync(AdminOtpSendRequest request, CancellationToken ct = default);

    /// <summary>
    /// Checks the code. When <paramref name="expectedPurpose"/> or <paramref name="expectedWebsiteId"/>
    /// is set, a code minted for a different action is rejected.
    /// </summary>
    Task<AdminOtpVerifyResult> VerifyAsync(
        string challengeId,
        string code,
        string? expectedPurpose = null,
        int? expectedWebsiteId = null,
        CancellationToken ct = default);
}

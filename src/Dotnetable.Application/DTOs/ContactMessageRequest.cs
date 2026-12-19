namespace Dotnetable.Application.DTOs;

/// <summary>Payload for a visitor-submitted contact form message.</summary>
public sealed class ContactMessageRequest
{
    public string SenderName { get; set; } = string.Empty;
    public string EmailAddress { get; set; } = string.Empty;
    public string CellphoneNumber { get; set; } = string.Empty;
    public string MessageSubject { get; set; } = string.Empty;
    public string MessageBody { get; set; } = string.Empty;

    /// <summary>
    /// False (the default) stores the message after the captcha, the same as before.
    /// True stores it only after <see cref="OtpChallengeId"/> and <see cref="OtpCode"/> prove
    /// the visitor owns <see cref="CellphoneNumber"/>. The captcha is checked when the code is sent,
    /// not again on this post.
    /// </summary>
    public bool RequireMobileVerification { get; set; }

    /// <summary>Id returned by <c>POST /api/Contact/otp</c>. Required when
    /// <see cref="RequireMobileVerification"/> is true.</summary>
    public string? OtpChallengeId { get; set; }

    /// <summary>The 6-digit SMS code. Required when <see cref="RequireMobileVerification"/> is true.</summary>
    public string? OtpCode { get; set; }

    /// <summary>Turnstile response token (when the site uses Turnstile) or the math-captcha token
    /// (hidden field paired with <see cref="CaptchaAnswer"/>).</summary>
    public string? CaptchaToken { get; set; }

    /// <summary>Answer to the math captcha; unused when the site uses Turnstile.</summary>
    public string? CaptchaAnswer { get; set; }

    /// <summary>Honeypot field: must stay empty. Hidden from real visitors with CSS; bots that
    /// autofill every field will trip it.</summary>
    public string? Website { get; set; }
}

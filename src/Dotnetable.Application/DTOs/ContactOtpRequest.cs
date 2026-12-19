namespace Dotnetable.Application.DTOs;

/// <summary>Asks the contact API to text a one-time code to a mobile number.</summary>
public sealed class ContactOtpRequest
{
    public string CellphoneNumber { get; set; } = string.Empty;

    /// <summary>Dialing code digits, for example <c>98</c>. Empty means Iran.</summary>
    public string? CountryCode { get; set; }

    /// <summary>Turnstile response token, or the math-captcha token paired with <see cref="CaptchaAnswer"/>.</summary>
    public string? CaptchaToken { get; set; }

    /// <summary>Answer to the math captcha. Unused when the site uses Turnstile.</summary>
    public string? CaptchaAnswer { get; set; }

    /// <summary>Honeypot. Must stay empty.</summary>
    public string? Website { get; set; }
}

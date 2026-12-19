using Dotnetable.Application.DTOs;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Entities;
using Dotnetable.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Dotnetable.Hosting;
using Microsoft.Extensions.Caching.Memory;

namespace Dotnetable.API.Controllers;

/// <summary>
/// Public contact-form submission for the website front-end (resolved from the <c>X-Website-Key</c> header).
/// <para>Default <c>POST /api/Contact</c> stores the message after the captcha. Mobile is optional and is not checked.</para>
/// <para>Verified mode is for requests the site must be able to call back (an order, a booking). The site
/// first calls <c>POST /api/Contact/otp</c>, then posts the same form with
/// <c>requireMobileVerification: true</c>, <c>otpChallengeId</c> and <c>otpCode</c>.
/// Nothing is stored unless that code matches the mobile on the form.</para>
/// </summary>
[EnableRateLimiting(RateLimiting.PublicWritePolicy)]
public class ContactController : BaseController
{
    // Blocks rapid-fire scripted submissions from the same IP without punishing a human who
    // double-clicks; the captcha is the real bot gate.
    private static readonly TimeSpan ThrottleWindow = TimeSpan.FromSeconds(20);

    private readonly IContactMessageService _contactMessageService;
    private readonly IContactMobileOtpService _otp;
    private readonly IWebsiteService _websiteService;
    private readonly IHumanVerificationService _verification;
    private readonly IMemoryCache _cache;

    public ContactController(
        IContactMessageService contactMessageService,
        IContactMobileOtpService otp,
        IWebsiteService websiteService,
        IHumanVerificationService verification,
        IMemoryCache cache)
    {
        _contactMessageService = contactMessageService;
        _otp = otp;
        _websiteService = websiteService;
        _verification = verification;
        _cache = cache;
    }

    /// <summary>Texts a 6-digit code. The captcha is required here so a script cannot spend the SMS budget.</summary>
    [HttpPost("otp")]
    [EnableRateLimiting(RateLimiting.OtpPolicy)]
    public async Task<IActionResult> SendOtp([FromBody] ContactOtpRequest request, CancellationToken ct = default)
    {
        var website = await ResolveWebsiteAsync(_websiteService, ct);
        if (website is null) return NotFound(new { message = "Website could not be resolved." });

        if (!string.IsNullOrEmpty(request.Website))
            return Ok(new { message = "If this number can receive SMS, a code is on the way." });

        if (!await CaptchaOkAsync(website.WebsiteID, request.CaptchaToken, request.CaptchaAnswer, ct))
            return BadRequest(new { code = "captcha", message = "Captcha verification failed. Please try again." });

        var sent = await _otp.SendAsync(website.WebsiteID, request.CountryCode, request.CellphoneNumber, ct);
        return sent.Status switch
        {
            ContactOtpSendStatus.Sent => Ok(new
            {
                code = "sent",
                challengeId = sent.ChallengeId,
                cellphoneNumber = sent.CellphoneNumber,
                expiresInSeconds = sent.ExpiresInSeconds,
                retryAfterSeconds = sent.RetryAfterSeconds,
                message = "We sent a verification code to your mobile.",
            }),
            ContactOtpSendStatus.TooSoon => StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                code = "otp_too_soon",
                challengeId = sent.ChallengeId,
                cellphoneNumber = sent.CellphoneNumber,
                expiresInSeconds = sent.ExpiresInSeconds,
                retryAfterSeconds = sent.RetryAfterSeconds,
                message = "A code was just sent. Please wait a minute before requesting another.",
            }),
            ContactOtpSendStatus.DeliveryNotConfigured => StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                code = "sms_unavailable",
                message = "Verification SMS cannot be sent. Set a pattern or a simple OTP text on the website SMS gateway.",
            }),
            _ => BadRequest(new { code = "invalid_mobile", message = "Enter a valid mobile number." }),
        };
    }

    [HttpPost]
    public async Task<IActionResult> Submit([FromBody] ContactMessageRequest request, CancellationToken ct = default)
    {
        // Existing sites omit this flag. Their payload, checks, and { message } responses stay as they were.
        if (request.RequireMobileVerification)
            return await SubmitVerifiedAsync(request, ct);

        var website = await ResolveWebsiteAsync(_websiteService, ct);
        if (website is null) return NotFound(new { message = "Website could not be resolved." });

        // Honeypot: real visitors never see or fill this field. Bots that autofill every input
        // trip it — pretend success so the bot doesn't learn to skip the field next time.
        if (!string.IsNullOrEmpty(request.Website))
            return Ok(new { message = "Your message has been sent." });

        if (string.IsNullOrWhiteSpace(request.SenderName) ||
            string.IsNullOrWhiteSpace(request.EmailAddress) ||
            string.IsNullOrWhiteSpace(request.MessageBody))
            return BadRequest(new { message = "Name, email and message are required." });

        var remoteIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? string.Empty;
        var throttleKey = $"contact-throttle:{website.WebsiteID}:{remoteIp}";
        if (!string.IsNullOrEmpty(remoteIp) && _cache.TryGetValue(throttleKey, out _))
            return StatusCode(StatusCodes.Status429TooManyRequests, new { message = "Please wait a moment before sending another message." });

        if (!await CaptchaOkAsync(website.WebsiteID, request.CaptchaToken, request.CaptchaAnswer, ct))
            return BadRequest(new { message = "Captcha verification failed. Please try again." });

        if (!string.IsNullOrEmpty(remoteIp))
            _cache.Set(throttleKey, true, ThrottleWindow);

        await _contactMessageService.CreateAsync(new ContactUsMessage
        {
            WebsiteID = website.WebsiteID,
            SenderName = request.SenderName.Trim(),
            EmailAddress = request.EmailAddress.Trim(),
            CellphoneNumber = request.CellphoneNumber?.Trim() ?? string.Empty,
            MessageSubject = request.MessageSubject?.Trim() ?? string.Empty,
            MessageBody = request.MessageBody.Trim(),
            SenderIPAddress = remoteIp,
        }, ct);

        return Ok(new { message = "Your message has been sent." });
    }

    /// <summary>Stores a message only after the SMS code matches the mobile. Never used by the default form.</summary>
    private async Task<IActionResult> SubmitVerifiedAsync(ContactMessageRequest request, CancellationToken ct)
    {
        var website = await ResolveWebsiteAsync(_websiteService, ct);
        if (website is null) return NotFound(new { message = "Website could not be resolved." });

        if (!string.IsNullOrEmpty(request.Website))
            return Ok(new { message = "Your message has been sent." });

        var name = request.SenderName?.Trim() ?? "";
        var email = request.EmailAddress?.Trim() ?? "";
        var body = request.MessageBody?.Trim() ?? "";
        var subject = request.MessageSubject?.Trim() ?? "";
        var phone = request.CellphoneNumber?.Trim() ?? "";

        if (name.Length is < 1 or > 64 || body.Length is < 1 or > 4000 || subject.Length > 512 || email.Length > 64)
            return BadRequest(new { code = "invalid", message = "Name, mobile and message are required." });

        if (ContactMobileOtpService.CanonicalMobile(phone) is null)
            return BadRequest(new { code = "invalid_mobile", message = "Enter a valid mobile number." });

        var remoteIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? string.Empty;
        var throttleKey = $"contact-throttle:{website.WebsiteID}:{remoteIp}";
        if (!string.IsNullOrEmpty(remoteIp) && _cache.TryGetValue(throttleKey, out _))
            return StatusCode(StatusCodes.Status429TooManyRequests, new { code = "throttle", message = "Please wait a moment before sending another message." });

        var check = await _otp.ConsumeAsync(website.WebsiteID, request.OtpChallengeId, phone, request.OtpCode, ct);
        if (check != ContactOtpCheckStatus.Valid)
            return OtpRejected(check);

        if (!string.IsNullOrEmpty(remoteIp))
            _cache.Set(throttleKey, true, ThrottleWindow);

        await _contactMessageService.CreateAsync(new ContactUsMessage
        {
            WebsiteID = website.WebsiteID,
            SenderName = name,
            EmailAddress = email,
            CellphoneNumber = ContactMobileOtpService.CanonicalMobile(phone)!,
            MessageSubject = subject,
            MessageBody = body,
            SenderIPAddress = remoteIp,
            MobileVerified = true,
        }, ct);

        return Ok(new { message = "Your message has been sent.", mobileVerified = true });
    }

    private IActionResult OtpRejected(ContactOtpCheckStatus status) => status switch
    {
        ContactOtpCheckStatus.Expired => BadRequest(new { code = "otp_expired", message = "That code has expired. Request a new one." }),
        ContactOtpCheckStatus.TooManyAttempts => BadRequest(new { code = "otp_locked", message = "Too many wrong codes. Request a new one." }),
        ContactOtpCheckStatus.MobileMismatch => BadRequest(new { code = "mobile_mismatch", message = "The mobile number does not match the code that was sent." }),
        ContactOtpCheckStatus.InvalidCode => BadRequest(new { code = "otp_invalid", message = "The verification code is wrong." }),
        _ => BadRequest(new { code = "otp_required", message = "A verification code is required before this message can be saved." }),
    };

    private async Task<bool> CaptchaOkAsync(int websiteId, string? token, string? answer, CancellationToken ct)
    {
        var setting = await _websiteService.GetCaptchaSettingAsync(websiteId, ct);
        var resolution = _verification.ResolveForWebsite(setting);
        if (resolution.UseTurnstile)
        {
            var remoteIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? string.Empty;
            var result = await _verification.VerifyTurnstileAsync(token, remoteIp, resolution.TurnstileSecretKey!, ct);
            return result == true;
        }

        return _verification.ValidateMath(token, answer);
    }
}

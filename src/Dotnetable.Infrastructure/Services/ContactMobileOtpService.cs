using System.Security.Cryptography;
using System.Text;
using Dotnetable.Application.Interfaces;
using Dotnetable.Application.Messaging;
using Microsoft.Extensions.Caching.Memory;

namespace Dotnetable.Infrastructure.Services;

/// <summary>
/// SMS confirmation for contact messages that must be tied to a real mobile.
/// The cache holds a hash of the code, keyed by a challenge id the site sends back with the form.
/// </summary>
public sealed class ContactMobileOtpService : IContactMobileOtpService
{
    public const int LifetimeMinutes = 10;
    public const int MaxAttempts = 5;
    public static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);

    private readonly ISmsSender _sms;
    private readonly IMemoryCache _cache;
    private readonly object _gate = new();

    public ContactMobileOtpService(ISmsSender sms, IMemoryCache cache)
    {
        _sms = sms;
        _cache = cache;
    }

    public async Task<ContactOtpSendResult> SendAsync(
        int websiteId, string? countryCode, string? cellphone, CancellationToken ct = default)
    {
        var canonical = CanonicalMobile(cellphone);
        if (canonical is null)
            return new ContactOtpSendResult(ContactOtpSendStatus.InvalidMobile, null, "", 0, 0);

        var country = Digits(countryCode);
        if (string.IsNullOrEmpty(country))
            country = "98";

        var activeKey = ActiveKey(websiteId, canonical);
        lock (_gate)
        {
            if (_cache.Get(activeKey) is string existingId
                && _cache.Get(EntryKey(existingId)) is OtpEntry existing
                && existing.WebsiteId == websiteId
                && existing.Mobile == canonical)
            {
                var elapsed = DateTime.UtcNow - existing.SentAtUtc;
                if (elapsed < ResendCooldown)
                {
                    var retry = (int)Math.Ceiling((ResendCooldown - elapsed).TotalSeconds);
                    var left = (int)Math.Max(0, (existing.ExpiresAtUtc - DateTime.UtcNow).TotalSeconds);
                    return new ContactOtpSendResult(ContactOtpSendStatus.TooSoon, existingId, canonical, left, retry);
                }
            }
        }

        if (!await _sms.IsConfiguredAsync(websiteId, ct))
            return new ContactOtpSendResult(ContactOtpSendStatus.DeliveryNotConfigured, null, canonical, 0, 0);

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var challengeId = Guid.NewGuid().ToString("N");
        var now = DateTime.UtcNow;
        var entry = new OtpEntry
        {
            WebsiteId = websiteId,
            Mobile = canonical,
            Hash = Hash(challengeId, code),
            Attempts = 0,
            SentAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(LifetimeMinutes),
        };

        bool sent;
        using (MessageLogScope.Begin(MessageLogSources.Otp, redactBody: true))
        {
            sent = await _sms.SendOtpAsync(websiteId, country, canonical, code, ct);
        }

        if (!sent)
            return new ContactOtpSendResult(ContactOtpSendStatus.DeliveryNotConfigured, null, canonical, 0, 0);

        var options = new MemoryCacheEntryOptions { AbsoluteExpiration = entry.ExpiresAtUtc };
        lock (_gate)
        {
            if (_cache.Get(activeKey) is string previousId)
                _cache.Remove(EntryKey(previousId));
            _cache.Set(EntryKey(challengeId), entry, options);
            _cache.Set(activeKey, challengeId, options);
        }

        return new ContactOtpSendResult(
            ContactOtpSendStatus.Sent,
            challengeId,
            canonical,
            LifetimeMinutes * 60,
            (int)ResendCooldown.TotalSeconds);
    }

    public Task<ContactOtpCheckStatus> ConsumeAsync(
        int websiteId, string? challengeId, string? cellphone, string? code, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var id = (challengeId ?? "").Trim();
        var canonical = CanonicalMobile(cellphone);
        if (string.IsNullOrEmpty(id) || canonical is null)
            return Task.FromResult(ContactOtpCheckStatus.Missing);

        lock (_gate)
        {
            var key = EntryKey(id);
            if (_cache.Get(key) is not OtpEntry entry || entry.WebsiteId != websiteId)
                return Task.FromResult(ContactOtpCheckStatus.Missing);

            if (DateTime.UtcNow > entry.ExpiresAtUtc)
            {
                Remove(entry, id);
                return Task.FromResult(ContactOtpCheckStatus.Expired);
            }

            if (entry.Mobile != canonical)
            {
                return Task.FromResult(ChargeFailure(entry, id, ContactOtpCheckStatus.MobileMismatch));
            }

            var digits = Digits(code);
            var matches = digits.Length == 6
                && CryptographicOperations.FixedTimeEquals(entry.Hash, Hash(id, digits));
            if (!matches)
                return Task.FromResult(ChargeFailure(entry, id, ContactOtpCheckStatus.InvalidCode));

            Remove(entry, id);
            return Task.FromResult(ContactOtpCheckStatus.Valid);
        }
    }

    private ContactOtpCheckStatus ChargeFailure(OtpEntry entry, string challengeId, ContactOtpCheckStatus status)
    {
        entry.Attempts++;
        if (entry.Attempts >= MaxAttempts)
        {
            Remove(entry, challengeId);
            return ContactOtpCheckStatus.TooManyAttempts;
        }

        return status;
    }

    private void Remove(OtpEntry entry, string challengeId)
    {
        _cache.Remove(EntryKey(challengeId));
        var activeKey = ActiveKey(entry.WebsiteId, entry.Mobile);
        if (_cache.Get(activeKey) is string active && active == challengeId)
            _cache.Remove(activeKey);
    }

    /// <summary>Iranian mobile as <c>09xxxxxxxxx</c>, or null when it is not one.</summary>
    public static string? CanonicalMobile(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var digits = Digits(raw);
        if (digits.StartsWith("0098", StringComparison.Ordinal))
            digits = digits[4..];
        else if (digits.StartsWith("98", StringComparison.Ordinal) && digits.Length >= 12)
            digits = digits[2..];
        if (digits.StartsWith('0'))
            digits = digits[1..];
        return digits.Length == 10 && digits.StartsWith('9') ? "0" + digits : null;
    }

    private static string Digits(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        var chars = raw.ToCharArray();
        var written = 0;
        foreach (var ch in chars)
        {
            var digit = ch switch
            {
                >= '0' and <= '9' => ch,
                >= '۰' and <= '۹' => (char)('0' + (ch - '۰')),
                >= '٠' and <= '٩' => (char)('0' + (ch - '٠')),
                _ => '\0',
            };
            if (digit != '\0')
                chars[written++] = digit;
        }

        return new string(chars, 0, written);
    }

    private static string EntryKey(string challengeId) => "contact-otp:" + challengeId;

    private static string ActiveKey(int websiteId, string mobile) => $"contact-otp-active:{websiteId}:{mobile}";

    private static byte[] Hash(string challengeId, string code)
    {
        var text = Encoding.UTF8.GetBytes(challengeId + ":" + code);
        return SHA256.HashData(text);
    }

    private sealed class OtpEntry
    {
        public int WebsiteId { get; init; }
        public string Mobile { get; init; } = "";
        public byte[] Hash { get; init; } = [];
        public int Attempts { get; set; }
        public DateTime SentAtUtc { get; init; }
        public DateTime ExpiresAtUtc { get; init; }
    }
}

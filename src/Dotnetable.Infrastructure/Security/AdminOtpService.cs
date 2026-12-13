using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Dotnetable.Application;
using Dotnetable.Application.Interfaces;
using Dotnetable.Domain.Enums;
using Dotnetable.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Dotnetable.Infrastructure.Security;

/// <summary>
/// Mails a short-lived confirmation code to site admins and checks it later.
/// The code itself is not stored; the cache holds only a hash, and a second send inside a minute
/// reuses the same challenge instead of starting a new mail.
/// </summary>
public sealed class AdminOtpService : IAdminOtpService
{
    public const int LifetimeMinutes = 10;
    public const int MaxAttempts = 5;
    public static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);

    private static readonly Regex PurposePattern = new("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IDbContextFactory<AppDbContext> _db;
    private readonly IEmailService _email;
    private readonly IMemoryCache _cache;

    public AdminOtpService(IDbContextFactory<AppDbContext> db, IEmailService email, IMemoryCache cache)
    {
        _db = db;
        _email = email;
        _cache = cache;
    }

    public async Task<AdminOtpChallenge> SendAsync(AdminOtpSendRequest request, CancellationToken ct = default)
    {
        var purpose = (request.Purpose ?? "").Trim().ToLowerInvariant();
        if (purpose.Length is < 1 or > 64 || !PurposePattern.IsMatch(purpose))
            throw new InvalidOperationException("OTP purpose must be 1–64 characters of lowercase letters, digits, and hyphens.");
        if (request.WebsiteId <= 0)
            throw new InvalidOperationException("Choose a website before sending a confirmation code.");
        if (string.IsNullOrWhiteSpace(request.ActionTitle))
            throw new InvalidOperationException("A confirmation code needs a short description of the action.");

        var mailWebsiteId = request.Audience == AdminOtpAudience.MasterSiteAdmin
            ? AppConstants.MasterWebsiteId
            : request.WebsiteId;

        var activeKey = ActiveKey(purpose, request.Audience, request.WebsiteId);
        if (_cache.Get(activeKey) is string existingId
            && _cache.Get(EntryKey(existingId)) is OtpEntry existing
            && DateTime.UtcNow - existing.SentAtUtc < ResendCooldown)
        {
            return ToChallenge(existingId, existing, newlySent: false);
        }

        await using var db = await _db.CreateDbContextAsync(ct);
        var recipients = await db.Members.AsNoTracking()
            .Where(m => m.WebsiteID == mailWebsiteId && m.IsSiteAdmin && m.Active && m.Email != "")
            .Select(m => m.Email)
            .Distinct()
            .ToListAsync(ct);

        if (recipients.Count == 0)
        {
            var fallback = await db.Websites.AsNoTracking()
                .Where(w => w.WebsiteID == mailWebsiteId)
                .Select(w => w.Email)
                .FirstOrDefaultAsync(ct);
            if (!string.IsNullOrWhiteSpace(fallback))
                recipients.Add(fallback.Trim());
        }

        if (recipients.Count == 0)
            throw new InvalidOperationException(
                request.Audience == AdminOtpAudience.MasterSiteAdmin
                    ? "Website 1 has no site-admin email to receive the confirmation code."
                    : "This website has no site-admin email to receive the confirmation code.");

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var challengeId = Guid.NewGuid().ToString("N");
        var now = DateTime.UtcNow;
        var entry = new OtpEntry
        {
            Purpose = purpose,
            Audience = request.Audience,
            WebsiteId = request.WebsiteId,
            Hash = Hash(challengeId, code),
            Attempts = 0,
            SentAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(LifetimeMinutes),
            SentTo = recipients,
        };

        var options = new MemoryCacheEntryOptions { AbsoluteExpiration = entry.ExpiresAtUtc };
        _cache.Set(EntryKey(challengeId), entry, options);
        _cache.Set(activeKey, challengeId, options);

        var subject = "Confirmation code";
        var body = BuildBody(request.ActionTitle.Trim(), request.ActionDetail, code);
        var sent = 0;
        Exception? last = null;
        foreach (var address in recipients)
        {
            try
            {
                await _email.SendAsync(mailWebsiteId, EmailAccountType.NoReply, address, subject, body, ct);
                sent++;
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }

        if (sent == 0)
        {
            _cache.Remove(EntryKey(challengeId));
            _cache.Remove(activeKey);
            throw new InvalidOperationException(
                "The confirmation code could not be emailed. Check the website 1 mail account. " + last?.Message);
        }

        return ToChallenge(challengeId, entry, newlySent: true);
    }

    public Task<AdminOtpVerifyResult> VerifyAsync(
        string challengeId,
        string code,
        string? expectedPurpose = null,
        int? expectedWebsiteId = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var id = (challengeId ?? "").Trim();
        var key = EntryKey(id);
        if (string.IsNullOrEmpty(id) || _cache.Get(key) is not OtpEntry entry)
            return Task.FromResult(new AdminOtpVerifyResult(AdminOtpVerifyStatus.NotFound, null, null));

        if (DateTime.UtcNow > entry.ExpiresAtUtc)
        {
            _cache.Remove(key);
            return Task.FromResult(new AdminOtpVerifyResult(AdminOtpVerifyStatus.Expired, entry.Purpose, entry.WebsiteId));
        }

        var purposeOk = expectedPurpose is null
            || string.Equals(entry.Purpose, expectedPurpose.Trim(), StringComparison.OrdinalIgnoreCase);
        var websiteOk = expectedWebsiteId is null || entry.WebsiteId == expectedWebsiteId.Value;
        var digits = new string((code ?? "").Where(char.IsDigit).ToArray());
        var matches = purposeOk && websiteOk && CryptographicOperations.FixedTimeEquals(entry.Hash, Hash(id, digits));
        if (!matches)
        {
            entry.Attempts++;
            if (entry.Attempts >= MaxAttempts)
            {
                _cache.Remove(key);
                _cache.Remove(ActiveKey(entry.Purpose, entry.Audience, entry.WebsiteId));
                return Task.FromResult(new AdminOtpVerifyResult(AdminOtpVerifyStatus.TooManyAttempts, entry.Purpose, entry.WebsiteId));
            }

            return Task.FromResult(new AdminOtpVerifyResult(AdminOtpVerifyStatus.Invalid, entry.Purpose, entry.WebsiteId));
        }

        _cache.Remove(key);
        _cache.Remove(ActiveKey(entry.Purpose, entry.Audience, entry.WebsiteId));
        return Task.FromResult(new AdminOtpVerifyResult(AdminOtpVerifyStatus.Valid, entry.Purpose, entry.WebsiteId));
    }

    private static AdminOtpChallenge ToChallenge(string id, OtpEntry entry, bool newlySent) =>
        new(id, entry.Purpose, entry.Audience, entry.WebsiteId, entry.SentTo, entry.ExpiresAtUtc, newlySent);

    private static string EntryKey(string challengeId) => "admin-otp:" + challengeId;

    private static string ActiveKey(string purpose, AdminOtpAudience audience, int websiteId) =>
        $"admin-otp-active:{purpose}:{(int)audience}:{websiteId}";

    private static byte[] Hash(string challengeId, string code)
    {
        var text = Encoding.UTF8.GetBytes(challengeId + ":" + code);
        return SHA256.HashData(text);
    }

    private static string BuildBody(string title, string? detail, string code)
    {
        var detailHtml = string.IsNullOrWhiteSpace(detail)
            ? ""
            : $"<p style=\"margin:0 0 16px\">{WebUtility.HtmlEncode(detail.Trim())}</p>";
        return $"""
            <div style="font-family:Segoe UI,Tahoma,sans-serif;color:#2d353c;line-height:1.5">
              <p style="margin:0 0 8px;font-size:16px"><strong>{WebUtility.HtmlEncode(title)}</strong></p>
              {detailHtml}
              <p style="margin:0 0 8px">Confirmation code:</p>
              <p style="margin:0 0 16px;font-size:28px;letter-spacing:6px;font-weight:700">{code}</p>
              <p style="margin:0;color:#6c757d;font-size:13px">This code expires in {LifetimeMinutes} minutes. If you did not ask for it, ignore this message.</p>
            </div>
            """;
    }

    private sealed class OtpEntry
    {
        public string Purpose { get; init; } = "";
        public AdminOtpAudience Audience { get; init; }
        public int WebsiteId { get; init; }
        public byte[] Hash { get; init; } = [];
        public int Attempts { get; set; }
        public DateTime SentAtUtc { get; init; }
        public DateTime ExpiresAtUtc { get; init; }
        public IReadOnlyList<string> SentTo { get; init; } = [];
    }
}

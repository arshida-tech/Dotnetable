using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dotnetable.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Dotnetable.Infrastructure.Services;

public sealed class EhrazinoService(IConfiguration config, IHttpClientFactory http, IDbContextFactory<AppDbContext> contexts,
    TimeProvider? clock = null)
{
    private long Now => (clock ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
    private readonly string? path = config["Ehrazino:DatabasePath"];
    private readonly string? secret = config["Ehrazino:MasterKey"];
    public bool Ready => Path.IsPathFullyQualified(path ?? "") && secret != null &&
        Convert.TryFromBase64String(secret, new byte[32], out var size) && size == 32;

    private SqliteConnection Open()
    {
        if (!Ready) throw new InvalidOperationException("Ehrazino is not configured");
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 5 }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS settings(site INTEGER PRIMARY KEY, token BLOB, cap INTEGER);
            CREATE TABLE IF NOT EXISTS attempts(id INTEGER PRIMARY KEY AUTOINCREMENT, site INTEGER, client INTEGER,
                phone TEXT, identityHash TEXT, started INTEGER, challenge BLOB, expires INTEGER, tries INTEGER DEFAULT 0,
                verified INTEGER DEFAULT 0);
            CREATE INDEX IF NOT EXISTS attempt_time ON attempts(site,started);
            CREATE INDEX IF NOT EXISTS verified_identity ON attempts(identityHash) WHERE verified=1;
            CREATE TABLE IF NOT EXISTS shared_matches(pair TEXT PRIMARY KEY, validUntil INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS match_expiry ON shared_matches(validUntil);
            CREATE TABLE IF NOT EXISTS pending_matches(pair TEXT PRIMARY KEY, attempt INTEGER, untilUtc INTEGER);
            """;
        cmd.ExecuteNonQuery();
        return db;
    }

    private byte[] Seal(string value, string purpose)
    {
        var input = Encoding.UTF8.GetBytes(value);
        var output = new byte[28 + input.Length];
        RandomNumberGenerator.Fill(output.AsSpan(0,12));
        using var aes = new AesGcm(Convert.FromBase64String(secret!), 16);
        aes.Encrypt(output.AsSpan(0,12), input, output.AsSpan(28), output.AsSpan(12,16), Encoding.UTF8.GetBytes(purpose));
        return output;
    }

    private string Read(byte[] value, string purpose)
    {
        var plain = new byte[value.Length - 28];
        using var aes = new AesGcm(Convert.FromBase64String(secret!), 16);
        aes.Decrypt(value.AsSpan(0,12), value.AsSpan(28), value.AsSpan(12,16), plain, Encoding.UTF8.GetBytes(purpose));
        return Encoding.UTF8.GetString(plain);
    }

    public int DailyLimit(int site)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT cap FROM settings WHERE site=$site";
        cmd.Parameters.AddWithValue("$site", site);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public void Configure(int site, string key, int cap)
    {
        if (site <= 0 || cap is < 0 or > 10000 || (cap > 0 &&
            (key.Length is < 12 or > 512 || key.Any(c => c <= 32 || c >= 127))))
            throw new ArgumentException();
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM pending_matches WHERE attempt IN (SELECT id FROM attempts WHERE site=$site);
            UPDATE attempts SET challenge=NULL, tries=5 WHERE site=$site AND verified=0;
            DELETE FROM settings WHERE site=$site;
            INSERT INTO settings SELECT $site,$token,$cap WHERE $cap>0;
            """;
        cmd.Parameters.AddWithValue("$site", site);
        cmd.Parameters.AddWithValue("$token", Seal(key, $"key/{site}"));
        cmd.Parameters.AddWithValue("$cap", cap);
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    public static bool ValidCode(string code)
    {
        if (code.Length != 10 || !code.All(char.IsAsciiDigit) || code.All(c => c == code[0])) return false;
        int remainder = Enumerable.Range(0,9).Sum(i => (code[i]-'0') * (10-i)) % 11;
        return code[9]-'0' == (remainder < 2 ? remainder : 11-remainder);
    }

    public enum Result { Disabled, Invalid, Limited, Sent, Verified, Unavailable, Pending }

    public async Task<Result> CheckAsync(int site, int client, bool statusOnly, string? otp, CancellationToken ct)
    {
        if (!Ready || DailyLimit(site) == 0) return Result.Disabled;
        await using var context = await contexts.CreateDbContextAsync(ct);
        var user = await context.WebsiteClients.AsNoTracking().SingleOrDefaultAsync(
            x => x.WebsiteID == site && x.WebsiteClientID == client && x.Active, ct);
        var mobile = WebsiteClientAuthService.CanonicalMobile(user?.Cellphone);
        if (mobile == null || !mobile.All(char.IsAsciiDigit) || user?.NationalId is not string nationalCode ||
            !ValidCode(nationalCode) || user.CountryCode is not (null or "" or "98" or "+98" or "0098"))
            return Result.Invalid;

        string Hash(string s) => Convert.ToHexString(HMACSHA256.HashData(
            Convert.FromBase64String(secret!), Encoding.UTF8.GetBytes(s)));
        var pair = Hash($"pair/v1/{mobile}/{nationalCode}");
        var proof = Hash($"customer/v1/{site}/{client}/{user.RegisterDate.DayNumber}/{pair}");
        // Keep short-lived challenges tied to the current security stamp.
        var identity = Hash($"identity/{site}/{client}/{user.HashKey}/{mobile}/{nationalCode}");
        long now = Now;
        bool smsOnly;
        string token;
        long id;
        string? challenge = null;
        using (var db = Open())
        using (var tx = db.BeginTransaction())
        using (var cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.Parameters.AddWithValue("$site", site);
            cmd.Parameters.AddWithValue("$client", client);
            cmd.Parameters.AddWithValue("$phone", Hash($"phone/{site}/{mobile}"));
            cmd.Parameters.AddWithValue("$hash", identity);
            cmd.Parameters.AddWithValue("$proof", proof);
            cmd.Parameters.AddWithValue("$pair", pair);
            cmd.Parameters.AddWithValue("$now", now);
            object? Query(string sql)
            {
                cmd.CommandText = sql;
                return cmd.ExecuteScalar();
            }
            if (Query("SELECT token FROM settings WHERE site=$site") is not byte[] encrypted) return Result.Disabled;
            if (Query("SELECT 1 FROM attempts WHERE identityHash=$proof AND verified=1 LIMIT 1") != null)
                return Result.Verified;
            // Upgrade existing successful records only when the original profile still matches.
            if (Query("SELECT max(started) FROM attempts WHERE identityHash=$hash AND verified=1") is long original)
            {
                Query("UPDATE attempts SET identityHash=$proof WHERE identityHash=$hash AND verified=1");
                if (original > now - 604800)
                {
                    cmd.Parameters.AddWithValue("$end", original + 604800);
                    Query("INSERT INTO shared_matches VALUES($pair,$end) ON CONFLICT(pair) DO UPDATE SET validUntil=max(validUntil,$end)");
                }
                tx.Commit();
                return Result.Verified;
            }
            if (statusOnly) return Result.Pending;
            token = Read(encrypted, $"key/{site}");
            if (otp == null)
            {
                // Reserve before sending. Timeouts may still incur a charge.
                Query("DELETE FROM attempts WHERE site=$site AND verified=0 AND started<$now-86400");
                Query("DELETE FROM shared_matches WHERE validUntil <= $now");
                Query("DELETE FROM pending_matches WHERE untilUtc <= $now");
                smsOnly = Query("SELECT 1 FROM shared_matches WHERE pair=$pair AND validUntil>$now") != null;
                // Apply the same reservation to both paths so concurrent requests cannot probe cache hits.
                if (Query("SELECT 1 FROM pending_matches WHERE pair=$pair") != null)
                    return Result.Limited;
                if (Query("""
                    SELECT count(*) FROM attempts WHERE site=$site AND started>$now-86400
                    HAVING count(*) >= (SELECT cap FROM settings WHERE site=$site)
                        OR sum(client=$client OR phone=$phone)>=3
                        OR max(CASE WHEN client=$client OR phone=$phone THEN started END)>$now-120
                    """) != null) return Result.Limited;
                id = (long)Query("""
                    INSERT INTO attempts(site,client,phone,identityHash,started)
                    VALUES($site,$client,$phone,$hash,$now) RETURNING id
                    """)!;
                cmd.Parameters.AddWithValue("$id", id);
                Query("INSERT INTO pending_matches VALUES($pair,$id,$now+320)");
            }
            else
            {
                if (otp.Length is < 4 or > 8 || !otp.All(char.IsAsciiDigit)) return Result.Invalid;
                if (Query("SELECT max(id) FROM attempts WHERE site=$site AND client=$client") is not long latest)
                    return Result.Invalid;
                id = latest;
                cmd.Parameters.AddWithValue("$id", id);
                if (Query("""
                    UPDATE attempts SET tries=tries+1 WHERE id=$id AND identityHash=$hash
                    AND expires>$now AND tries<5 AND challenge IS NOT NULL RETURNING challenge
                    """) is not byte[] data) return Result.Invalid;
                challenge = Read(data, $"otp/{identity}/{id}");
                smsOnly = challenge.StartsWith("sms:", StringComparison.Ordinal);
                if (smsOnly)
                    challenge = challenge[4..];
                if (Query("SELECT 1 FROM pending_matches WHERE pair=$pair AND attempt=$id AND untilUtc>$now") == null)
                    return Result.Invalid;
            }
            tx.Commit();
        }

        var endpoint = smsOnly ? "sms-otp" : "shahkar-sms-verified";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://ehrazino.com/api/v1/{endpoint}/");
        request.Headers.Authorization = new("Bearer", token);
        request.Content = (smsOnly, otp) switch
        {
            (true, null) => JsonContent.Create(new { mobile }),
            (true, _) => JsonContent.Create(new { mobile, otp, verification_id = challenge }),
            (false, null) => JsonContent.Create(new { mobile, nationalCode }),
            _ => JsonContent.Create(new { mobile, nationalCode, otp, verification_id = challenge })
        };
        using var response = await http.CreateClient("Ehrazino").SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return otp == null ? Result.Unavailable : Result.Invalid;
        var root = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var ok) ||
            ok.ValueKind != JsonValueKind.True || !root.TryGetProperty("data", out var result) ||
            result.ValueKind != JsonValueKind.Object) return Result.Unavailable;

        using var connection = Open();
        using var update = connection.CreateCommand();
        update.Parameters.AddWithValue("$id", id);
        if (otp == null)
        {
            if (!result.TryGetProperty("otp_sent", out var sent) || sent.ValueKind != JsonValueKind.True ||
                !result.TryGetProperty("verification_id", out var value) || value.ValueKind != JsonValueKind.String ||
                value.GetString() is not { Length: > 0 } ticket ||
                !result.TryGetProperty("expires_in", out var expiry) || expiry.ValueKind != JsonValueKind.Number ||
                !expiry.TryGetInt32(out int seconds) || seconds <= 0) return Result.Unavailable;
            using var save = connection.BeginTransaction();
            update.Transaction = save;
            update.CommandText = "UPDATE attempts SET challenge=$ticket,expires=$expiry WHERE id=$id AND tries=0";
            update.Parameters.AddWithValue("$ticket", Seal(smsOnly ? "sms:" + ticket : ticket, $"otp/{identity}/{id}"));
            update.Parameters.AddWithValue("$expiry", now + Math.Min(seconds, 300));
            if (update.ExecuteNonQuery() != 1) return Result.Unavailable;
            update.Parameters.AddWithValue("$pair", pair);
            update.CommandText = "UPDATE pending_matches SET untilUtc=$expiry WHERE pair=$pair AND attempt=$id";
            if (update.ExecuteNonQuery() != 1) return Result.Unavailable;
            save.Commit();
            return Result.Sent;
        }
        if (!result.TryGetProperty(smsOnly ? "verified" : "matched", out var matched) ||
            matched.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return Result.Unavailable;
        using var commit = connection.BeginTransaction();
        update.Transaction = commit;
        update.Parameters.AddWithValue("$pair", pair);
        update.Parameters.AddWithValue("$now", Now);
        if (smsOnly)
        {
            update.CommandText = "SELECT 1 FROM shared_matches WHERE pair=$pair AND validUntil>$now";
            if (update.ExecuteScalar() == null) return Result.Invalid;
        }
        update.CommandText = """
            UPDATE attempts SET challenge=NULL,verified=$verified,identityHash=$proof
            WHERE id=$id AND challenge IS NOT NULL AND expires>$now
            AND id=(SELECT max(id) FROM attempts WHERE site=$site AND client=$client)
            """;
        update.Parameters.AddWithValue("$site", site);
        update.Parameters.AddWithValue("$client", client);
        update.Parameters.AddWithValue("$proof", proof);
        update.Parameters.AddWithValue("$verified", matched.GetBoolean());
        if (update.ExecuteNonQuery() != 1) return Result.Invalid;
        update.CommandText = "DELETE FROM pending_matches WHERE pair=$pair AND attempt=$id";
        if (update.ExecuteNonQuery() != 1) return Result.Invalid;
        if (!smsOnly && matched.GetBoolean())
        {
            update.CommandText = "INSERT OR REPLACE INTO shared_matches VALUES($pair,$now+604800)";
            update.ExecuteNonQuery();
        }
        commit.Commit();
        return matched.GetBoolean() ? Result.Verified : Result.Invalid;
    }
}

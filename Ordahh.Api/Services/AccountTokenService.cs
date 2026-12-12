using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Ordahh.Api.Data;
using Ordahh.Api.Models;
using System.Security.Cryptography;
using System.Text;

namespace Ordahh.Api.Services;

// Creates and checks the single-use links behind email verification,
// password reset and email change.
public class AccountTokenService
{
    private readonly AppDBContext _db;

    public AccountTokenService(AppDBContext db) => _db = db;

    private static string Hash(string rawToken) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

    // Returns the raw token to put in the email. Only its hash is stored.
    // A new link replaces any older unused link of the same kind.
    public async Task<string> IssueAsync(
        int customerId, string purpose, TimeSpan lifetime, string? newEmail = null)
    {
        var now = DateTime.UtcNow;

        await _db.AccountTokens
            .Where(t => t.CustomerId == customerId && t.Purpose == purpose && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now));

        var raw = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

        _db.AccountTokens.Add(new AccountToken
        {
            CustomerId = customerId,
            Purpose = purpose,
            TokenHash = Hash(raw),
            NewEmail = newEmail,
            CreatedAt = now,
            ExpiresAt = now.Add(lifetime),
        });
        await _db.SaveChangesAsync();

        return raw;
    }

    // Finds a usable token without using it up (so a rejected password does not burn the link).
    public async Task<AccountToken?> PeekAsync(string? rawToken, string purpose)
    {
        if (string.IsNullOrWhiteSpace(rawToken) || rawToken.Length > 200)
            return null;

        var hash = Hash(rawToken.Trim());
        var now = DateTime.UtcNow;

        return await _db.AccountTokens
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.TokenHash == hash
                                      && t.Purpose == purpose
                                      && t.UsedAt == null
                                      && t.ExpiresAt > now);
    }

    // Uses the token up. Exactly one caller can win, even if the link is clicked twice at once.
    public async Task<bool> ClaimAsync(AccountToken token)
    {
        var now = DateTime.UtcNow;

        var claimed = await _db.AccountTokens
            .Where(t => t.Id == token.Id && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now));

        return claimed == 1;
    }

    // Used to stop someone from using "resend" to flood an inbox.
    public async Task<bool> IssuedRecentlyAsync(int customerId, string purpose, TimeSpan window)
    {
        var since = DateTime.UtcNow - window;

        return await _db.AccountTokens.AnyAsync(t =>
            t.CustomerId == customerId && t.Purpose == purpose && t.CreatedAt > since);
    }
}
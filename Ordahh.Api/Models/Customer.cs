namespace Ordahh.Api.Models;

// A customer account. Separate from User (staff) on purpose, so a customer
// can never be confused with, or promoted to, a staff member.
public class Customer
{
    public int Id { get; set; }
    public string Email { get; set; } = string.Empty;          // always stored lower case
    public string DisplayName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? EmailVerifiedAt { get; set; }

    // Stored in every sign-in token. Changing a password bumps it, which signs the
    // customer out everywhere because old tokens no longer match.
    public int TokenVersion { get; set; }
}

// A single-use link sent by email. Only a hash is stored, so a copy of the
// database cannot be used to take over accounts.
public class AccountToken
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    public string Purpose { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public string? NewEmail { get; set; }                       // only for ChangeEmail
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
}

public static class AccountTokenPurposes
{
    public const string VerifyEmail = "VerifyEmail";
    public const string ResetPassword = "ResetPassword";
    public const string ChangeEmail = "ChangeEmail";
}
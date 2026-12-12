namespace Ordahh.Api.Services;

public static class PasswordPolicy
{
    private static readonly HashSet<string> TooCommon = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "password1", "password123", "12345678", "123456789", "1234567890",
        "qwertyuiop", "qwerty123", "iloveyou", "letmein123", "welcome123", "admin1234",
    };

    // Returns a message for the customer, or null when the password is acceptable.
    public static string? Check(string password, string? email)
    {
        if (password.Length < 8) return "Password must be at least 8 characters.";
        if (password.Length > 100) return "Password can be at most 100 characters.";
        if (string.IsNullOrWhiteSpace(password)) return "Password cannot be only spaces.";
        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit))
            return "Password needs at least one letter and one number.";
        if (TooCommon.Contains(password)) return "That password is too common. Choose another.";
        if (email != null && password.Equals(email, StringComparison.OrdinalIgnoreCase))
            return "Password cannot be the same as your email address.";
        return null;
    }
}
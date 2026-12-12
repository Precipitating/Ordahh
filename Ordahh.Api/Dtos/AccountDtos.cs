using System.ComponentModel.DataAnnotations;

namespace Ordahh.Api.Dtos;

public class RegisterRequest
{
    [Required, EmailAddress, MaxLength(254)]
    public string Email { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string Password { get; set; } = string.Empty;

    [Required, MaxLength(60)]
    public string DisplayName { get; set; } = string.Empty;
}

public class CustomerLoginRequest
{
    [Required, MaxLength(254)]
    public string Email { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string Password { get; set; } = string.Empty;
}

public class UpdateProfileRequest
{
    [Required, MaxLength(60)]
    public string DisplayName { get; set; } = string.Empty;
}

public class TokenRequest
{
    [Required, MaxLength(200)]
    public string Token { get; set; } = string.Empty;
}

public class ForgotPasswordRequest
{
    [Required, MaxLength(254)]
    public string Email { get; set; } = string.Empty;
}

public class ResetPasswordRequest
{
    [Required, MaxLength(200)]
    public string Token { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string NewPassword { get; set; } = string.Empty;
}

public class ChangePasswordRequest
{
    [Required, MaxLength(100)]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string NewPassword { get; set; } = string.Empty;
}

public class ChangeEmailRequest
{
    [Required, EmailAddress, MaxLength(254)]
    public string NewEmail { get; set; } = string.Empty;

    [Required, MaxLength(100)]
    public string CurrentPassword { get; set; } = string.Empty;
}

public class DeleteAccountRequest
{
    [Required, MaxLength(100)]
    public string Password { get; set; } = string.Empty;
}

public class CustomerProfile
{
    public string Email { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool EmailVerified { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class CustomerAuthResponse
{
    public string Token { get; set; } = string.Empty;
    public DateTime ExpiryTime { get; set; }
    public CustomerProfile Profile { get; set; } = new();
}

// What a customer sees about their own order: the public tracking view,
// plus what is needed to link to it. No payment or refund ids.
public class AccountOrderResponse : TrackingResponse
{
    public int Id { get; set; }
    public Guid TrackingCode { get; set; }
}

public class AccountOrdersPage
{
    public List<AccountOrderResponse> Items { get; set; } = new();
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
}
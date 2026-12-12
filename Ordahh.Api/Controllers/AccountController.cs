using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Ordahh.Api.Data;
using Ordahh.Api.Dtos;
using Ordahh.Api.Models;
using Ordahh.Api.Services;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace Ordahh.Api.Controllers;

[ApiController]
[Route("api/account")]
public class AccountController : ControllerBase
{
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(7);
    private static readonly TimeSpan VerifyLifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan ResetLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan EmailCooldown = TimeSpan.FromMinutes(1);

    private const string WrongLogin = "Invalid email or password.";
    private const string EmailTaken = "An account with this email already exists. Try signing in.";
    private const string BadLink = "This link is invalid or has expired. Please request a new one.";

    private static readonly PasswordHasher<Customer> Hasher = new();

    // Verified against when the email is unknown, so a login takes the same time either way.
    private static readonly Customer TimingDummy = new();
    private static readonly string TimingDummyHash =
        Hasher.HashPassword(TimingDummy, Guid.NewGuid().ToString("N"));

    private static readonly OrderStatus[] ActiveStatuses =
    {
        OrderStatus.PendingPayment, OrderStatus.Received, OrderStatus.Preparing
    };

    private readonly AppDBContext _db;
    private readonly IConfiguration _config;
    private readonly IEmailSender _email;
    private readonly AccountTokenService _tokens;
    private readonly ILogger<AccountController> _logger;

    public AccountController(
        AppDBContext db,
        IConfiguration config,
        IEmailSender email,
        AccountTokenService tokens,
        ILogger<AccountController> logger)
    {
        _db = db;
        _config = config;
        _email = email;
        _tokens = tokens;
        _logger = logger;
    }

    // ---- helpers ----

    private static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    private static CustomerProfile ToProfile(Customer c) => new()
    {
        Email = c.Email,
        DisplayName = c.DisplayName,
        EmailVerified = c.EmailVerifiedAt != null,
        CreatedAt = DateTime.SpecifyKind(c.CreatedAt, DateTimeKind.Utc),
    };

    private CustomerAuthResponse BuildAuth(Customer customer)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, customer.Id.ToString()),
            new Claim(ClaimTypes.Name, customer.Email),
            new Claim(ClaimTypes.Role, CustomerClaims.Role),
            new Claim(CustomerClaims.TokenVersion, customer.TokenVersion.ToString()),
        };

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_config["Jwt:Key"]!));
        var expires = DateTime.UtcNow.Add(SessionLifetime);

        var token = new JwtSecurityToken(
            issuer: _config["Jwt:Issuer"],
            audience: _config["Jwt:Audience"],
            claims: claims,
            expires: expires,
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        return new CustomerAuthResponse
        {
            Token = new JwtSecurityTokenHandler().WriteToken(token),
            ExpiryTime = expires,
            Profile = ToProfile(customer),
        };
    }

    private async Task<Customer?> CurrentAsync()
    {
        var id = User.GetCustomerId();
        return id == null
            ? null
            : await _db.Customers.FirstOrDefaultAsync(c => c.Id == id.Value);
    }

    private string Link(string path, string token)
    {
        var baseUrl = (_config["Frontend:BaseUrl"] ?? "http://localhost:5173").TrimEnd('/');
        return $"{baseUrl}/{path}?token={Uri.EscapeDataString(token)}";
    }

    // The account change is already saved, so a mail problem must not turn it into a 500.
    private async Task<bool> TrySendAsync(EmailMessage message)
    {
        try
        {
            await _email.SendAsync(message);
            return true;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Could not send an account email ({Subject})", message.Subject);
            return false;
        }
    }

    private async Task<bool> SendVerificationAsync(Customer customer)
    {
        var raw = await _tokens.IssueAsync(customer.Id, AccountTokenPurposes.VerifyEmail, VerifyLifetime);
        return await TrySendAsync(AccountEmails.VerifyEmail(
            customer.Email, customer.DisplayName, Link("account/verify-email", raw)));
    }

    // ---- registration and sign-in ----

    [EnableRateLimiting("account")]
    [HttpPost("register")]
    public async Task<IActionResult> Register(RegisterRequest request)
    {
        var email = NormalizeEmail(request.Email);
        var name = request.DisplayName.Trim();

        if (name.Length == 0 || name.Any(char.IsControl))
            return BadRequest("Enter your name.");

        var passwordProblem = PasswordPolicy.Check(request.Password, email);
        if (passwordProblem != null)
            return BadRequest(passwordProblem);

        if (await _db.Customers.AnyAsync(c => c.Email == email))
            return Conflict(EmailTaken);

        var customer = new Customer { Email = email, DisplayName = name };
        customer.PasswordHash = Hasher.HashPassword(customer, request.Password);

        _db.Customers.Add(customer);
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // two sign-ups with the same email at the same moment
            return Conflict(EmailTaken);
        }

        // best effort: the account works without it, and "resend" is on the account page
        await SendVerificationAsync(customer);

        return Ok(BuildAuth(customer));
    }

    [EnableRateLimiting("login")]
    [HttpPost("login")]
    public async Task<IActionResult> Login(CustomerLoginRequest request)
    {
        var email = NormalizeEmail(request.Email);
        var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Email == email);

        if (customer == null)
        {
            Hasher.VerifyHashedPassword(TimingDummy, TimingDummyHash, request.Password);
            return Unauthorized(WrongLogin);
        }

        var result = Hasher.VerifyHashedPassword(customer, customer.PasswordHash, request.Password);
        if (result == PasswordVerificationResult.Failed)
            return Unauthorized(WrongLogin);

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            customer.PasswordHash = Hasher.HashPassword(customer, request.Password);
            await _db.SaveChangesAsync();
        }

        return Ok(BuildAuth(customer));
    }

    // ---- profile ----

    [Authorize(Policy = CustomerClaims.Policy)]
    [HttpGet("me")]
    public async Task<IActionResult> Me()
    {
        var customer = await CurrentAsync();
        if (customer == null) return Unauthorized();

        return Ok(ToProfile(customer));
    }

    [Authorize(Policy = CustomerClaims.Policy)]
    [HttpPut("me")]
    public async Task<IActionResult> UpdateProfile(UpdateProfileRequest request)
    {
        var name = request.DisplayName.Trim();
        if (name.Length == 0 || name.Any(char.IsControl))
            return BadRequest("Enter your name.");

        var customer = await CurrentAsync();
        if (customer == null) return Unauthorized();

        customer.DisplayName = name;
        await _db.SaveChangesAsync();

        return Ok(ToProfile(customer));
    }

    // ---- email verification ----

    [EnableRateLimiting("account")]
    [HttpPost("verify-email")]
    public async Task<IActionResult> VerifyEmail(TokenRequest request)
    {
        var token = await _tokens.PeekAsync(request.Token, AccountTokenPurposes.VerifyEmail);
        if (token == null || !await _tokens.ClaimAsync(token))
            return BadRequest(BadLink);

        var now = DateTime.UtcNow;
        await _db.Customers
            .Where(c => c.Id == token.CustomerId && c.EmailVerifiedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.EmailVerifiedAt, now));

        return Ok(new { message = "Your email address is confirmed." });
    }

    [Authorize(Policy = CustomerClaims.Policy)]
    [EnableRateLimiting("account")]
    [HttpPost("resend-verification")]
    public async Task<IActionResult> ResendVerification()
    {
        var customer = await CurrentAsync();
        if (customer == null) return Unauthorized();

        if (customer.EmailVerifiedAt != null)
            return Ok(new { message = "Your email address is already confirmed." });

        if (await _tokens.IssuedRecentlyAsync(customer.Id, AccountTokenPurposes.VerifyEmail, EmailCooldown))
            return StatusCode(StatusCodes.Status429TooManyRequests,
                "Please wait a minute before asking for another email.");

        if (!await SendVerificationAsync(customer))
            return StatusCode(StatusCodes.Status502BadGateway,
                "We could not send the email. Please try again later.");

        return Ok(new { message = "We sent you a new confirmation email." });
    }

    // ---- forgotten password ----

    [EnableRateLimiting("account")]
    [HttpPost("forgot-password")]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request)
    {
        var email = NormalizeEmail(request.Email);
        var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Email == email);

        if (customer != null &&
            !await _tokens.IssuedRecentlyAsync(customer.Id, AccountTokenPurposes.ResetPassword, EmailCooldown))
        {
            var raw = await _tokens.IssueAsync(customer.Id, AccountTokenPurposes.ResetPassword, ResetLifetime);
            await TrySendAsync(AccountEmails.ResetPassword(
                customer.Email, customer.DisplayName, Link("account/reset-password", raw)));
        }

        // the same answer whether or not the address has an account
        return Ok(new { message = "If an account exists for that email, we have sent a link to reset the password." });
    }

    [EnableRateLimiting("account")]
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request)
    {
        var token = await _tokens.PeekAsync(request.Token, AccountTokenPurposes.ResetPassword);
        if (token == null) return BadRequest(BadLink);

        var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Id == token.CustomerId);
        if (customer == null) return BadRequest(BadLink);

        // checked before the link is used up, so a weak password does not burn it
        var problem = PasswordPolicy.Check(request.NewPassword, customer.Email);
        if (problem != null) return BadRequest(problem);

        if (!await _tokens.ClaimAsync(token))
            return BadRequest(BadLink);

        customer.PasswordHash = Hasher.HashPassword(customer, request.NewPassword);
        customer.TokenVersion++;                                  // signs every device out
        customer.EmailVerifiedAt ??= DateTime.UtcNow;             // they just proved they own the inbox
        await _db.SaveChangesAsync();

        await TrySendAsync(AccountEmails.PasswordChanged(customer.Email, customer.DisplayName));

        return Ok(new { message = "Your password has been changed. You can sign in now." });
    }

    // ---- password, email and account removal (all need the current password) ----

    [Authorize(Policy = CustomerClaims.Policy)]
    [EnableRateLimiting("account")]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request)
    {
        var customer = await CurrentAsync();
        if (customer == null) return Unauthorized();

        // 400, not 401: a 401 makes the website think the session expired and sign out
        if (!PasswordMatches(customer, request.CurrentPassword))
            return BadRequest("Your current password is wrong.");

        var problem = PasswordPolicy.Check(request.NewPassword, customer.Email);
        if (problem != null) return BadRequest(problem);

        if (request.NewPassword == request.CurrentPassword)
            return BadRequest("Choose a password you have not used just now.");

        customer.PasswordHash = Hasher.HashPassword(customer, request.NewPassword);
        customer.TokenVersion++;
        await _db.SaveChangesAsync();

        await TrySendAsync(AccountEmails.PasswordChanged(customer.Email, customer.DisplayName));

        // every old token is now invalid, so hand back one that works for this device
        return Ok(BuildAuth(customer));
    }

    [Authorize(Policy = CustomerClaims.Policy)]
    [EnableRateLimiting("account")]
    [HttpPost("change-email")]
    public async Task<IActionResult> ChangeEmail(ChangeEmailRequest request)
    {
        var customer = await CurrentAsync();
        if (customer == null) return Unauthorized();

        if (!PasswordMatches(customer, request.CurrentPassword))
            return BadRequest("Your current password is wrong.");

        var newEmail = NormalizeEmail(request.NewEmail);

        if (newEmail == customer.Email)
            return BadRequest("That is already your email address.");

        if (await _db.Customers.AnyAsync(c => c.Email == newEmail))
            return Conflict("That email address is already in use.");

        if (await _tokens.IssuedRecentlyAsync(customer.Id, AccountTokenPurposes.ChangeEmail, EmailCooldown))
            return StatusCode(StatusCodes.Status429TooManyRequests,
                "Please wait a minute before asking for another email.");

        var raw = await _tokens.IssueAsync(
            customer.Id, AccountTokenPurposes.ChangeEmail, VerifyLifetime, newEmail);

        // the link goes to the NEW address, so only its owner can finish the change
        if (!await TrySendAsync(AccountEmails.ConfirmNewEmail(
                newEmail, customer.DisplayName, Link("account/confirm-email", raw))))
            return StatusCode(StatusCodes.Status502BadGateway,
                "We could not send the email. Please try again later.");

        return Ok(new { message = $"We sent a confirmation link to {newEmail}. Your email changes once you open it." });
    }

    [EnableRateLimiting("account")]
    [HttpPost("confirm-email-change")]
    public async Task<IActionResult> ConfirmEmailChange(TokenRequest request)
    {
        var token = await _tokens.PeekAsync(request.Token, AccountTokenPurposes.ChangeEmail);
        if (token == null || token.NewEmail == null || !await _tokens.ClaimAsync(token))
            return BadRequest(BadLink);

        var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Id == token.CustomerId);
        if (customer == null) return BadRequest(BadLink);

        if (await _db.Customers.AnyAsync(c => c.Email == token.NewEmail && c.Id != customer.Id))
            return Conflict("That email address is already in use.");

        var oldEmail = customer.Email;
        customer.Email = token.NewEmail;
        customer.EmailVerifiedAt = DateTime.UtcNow;

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            return Conflict("That email address is already in use.");
        }

        // tell the old address, in case the change was not the owner's doing
        await TrySendAsync(AccountEmails.EmailChanged(oldEmail, customer.DisplayName, customer.Email));

        return Ok(new { message = "Your email address has been changed." });
    }

    [Authorize(Policy = CustomerClaims.Policy)]
    [EnableRateLimiting("account")]
    [HttpPost("delete-account")]
    public async Task<IActionResult> DeleteAccount(DeleteAccountRequest request)
    {
        var customer = await CurrentAsync();
        if (customer == null) return Unauthorized();

        if (!PasswordMatches(customer, request.Password))
            return BadRequest("Your password is wrong.");

        var id = customer.Id;

        await using var tx = await _db.Database.BeginTransactionAsync();

        // orders are kept for the restaurant's records; they just stop belonging to anyone
        await _db.Orders
            .Where(o => o.CustomerId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.CustomerId, (int?)null));
        await _db.AccountTokens.Where(t => t.CustomerId == id).ExecuteDeleteAsync();
        await _db.Customers.Where(c => c.Id == id).ExecuteDeleteAsync();

        await tx.CommitAsync();

        return Ok(new { message = "Your account has been deleted." });
    }

    private static bool PasswordMatches(Customer customer, string password) =>
        Hasher.VerifyHashedPassword(customer, customer.PasswordHash, password)
            != PasswordVerificationResult.Failed;

    // ---- orders ----

    // scope: active (being made or awaiting payment), past (completed or cancelled), all
    [Authorize(Policy = CustomerClaims.Policy)]
    [HttpGet("orders")]
    public async Task<IActionResult> Orders(
        [FromQuery] string scope = "all", [FromQuery] int page = 1, [FromQuery] int pageSize = 10)
    {
        var customerId = User.GetCustomerId();
        if (customerId == null) return Unauthorized();

        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, 50);

        var query = _db.Orders.AsNoTracking().Where(o => o.CustomerId == customerId);

        if (scope == "active")
            query = query.Where(o => ActiveStatuses.Contains(o.Status));
        else if (scope == "past")
            query = query.Where(o => !ActiveStatuses.Contains(o.Status));
        else if (scope != "all")
            return BadRequest("scope must be active, past or all.");

        var total = await query.CountAsync();

        var rows = await query
            .Include(o => o.Items).ThenInclude(oi => oi.MenuItem)
            .OrderByDescending(o => o.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return Ok(new AccountOrdersPage
        {
            Items = rows.Select(ToAccountOrder).ToList(),
            Total = total,
            Page = page,
            PageSize = pageSize,
        });
    }

    private static AccountOrderResponse ToAccountOrder(Order o)
    {
        var t = OrderMapping.ToTracking(o);

        return new AccountOrderResponse
        {
            Id = o.Id,
            TrackingCode = o.TrackingCode,
            Status = t.Status,
            CreatedAt = t.CreatedAt,
            Total = t.Total,
            OrderType = t.OrderType,
            TableLabel = t.TableLabel,
            PaymentUrl = t.PaymentUrl,
            PaymentExpiresAt = t.PaymentExpiresAt,
            RefundState = t.RefundState,
            RefundedAt = t.RefundedAt,
            Items = t.Items,
        };
    }
}
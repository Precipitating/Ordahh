using System.Security.Claims;

namespace Ordahh.Api.Services;

public static class CustomerClaims
{
    public const string Role = "Customer";
    public const string TokenVersion = "tv";
    public const string Policy = "CustomerAccount";

    // The customer's id, or null for guests, staff, and any token that AccountController
    // did not issue. (A staff-table user with role "Customer" has no "tv" claim.)
    public static int? GetCustomerId(this ClaimsPrincipal user)
    {
        if (!user.IsInRole(Role) || user.FindFirst(TokenVersion) == null)
            return null;

        return int.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id)
            ? id
            : null;
    }
}
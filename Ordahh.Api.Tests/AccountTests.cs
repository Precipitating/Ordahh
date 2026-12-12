using Ordahh.Api.Models;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

public class AccountTests : IClassFixture<TestFactory>
{
    private const string Password = "CorrectHorse42";
    private readonly TestFactory _factory;

    public AccountTests(TestFactory factory) => _factory = factory;

    private async Task<(HttpClient Client, string Email, string Token)> SignUpAsync()
    {
        var email = $"{Guid.NewGuid():N}@example.com";
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/account/register",
            new { email, password = Password, displayName = "Test Customer" });
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var token = json.GetProperty("token").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (client, email, token);
    }

    private HttpClient ClientWith(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Register_SendsAConfirmationEmail()
    {
        var (_, email, _) = await SignUpAsync();

        Assert.Contains(_factory.Emails.Sent, m => m.To == email && m.Subject.Contains("Confirm"));
    }

    [Fact]
    public async Task Register_SameEmailInAnyCase_Returns409()
    {
        var (_, email, _) = await SignUpAsync();

        var response = await _factory.CreateClient().PostAsJsonAsync("/api/account/register",
            new { email = email.ToUpperInvariant(), password = Password, displayName = "Again" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Register_WeakPassword_Returns400()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/account/register",
            new { email = $"{Guid.NewGuid():N}@example.com", password = "short1", displayName = "Weak" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Login_WrongPasswordAndUnknownEmail_GiveTheSame401()
    {
        var (_, email, _) = await SignUpAsync();
        var client = _factory.CreateClient();

        var wrong = await client.PostAsJsonAsync("/api/account/login", new { email, password = "WrongPass99" });
        var unknown = await client.PostAsJsonAsync("/api/account/login",
            new { email = "nobody@example.com", password = "WrongPass99" });

        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(await wrong.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Me_NeedsATokenAndReturnsTheProfile()
    {
        var (client, email, _) = await SignUpAsync();

        var anonymous = await _factory.CreateClient().GetAsync("/api/account/me");
        var response = await client.GetAsync("/api/account/me");
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(email, json.GetProperty("email").GetString());
        Assert.False(json.GetProperty("emailVerified").GetBoolean());
    }

    [Fact]
    public async Task VerifyEmail_WorksOnce()
    {
        var (client, email, _) = await SignUpAsync();
        var token = _factory.Emails.TokenFor(email);

        var first = await _factory.CreateClient().PostAsJsonAsync("/api/account/verify-email", new { token });
        var second = await _factory.CreateClient().PostAsJsonAsync("/api/account/verify-email", new { token });
        var me = await (await client.GetAsync("/api/account/me")).Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.True(me.GetProperty("emailVerified").GetBoolean());
    }

    [Fact]
    public async Task ForgotPassword_UnknownEmail_Returns200AndSendsNothing()
    {
        var email = $"{Guid.NewGuid():N}@example.com";

        var response = await _factory.CreateClient().PostAsJsonAsync("/api/account/forgot-password", new { email });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(_factory.Emails.Sent, m => m.To == email);
    }

    [Fact]
    public async Task ResetPassword_SetsTheNewPassword_AndEndsOldSessions()
    {
        var (client, email, _) = await SignUpAsync();
        var anonymous = _factory.CreateClient();

        await anonymous.PostAsJsonAsync("/api/account/forgot-password", new { email });
        var token = _factory.Emails.TokenFor(email);

        var reset = await anonymous.PostAsJsonAsync("/api/account/reset-password",
            new { token, newPassword = "BrandNewPass77" });
        var oldPassword = await anonymous.PostAsJsonAsync("/api/account/login", new { email, password = Password });
        var newPassword = await anonymous.PostAsJsonAsync("/api/account/login", new { email, password = "BrandNewPass77" });
        var oldSession = await client.GetAsync("/api/account/me");

        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, oldPassword.StatusCode);
        Assert.Equal(HttpStatusCode.OK, newPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, oldSession.StatusCode);
    }

    [Fact]
    public async Task ChangePassword_WrongCurrent_Returns400_RightOneSwapsTheSession()
    {
        var (client, _, oldToken) = await SignUpAsync();

        var wrong = await client.PostAsJsonAsync("/api/account/change-password",
            new { currentPassword = "NotMyPassword1", newPassword = "BrandNewPass77" });
        var right = await client.PostAsJsonAsync("/api/account/change-password",
            new { currentPassword = Password, newPassword = "BrandNewPass77" });
        var json = await right.Content.ReadFromJsonAsync<JsonElement>();
        var newToken = json.GetProperty("token").GetString()!;

        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ClientWith(oldToken).GetAsync("/api/account/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ClientWith(newToken).GetAsync("/api/account/me")).StatusCode);
    }

    [Fact]
    public async Task ChangeEmail_MovesTheLoginOnceTheNewAddressConfirms()
    {
        var (client, oldEmail, _) = await SignUpAsync();
        var newEmail = $"{Guid.NewGuid():N}@example.com";

        var request = await client.PostAsJsonAsync("/api/account/change-email",
            new { newEmail, currentPassword = Password });
        var token = _factory.Emails.TokenFor(newEmail);
        var confirm = await _factory.CreateClient().PostAsJsonAsync("/api/account/confirm-email-change", new { token });

        var anonymous = _factory.CreateClient();
        var withNew = await anonymous.PostAsJsonAsync("/api/account/login", new { email = newEmail, password = Password });
        var withOld = await anonymous.PostAsJsonAsync("/api/account/login", new { email = oldEmail, password = Password });

        Assert.Equal(HttpStatusCode.OK, request.StatusCode);
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        Assert.Equal(HttpStatusCode.OK, withNew.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, withOld.StatusCode);
    }

    [Fact]
    public async Task StaffAndCustomerTokensDoNotCrossOver()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var (customer, _, _) = await SignUpAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync("/api/account/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/orders")).StatusCode);
    }

    [Fact]
    public async Task Orders_AreLinkedToTheSignedInCustomerOnly()
    {
        var (mine, _, _) = await SignUpAsync();
        var (someoneElse, _, _) = await SignUpAsync();

        (await TestHelpers.PostOrderAsync(mine, (1, 1))).EnsureSuccessStatusCode();
        (await TestHelpers.PostOrderAsync(_factory.CreateClient(), (1, 1))).EnsureSuccessStatusCode();   // a guest

        var mineJson = await (await mine.GetAsync("/api/account/orders?scope=active")).Content.ReadFromJsonAsync<JsonElement>();
        var theirsJson = await (await someoneElse.GetAsync("/api/account/orders?scope=all")).Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(1, mineJson.GetProperty("total").GetInt32());
        Assert.Equal(0, theirsJson.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Orders_ScopeSplitsActiveFromPast()
    {
        var (client, _, _) = await SignUpAsync();
        var orderId = await TestHelpers.CreateOrderAsync(client);
        await TestHelpers.SetOrderTimesAsync(_factory, orderId, DateTime.UtcNow.AddHours(-1),
            OrderStatus.Completed, DateTime.UtcNow);

        var active = await (await client.GetAsync("/api/account/orders?scope=active")).Content.ReadFromJsonAsync<JsonElement>();
        var past = await (await client.GetAsync("/api/account/orders?scope=past")).Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(0, active.GetProperty("total").GetInt32());
        Assert.Equal(1, past.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task DeleteAccount_NeedsThePassword_AndKeepsTheOrders()
    {
        var (client, email, _) = await SignUpAsync();
        await TestHelpers.CreateOrderAsync(client);
        var before = await TestHelpers.CountOrdersAsync(_factory);

        var wrong = await client.PostAsJsonAsync("/api/account/delete-account", new { password = "NotMyPassword1" });
        var right = await client.PostAsJsonAsync("/api/account/delete-account", new { password = Password });
        var login = await _factory.CreateClient().PostAsJsonAsync("/api/account/login", new { email, password = Password });

        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.Equal(before, await TestHelpers.CountOrdersAsync(_factory));
    }
}
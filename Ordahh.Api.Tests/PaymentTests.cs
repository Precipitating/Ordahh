using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ordahh.Api.Data;
using Ordahh.Api.Models;

public class PaymentTests : IClassFixture<TestFactory>
{
    private const string WebhookSecret = "whsec_test_secret_for_tests";
    private readonly TestFactory _factory;

    public PaymentTests(TestFactory factory)
    {
        _factory = factory;
    }

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    // ---- helpers ----

    private async Task<T> WithDb<T>(Func<AppDBContext, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDBContext>());
    }

    private Task<Order> GetOrder(string sessionId) =>
        WithDb(db => db.Orders.AsNoTracking().SingleAsync(o => o.PaymentRef == sessionId));

    private static Task<HttpResponseMessage> PostOrder(HttpClient client, bool payOnline, params (int id, int qty)[] lines)
    {
        var body = new
        {
            items = lines.Select(l => new { menuItemId = l.id, quantity = l.qty }).ToArray(),
            orderType = "DineIn",
            tableLabel = "T1",
            payOnline
        };
        return client.PostAsJsonAsync("/api/orders", body);
    }

    private async Task<(string code, string sessionId)> PlaceOnline(int menuItemId, int qty)
    {
        var response = await PostOrder(_factory.CreateClient(), true, (menuItemId, qty));
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var code = json.GetProperty("trackingCode").GetGuid();
        var sessionId = await WithDb(db => db.Orders.Where(o => o.TrackingCode == code).Select(o => o.PaymentRef).SingleAsync());
        return (code.ToString(), sessionId!);
    }

    private async Task<bool> StaffSeesOrder(string code)
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var orders = await staff.GetFromJsonAsync<JsonElement>("/api/orders?closedLimit=200");
        return orders.EnumerateArray().Any(o => o.GetProperty("trackingCode").GetGuid().ToString() == code);
    }

    private async Task<string> TrackedStatus(string code)
    {
        var track = await _factory.CreateClient().GetFromJsonAsync<JsonElement>($"/api/orders/track/{code}");
        return track.GetProperty("status").GetString()!;
    }

    private static string Sign(string payload)
    {
        var t = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(WebhookSecret));
        var sig = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{t}.{payload}"))).ToLowerInvariant();
        return $"t={t},v1={sig}";
    }

    private Task<HttpResponseMessage> SendWebhook(
        string type, string sessionId, string paymentStatus = "paid", string? signature = "valid", HttpClient? client = null)
    {
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var payload =
            $"{{\"id\":\"evt_{Guid.NewGuid():N}\",\"object\":\"event\",\"api_version\":\"2020-08-27\"," +
            $"\"created\":{created},\"livemode\":false,\"type\":\"{type}\"," +
            $"\"data\":{{\"object\":{{\"id\":\"{sessionId}\",\"object\":\"checkout.session\",\"payment_status\":\"{paymentStatus}\"}}}}}}";

        var request = new HttpRequestMessage(HttpMethod.Post, "/api/payments/webhook")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        if (signature == "valid") request.Headers.Add("Stripe-Signature", Sign(payload));
        else if (signature != null) request.Headers.Add("Stripe-Signature", signature);

        return (client ?? _factory.CreateClient()).SendAsync(request);
    }

    // ---- creating an online order ----

    [Fact]
    public async Task PayOnline_CreatesAPendingOrder_WithAPaymentUrl_AndReservesStock()
    {
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Pay"), 4.00m, stock: 5);

        var response = await PostOrder(_factory.CreateClient(), true, (id, 2));
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("PendingPayment", json.GetProperty("status").GetString());
        Assert.StartsWith("https://checkout.test/", json.GetProperty("paymentUrl").GetString());
        Assert.Equal(3, await TestHelpers.GetStockAsync(_factory, id));
    }

    [Fact]
    public async Task APendingOrder_IsHiddenFromStaff_AndPendingToTheCustomer()
    {
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Hidden"), 4.00m);
        var (code, _) = await PlaceOnline(id, 1);

        Assert.False(await StaffSeesOrder(code));
        Assert.Equal("PendingPayment", await TrackedStatus(code));
    }

    [Fact]
    public async Task PayAtPickup_IsStillImmediatelyRealAndNeverTouchesTheGateway()
    {
        var created = _factory.Gateway.Created.Count;
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Pickup"), 4.00m);

        var response = await PostOrder(_factory.CreateClient(), false, (id, 1));
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("Received", json.GetProperty("status").GetString());
        Assert.True(await StaffSeesOrder(json.GetProperty("trackingCode").GetGuid().ToString()));
        Assert.Equal(created, _factory.Gateway.Created.Count);
    }

    [Fact]
    public async Task PayOnline_WhenTheGatewayFails_Returns502_AndSavesNothing()
    {
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Down"), 4.00m, stock: 5);
        var before = await TestHelpers.CountOrdersAsync(_factory);

        _factory.Gateway.Fail = true;
        try
        {
            var response = await PostOrder(_factory.CreateClient(), true, (id, 1));
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        }
        finally
        {
            _factory.Gateway.Fail = false;
        }

        Assert.Equal(before, await TestHelpers.CountOrdersAsync(_factory));
        Assert.Equal(5, await TestHelpers.GetStockAsync(_factory, id));
    }

    [Fact]
    public async Task Staff_CannotMoveAnUnpaidOrder()
    {
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Stuck"), 4.00m);
        await PlaceOnline(id, 1);
        var orderId = await WithDb(db => db.Orders.OrderByDescending(o => o.Id).Select(o => o.Id).FirstAsync());
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var response = await TestHelpers.PatchStatusAsync(staff, orderId, "Preparing");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    // ---- the webhook: signatures ----

    [Fact]
    public async Task Webhook_WithABadSignature_Returns400_AndChangesNothing()
    {
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Forged"), 4.00m);
        var (_, sessionId) = await PlaceOnline(id, 1);

        var response = await SendWebhook("checkout.session.completed", sessionId, signature: "t=1,v1=deadbeef");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(OrderStatus.PendingPayment, (await GetOrder(sessionId)).Status);
    }

    [Fact]
    public async Task Webhook_WithNoSignature_Returns400()
    {
        var response = await SendWebhook("checkout.session.completed", "cs_test_x", signature: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- the webhook: payment ----

    [Fact]
    public async Task Webhook_PaymentCompleted_MakesTheOrderRealAndVisibleToStaff()
    {
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Paid"), 4.00m);
        var (code, sessionId) = await PlaceOnline(id, 1);

        var response = await SendWebhook("checkout.session.completed", sessionId);
        var order = await GetOrder(sessionId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(OrderStatus.Received, order.Status);
        Assert.NotNull(order.PaidAt);
        Assert.True(await StaffSeesOrder(code));
        Assert.Equal("Received", await TrackedStatus(code));
    }

    [Fact]
    public async Task Webhook_Replayed_DoesNothingTheSecondTime()
    {
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Replay"), 4.00m);
        var (_, sessionId) = await PlaceOnline(id, 1);

        await SendWebhook("checkout.session.completed", sessionId);
        var firstPaidAt = (await GetOrder(sessionId)).PaidAt;
        var second = await SendWebhook("checkout.session.completed", sessionId);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(OrderStatus.Received, (await GetOrder(sessionId)).Status);
        Assert.Equal(firstPaidAt, (await GetOrder(sessionId)).PaidAt);
    }

    [Fact]
    public async Task Webhook_DuplicatesArrivingTogether_ConfirmExactlyOnce()
    {
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Burst"), 4.00m);
        var (_, sessionId) = await PlaceOnline(id, 1);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => SendWebhook("checkout.session.completed", sessionId)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(OrderStatus.Received, (await GetOrder(sessionId)).Status);
    }

    [Fact]
    public async Task Webhook_CompletedButUnpaid_ChangesNothing()
    {
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Unpaid"), 4.00m);
        var (_, sessionId) = await PlaceOnline(id, 1);

        await SendWebhook("checkout.session.completed", sessionId, paymentStatus: "unpaid");

        Assert.Equal(OrderStatus.PendingPayment, (await GetOrder(sessionId)).Status);
    }

    [Fact]
    public async Task Webhook_ForAnUnknownSession_Returns200_AndChangesNothing()
    {
        var response = await SendWebhook("checkout.session.completed", "cs_test_nobody");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---- the webhook: expiry ----

    [Fact]
    public async Task Webhook_Expired_CancelsTheOrder_AndReturnsTheStock()
    {
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Lapse"), 4.00m, stock: 5);
        var (code, sessionId) = await PlaceOnline(id, 2);
        Assert.Equal(3, await TestHelpers.GetStockAsync(_factory, id));

        var response = await SendWebhook("checkout.session.expired", sessionId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(OrderStatus.Cancelled, (await GetOrder(sessionId)).Status);
        Assert.Equal(5, await TestHelpers.GetStockAsync(_factory, id));
        Assert.Equal("Cancelled", await TrackedStatus(code));
    }

    [Fact]
    public async Task Webhook_ExpiredTwice_ReturnsTheStockOnlyOnce()
    {
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Twice"), 4.00m, stock: 5);
        var (_, sessionId) = await PlaceOnline(id, 2);

        await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => SendWebhook("checkout.session.expired", sessionId)));

        Assert.Equal(5, await TestHelpers.GetStockAsync(_factory, id));
    }

    [Fact]
    public async Task Webhook_PaymentAfterCancellation_DoesNotResurrectTheOrder()
    {
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Late"), 4.00m, stock: 5);
        var (code, sessionId) = await PlaceOnline(id, 1);
        await SendWebhook("checkout.session.expired", sessionId);

        var late = await SendWebhook("checkout.session.completed", sessionId);

        Assert.Equal(HttpStatusCode.OK, late.StatusCode);
        Assert.Equal(OrderStatus.Cancelled, (await GetOrder(sessionId)).Status);
        Assert.True(await StaffSeesOrder(code));
        Assert.Equal(5, await TestHelpers.GetStockAsync(_factory, id));
    }
}
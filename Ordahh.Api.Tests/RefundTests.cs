using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ordahh.Api.Data;
using Ordahh.Api.Models;
using Ordahh.Api.Services;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

static class RefundTestHelpers
{
    public static async Task<(int Id, Guid Code)> PlaceOnlineOrderAsync(TestFactory factory)
    {
        var itemId = await TestHelpers.AddMenuItemAsync(factory, $"Refund-{Guid.NewGuid():N}", 4.00m);
        var response = await factory.CreateClient().PostAsJsonAsync("/api/orders", new
        {
            items = new[] { new { menuItemId = itemId, quantity = 1 } },
            orderType = "DineIn",
            tableLabel = "T1"
        });
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (json.GetProperty("id").GetInt32(), json.GetProperty("trackingCode").GetGuid());
    }

    public static async Task<Order> GetOrderAsync(TestFactory factory, int id)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        return await db.Orders.AsNoTracking().SingleAsync(o => o.Id == id);
    }

    // simulates Stripe's "payment succeeded" webhook: PendingPayment -> Received
    public static async Task PayAsync(TestFactory factory, int id)
    {
        var order = await GetOrderAsync(factory, id);
        using var scope = factory.Services.CreateScope();
        var payments = scope.ServiceProvider.GetRequiredService<PaymentService>();
        Assert.True(await payments.ConfirmPaidAsync(order.PaymentRef!));
    }

    public static Task<HttpResponseMessage> CancelAsync(HttpClient staff, int id) =>
        staff.SendAsync(new HttpRequestMessage(HttpMethod.Patch, $"/api/orders/{id}/status")
        {
            Content = JsonContent.Create(new { status = "Cancelled", reason = "KitchenError" })
        });

    public static Task<HttpResponseMessage> RetryRefundAsync(HttpClient staff, int id) =>
        staff.PostAsync($"/api/orders/{id}/refund", null);
}

public class RefundTests : IClassFixture<OnlineOnlyFactory>, IDisposable
{
    private readonly OnlineOnlyFactory _factory;

    public RefundTests(OnlineOnlyFactory factory)
    {
        _factory = factory;
    }

    // xUnit builds a new instance per test, so this resets the shared fake after each one
    public void Dispose()
    {
        _factory.Gateway.ShouldFailRefund = false;
        _factory.Gateway.RefundException = null;
        _factory.Gateway.RefundStatusToReturn = "succeeded";
    }

    private List<(string SessionId, string IdempotencyKey)> CallsFor(Order order) =>
        _factory.Gateway.RefundCalls.Where(c => c.SessionId == order.PaymentRef).ToList();

    private async Task<(int Id, Guid Code, HttpClient Staff)> PaidOrderAsync()
    {
        var (id, code) = await RefundTestHelpers.PlaceOnlineOrderAsync(_factory);
        await RefundTestHelpers.PayAsync(_factory, id);
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        return (id, code, staff);
    }

    [Fact]
    public async Task CancellingAPaidOrder_RefundsExactlyOnce()
    {
        var (id, code, staff) = await PaidOrderAsync();

        var response = await RefundTestHelpers.CancelAsync(staff, id);
        var order = await RefundTestHelpers.GetOrderAsync(_factory, id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Equal("succeeded", order.RefundStatus);
        Assert.NotNull(order.RefundId);
        Assert.NotNull(order.RefundedAt);

        var calls = CallsFor(order);
        Assert.Single(calls);
        Assert.Equal($"refund-{code}-1", calls[0].IdempotencyKey);
    }

    [Fact]
    public async Task WhenTheGatewayThrows_TheOrderIsStillCancelled_AndCanBeRetried()
    {
        var (id, _, staff) = await PaidOrderAsync();
        _factory.Gateway.RefundException = new HttpRequestException("Simulated network failure");

        var response = await RefundTestHelpers.CancelAsync(staff, id);
        var order = await RefundTestHelpers.GetOrderAsync(_factory, id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Null(order.RefundId);
        Assert.Null(order.RefundStatus);
        Assert.Equal(0, order.RefundRetryCount);
        Assert.NotNull(order.PaidAt);   // paid + cancelled + no refund = the retry button condition
    }

    [Fact]
    public async Task RetryAfterAGatewayException_ReusesTheSameKey()
    {
        var (id, code, staff) = await PaidOrderAsync();
        _factory.Gateway.RefundException = new HttpRequestException("Simulated network failure");
        await RefundTestHelpers.CancelAsync(staff, id);

        _factory.Gateway.RefundException = null;
        var retry = await RefundTestHelpers.RetryRefundAsync(staff, id);
        var order = await RefundTestHelpers.GetOrderAsync(_factory, id);

        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal("succeeded", order.RefundStatus);

        var calls = CallsFor(order);
        Assert.Equal(2, calls.Count);
        Assert.All(calls, c => Assert.Equal($"refund-{code}-1", c.IdempotencyKey));
    }

    [Fact]
    public async Task RetryAfterAFailedRefund_UsesANewKey()
    {
        var (id, code, staff) = await PaidOrderAsync();
        _factory.Gateway.ShouldFailRefund = true;
        await RefundTestHelpers.CancelAsync(staff, id);

        var failed = await RefundTestHelpers.GetOrderAsync(_factory, id);
        Assert.Equal("failed", failed.RefundStatus);
        Assert.Equal(1, failed.RefundRetryCount);

        _factory.Gateway.ShouldFailRefund = false;
        var retry = await RefundTestHelpers.RetryRefundAsync(staff, id);
        var order = await RefundTestHelpers.GetOrderAsync(_factory, id);

        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal("succeeded", order.RefundStatus);
        Assert.Equal(2, order.RefundRetryCount);

        var keys = CallsFor(order).Select(c => c.IdempotencyKey).ToList();
        Assert.Equal(new[] { $"refund-{code}-1", $"refund-{code}-2" }, keys);
    }

    [Fact]
    public async Task ASucceededRefund_CannotBeRetried()
    {
        var (id, _, staff) = await PaidOrderAsync();
        await RefundTestHelpers.CancelAsync(staff, id);

        var retry = await RefundTestHelpers.RetryRefundAsync(staff, id);
        var order = await RefundTestHelpers.GetOrderAsync(_factory, id);

        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Single(CallsFor(order));
    }

    [Fact]
    public async Task TwoSimultaneousCancels_RefundOnlyOnce()
    {
        var (id, _, staff) = await PaidOrderAsync();

        var responses = await Task.WhenAll(
            RefundTestHelpers.CancelAsync(staff, id),
            RefundTestHelpers.CancelAsync(staff, id));
        var order = await RefundTestHelpers.GetOrderAsync(_factory, id);

        var codes = string.Join(", ", responses.Select(r => (int)r.StatusCode));
        Assert.True(responses.Count(r => r.StatusCode == HttpStatusCode.OK) == 1, codes);
        Assert.True(responses.Count(r => r.StatusCode == HttpStatusCode.Conflict) == 1, codes);
        Assert.Single(CallsFor(order));
    }

    [Fact]
    public async Task PaymentArrivingAfterTheSessionExpired_IsRefunded_AndRedeliveryDoesNotRefundAgain()
    {
        var (id, _) = await RefundTestHelpers.PlaceOnlineOrderAsync(_factory);
        var session = (await RefundTestHelpers.GetOrderAsync(_factory, id)).PaymentRef!;

        using var scope = _factory.Services.CreateScope();
        var payments = scope.ServiceProvider.GetRequiredService<PaymentService>();

        Assert.True(await payments.CancelUnpaidAsync(session));   // session expired, order cancelled
        Assert.True(await payments.ConfirmPaidAsync(session));    // ...then the payment lands anyway
        Assert.False(await payments.ConfirmPaidAsync(session));   // Stripe redelivers the webhook

        var order = await RefundTestHelpers.GetOrderAsync(_factory, id);
        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.NotNull(order.PaidAt);
        Assert.Equal("succeeded", order.RefundStatus);
        Assert.Single(CallsFor(order));
    }

    [Fact]
    public async Task APendingRefund_BecomesSucceeded_WhenTheWebhookSaysSo()
    {
        var (id, code, staff) = await PaidOrderAsync();
        _factory.Gateway.RefundStatusToReturn = "pending";
        await RefundTestHelpers.CancelAsync(staff, id);

        var pending = await RefundTestHelpers.GetOrderAsync(_factory, id);
        Assert.Equal("pending", pending.RefundStatus);
        Assert.Null(pending.RefundedAt);

        var tracking = await _factory.CreateClient()
            .GetFromJsonAsync<JsonElement>($"/api/orders/track/{code}");
        Assert.Equal("Refund processing", tracking.GetProperty("refundState").GetString());

        using var scope = _factory.Services.CreateScope();
        var payments = scope.ServiceProvider.GetRequiredService<PaymentService>();
        await payments.UpdateRefundStatusAsync(pending.RefundId!, "succeeded");

        var done = await RefundTestHelpers.GetOrderAsync(_factory, id);
        Assert.Equal("succeeded", done.RefundStatus);
        Assert.NotNull(done.RefundedAt);

        tracking = await _factory.CreateClient()
            .GetFromJsonAsync<JsonElement>($"/api/orders/track/{code}");
        Assert.Equal("Refunded", tracking.GetProperty("refundState").GetString());
    }

    [Fact]
    public async Task ALateWebhook_CannotDowngradeAFinishedRefund()
    {
        var (id, _, staff) = await PaidOrderAsync();
        await RefundTestHelpers.CancelAsync(staff, id);
        var order = await RefundTestHelpers.GetOrderAsync(_factory, id);

        using var scope = _factory.Services.CreateScope();
        var payments = scope.ServiceProvider.GetRequiredService<PaymentService>();
        await payments.UpdateRefundStatusAsync(order.RefundId!, "pending");

        var after = await RefundTestHelpers.GetOrderAsync(_factory, id);
        Assert.Equal("succeeded", after.RefundStatus);
        Assert.Equal(order.RefundedAt, after.RefundedAt);
    }

    [Fact]
    public async Task AWebhookForAnUnknownRefund_Throws_SoStripeRetriesLater()
    {
        using var scope = _factory.Services.CreateScope();
        var payments = scope.ServiceProvider.GetRequiredService<PaymentService>();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => payments.UpdateRefundStatusAsync("re_not_stored_yet", "succeeded"));
    }
}

public class UnpaidCancelTests : IClassFixture<TestFactory>
{
    private readonly TestFactory _factory;

    public UnpaidCancelTests(TestFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task CancellingAnUnpaidOrder_NeverCallsTheGateway()
    {
        var customer = _factory.CreateClient();
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var placed = await TestHelpers.PostOrderAsync(customer, (1, 1));
        var id = (await placed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var callsBefore = _factory.Gateway.RefundCalls.Count;

        var response = await RefundTestHelpers.CancelAsync(staff, id);
        var order = await RefundTestHelpers.GetOrderAsync(_factory, id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Null(order.RefundId);
        Assert.Equal(callsBefore, _factory.Gateway.RefundCalls.Count);
    }
}
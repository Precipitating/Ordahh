using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ordahh.Api.Data;
using Ordahh.Api.Models;
using Ordahh.Api.Services;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

public class ReconcileTests : IClassFixture<OnlineOnlyFactory>
{
    private readonly OnlineOnlyFactory _factory;

    public ReconcileTests(OnlineOnlyFactory factory)
    {
        _factory = factory;
    }

    private async Task<(int Id, string Session)> PlaceOnlineOrderAsync(int menuItemId = 1, int quantity = 1)
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/orders", new
        {
            items = new[] { new { menuItemId, quantity } },
            orderType = "DineIn",
            tableLabel = "T1"
        });
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = json.GetProperty("id").GetInt32();

        var order = await GetOrderAsync(id);
        return (id, order.PaymentRef!);
    }

    private async Task<Order> GetOrderAsync(int id)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        return await db.Orders.AsNoTracking().FirstAsync(o => o.Id == id);
    }

    private async Task SetWindowAsync(int id, DateTime expiresAtUtc)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var order = await db.Orders.FirstAsync(o => o.Id == id);
        order.PaymentExpiresAt = expiresAtUtc;
        await db.SaveChangesAsync();
    }

    private async Task<ReconcileOutcome> ReconcileAsync(string session)
    {
        using var scope = _factory.Services.CreateScope();
        var payments = scope.ServiceProvider.GetRequiredService<PaymentService>();
        return await payments.ReconcileAsync(session);
    }

    [Fact]
    public async Task APaidSession_ConfirmsTheOrder()
    {
        var (id, session) = await PlaceOnlineOrderAsync();
        _factory.Gateway.Sessions[session] = new


            ("complete", "paid");

        var outcome = await ReconcileAsync(session);
        var order = await GetOrderAsync(id);

        Assert.Equal(ReconcileOutcome.Paid, outcome);
        Assert.Equal(OrderStatus.Received, order.Status);
        Assert.NotNull(order.PaidAt);
    }

    [Fact]
    public async Task AnExpiredSession_CancelsTheOrder_AndReturnsItsStock()
    {
        var itemId = await TestHelpers.AddMenuItemAsync(_factory, $"Recon-{Guid.NewGuid():N}", 4.00m, stock: 5);
        var (id, session) = await PlaceOnlineOrderAsync(itemId, 2);
        Assert.Equal(3, await TestHelpers.GetStockAsync(_factory, itemId));

        _factory.Gateway.Sessions[session] = new SessionStatus("expired", "unpaid");

        var outcome = await ReconcileAsync(session);
        var order = await GetOrderAsync(id);

        Assert.Equal(ReconcileOutcome.Expired, outcome);
        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Null(order.PaidAt);
        Assert.Equal(5, await TestHelpers.GetStockAsync(_factory, itemId));
    }

    [Fact]
    public async Task AnOpenSessionPastItsWindow_IsClosedAtStripe_AndCancelled()
    {
        var (id, session) = await PlaceOnlineOrderAsync();
        await SetWindowAsync(id, DateTime.UtcNow.AddMinutes(-30));

        var outcome = await ReconcileAsync(session);
        var order = await GetOrderAsync(id);

        Assert.Equal(ReconcileOutcome.Expired, outcome);
        Assert.Contains(session, _factory.Gateway.Expired);
        Assert.Equal(OrderStatus.Cancelled, order.Status);
    }

    [Fact]
    public async Task AnOpenSessionInsideItsWindow_IsLeftAlone()
    {
        var (id, session) = await PlaceOnlineOrderAsync();

        var outcome = await ReconcileAsync(session);
        var order = await GetOrderAsync(id);

        Assert.Equal(ReconcileOutcome.StillOpen, outcome);
        Assert.Equal(OrderStatus.PendingPayment, order.Status);
        Assert.DoesNotContain(session, _factory.Gateway.Expired);
    }

    [Fact]
    public async Task WhenStripeCannotBeReached_TheOrderIsLeftAlone()
    {
        var (id, session) = await PlaceOnlineOrderAsync();
        await SetWindowAsync(id, DateTime.UtcNow.AddMinutes(-30));

        _factory.Gateway.SessionLookupException = new HttpRequestException("Simulated outage");
        try
        {
            var outcome = await ReconcileAsync(session);
            var order = await GetOrderAsync(id);

            Assert.Equal(ReconcileOutcome.StripeUnavailable, outcome);
            Assert.Equal(OrderStatus.PendingPayment, order.Status);
        }
        finally
        {
            _factory.Gateway.SessionLookupException = null;
        }
    }

    [Fact]
    public async Task AnOrderThatIsNoLongerPending_IsNotTouched()
    {
        var (id, session) = await PlaceOnlineOrderAsync();
        _factory.Gateway.Sessions[session] = new SessionStatus("complete", "paid");
        await ReconcileAsync(session);   // now Received

        var outcome = await ReconcileAsync(session);

        Assert.Equal(ReconcileOutcome.NotPending, outcome);
        Assert.Equal(OrderStatus.Received, (await GetOrderAsync(id)).Status);
    }

    [Fact]
    public async Task TheStaffEndpoint_SettlesAStaleOrder_AndRefusesASettledOne()
    {
        var (id, session) = await PlaceOnlineOrderAsync();
        await SetWindowAsync(id, DateTime.UtcNow.AddMinutes(-30));
        _factory.Gateway.Sessions[session] = new SessionStatus("expired", "unpaid");
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var first = await staff.PostAsync($"/api/staff/orders/{id}/reconcile", null);
        var json = await first.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("Expired", json.GetProperty("outcome").GetString());
        Assert.Equal(OrderStatus.Cancelled, (await GetOrderAsync(id)).Status);

        var second = await staff.PostAsync($"/api/staff/orders/{id}/reconcile", null);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task TheStaffEndpoint_RequiresStaff_AndReturns404ForAnUnknownOrder()
    {
        var anonymous = await _factory.CreateClient().PostAsync("/api/staff/orders/1/reconcile", null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var missing = await staff.PostAsync("/api/staff/orders/999999/reconcile", null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
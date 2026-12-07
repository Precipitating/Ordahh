using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ordahh.Api.Data;
using Ordahh.Api.Models;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

public class StaffHistoryTests : IClassFixture<TestFactory>
{
    private readonly TestFactory _factory;

    public StaffHistoryTests(TestFactory factory)
    {
        _factory = factory;
    }

    private static string UniqueName() => $"Tester {Guid.NewGuid():N}";

    private async Task<(int Id, Guid Code)> PlaceAsync(string name)
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/orders", new
        {
            items = new[] { new { menuItemId = 1, quantity = 1 } },
            orderType = "Takeaway",
            customerName = name
        });
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (json.GetProperty("id").GetInt32(), json.GetProperty("trackingCode").GetGuid());
    }

    private static Task<HttpResponseMessage> Cancel(HttpClient staff, int id,
        string? reason = "KitchenError", string? note = null) =>
        staff.PatchAsJsonAsync($"/api/orders/{id}/status",
            new { status = OrderStatus.Cancelled, reason, note });

    private async Task MarkPaidAsync(int id)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var order = await db.Orders.FirstAsync(o => o.Id == id);
        order.PaidAt = DateTime.UtcNow;
        order.PaymentRef = "cs_test_hist_" + Guid.NewGuid().ToString("N");
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task History_RequiresStaff()
    {
        var response = await _factory.CreateClient().GetAsync("/api/staff/orders");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task History_FiltersByStatus()
    {
        var name = UniqueName();
        var (keep, _) = await PlaceAsync(name);
        var (cancelled, _) = await PlaceAsync(name);
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        await Cancel(staff, cancelled);

        var json = await staff.GetFromJsonAsync<JsonElement>(
            $"/api/staff/orders?status=Cancelled&search={Uri.EscapeDataString(name)}");

        Assert.Equal(1, json.GetProperty("total").GetInt32());
        var item = json.GetProperty("items")[0];
        Assert.Equal(cancelled, item.GetProperty("id").GetInt32());
        Assert.NotEqual(keep, item.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task History_FindsAnOrderByTrackingCode_AndByPastedLink()
    {
        var (id, code) = await PlaceAsync(UniqueName());
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var byCode = await staff.GetFromJsonAsync<JsonElement>($"/api/staff/orders?search={code}");
        var byLink = await staff.GetFromJsonAsync<JsonElement>(
            $"/api/staff/orders?search={Uri.EscapeDataString($"http://localhost:5173/track/{code}")}");

        Assert.Equal(id, byCode.GetProperty("items")[0].GetProperty("id").GetInt32());
        Assert.Equal(id, byLink.GetProperty("items")[0].GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task History_PagesResults()
    {
        var name = UniqueName();
        for (var i = 0; i < 6; i++) await PlaceAsync(name);
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var second = await staff.GetFromJsonAsync<JsonElement>(
            $"/api/staff/orders?search={Uri.EscapeDataString(name)}&page=2&pageSize=5");

        Assert.Equal(6, second.GetProperty("total").GetInt32());
        Assert.Equal(1, second.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Detail_UnknownOrder_Returns404()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var response = await staff.GetAsync("/api/staff/orders/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Cancel_WithoutAReason_IsRefused_AndTheOrderStaysOpen()
    {
        var (id, _) = await PlaceAsync(UniqueName());
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var response = await Cancel(staff, id, reason: null);
        var detail = await staff.GetFromJsonAsync<JsonElement>($"/api/staff/orders/{id}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Received", detail.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Cancel_WithAnUnknownReason_IsRefused()
    {
        var (id, _) = await PlaceAsync(UniqueName());
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var response = await Cancel(staff, id, reason: "BecauseIFeelLikeIt");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Cancel_ReasonOther_NeedsANote()
    {
        var (id, _) = await PlaceAsync(UniqueName());
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var withoutNote = await Cancel(staff, id, reason: "Other", note: null);
        var withNote = await Cancel(staff, id, reason: "Other", note: "Customer left before paying");

        Assert.Equal(HttpStatusCode.BadRequest, withoutNote.StatusCode);
        Assert.Equal(HttpStatusCode.OK, withNote.StatusCode);
    }

    [Fact]
    public async Task Cancel_RecordsWhoReasonAndNote_InTheTimeline()
    {
        var (id, _) = await PlaceAsync(UniqueName());
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        await Cancel(staff, id, reason: "KitchenError", note: "Burnt the order");

        var json = await staff.GetFromJsonAsync<JsonElement>($"/api/staff/orders/{id}");
        var timeline = json.GetProperty("timeline").EnumerateArray().ToList();

        Assert.False(json.GetProperty("timelineReconstructed").GetBoolean());
        Assert.Contains(timeline, t => t.GetProperty("type").GetString() == "Created");

        var change = timeline.Single(t => t.GetProperty("type").GetString() == "StatusChanged");
        var detail = change.GetProperty("detail").GetString()!;
        Assert.Contains("Kitchen error", detail);
        Assert.Contains("Burnt the order", detail);
        Assert.False(string.IsNullOrWhiteSpace(change.GetProperty("actor").GetString()));
    }

    [Fact]
    public async Task Attention_ListsAPaidCancelledOrderWhoseRefundFailed()
    {
        var (id, _) = await PlaceAsync(UniqueName());
        await MarkPaidAsync(id);
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        _factory.Gateway.ShouldFailRefund = true;
        try
        {
            await Cancel(staff, id);
        }
        finally
        {
            _factory.Gateway.ShouldFailRefund = false;
        }

        var json = await staff.GetFromJsonAsync<JsonElement>("/api/staff/attention");
        var ids = json.GetProperty("needsRefund").EnumerateArray()
            .Select(o => o.GetProperty("id").GetInt32()).ToList();

        Assert.Contains(id, ids);
    }

    [Fact]
    public async Task Attention_DoesNotListACleanlyRefundedOrder()
    {
        var (id, _) = await PlaceAsync(UniqueName());
        await MarkPaidAsync(id);
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        await Cancel(staff, id);

        var json = await staff.GetFromJsonAsync<JsonElement>("/api/staff/attention");
        var ids = json.GetProperty("needsRefund").EnumerateArray()
            .Select(o => o.GetProperty("id").GetInt32()).ToList();

        Assert.DoesNotContain(id, ids);
    }

    [Fact]
    public async Task Attention_RequiresStaff()
    {
        var response = await _factory.CreateClient().GetAsync("/api/staff/attention");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Attention_DoesNotListAnOrderThatAlreadyHasARefundId_AndRetryAgreesWithIt()
    {
        var (id, _) = await PlaceAsync(UniqueName());
        await MarkPaidAsync(id);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
            var order = await db.Orders.FirstAsync(o => o.Id == id);
            order.Status = OrderStatus.Cancelled;
            order.RefundId = "re_legacy_without_status";
            order.RefundStatus = null;
            await db.SaveChangesAsync();
        }

        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var json = await staff.GetFromJsonAsync<JsonElement>("/api/staff/attention");
        var ids = json.GetProperty("needsRefund").EnumerateArray()
            .Select(o => o.GetProperty("id").GetInt32()).ToList();
        Assert.DoesNotContain(id, ids);

        var retry = await staff.PostAsync($"/api/orders/{id}/refund", null);
        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
    }
}
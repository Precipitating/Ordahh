using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ordahh.Api.Data;
using Ordahh.Api.Models;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
public class ReportsAndExportTests : IClassFixture<TestFactory>
{
    private readonly TestFactory _factory;

    public ReportsAndExportTests(TestFactory factory)
    {
        _factory = factory;
    }

    private static string UniqueName() => $"Tester {Guid.NewGuid():N}";

    private async Task<int> PlaceAsync(string name, int menuItemId = 1, int quantity = 1)
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/orders", new
        {
            items = new[] { new { menuItemId, quantity } },
            orderType = "Takeaway",
            customerName = name
        });

        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("id").GetInt32();
    }

    private async Task MarkPaidAsync(int id)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();

        var order = await db.Orders.FirstAsync(o => o.Id == id);
        order.PaidAt = DateTime.UtcNow;
        order.PaymentRef = "cs_test_report_" + Guid.NewGuid().ToString("N");

        await db.SaveChangesAsync();
    }

    private static Task<HttpResponseMessage> Cancel(HttpClient staff, int id, string reason = "KitchenError") =>
        staff.PatchAsJsonAsync($"/api/orders/{id}/status",
            new { status = OrderStatus.Cancelled, reason });

    private static async Task<JsonElement> GetJsonAsync(HttpClient staff, string url) =>
        await staff.GetFromJsonAsync<JsonElement>(url);

    [Fact]
    public async Task Reports_RequireStaff()
    {
        var client = _factory.CreateClient();

        var sales = await client.GetAsync("/api/staff/reports/sales");
        var activity = await client.GetAsync("/api/staff/reports/activity");
        var export = await client.GetAsync("/api/staff/orders/export");

        Assert.Equal(HttpStatusCode.Unauthorized, sales.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, activity.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, export.StatusCode);
    }

    [Fact]
    public async Task Reports_RefuseABackwardsRange()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var response = await staff.GetAsync(
            "/api/staff/reports/sales?from=2026-12-10&to=2026-12-01");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Sales_CountsAPaidOrder()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var itemId = await TestHelpers.AddMenuItemAsync(
            _factory, $"Sale-{Guid.NewGuid():N}", 4.00m);

        var before = await GetJsonAsync(staff, "/api/staff/reports/sales");

        var id = await PlaceAsync(UniqueName(), itemId, 2);
        await MarkPaidAsync(id);

        var after = await GetJsonAsync(staff, "/api/staff/reports/sales");

        Assert.Equal(
            before.GetProperty("paidOrders").GetInt32() + 1,
            after.GetProperty("paidOrders").GetInt32());

        Assert.Equal(
            before.GetProperty("gross").GetDecimal() + 8.00m,
            after.GetProperty("gross").GetDecimal());
    }

    [Fact]
    public async Task Sales_ARefundedOrder_CancelsOutOfTheNetTotal()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var itemId = await TestHelpers.AddMenuItemAsync(
            _factory, $"Refd-{Guid.NewGuid():N}", 5.00m);

        var before = await GetJsonAsync(staff, "/api/staff/reports/sales");

        var id = await PlaceAsync(UniqueName(), itemId);
        await MarkPaidAsync(id);

        var cancel = await Cancel(staff, id);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);

        var after = await GetJsonAsync(staff, "/api/staff/reports/sales");

        Assert.Equal(
            before.GetProperty("paidOrders").GetInt32() + 1,
            after.GetProperty("paidOrders").GetInt32());

        Assert.Equal(
            before.GetProperty("refundedOrders").GetInt32() + 1,
            after.GetProperty("refundedOrders").GetInt32());

        Assert.Equal(
            before.GetProperty("net").GetDecimal(),
            after.GetProperty("net").GetDecimal());
    }

    [Fact]
    public async Task Activity_ListsACancellationWithItsReason()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var id = await PlaceAsync(UniqueName());

        await Cancel(staff, id, "OutOfStock");

        var json = await GetJsonAsync(staff, "/api/staff/reports/activity");

        var recent = json.GetProperty("recent").EnumerateArray().ToList();
        var entry = recent.Single(c => c.GetProperty("orderId").GetInt32() == id);

        Assert.Equal("OutOfStock", entry.GetProperty("reason").GetString());

        var someoneCancelled = json.GetProperty("staff").EnumerateArray().Any(s =>
            s.GetProperty("cancelled").GetInt32() >= 1 &&
            s.GetProperty("reasons").TryGetProperty("OutOfStock", out var n) &&
            n.GetInt32() >= 1);

        Assert.True(someoneCancelled);
    }

    [Fact]
    public async Task Export_ReturnsAnExcelFileWithTheFiltersApplied()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var name = UniqueName();

        var kept = await PlaceAsync(name);
        var other = await PlaceAsync(UniqueName());

        var response = await staff.GetAsync(
            $"/api/staff/orders/export?search={Uri.EscapeDataString(name)}");

        var bytes = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Assert.Equal(
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            response.Content.Headers.ContentType!.MediaType);

        Assert.EndsWith(
            ".xlsx",
            response.Content.Headers.ContentDisposition!.FileName!.Trim('"'));

        using var stream = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(stream);

        var worksheet = workbook.Worksheet("Orders");

        Assert.Equal("Order", worksheet.Cell(1, 1).GetString());
        Assert.Equal("Placed (UTC)", worksheet.Cell(1, 2).GetString());
        Assert.Equal("Type", worksheet.Cell(1, 3).GetString());

        Assert.Equal(name, worksheet.Cell(2, 5).GetString());
        Assert.Equal(kept, worksheet.Cell(2, 1).GetValue<int>());

        Assert.Equal(2, worksheet.LastRowUsed()!.RowNumber());
        Assert.NotEqual(kept, other);
    }

    [Fact]
    public async Task Export_StoresFormulaLikeCustomerNamesAsText()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var token = Guid.NewGuid().ToString("N");

        var name = $"=SUM(1+1) {token}";
        await PlaceAsync(name);

        var response = await staff.GetAsync(
            $"/api/staff/orders/export?search={token}");

        response.EnsureSuccessStatusCode();

        var bytes = await response.Content.ReadAsByteArrayAsync();

        using var stream = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(stream);

        var worksheet = workbook.Worksheet("Orders");
        var customerCell = worksheet.Cell(2, 5);

        Assert.Equal(name, customerCell.GetString());
        Assert.False(customerCell.HasFormula);
    }
}

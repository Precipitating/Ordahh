using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ordahh.Api.Models;

public class ReportTests : IClassFixture<TestFactory>
{
    private readonly TestFactory _factory;

    public ReportTests(TestFactory factory)
    {
        _factory = factory;
    }

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    private static Task<JsonElement> GetSales(HttpClient staff, int days = 7)
        => staff.GetFromJsonAsync<JsonElement>($"/api/admin/reports/sales?days={days}");

    private static async Task CompleteAsync(HttpClient staff, int orderId)
    {
        await TestHelpers.PatchStatusAsync(staff, orderId, "Preparing");
        await TestHelpers.PatchStatusAsync(staff, orderId, "Completed");
    }

    // the daily entry for a given UTC day, e.g. "2026-11-12"
    private static JsonElement Day(JsonElement report, DateTime utcDay)
        => report.GetProperty("daily").EnumerateArray()
            .Single(d => d.GetProperty("date").GetString() == utcDay.ToString("yyyy-MM-dd"));

    // ---- authorization ----

    [Fact]
    public async Task Sales_WithoutToken_Returns401()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/admin/reports/sales");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---- what counts ----

    [Fact]
    public async Task Sales_OnlyCountsCompletedOrders()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var customer = _factory.CreateClient();
        var itemId = await TestHelpers.AddMenuItemAsync(_factory, Unique("Report"), 10.00m);
        var before = await GetSales(staff);

        var completed = await TestHelpers.CreateOrderAsync(customer, itemId, 2);   // 20.00, counts
        await CompleteAsync(staff, completed);

        await TestHelpers.CreateOrderAsync(customer, itemId, 1);                   // still Received, ignored

        var preparing = await TestHelpers.CreateOrderAsync(customer, itemId, 1);   // Preparing, ignored
        await TestHelpers.PatchStatusAsync(staff, preparing, "Preparing");

        var cancelled = await TestHelpers.CreateOrderAsync(customer, itemId, 1);   // Cancelled, ignored
        await TestHelpers.PatchStatusAsync(staff, cancelled, "Cancelled");

        var after = await GetSales(staff);

        Assert.Equal(before.GetProperty("orders").GetInt32() + 1, after.GetProperty("orders").GetInt32());
        Assert.Equal(before.GetProperty("revenue").GetDecimal() + 20.00m, after.GetProperty("revenue").GetDecimal());
    }

    [Fact]
    public async Task Sales_TopItems_ListsABigSellerWithItsQuantityAndRevenue()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var customer = _factory.CreateClient();
        var name = Unique("Best");
        var itemId = await TestHelpers.AddMenuItemAsync(_factory, name, 3.00m);
        for (var i = 0; i < 5; i++)
        {
            var orderId = await TestHelpers.CreateOrderAsync(customer, itemId, 10);   // 50 units, enough to rank
            await CompleteAsync(staff, orderId);
        }

        var report = await GetSales(staff);
        var top = report.GetProperty("topItems").EnumerateArray()
            .FirstOrDefault(t => t.GetProperty("name").GetString() == name);

        Assert.Equal(JsonValueKind.Object, top.ValueKind);
        Assert.Equal(50, top.GetProperty("quantity").GetInt32());
        Assert.Equal(150.00m, top.GetProperty("revenue").GetDecimal());
    }

    [Fact]
    public async Task Sales_TopItems_IgnoreItemsFromOrdersThatAreNotCompleted()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var customer = _factory.CreateClient();
        var name = Unique("NeverFinished");
        var itemId = await TestHelpers.AddMenuItemAsync(_factory, name, 3.00m);
        for (var i = 0; i < 5; i++)
            await TestHelpers.CreateOrderAsync(customer, itemId, 10);   // 50 units, but never completed

        var report = await GetSales(staff);
        var listed = report.GetProperty("topItems").EnumerateArray()
            .Any(t => t.GetProperty("name").GetString() == name);

        Assert.False(listed);
    }

    // ---- CompletedAt ----

    [Fact]
    public async Task CompletedAt_IsSetWhenAnOrderIsCompleted_AndNotBefore()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var customer = _factory.CreateClient();
        var orderId = await TestHelpers.CreateOrderAsync(customer, 1, 1);

        var atCreation = await TestHelpers.GetCompletedAtAsync(_factory, orderId);
        await TestHelpers.PatchStatusAsync(staff, orderId, "Preparing");
        var whilePreparing = await TestHelpers.GetCompletedAtAsync(_factory, orderId);
        await TestHelpers.PatchStatusAsync(staff, orderId, "Completed");
        var afterCompleting = await TestHelpers.GetCompletedAtAsync(_factory, orderId);

        Assert.Null(atCreation);
        Assert.Null(whilePreparing);
        Assert.NotNull(afterCompleting);
        Assert.InRange((DateTime.UtcNow - afterCompleting!.Value).TotalSeconds, -5, 60);
    }

    [Fact]
    public async Task CompletedAt_StaysNullForACancelledOrder()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var customer = _factory.CreateClient();
        var orderId = await TestHelpers.CreateOrderAsync(customer, 1, 1);

        await TestHelpers.PatchStatusAsync(staff, orderId, "Cancelled");

        Assert.Null(await TestHelpers.GetCompletedAtAsync(_factory, orderId));
    }

    [Fact]
    public async Task Sales_AreCountedOnTheDayOfCompletion_NotTheDayOfOrdering()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var customer = _factory.CreateClient();
        var itemId = await TestHelpers.AddMenuItemAsync(_factory, Unique("Slow"), 5.00m);
        var orderId = await TestHelpers.CreateOrderAsync(customer, itemId, 3);   // 15.00

        // pretend it was placed three days ago, then complete it now
        var placed = DateTime.UtcNow.Date.AddDays(-3).AddHours(12);
        await TestHelpers.SetOrderTimesAsync(_factory, orderId, createdAt: placed);
        var before = await GetSales(staff);

        await CompleteAsync(staff, orderId);
        var after = await GetSales(staff);

        var today = DateTime.UtcNow.Date;   // a run crossing midnight UTC could flake here; negligible
        Assert.Equal(
            Day(before, today).GetProperty("revenue").GetDecimal() + 15.00m,
            Day(after, today).GetProperty("revenue").GetDecimal());
        Assert.Equal(
            Day(before, placed).GetProperty("revenue").GetDecimal(),
            Day(after, placed).GetProperty("revenue").GetDecimal());
    }

    [Fact]
    public async Task Sales_FilterByCompletionTime_SoOldCompletionsFallOutOfShortRanges()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var customer = _factory.CreateClient();
        var itemId = await TestHelpers.AddMenuItemAsync(_factory, Unique("Old"), 4.00m);
        var orderId = await TestHelpers.CreateOrderAsync(customer, itemId, 1);   // 4.00
        var weekBefore = await GetSales(staff, 7);
        var quarterBefore = await GetSales(staff, 90);

        // completed 30 days ago: inside a 90-day window, outside a 7-day one
        var thirtyDaysAgo = DateTime.UtcNow.AddDays(-30);
        await TestHelpers.SetOrderTimesAsync(_factory, orderId, createdAt: thirtyDaysAgo,
            status: OrderStatus.Completed, completedAt: thirtyDaysAgo);
        var weekAfter = await GetSales(staff, 7);
        var quarterAfter = await GetSales(staff, 90);

        Assert.Equal(weekBefore.GetProperty("orders").GetInt32(), weekAfter.GetProperty("orders").GetInt32());
        Assert.Equal(quarterBefore.GetProperty("orders").GetInt32() + 1, quarterAfter.GetProperty("orders").GetInt32());
        Assert.Equal(quarterBefore.GetProperty("revenue").GetDecimal() + 4.00m, quarterAfter.GetProperty("revenue").GetDecimal());
    }

    // ---- shape ----

    [Fact]
    public async Task Sales_ReturnsOneEntryPerDay_AndClampsTheRange()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var week = await GetSales(staff, 7);
        var huge = await GetSales(staff, 5000);
        var zero = await GetSales(staff, 0);

        Assert.Equal(7, week.GetProperty("daily").GetArrayLength());
        Assert.Equal(90, huge.GetProperty("daily").GetArrayLength());
        Assert.Equal(1, zero.GetProperty("daily").GetArrayLength());
    }

    [Fact]
    public async Task Sales_PriceChangeAfterOrdering_DoesNotRewriteHistory()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var customer = _factory.CreateClient();
        var itemId = await TestHelpers.AddMenuItemAsync(_factory, Unique("Hist"), 5.00m);
        var before = await GetSales(staff);

        var orderId = await TestHelpers.CreateOrderAsync(customer, itemId, 1);
        await CompleteAsync(staff, orderId);
        await TestHelpers.SetPriceAsync(_factory, itemId, 50.00m);
        var after = await GetSales(staff);

        Assert.Equal(before.GetProperty("revenue").GetDecimal() + 5.00m, after.GetProperty("revenue").GetDecimal());
    }
}
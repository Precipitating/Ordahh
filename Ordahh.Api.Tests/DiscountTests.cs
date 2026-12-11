using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ordahh.Api.Data;
using Ordahh.Api.Models;
using Ordahh.Api.Services;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

public class DiscountTests : IClassFixture<TestFactory>
{
    private readonly TestFactory _factory;

    public DiscountTests(TestFactory factory) => _factory = factory;

    // Mon = bit 1 ... Sat = bit 6, Sun = bit 0
    private const int Weekdays = 2 | 4 | 8 | 16 | 32;
    private const int FridayOnly = 32;

    // ---- helpers ----

    private static string Unique() => Guid.NewGuid().ToString("N")[..8];

    private async Task<T> WithDb<T>(Func<AppDBContext, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDBContext>());
    }

    private Task ResetAsync() => WithDb(async db =>
    {
        db.Discounts.RemoveRange(db.Discounts);
        await db.SaveChangesAsync();
        return 0;
    });

    private Task<int> AddDiscountAsync(
        string name, DiscountType type, decimal value,
        int? itemId = null, int? categoryId = null, bool enabled = true,
        DateTime? startsAt = null, DateTime? endsAt = null) =>
        WithDb(async db =>
        {
            var d = new Discount
            {
                Name = name,
                Type = type,
                Value = value,
                MenuItemId = itemId,
                CategoryId = categoryId,
                IsEnabled = enabled,
                StartsAt = startsAt,
                EndsAt = endsAt
            };
            db.Discounts.Add(d);
            await db.SaveChangesAsync();
            return d.Id;
        });

    // a fresh category and item per test, so tests never see each other's discounts
    private async Task<(int itemId, int categoryId, string name)> NewItemAsync(decimal price)
    {
        var name = $"Item {Unique()}";
        var categoryId = await TestHelpers.AddCategoryAsync(_factory, $"Cat {Unique()}");
        var itemId = await TestHelpers.AddMenuItemAsync(_factory, name, price, categoryId: categoryId);
        return (itemId, categoryId, name);
    }

    private async Task<JsonElement> MenuItemAsync(int itemId)
    {
        var menu = await _factory.CreateClient().GetFromJsonAsync<JsonElement>("/api/menu");
        foreach (var category in menu.EnumerateArray())
            foreach (var item in category.GetProperty("items").EnumerateArray())
                if (item.GetProperty("id").GetInt32() == itemId)
                    return item;
        throw new InvalidOperationException($"Item {itemId} is not on the menu.");
    }

    private static Task<HttpResponseMessage> PostOrderAsync(
        HttpClient client, int itemId, int quantity, decimal? expected = null, bool payOnline = false) =>
        client.PostAsJsonAsync("/api/orders", new
        {
            items = new[] { new { menuItemId = itemId, quantity, expectedUnitPrice = expected } },
            orderType = "DineIn",
            tableLabel = "T1",
            payOnline
        });

    private static DateTime? At(int? hours) =>
        hours is int h ? DateTime.UtcNow.AddHours(h) : null;

    private static DiscountService Service(string? timeZone = null)
    {
        var settings = new Dictionary<string, string?>();
        if (timeZone != null) settings["Business:TimeZone"] = timeZone;
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new DiscountService(null!, config);
    }

    private static DateTime Utc(int day, int hour, int minute = 0) =>
        new(2026, 12, day, hour, minute, 0, DateTimeKind.Utc);   // 14 = Monday, 11 = Friday, 12 = Saturday

    // ---- pricing ----

    [Fact]
    public async Task NoDiscount_ShowsTheNormalPrice()
    {
        await ResetAsync();
        var (itemId, _, _) = await NewItemAsync(10.00m);

        var item = await MenuItemAsync(itemId);

        Assert.Equal(10.00m, item.GetProperty("price").GetDecimal());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("originalPrice").ValueKind);
    }

    [Fact]
    public async Task PercentDiscount_AppliesOnTheMenuAndOnTheOrder()
    {
        await ResetAsync();
        var (itemId, _, _) = await NewItemAsync(10.00m);
        await AddDiscountAsync("Lunch deal", DiscountType.Percent, 20, itemId: itemId);

        var item = await MenuItemAsync(itemId);
        Assert.Equal(8.00m, item.GetProperty("price").GetDecimal());
        Assert.Equal(10.00m, item.GetProperty("originalPrice").GetDecimal());
        Assert.Equal("20% off", item.GetProperty("discountLabel").GetString());

        var response = await PostOrderAsync(_factory.CreateClient(), itemId, 2);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(16.00m, json.GetProperty("total").GetDecimal());
        var line = json.GetProperty("items")[0];
        Assert.Equal(8.00m, line.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(10.00m, line.GetProperty("originalUnitPrice").GetDecimal());
        Assert.Equal("Lunch deal", line.GetProperty("discountName").GetString());
    }

    [Fact]
    public async Task FixedAmountDiscount_TakesThatAmountOffEachUnit()
    {
        await ResetAsync();
        var (itemId, _, _) = await NewItemAsync(10.00m);
        await AddDiscountAsync("Dollar off", DiscountType.FixedAmount, 1.50m, itemId: itemId);

        var response = await PostOrderAsync(_factory.CreateClient(), itemId, 3);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(25.50m, json.GetProperty("total").GetDecimal());   // 3 x 8.50
    }

    [Fact]
    public async Task Price_NeverDropsBelowOneCent()
    {
        await ResetAsync();
        var (itemId, _, _) = await NewItemAsync(0.50m);
        await AddDiscountAsync("Huge", DiscountType.FixedAmount, 5m, itemId: itemId);

        var item = await MenuItemAsync(itemId);

        Assert.Equal(0.01m, item.GetProperty("price").GetDecimal());
    }

    [Fact]
    public async Task OverlappingDiscounts_BestOneWins_AndTheyDoNotStack()
    {
        await ResetAsync();
        var (itemId, categoryId, _) = await NewItemAsync(10.00m);
        await AddDiscountAsync("Ten", DiscountType.Percent, 10, itemId: itemId);
        await AddDiscountAsync("Quarter", DiscountType.Percent, 25, categoryId: categoryId);
        await AddDiscountAsync("Dollar", DiscountType.FixedAmount, 1m);   // whole menu

        var item = await MenuItemAsync(itemId);

        Assert.Equal(7.50m, item.GetProperty("price").GetDecimal());
        Assert.Equal("Quarter", item.GetProperty("discountName").GetString());
    }

    [Fact]
    public async Task CategoryDiscount_OnlyAffectsThatCategory()
    {
        await ResetAsync();
        var (inside, categoryId, _) = await NewItemAsync(10.00m);
        var (outside, _, _) = await NewItemAsync(10.00m);
        await AddDiscountAsync("Category deal", DiscountType.Percent, 50, categoryId: categoryId);

        Assert.Equal(5.00m, (await MenuItemAsync(inside)).GetProperty("price").GetDecimal());
        Assert.Equal(10.00m, (await MenuItemAsync(outside)).GetProperty("price").GetDecimal());
    }

    [Theory]
    [InlineData(true, -1, 1, true)]       // running now
    [InlineData(false, null, null, false)] // switched off
    [InlineData(true, -5, -1, false)]      // already ended
    [InlineData(true, 1, 5, false)]        // starts later
    public async Task DiscountOnlyApplies_WhenEnabledAndInsideItsDates(
        bool enabled, int? startsInHours, int? endsInHours, bool expectDiscount)
    {
        await ResetAsync();
        var (itemId, _, _) = await NewItemAsync(10.00m);
        await AddDiscountAsync("Timed", DiscountType.Percent, 20, itemId: itemId,
            enabled: enabled, startsAt: At(startsInHours), endsAt: At(endsInHours));

        var item = await MenuItemAsync(itemId);

        Assert.Equal(expectDiscount ? 8.00m : 10.00m, item.GetProperty("price").GetDecimal());
    }

    [Fact]
    public void PercentDiscount_RoundsToTheNearestCent()
    {
        var d = new Discount { Id = 1, Name = "x", Type = DiscountType.Percent, Value = 15 };

        var quote = DiscountService.Quote(8.99m, 1, 1, [d]);

        Assert.Equal(7.64m, quote.UnitPrice);   // 7.6415
    }

    // ---- recurring windows ----

    [Theory]
    [InlineData(14, 17, 0, true)]    // Monday 17:00
    [InlineData(14, 16, 0, true)]    // start is included
    [InlineData(14, 15, 59, false)]
    [InlineData(14, 18, 0, false)]   // end is excluded
    [InlineData(12, 17, 0, false)]   // Saturday
    public void WeekdayHappyHour_ActsOnlyInsideItsWindow(int day, int hour, int minute, bool expected)
    {
        var d = new Discount
        {
            Name = "Happy hour",
            IsEnabled = true,
            DaysOfWeek = Weekdays,
            DailyStartMinute = 16 * 60,
            DailyEndMinute = 18 * 60
        };

        Assert.Equal(expected, Service().IsActive(d, Utc(day, hour, minute)));
    }

    [Theory]
    [InlineData(11, 23, 0, true)]    // Friday 23:00
    [InlineData(12, 1, 0, true)]     // Saturday 01:00 still belongs to Friday's window
    [InlineData(12, 2, 0, false)]    // end is excluded
    [InlineData(12, 23, 0, false)]   // Saturday night is not a Friday window
    [InlineData(11, 1, 0, false)]    // Friday 01:00 belongs to Thursday's window
    public void OvernightWindow_BelongsToTheDayItStarted(int day, int hour, int minute, bool expected)
    {
        var d = new Discount
        {
            Name = "Late night",
            IsEnabled = true,
            DaysOfWeek = FridayOnly,
            DailyStartMinute = 22 * 60,
            DailyEndMinute = 2 * 60
        };

        Assert.Equal(expected, Service().IsActive(d, Utc(day, hour, minute)));
    }

    [Fact]
    public void Window_IsEvaluatedInTheRestaurantsTimeZone()
    {
        var d = new Discount
        {
            Name = "Happy hour",
            IsEnabled = true,
            DailyStartMinute = 16 * 60,
            DailyEndMinute = 18 * 60
        };
        var moment = Utc(14, 21, 30);   // 16:30 in New York (winter), 21:30 in UTC

        Assert.True(Service("America/New_York").IsActive(d, moment));
        Assert.False(Service().IsActive(d, moment));
    }

    // ---- the customer is charged what they saw ----

    [Fact]
    public async Task ExpectedPriceMismatch_IsRejected_AndNoOrderIsCreated()
    {
        await ResetAsync();
        var (itemId, _, _) = await NewItemAsync(10.00m);
        await AddDiscountAsync("Lunch deal", DiscountType.Percent, 20, itemId: itemId);
        var before = await TestHelpers.CountOrdersAsync(_factory);

        // the customer saw the full price, but the discount is now running (or the reverse)
        var response = await PostOrderAsync(_factory.CreateClient(), itemId, 1, expected: 10.00m);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(before, await TestHelpers.CountOrdersAsync(_factory));
    }

    [Fact]
    public async Task ExpectedPriceThatMatches_IsAccepted()
    {
        await ResetAsync();
        var (itemId, _, _) = await NewItemAsync(10.00m);
        await AddDiscountAsync("Lunch deal", DiscountType.Percent, 20, itemId: itemId);

        var response = await PostOrderAsync(_factory.CreateClient(), itemId, 1, expected: 8.00m);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task OrderWithoutExpectedPrice_StillWorks()
    {
        await ResetAsync();
        var (itemId, _, _) = await NewItemAsync(10.00m);

        var response = await PostOrderAsync(_factory.CreateClient(), itemId, 1);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task StripeIsChargedTheDiscountedPrice()
    {
        await ResetAsync();
        var (itemId, _, name) = await NewItemAsync(10.00m);
        await AddDiscountAsync("Lunch deal", DiscountType.Percent, 20, itemId: itemId);

        var response = await PostOrderAsync(_factory.CreateClient(), itemId, 2, payOnline: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var line = _factory.Gateway.Lines.SelectMany(l => l).Single(l => l.Name.StartsWith(name));
        Assert.Equal(800, line.UnitAmountCents);
        Assert.Equal(2, line.Quantity);
        Assert.Equal($"{name} (Lunch deal)", line.Name);
    }

    [Fact]
    public async Task PastOrders_KeepTheirDiscount_WhenTheDiscountIsDeleted()
    {
        await ResetAsync();
        var (itemId, _, _) = await NewItemAsync(10.00m);
        var discountId = await AddDiscountAsync("Lunch deal", DiscountType.Percent, 20, itemId: itemId);

        var orderJson = await (await PostOrderAsync(_factory.CreateClient(), itemId, 1))
            .Content.ReadFromJsonAsync<JsonElement>();
        var orderId = orderJson.GetProperty("id").GetInt32();

        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var delete = await staff.DeleteAsync($"/api/admin/discounts/{discountId}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        var line = await WithDb(db => db.OrderItems.AsNoTracking().SingleAsync(i => i.OrderId == orderId));
        Assert.Equal(8.00m, line.UnitPrice);
        Assert.Equal(10.00m, line.OriginalUnitPrice);
        Assert.Equal("Lunch deal", line.DiscountName);
    }

    // ---- admin API ----

    [Fact]
    public async Task AdminEndpoints_RequireStaff()
    {
        var response = await _factory.CreateClient().GetAsync("/api/admin/discounts");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Staff_CanCreateAndSwitchOffADiscount()
    {
        await ResetAsync();
        var (itemId, _, _) = await NewItemAsync(10.00m);
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var create = await staff.PostAsJsonAsync("/api/admin/discounts",
            new { name = "Lunch deal", type = "Percent", value = 20, menuItemId = itemId });
        var created = await create.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        Assert.Equal("Active", created.GetProperty("status").GetString());
        Assert.Equal("20% off", created.GetProperty("label").GetString());
        Assert.Equal(8.00m, (await MenuItemAsync(itemId)).GetProperty("price").GetDecimal());

        var id = created.GetProperty("id").GetInt32();
        var off = await staff.PatchAsJsonAsync($"/api/admin/discounts/{id}/enabled", new { isEnabled = false });
        var offJson = await off.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("Disabled", offJson.GetProperty("status").GetString());
        Assert.Equal(10.00m, (await MenuItemAsync(itemId)).GetProperty("price").GetDecimal());
    }

    [Fact]
    public async Task Staff_CanScheduleADiscountForLater()
    {
        await ResetAsync();
        var (itemId, _, _) = await NewItemAsync(10.00m);
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var create = await staff.PostAsJsonAsync("/api/admin/discounts", new
        {
            name = "Tomorrow",
            type = "Percent",
            value = 20,
            menuItemId = itemId,
            startsAt = DateTime.UtcNow.AddDays(1),
            endsAt = DateTime.UtcNow.AddDays(2)
        });
        var json = await create.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("Scheduled", json.GetProperty("status").GetString());
        Assert.Equal(10.00m, (await MenuItemAsync(itemId)).GetProperty("price").GetDecimal());
    }

    [Fact]
    public async Task Staff_CanCreateARecurringDiscount()
    {
        await ResetAsync();
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var create = await staff.PostAsJsonAsync("/api/admin/discounts", new
        {
            name = "Happy hour",
            type = "Percent",
            value = 25,
            daysOfWeek = Weekdays,
            dailyStartMinute = 16 * 60,
            dailyEndMinute = 18 * 60
        });
        var json = await create.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        Assert.Equal("Mon, Tue, Wed, Thu, Fri 16:00-18:00", json.GetProperty("schedule").GetString());
    }

    public static IEnumerable<object[]> BadDiscounts()
    {
        yield return new object[] { new { name = "x", type = "Percent", value = 95 } };
        yield return new object[] { new { name = "x", type = "Percent", value = 0 } };
        yield return new object[] { new { name = "x", type = "FixedAmount", value = 0 } };
        yield return new object[] { new { name = "", type = "Percent", value = 10 } };
        yield return new object[] { new { name = "x", type = "Percent", value = 10, menuItemId = 1, categoryId = 1 } };
        yield return new object[] { new { name = "x", type = "Percent", value = 10, menuItemId = 99999 } };
        yield return new object[] { new { name = "x", type = "Percent", value = 10, endsAt = DateTime.UtcNow.AddHours(-1) } };
        yield return new object[] { new { name = "x", type = "Percent", value = 10, dailyStartMinute = 600 } };
        yield return new object[] { new { name = "x", type = "Percent", value = 10, dailyStartMinute = 600, dailyEndMinute = 600 } };
        yield return new object[] { new { name = "x", type = "Percent", value = 10, daysOfWeek = 200 } };
        yield return new object[] { new { name = "x", type = "Percent", value = 10,
            startsAt = DateTime.UtcNow.AddHours(5), endsAt = DateTime.UtcNow.AddHours(2) } };
    }

    [Theory]
    [MemberData(nameof(BadDiscounts))]
    public async Task InvalidDiscounts_AreRejected(object body)
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var response = await staff.PostAsJsonAsync("/api/admin/discounts", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- reports ----

    [Fact]
    public async Task SalesReport_ShowsDiscountsGiven()
    {
        await ResetAsync();
        var (itemId, _, _) = await NewItemAsync(10.00m);
        await AddDiscountAsync("Lunch deal", DiscountType.Percent, 20, itemId: itemId);

        var orderJson = await (await PostOrderAsync(_factory.CreateClient(), itemId, 2))
            .Content.ReadFromJsonAsync<JsonElement>();
        var orderId = orderJson.GetProperty("id").GetInt32();
        await WithDb(async db =>
        {
            (await db.Orders.SingleAsync(o => o.Id == orderId)).PaidAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return 0;
        });

        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        var report = await staff.GetFromJsonAsync<JsonElement>(
            $"/api/staff/reports/sales?from={today}&to={today}&offsetMinutes=0");

        Assert.Equal(4.00m, report.GetProperty("discountsGiven").GetDecimal());   // 2 x (10.00 - 8.00)
        Assert.Equal(1, report.GetProperty("discountedOrders").GetInt32());
        var used = report.GetProperty("byDiscount")[0];
        Assert.Equal("Lunch deal", used.GetProperty("name").GetString());
        Assert.Equal(2, used.GetProperty("units").GetInt32());
    }

    [Fact]
    public async Task OrderExport_HasADiscountColumn()
    {
        await ResetAsync();
        var (itemId, _, _) = await NewItemAsync(10.00m);
        await AddDiscountAsync("Lunch deal", DiscountType.Percent, 20, itemId: itemId);
        var orderJson = await (await PostOrderAsync(_factory.CreateClient(), itemId, 2))
            .Content.ReadFromJsonAsync<JsonElement>();
        var orderId = orderJson.GetProperty("id").GetInt32();

        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var bytes = await staff.GetByteArrayAsync("/api/staff/orders/export");

        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheet("Orders");
        Assert.Equal("Discount", sheet.Cell(1, 14).GetString());

        var row = sheet.RowsUsed().Single(r => r.RowNumber() > 1 && r.Cell(1).GetDouble() == orderId);
        Assert.Equal(4.00, row.Cell(14).GetDouble());
    }
}
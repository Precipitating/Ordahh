using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

public class OrderDetailsTests : IClassFixture<TestFactory>
{
    private readonly TestFactory _factory;

    public OrderDetailsTests(TestFactory factory)
    {
        _factory = factory;
    }

    private static Task<HttpResponseMessage> Place(
        HttpClient client, string? orderType, string? table = null, string? name = null, string? key = null)
    {
        var body = new
        {
            items = new[] { new { menuItemId = 1, quantity = 1 } },
            orderType,
            tableLabel = table,
            customerName = name
        };
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/orders") { Content = JsonContent.Create(body) };
        if (key != null) request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
        => await response.Content.ReadFromJsonAsync<JsonElement>();

    // ---- dine in ----

    [Fact]
    public async Task DineIn_WithATable_IsAccepted_TrimmedAndUpperCased()
    {
        var response = await Place(_factory.CreateClient(), "DineIn", table: "  a3 ");
        var json = await Json(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("DineIn", json.GetProperty("orderType").GetString());
        Assert.Equal("A3", json.GetProperty("tableLabel").GetString());
    }

    [Fact]
    public async Task DineIn_NameIsOptional_ButKeptWhenGiven()
    {
        var withName = await Json(await Place(_factory.CreateClient(), "DineIn", table: "5", name: "  Sam "));
        var without = await Place(_factory.CreateClient(), "DineIn", table: "5");

        Assert.Equal("Sam", withName.GetProperty("customerName").GetString());
        Assert.Equal(HttpStatusCode.OK, without.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<b>")]
    [InlineData("T1; DROP")]
    [InlineData("12345678901")]   // 11 characters
    public async Task DineIn_WithAMissingOrInvalidTable_Returns400(string? table)
    {
        var response = await Place(_factory.CreateClient(), "DineIn", table: table);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- takeaway ----

    [Fact]
    public async Task Takeaway_WithAName_IsAccepted_AndIgnoresAnyTable()
    {
        var response = await Place(_factory.CreateClient(), "Takeaway", table: "9", name: "Alex");
        var json = await Json(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Takeaway", json.GetProperty("orderType").GetString());
        Assert.Equal("Alex", json.GetProperty("customerName").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("tableLabel").ValueKind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Takeaway_WithoutAName_Returns400(string? name)
    {
        var response = await Place(_factory.CreateClient(), "Takeaway", name: name);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- the order type itself ----

    [Fact]
    public async Task AMissingOrderType_Returns400()
    {
        var response = await Place(_factory.CreateClient(), null, table: "1", name: "Sam");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AnUnknownOrderType_Returns400()
    {
        var response = await Place(_factory.CreateClient(), "Delivery", table: "1", name: "Sam");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ANameOverSixtyCharacters_Returns400()
    {

        var response = await Place(_factory.CreateClient(), "Takeaway", name: new string('x', 61));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ARejectedOrder_SavesNothing()
    {
        var before = await TestHelpers.CountOrdersAsync(_factory);

        await Place(_factory.CreateClient(), "DineIn");   // no table

        Assert.Equal(before, await TestHelpers.CountOrdersAsync(_factory));
    }

    // ---- who can see what ----

    [Fact]
    public async Task Staff_SeeTheTypeTableAndName()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var placed = await Json(await Place(_factory.CreateClient(), "DineIn", table: "b2", name: "Robin"));
        var code = placed.GetProperty("trackingCode").GetGuid();

        var orders = await staff.GetFromJsonAsync<JsonElement>("/api/orders");
        var order = orders.EnumerateArray()
            .Single(o => o.GetProperty("trackingCode").GetGuid() == code);

        Assert.Equal("DineIn", order.GetProperty("orderType").GetString());
        Assert.Equal("B2", order.GetProperty("tableLabel").GetString());
        Assert.Equal("Robin", order.GetProperty("customerName").GetString());
    }

    [Fact]
    public async Task Tracking_ShowsTheTable_ButNeverTheCustomersName()
    {
        var placed = await Json(await Place(_factory.CreateClient(), "DineIn", table: "7", name: "Private Person"));
        var code = placed.GetProperty("trackingCode").GetGuid();

        var track = await _factory.CreateClient().GetFromJsonAsync<JsonElement>($"/api/orders/track/{code}");

        Assert.Equal("DineIn", track.GetProperty("orderType").GetString());
        Assert.Equal("7", track.GetProperty("tableLabel").GetString());
        Assert.False(track.TryGetProperty("customerName", out _));
    }

    [Fact]
    public async Task ReplayingACheckout_ReturnsTheSameOrderDetails()
    {
        var client = _factory.CreateClient();
        var key = Guid.NewGuid().ToString();

        var first = await Json(await Place(client, "DineIn", table: "3", name: "Sam", key: key));
        var second = await Json(await Place(client, "DineIn", table: "3", name: "Sam", key: key));

        Assert.Equal(first.GetProperty("trackingCode").GetGuid(), second.GetProperty("trackingCode").GetGuid());
        Assert.Equal("3", second.GetProperty("tableLabel").GetString());
    }
}
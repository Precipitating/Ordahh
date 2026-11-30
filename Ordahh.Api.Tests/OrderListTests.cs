using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

public class OrderListTests : IClassFixture<TestFactory>
{
    private readonly TestFactory _factory;

    public OrderListTests(TestFactory factory)
    {
        _factory = factory;
    }

    private static Task<JsonElement> GetOrders(HttpClient staff, string query = "")
        => staff.GetFromJsonAsync<JsonElement>("/api/orders" + query);

    private static int CountClosed(JsonElement orders) =>
        orders.EnumerateArray().Count(o => o.GetProperty("status").GetString() is "Completed" or "Cancelled");

    private async Task CreateClosedOrders(HttpClient staff, int count)
    {
        var customer = _factory.CreateClient();
        for (var i = 0; i < count; i++)
        {
            var id = await TestHelpers.CreateOrderAsync(customer);
            await TestHelpers.PatchStatusAsync(staff, id, "Cancelled");
        }
    }

    [Fact]
    public async Task ClosedLimit_CapsTheNumberOfClosedOrders()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        await CreateClosedOrders(staff, 4);

        var orders = await GetOrders(staff, "?closedLimit=2");

        Assert.Equal(2, CountClosed(orders));
    }

    [Fact]
    public async Task TheDefault_IsThirtyClosedOrders()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        await CreateClosedOrders(staff, 32);

        var orders = await GetOrders(staff);

        Assert.Equal(30, CountClosed(orders));
    }

    [Fact]
    public async Task ActiveOrders_AreAlwaysIncluded_EvenWithNoClosedOnes()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        await CreateClosedOrders(staff, 3);
        var activeId = await TestHelpers.CreateOrderAsync(_factory.CreateClient());

        var orders = await GetOrders(staff, "?closedLimit=0");

        Assert.Equal(0, CountClosed(orders));
        Assert.Contains(orders.EnumerateArray(), o => o.GetProperty("id").GetInt32() == activeId);
    }

    [Fact]
    public async Task ClosedLimit_IsClamped()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        await CreateClosedOrders(staff, 2);

        var negative = await GetOrders(staff, "?closedLimit=-5");
        var huge = await staff.GetAsync("/api/orders?closedLimit=99999");

        Assert.Equal(0, CountClosed(negative));
        Assert.Equal(HttpStatusCode.OK, huge.StatusCode);
    }

    [Fact]
    public async Task Orders_AreReturnedNewestFirst()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var customer = _factory.CreateClient();
        var first = await TestHelpers.CreateOrderAsync(customer);
        var second = await TestHelpers.CreateOrderAsync(customer);

        var orders = await GetOrders(staff);
        var ids = orders.EnumerateArray().Select(o => o.GetProperty("id").GetInt32()).ToList();

        Assert.True(ids.IndexOf(second) < ids.IndexOf(first));
    }
}
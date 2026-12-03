using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

public class IdempotencyTests : IClassFixture<TestFactory>
{
    private readonly TestFactory _factory;

    public IdempotencyTests(TestFactory factory)
    {
        _factory = factory;
    }

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    private static Task<HttpResponseMessage> Post(HttpClient client, string? key, params (int id, int qty)[] lines)
    {
        var body = new
        {
            items = lines.Select(l => new { menuItemId = l.id, quantity = l.qty }).ToArray(),
            orderType = "DineIn",
            tableLabel = "T1"
        };
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/orders") { Content = JsonContent.Create(body) };
        if (key != null) request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    private static async Task<string> CodeOf(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("trackingCode").GetGuid().ToString();

    [Fact]
    public async Task SameKeyTwice_ReturnsTheSameOrder_AndCreatesOnlyOne()
    {
        var client = _factory.CreateClient();
        var key = Guid.NewGuid().ToString();
        var before = await TestHelpers.CountOrdersAsync(_factory);

        var first = await Post(client, key, (1, 1));
        var second = await Post(client, key, (1, 1));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(await CodeOf(first), await CodeOf(second));
        Assert.Equal(before + 1, await TestHelpers.CountOrdersAsync(_factory));
    }

    [Fact]
    public async Task ReplayingAnOrder_DoesNotTakeStockTwice()
    {
        var client = _factory.CreateClient();
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Once"), 4.00m, stock: 5);
        var key = Guid.NewGuid().ToString();

        await Post(client, key, (id, 2));
        await Post(client, key, (id, 2));

        Assert.Equal(3, await TestHelpers.GetStockAsync(_factory, id));
    }

    [Fact]
    public async Task TheKey_IsCaseInsensitive()
    {
        var client = _factory.CreateClient();
        var key = Guid.NewGuid().ToString();

        var first = await Post(client, key.ToLower(), (1, 1));
        var second = await Post(client, key.ToUpper(), (1, 1));

        Assert.Equal(await CodeOf(first), await CodeOf(second));
    }

    [Fact]
    public async Task DifferentKeys_CreateSeparateOrders()
    {
        var client = _factory.CreateClient();
        var before = await TestHelpers.CountOrdersAsync(_factory);

        await Post(client, Guid.NewGuid().ToString(), (1, 1));
        await Post(client, Guid.NewGuid().ToString(), (1, 1));

        Assert.Equal(before + 2, await TestHelpers.CountOrdersAsync(_factory));
    }

    [Fact]
    public async Task NoKey_StillCreatesSeparateOrders()
    {
        var client = _factory.CreateClient();
        var before = await TestHelpers.CountOrdersAsync(_factory);

        await Post(client, null, (1, 1));
        await Post(client, null, (1, 1));

        Assert.Equal(before + 2, await TestHelpers.CountOrdersAsync(_factory));
    }

    [Fact]
    public async Task AMalformedKey_Returns400_AndSavesNothing()
    {
        var client = _factory.CreateClient();
        var before = await TestHelpers.CountOrdersAsync(_factory);

        var response = await Post(client, "not-a-guid", (1, 1));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await TestHelpers.CountOrdersAsync(_factory));
    }

    [Fact]
    public async Task ARejectedOrder_DoesNotConsumeItsKey()
    {
        var client = _factory.CreateClient();
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Short"), 4.00m, stock: 1);
        var key = Guid.NewGuid().ToString();

        var rejected = await Post(client, key, (id, 3));   // not enough stock
        await TestHelpers.SetStockAsync(_factory, id, 5);
        var retried = await Post(client, key, (id, 3));    // same key, now valid

        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
    }

    [Fact]
    public async Task ParallelRequestsWithTheSameKey_CreateExactlyOneOrder_AndTakeStockOnce()
    {
        var id = await TestHelpers.AddMenuItemAsync(_factory, Unique("Race"), 4.00m, stock: 5);
        var key = Guid.NewGuid().ToString();
        var before = await TestHelpers.CountOrdersAsync(_factory);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            Post(_factory.CreateClient(), key, (id, 1))));

        var codes = string.Join(", ", responses.Select(r => (int)r.StatusCode));
        Assert.True(responses.All(r => r.StatusCode == HttpStatusCode.OK), codes);

        var trackingCodes = new HashSet<string>();
        foreach (var response in responses)
            trackingCodes.Add(await CodeOf(response));

        Assert.Single(trackingCodes);
        Assert.Equal(before + 1, await TestHelpers.CountOrdersAsync(_factory));
        Assert.Equal(4, await TestHelpers.GetStockAsync(_factory, id));
    }
}
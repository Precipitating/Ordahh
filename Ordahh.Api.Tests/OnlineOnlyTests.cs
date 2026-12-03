using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

public class OnlineOnlyFactory : TestFactory
{
    protected override bool RequireOnline => true;
}

public class OnlineOnlyTests : IClassFixture<OnlineOnlyFactory>
{
    private readonly OnlineOnlyFactory _factory;

    public OnlineOnlyTests(OnlineOnlyFactory factory)
    {
        _factory = factory;
    }

    private static Task<HttpResponseMessage> Place(HttpClient client, bool? payOnline)
    {
        var body = new Dictionary<string, object?>
        {
            ["items"] = new[] { new { menuItemId = 1, quantity = 1 } },
            ["orderType"] = "DineIn",
            ["tableLabel"] = "T1"
        };
        if (payOnline != null) body["payOnline"] = payOnline;
        return client.PostAsJsonAsync("/api/orders", body);
    }

    [Theory]
    [InlineData(null)]    // the field is simply left out
    [InlineData(false)]   // the client tries to opt out
    [InlineData(true)]
    public async Task EveryOrder_IsPendingPayment_WithAPaymentUrl(bool? payOnline)
    {
        var response = await Place(_factory.CreateClient(), payOnline);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("PendingPayment", json.GetProperty("status").GetString());
        Assert.StartsWith("https://checkout.test/", json.GetProperty("paymentUrl").GetString());
    }

    [Fact]
    public async Task AnUnpaidOrder_NeverReachesTheStaffBoard()
    {
        var placed = await (await Place(_factory.CreateClient(), false)).Content.ReadFromJsonAsync<JsonElement>();
        var code = placed.GetProperty("trackingCode").GetGuid();
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var orders = await staff.GetFromJsonAsync<JsonElement>("/api/orders?closedLimit=200");

        Assert.DoesNotContain(orders.EnumerateArray(), o => o.GetProperty("trackingCode").GetGuid() == code);
    }

    [Fact]
    public async Task WhenStripeIsDown_NoOrderIsCreated_AndThereIsNoUnpaidFallback()
    {
        var before = await TestHelpers.CountOrdersAsync(_factory);

        _factory.Gateway.Fail = true;
        try
        {
            var response = await Place(_factory.CreateClient(), false);
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        }
        finally
        {
            _factory.Gateway.Fail = false;
        }

        Assert.Equal(before, await TestHelpers.CountOrdersAsync(_factory));
    }
}
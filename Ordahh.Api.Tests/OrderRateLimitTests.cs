using System.Net;

public class LowLimitFactory : TestFactory
{
    protected override int OrderLimit => 3;
}

public class OrderRateLimitTests : IClassFixture<LowLimitFactory>
{
    private readonly LowLimitFactory _factory;

    public OrderRateLimitTests(LowLimitFactory factory)
    {
        _factory = factory;
    }

    // one test on purpose: the limit window is shared, so separate tests would interfere
    [Fact]
    public async Task OrdersBeyondThePerMinuteLimit_Get429_AndNothingElseIsAffected()
    {
        var client = _factory.CreateClient();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
            statuses.Add((await TestHelpers.PostOrderAsync(client, (1, 1))).StatusCode);

        Assert.Equal(3, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(2, statuses.Count(s => s == HttpStatusCode.TooManyRequests));

        var menu = await client.GetAsync("/api/menu");
        Assert.Equal(HttpStatusCode.OK, menu.StatusCode);
    }
}
using System.Collections.Concurrent;
using Ordahh.Api.Services;

public class FakePaymentGateway : IPaymentGateway
{
    public ConcurrentBag<string> Created { get; } = new();
    public ConcurrentBag<string> Expired { get; } = new();
    public volatile bool Fail;

    public Task<PaymentSession> CreateCheckoutAsync(
        Guid trackingCode, IReadOnlyList<PaymentLine> lines,
        string successUrl, string cancelUrl, DateTime expiresAtUtc)
    {
        if (Fail) throw new InvalidOperationException("Simulated Stripe outage");

        var id = $"cs_test_{Guid.NewGuid():N}";
        Created.Add(id);
        return Task.FromResult(new PaymentSession(id, $"https://checkout.test/{id}"));
    }

    public Task ExpireAsync(string sessionId)
    {
        Expired.Add(sessionId);
        return Task.CompletedTask;
    }
}
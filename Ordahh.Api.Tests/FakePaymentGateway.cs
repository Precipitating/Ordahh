using System.Collections.Concurrent;
using Ordahh.Api.Services;

public class FakePaymentGateway : IPaymentGateway
{
    private readonly object _refundLock = new();

    public ConcurrentBag<string> Created { get; } = new();
    public ConcurrentBag<string> Expired { get; } = new();

    public List<(string SessionId, string IdempotencyKey)> RefundCalls { get; } = new();

    // returns a refund with status "failed" (Stripe accepted the call, the refund itself failed)
    public bool ShouldFailRefund { get; set; }

    // makes RefundAsync throw instead (network error, Stripe rejection)
    public Exception? RefundException { get; set; }

    // the status a successful call reports, e.g. "pending" to test async refunds
    public string RefundStatusToReturn { get; set; } = "succeeded";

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

    public Task<RefundResult> RefundAsync(string sessionId, string idempotencyKey)
    {
        lock (_refundLock)
            RefundCalls.Add((sessionId, idempotencyKey));

        if (RefundException != null)
            throw RefundException;

        var refundId = $"re_test_{idempotencyKey}";

        return Task.FromResult(ShouldFailRefund
            ? new RefundResult(refundId, "failed")
            : new RefundResult(refundId, RefundStatusToReturn));
    }
}
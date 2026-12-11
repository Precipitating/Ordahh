using Ordahh.Api.Services;
using System.Collections.Concurrent;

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

    // what Stripe reports for a session; a session nobody set up looks open and unpaid
    public ConcurrentDictionary<string, SessionStatus> Sessions { get; } = new();

    // makes GetSessionAsync throw, to simulate Stripe being unreachable
    public Exception? SessionLookupException { get; set; }

    public ConcurrentBag<IReadOnlyList<PaymentLine>> Lines { get; } = new();

    public volatile bool Fail;

    public Task<PaymentSession> CreateCheckoutAsync(
        Guid trackingCode, IReadOnlyList<PaymentLine> lines,
        string successUrl, string cancelUrl, DateTime expiresAtUtc)
    {
        if (Fail) throw new InvalidOperationException("Simulated Stripe outage");
        Lines.Add(lines);

        var id = $"cs_test_{Guid.NewGuid():N}";
        Created.Add(id);
        return Task.FromResult(new PaymentSession(id, $"https://checkout.test/{id}"));
    }

    public Task ExpireAsync(string sessionId)
    {
        Expired.Add(sessionId);
        Sessions[sessionId] = new SessionStatus("expired", "unpaid");
        return Task.CompletedTask;
    }

    public Task<RefundResult> RefundAsync(string sessionId, string idempotencyKey)
    {
        lock (_refundLock)
            RefundCalls.Add((sessionId, idempotencyKey));

        if (RefundException != null)
            throw RefundException;

        // derived from the key, like Stripe: the same key returns the same refund
        var refundId = $"re_test_{idempotencyKey}";

        return Task.FromResult(ShouldFailRefund
            ? new RefundResult(refundId, "failed")
            : new RefundResult(refundId, RefundStatusToReturn));
    }

    public Task<SessionStatus> GetSessionAsync(string sessionId)
    {
        if (SessionLookupException != null)
            throw SessionLookupException;

        return Task.FromResult(
            Sessions.TryGetValue(sessionId, out var status)
                ? status
                : new SessionStatus("open", "unpaid"));
    }
}
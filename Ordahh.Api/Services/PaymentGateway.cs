using Stripe;
using Stripe.Checkout;

namespace Ordahh.Api.Services;

public record PaymentLine(string Name, long UnitAmountCents, int Quantity);
public record PaymentSession(string SessionId, string Url);
public record RefundResult(string RefundId, string? Status);

// Stripe values: Status is open | complete | expired; PaymentStatus is paid | unpaid | no_payment_required
public record SessionStatus(string Status, string PaymentStatus);

public interface IPaymentGateway
{
    Task<PaymentSession> CreateCheckoutAsync(
        Guid trackingCode, IReadOnlyList<PaymentLine> lines,
        string successUrl, string cancelUrl, DateTime expiresAtUtc);

    Task ExpireAsync(string sessionId);

    Task<RefundResult> RefundAsync(string sessionId, string idempotencyKey);

    Task<SessionStatus> GetSessionAsync(string sessionId);
}

public class StripePaymentGateway : IPaymentGateway
{
    private readonly IConfiguration _config;

    public StripePaymentGateway(IConfiguration config)
    {
        _config = config;
    }

    // validated on use, not at startup, so the app still runs without a Stripe key
    private StripeClient Client()
    {
        var key = _config["Stripe:SecretKey"];
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("Stripe:SecretKey is not set.");
        if (!key.StartsWith("sk_test_") && !key.StartsWith("rk_test_"))
            throw new InvalidOperationException("Only Stripe test-mode keys are allowed in this demo.");
        return new StripeClient(key);
    }

    public async Task<PaymentSession> CreateCheckoutAsync(
        Guid trackingCode, IReadOnlyList<PaymentLine> lines,
        string successUrl, string cancelUrl, DateTime expiresAtUtc)
    {
        var options = new SessionCreateOptions
        {
            Mode = "payment",
            SuccessUrl = successUrl,
            CancelUrl = cancelUrl,
            ClientReferenceId = trackingCode.ToString(),
            ExpiresAt = expiresAtUtc,
            LineItems = lines.Select(l => new SessionLineItemOptions
            {
                Quantity = l.Quantity,
                PriceData = new SessionLineItemPriceDataOptions
                {
                    Currency = "usd",
                    UnitAmount = l.UnitAmountCents,
                    ProductData = new SessionLineItemPriceDataProductDataOptions { Name = l.Name }
                }
            }).ToList()
        };

        var session = await Client().V1.Checkout.Sessions.CreateAsync(options);
        return new PaymentSession(session.Id, session.Url);
    }

    public async Task ExpireAsync(string sessionId)
    {
        await Client().V1.Checkout.Sessions.ExpireAsync(sessionId);
    }

    public async Task<RefundResult> RefundAsync(string sessionId, string idempotencyKey)
    {
        var client = Client();

        var session = await client.V1.Checkout.Sessions.GetAsync(sessionId);

        if (string.IsNullOrWhiteSpace(session.PaymentIntentId))
            throw new InvalidOperationException("Checkout Session has no PaymentIntent.");

        var refund = await client.V1.Refunds.CreateAsync(
            new RefundCreateOptions
            {
                PaymentIntent = session.PaymentIntentId,
                Reason = "requested_by_customer"
            },
            new RequestOptions
            {
                IdempotencyKey = idempotencyKey
            });

        return new RefundResult(refund.Id, refund.Status);
    }

    public async Task<SessionStatus> GetSessionAsync(string sessionId)
    {
        var session = await Client().V1.Checkout.Sessions.GetAsync(sessionId);
        return new SessionStatus(session.Status ?? "", session.PaymentStatus ?? "");
    }
}
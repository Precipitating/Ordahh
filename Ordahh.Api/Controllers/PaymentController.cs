using Microsoft.AspNetCore.Mvc;
using Ordahh.Api.Services;
using Stripe;
using Stripe.Checkout;

namespace Ordahh.Api.Controllers;

[ApiController]
[Route("api/payments")]
public class PaymentsController : ControllerBase
{
    private readonly IConfiguration _config;
    private readonly PaymentService _payments;
    private readonly ILogger<PaymentsController> _logger;

    public PaymentsController(IConfiguration config, PaymentService payments, ILogger<PaymentsController> logger)
    {
        _config = config;
        _payments = payments;
        _logger = logger;
    }

    // open to the internet by design: its protection is the signature, not a login
    [HttpPost("webhook")]
    public async Task<IActionResult> Webhook()
    {
        var secret = _config["Stripe:WebhookSecret"];
        if (string.IsNullOrWhiteSpace(secret))
        {
            _logger.LogError("Stripe:WebhookSecret is not set");
            return StatusCode(StatusCodes.Status500InternalServerError);
        }

        // the signature is computed over the RAW body, so read it before anything parses it
        string json;
        using (var reader = new StreamReader(Request.Body))
            json = await reader.ReadToEndAsync();

        Stripe.Event stripeEvent;
        try
        {
            // the last argument stops a Stripe API-version mismatch from rejecting valid events
            var signature = Request.Headers["Stripe-Signature"].ToString();

            if (string.IsNullOrWhiteSpace(signature))
            {
                return BadRequest();
            }

            stripeEvent = EventUtility.ConstructEvent(json, signature, secret, 300, false);

            _logger.LogInformation("Stripe event {Type}, object is {ObjectType}",
                    stripeEvent.Type, stripeEvent.Data.Object?.GetType().Name ?? "null");
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Rejected a webhook with an invalid signature");
            return BadRequest();
        }

        try
        {
            if (stripeEvent.Data.Object is Session session)
            {
                switch (stripeEvent.Type)
                {
                    case "checkout.session.completed":
                        if (session.PaymentStatus == "paid")
                            await _payments.ConfirmPaidAsync(session.Id);
                        break;

                    case "checkout.session.expired":
                        await _payments.CancelUnpaidAsync(session.Id);
                        break;
                }
            }
            else if (stripeEvent.Data.Object is Stripe.Refund refund)
            {
                switch (stripeEvent.Type)
                {
                    case "refund.created":
                    case "refund.updated":
                        await _payments.UpdateRefundStatusAsync(
                            refund.Id,
                            refund.Status);
                        break;
                }
            }
        }
        catch (Exception e)
        {
            // a non-2xx makes Stripe retry later, which is safe because everything above is idempotent
            _logger.LogError(e, "Webhook processing failed for {EventType}", stripeEvent.Type);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }

        return Ok();   // events we don't handle are acknowledged and ignored
    }
}
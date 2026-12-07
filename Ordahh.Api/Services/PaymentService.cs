using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Ordahh.Api.Data;
using Ordahh.Api.Hubs;
using Ordahh.Api.Models;
using Stripe;
using System.Net;

namespace Ordahh.Api.Services;

public class PaymentService
{
    private readonly AppDBContext _db;
    private readonly IHubContext<OrdersHub> _staffHub;
    private readonly IHubContext<TrackingHub> _trackingHub;
    private readonly MenuNotifier _menu;
    private readonly ILogger<PaymentService> _logger;
    private readonly IPaymentGateway _gateway;

    public PaymentService(
        AppDBContext db,
        IHubContext<OrdersHub> staffHub,
        IHubContext<TrackingHub> trackingHub,
        MenuNotifier menu,
        ILogger<PaymentService> logger,
        IPaymentGateway gateway)
    {
        _db = db;
        _staffHub = staffHub;
        _trackingHub = trackingHub;
        _menu = menu;
        _logger = logger;
        _gateway = gateway;
    }

    private Task<Order?> LoadAsync(string sessionId) =>
        _db.Orders
            .AsNoTracking()
            .Include(o => o.Items).ThenInclude(oi => oi.MenuItem)
            .FirstOrDefaultAsync(o => o.PaymentRef == sessionId);

    // An audit write must never break a payment or a refund, so failures are logged and swallowed.
    private async Task RecordAsync(int orderId, string type, string actor, string? detail = null)
    {
        var ev = OrderEvent.Of(orderId, type, actor, detail);
        try
        {
            _db.OrderEvents.Add(ev);
            await _db.SaveChangesAsync();
        }
        catch (Exception e)
        {
            _db.Entry(ev).State = EntityState.Detached;   // not Clear(): the controller shares this context
            _logger.LogError(e, "Could not record {Type} for order {OrderId}", type, orderId);
        }
    }

    private static string? Short(string? s) => s is { Length: > 200 } ? s[..200] : s;

    // Stripe says the payment succeeded. Returns true only for the delivery that actually made the change.
    public async Task<bool> ConfirmPaidAsync(string sessionId)
    {
        var now = DateTime.UtcNow;

        // the claim: only one delivery can change PendingPayment -> Received
        var claimed = await _db.Orders
            .Where(o => o.PaymentRef == sessionId && o.Status == OrderStatus.PendingPayment)
            .ExecuteUpdateAsync(s => s
                .SetProperty(o => o.Status, OrderStatus.Received)
                .SetProperty(o => o.PaidAt, now));

        if (claimed == 0)
        {
            var existing = await _db.Orders
                .AsNoTracking()
                .FirstOrDefaultAsync(o => o.PaymentRef == sessionId);

            if (existing == null)
            {
                _logger.LogWarning("Payment confirmation for unknown session {SessionId}", sessionId);
                return false;
            }

            if (existing.Status == OrderStatus.Cancelled)
            {
                // Stripe confirmed payment after the order was cancelled.
                // Record the payment without changing the order status.
                var paidAtUpdated = await _db.Orders
                    .Where(o =>
                        o.Id == existing.Id &&
                        o.Status == OrderStatus.Cancelled &&
                        o.PaidAt == null)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(o => o.PaidAt, now));

                if (paidAtUpdated > 0)
                    await RecordAsync(existing.Id, OrderEventTypes.Paid, "stripe",
                        "Payment arrived after the order was cancelled");

                // Attempt the refund. This also retries if a previous
                // webhook delivery recorded payment but the refund failed.
                await RefundOrderAsync(existing.Id);

                // Refresh the tracking page with the latest refund information.
                var cancelledOrder = await LoadAsync(sessionId);

                try
                {
                    if (cancelledOrder != null)
                    {
                        await _trackingHub.Clients
                            .Group(TrackingHub.GroupName(cancelledOrder.TrackingCode))
                            .SendAsync("OrderStatusChanged", OrderMapping.ToTracking(cancelledOrder));
                    }
                }
                catch (Exception e)
                {
                    _logger.LogError(e, "Push failed for late payment on cancelled order {OrderId}", existing.Id);
                }

                return paidAtUpdated > 0;
            }

            return false;
        }

        // it's a real order now: tell staff, and the customer's tracking page
        var order = await LoadAsync(sessionId);
        await RecordAsync(order!.Id, OrderEventTypes.Paid, "stripe");

        try
        {
            await _staffHub.Clients.All.SendAsync("OrderCreated", OrderMapping.ToResponse(order));
            await _trackingHub.Clients
                .Group(TrackingHub.GroupName(order.TrackingCode))
                .SendAsync("OrderStatusChanged", OrderMapping.ToTracking(order));
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Push failed for paid order {OrderId}", order.Id);
        }

        return true;
    }

    // the session expired unpaid: cancel the order and give its stock back
    public async Task<bool> CancelUnpaidAsync(string sessionId)
    {
        await using var tx = await _db.Database.BeginTransactionAsync();

        // the claim comes first: a write first inside the transaction, and only one delivery wins
        var claimed = await _db.Orders
            .Where(o => o.PaymentRef == sessionId && o.Status == OrderStatus.PendingPayment)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Cancelled));

        if (claimed == 0)
            return false;   // leaving without Commit rolls back

        var lines = await _db.OrderItems
            .Where(oi => oi.Order!.PaymentRef == sessionId)
            .Select(oi => new { oi.MenuItemId, oi.Quantity })
            .ToListAsync();

        foreach (var line in lines)
        {
            await _db.MenuItems
                .Where(m => m.Id == line.MenuItemId && m.Stock != null)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Stock, m => m.Stock + line.Quantity));
        }

        await tx.CommitAsync();

        var order = await LoadAsync(sessionId);
        await RecordAsync(order!.Id, OrderEventTypes.PaymentExpired, "stripe", "Checkout session expired unpaid");

        try
        {
            await _trackingHub.Clients
                .Group(TrackingHub.GroupName(order.TrackingCode))
                .SendAsync("OrderStatusChanged", OrderMapping.ToTracking(order));
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Push failed for expired order {OrderId}", order.Id);
        }

        await _menu.NotifyAsync();   // the stock came back
        return true;
    }

    // Ask Stripe what really happened to a payment session that is still waiting,
    // and finish the job a missed webhook would have done.
    public async Task<ReconcileOutcome> ReconcileAsync(string sessionId)
    {
        var order = await _db.Orders
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.PaymentRef == sessionId);

        if (order == null) return ReconcileOutcome.NotFound;
        if (order.Status != OrderStatus.PendingPayment) return ReconcileOutcome.NotPending;

        SessionStatus session;
        try
        {
            session = await _gateway.GetSessionAsync(sessionId);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Could not look up checkout session {SessionId}", sessionId);
            return ReconcileOutcome.StripeUnavailable;
        }

        if (session.PaymentStatus == "paid")
        {
            await ConfirmPaidAsync(sessionId);
            return ReconcileOutcome.Paid;
        }

        if (session.Status == "expired")
        {
            await CancelUnpaidAsync(sessionId);
            return ReconcileOutcome.Expired;
        }

        // our window has passed but Stripe still shows the session open: close it, then cancel
        if (session.Status == "open" &&
            order.PaymentExpiresAt is { } expiresAt &&
            expiresAt < DateTime.UtcNow)
        {
            try
            {
                await _gateway.ExpireAsync(sessionId);
            }
            catch (Exception e)
            {
                // most likely the customer paid a moment ago; the next run sees the real state
                _logger.LogWarning(e, "Could not expire checkout session {SessionId}", sessionId);
                return ReconcileOutcome.StripeUnavailable;
            }

            await CancelUnpaidAsync(sessionId);
            return ReconcileOutcome.Expired;
        }

        return ReconcileOutcome.StillOpen;
    }

    // Stripe says the refund succeeded or failed. Returns true only for the delivery that actually made the change.
    // If the refund is still in progress, the order is updated but this method returns false.
    public async Task<bool> RefundOrderAsync(int orderId, string actor = "system")
    {
        var order = await _db.Orders
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == orderId);

        if (order == null) return false;

        if (order.Status != OrderStatus.Cancelled ||
            order.PaidAt == null ||
            string.IsNullOrWhiteSpace(order.PaymentRef))
            return false;

        if (order.RefundStatus == RefundStatuses.Succeeded) return true;
        if (!RefundStatuses.CanRetry(order.RefundId, order.RefundStatus)) return false;

        var retryNumber = order.RefundRetryCount + 1;
        var idempotencyKey = $"refund-{order.TrackingCode}-{retryNumber}";

        try
        {
            var refund = await _gateway.RefundAsync(order.PaymentRef, idempotencyKey);

            // a refund that exists but reports no status is treated as still in progress
            var status = refund.Status ?? RefundStatuses.Pending;

            var refundedAt = status == RefundStatuses.Succeeded
                ? DateTime.UtcNow
                : (DateTime?)null;

            var updated = await _db.Orders
                .Where(o =>
                    o.Id == orderId &&
                    o.Status == OrderStatus.Cancelled &&
                    o.PaidAt != null &&
                    o.RefundStatus != RefundStatuses.Succeeded)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.RefundId, refund.RefundId)
                    .SetProperty(o => o.RefundStatus, status)
                    .SetProperty(o => o.RefundedAt, refundedAt)
                    .SetProperty(o => o.RefundRetryCount, retryNumber));

            if (updated > 0)
                await RecordAsync(orderId, OrderEventTypes.RefundRequested, actor,
                    $"{refund.RefundId} is {status} (attempt {retryNumber})");

            return updated > 0 ||
                await _db.Orders.AnyAsync(o => o.Id == orderId && o.RefundId != null);
        }
        catch (StripeException e) when (e.StripeError != null && e.HttpStatusCode != HttpStatusCode.Conflict)
        {
            // Stripe answered with an error and stored it under this key,
            // so the next attempt needs a fresh key
            await _db.Orders
                .Where(o => o.Id == orderId && o.RefundRetryCount < retryNumber)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.RefundRetryCount, retryNumber));

            _logger.LogError(e, "Stripe rejected the refund for order {OrderId}", orderId);
            await RecordAsync(orderId, OrderEventTypes.RefundError, actor,
                Short(e.StripeError?.Message) ?? "Stripe rejected the refund");
            return false;
        }
        catch (Exception e)
        {
            // no answer from Stripe (network, our own exception): keep the same key
            _logger.LogError(e, "Refund failed for order {OrderId}", orderId);
            await RecordAsync(orderId, OrderEventTypes.RefundError, actor,
                "No answer from Stripe; a retry reuses the same key");
            return false;
        }
    }

    public async Task UpdateRefundStatusAsync(string refundId, string? status)
    {
        if (string.IsNullOrWhiteSpace(refundId) || string.IsNullOrWhiteSpace(status))
            return;

        if (!await _db.Orders.AnyAsync(o => o.RefundId == refundId))
            throw new InvalidOperationException(
                $"Refund {refundId} is not stored on an order yet; let Stripe retry.");

        var open = _db.Orders.Where(o =>
            o.RefundId == refundId &&
            (o.RefundStatus == null ||
             (o.RefundStatus != RefundStatuses.Succeeded &&
              o.RefundStatus != RefundStatuses.Failed &&
              o.RefundStatus != RefundStatuses.Canceled)));

        int changed;
        if (status == RefundStatuses.Succeeded)
        {
            var now = DateTime.UtcNow;
            changed = await open.ExecuteUpdateAsync(s => s
                .SetProperty(o => o.RefundStatus, status)
                .SetProperty(o => o.RefundedAt, o => o.RefundedAt ?? now));
        }
        else
        {
            changed = await open.ExecuteUpdateAsync(s => s
                .SetProperty(o => o.RefundStatus, status));
        }

        if (changed > 0)
        {
            var orderId = await _db.Orders
                .Where(o => o.RefundId == refundId)
                .Select(o => o.Id)
                .FirstAsync();

            await RecordAsync(orderId, OrderEventTypes.RefundUpdated, "stripe",
                $"Refund {refundId} is now {status}");
            await PushRefundChangeAsync(refundId);
        }
    }

    private async Task PushRefundChangeAsync(string refundId)
    {
        var order = await _db.Orders
            .AsNoTracking()
            .Include(o => o.Items).ThenInclude(oi => oi.MenuItem)
            .FirstOrDefaultAsync(o => o.RefundId == refundId);

        if (order == null) return;

        try
        {
            await _staffHub.Clients.All.SendAsync("StatusUpdated", OrderMapping.ToResponse(order));
            await _trackingHub.Clients
                .Group(TrackingHub.GroupName(order.TrackingCode))
                .SendAsync("OrderStatusChanged", OrderMapping.ToTracking(order));
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Push failed for refund {RefundId}", refundId);
        }
    }
}
public enum ReconcileOutcome
{
    NotFound,
    NotPending,
    Paid,
    Expired,
    StillOpen,
    StripeUnavailable
}
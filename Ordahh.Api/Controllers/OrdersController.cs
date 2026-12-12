using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Ordahh.Api.Data;
using Ordahh.Api.Dtos;
using Ordahh.Api.Hubs;
using Ordahh.Api.Models;
using Ordahh.Api.Services;
using System.Security.Claims;

namespace Ordahh.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class OrdersController : ControllerBase
{
    private readonly AppDBContext _db;
    private readonly IHubContext<OrdersHub> _hub;
    private readonly IHubContext<TrackingHub> _trackingHub;
    private readonly ILogger<OrdersController> _logger;
    private readonly MenuNotifier _menu;
    private readonly IPaymentGateway _payments;
    private readonly PaymentService _paymentService;
    private readonly IConfiguration _config;

    private readonly DiscountService _discounts;

    public OrdersController(
        AppDBContext db,
        IHubContext<OrdersHub> hub,
        IHubContext<TrackingHub> trackingHub,
        ILogger<OrdersController> logger,
        MenuNotifier menu,
        PaymentService paymentService,
        IPaymentGateway payments,
        IConfiguration config,
        DiscountService discountService)
    {
        _db = db;
        _hub = hub;
        _trackingHub = trackingHub;
        _logger = logger;
        _menu = menu;
        _payments = payments;
        _paymentService = paymentService;
        _config = config;
        _discounts = discountService;
    }

    private static readonly Dictionary<OrderStatus, OrderStatus[]> AllowedMoves = new()
    {
        [OrderStatus.Received] = new[] { OrderStatus.Preparing, OrderStatus.Cancelled },
        [OrderStatus.Preparing] = new[] { OrderStatus.Completed, OrderStatus.Cancelled },
        [OrderStatus.Completed] = Array.Empty<OrderStatus>(),
        [OrderStatus.Cancelled] = Array.Empty<OrderStatus>(),
        [OrderStatus.PendingPayment] = Array.Empty<OrderStatus>()
    };

    // who is acting, for the audit log
    private string Actor =>
        User.Identity?.Name
        ?? User.FindFirst("name")?.Value
        ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value
        ?? "staff";

    private static OrderResponse ToResponse(Order o) => OrderMapping.ToResponse(o);
    private static TrackingResponse ToTracking(Order o) => OrderMapping.ToTracking(o);

    private Task<Order?> FindByKeyAsync(string key) =>
        _db.Orders
            .AsNoTracking()
            .Include(o => o.Items).ThenInclude(oi => oi.MenuItem)
            .FirstOrDefaultAsync(o => o.IdempotencyKey == key);

    private async Task AbandonAsync(PaymentSession? payment)
    {
        if (payment == null) return;
        try { await _payments.ExpireAsync(payment.SessionId); }
        catch (Exception e) { _logger.LogWarning(e, "Could not expire checkout session {SessionId}", payment.SessionId); }
    }

    [Authorize(Roles = "Staff")]
    [HttpPatch("{id}/status")]
    public async Task<IActionResult> UpdateStatus(int id, UpdateOrderStatusRequest request)
    {
        if (!Enum.IsDefined(request.Status))
            return BadRequest("Unknown status.");

        string? reason = null, note = null;
        if (request.Status == OrderStatus.Cancelled)
        {
            reason = request.Reason?.Trim();
            note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();

            if (reason == null || !CancelReasons.Labels.ContainsKey(reason))
                return BadRequest("Choose a reason for the cancellation.");
            if (reason == CancelReasons.Other && (note == null || note.Length < 3))
                return BadRequest("Add a short note when the reason is Other.");
            if (note is { Length: > 300 })
                return BadRequest("The note can be at most 300 characters.");
        }

        var order = await _db.Orders
            .Include(o => o.Items)
            .ThenInclude(oi => oi.MenuItem)
            .FirstOrDefaultAsync(o => o.Id == id);

        if (order == null)
            return NotFound();

        if (!AllowedMoves[order.Status].Contains(request.Status))
            return Conflict($"Cannot move an order from {order.Status} to {request.Status}.");

        if (request.Status == OrderStatus.Cancelled)
        {
            var previous = order.Status;   // Received or Preparing; AllowedMoves already checked

            await using var tx = await _db.Database.BeginTransactionAsync();

            // Claim the cancellation. If staff moved the order on in the meantime, nothing matches.
            var claimed = await _db.Orders
                .Where(o => o.Id == id && o.Status == previous)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Cancelled));

            if (claimed == 0)
                return Conflict("This order was already changed by someone else.");   // rolls back

            // Give the quantities back, only for items whose stock is tracked
            foreach (var line in order.Items)
            {
                await _db.MenuItems
                    .Where(m => m.Id == line.MenuItemId && m.Stock != null)
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.Stock, m => m.Stock + line.Quantity));
            }

            var detail = $"{previous} to {OrderStatus.Cancelled}. Reason: {CancelReasons.Labels[reason!]}";
            if (note != null) detail += $". Note: {note}";

            _db.OrderEvents.Add(OrderEvent.Of(id, OrderEventTypes.StatusChanged, Actor, detail, reason));
            await _db.SaveChangesAsync();

            await tx.CommitAsync();

            // Refund if the order was paid. Unpaid orders and missing PaymentRef are handled safely.
            await _paymentService.RefundOrderAsync(id, Actor);

            // Refresh so the response has the latest status and refund information
            await _db.Entry(order).ReloadAsync();

            await _menu.NotifyAsync();
        }
        else
        {
            var from = order.Status;
            order.Status = request.Status;
            if (request.Status == OrderStatus.Completed)
                order.CompletedAt = DateTime.UtcNow;

            _db.OrderEvents.Add(OrderEvent.Of(id, OrderEventTypes.StatusChanged, Actor,
                $"{from} to {request.Status}"));
            await _db.SaveChangesAsync();
        }

        var response = ToResponse(order);

        // the change is saved, so a failed push must not turn this into a 500
        try
        {
            await _hub.Clients.All.SendAsync("StatusUpdated", response);

            await _trackingHub.Clients
                .Group(TrackingHub.GroupName(order.TrackingCode))
                .SendAsync("OrderStatusChanged", ToTracking(order));
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Push failed for order {OrderId}", order.Id);
        }

        return Ok(response);
    }

    [Authorize(Roles = "Staff")]
    [HttpPost("{id}/refund")]
    public async Task<IActionResult> RetryRefund(int id)
    {
        var order = await _db.Orders
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == id);

        if (order == null)
            return NotFound();

        if (order.Status != OrderStatus.Cancelled ||
            order.PaidAt == null ||
            string.IsNullOrWhiteSpace(order.PaymentRef))
        {
            return Conflict("This order is not eligible for a refund.");
        }

        // A successful refund must never be repeated
        if (!RefundStatuses.CanRetry(order.RefundId, order.RefundStatus))
            return Conflict("A refund has already been submitted or completed.");

        var success = await _paymentService.RefundOrderAsync(id, Actor);

        if (!success)
            return StatusCode(502, "The refund failed. Please try again.");

        var updatedOrder = await _db.Orders
            .AsNoTracking()
            .FirstAsync(o => o.Id == id);

        return Ok(new
        {
            updatedOrder.RefundId,
            updatedOrder.RefundedAt
        });
    }

    [HttpGet("track/{code:guid}")]
    public async Task<IActionResult> Track(Guid code)
    {
        var order = await _db.Orders
            .Include(o => o.Items)
            .ThenInclude(oi => oi.MenuItem)
            .FirstOrDefaultAsync(o => o.TrackingCode == code);

        if (order == null)
            return NotFound();

        return Ok(ToTracking(order));
    }

    [EnableRateLimiting("orders")]
    [HttpPost]
    public async Task<IActionResult> CreateOrder(CreateOrderRequest request)
    {
        // 0. Idempotency: a retry of the same checkout must not create a second order
        string? idempotencyKey = null;
        var rawKey = Request.Headers["Idempotency-Key"].ToString().Trim();
        if (rawKey.Length > 0)
        {
            if (!Guid.TryParse(rawKey, out var parsedKey))
                return BadRequest("Idempotency-Key must be a GUID.");

            idempotencyKey = parsedKey.ToString();   // normalized, so upper and lower case match

            var previous = await FindByKeyAsync(idempotencyKey);
            if (previous != null)
                return Ok(ToResponse(previous));
        }

        // 1. Merge duplicate lines: one entry per menu item, quantities added
        var lines = request.Items
            .GroupBy(i => i.MenuItemId)
            .Select(g => new { MenuItemId = g.Key, Quantity = g.Sum(i => i.Quantity) })
            .ToList();

        if (lines.Any(l => l.Quantity > 10))
            return BadRequest("You can order at most 10 of any one item.");

        // 2. Load the requested menu items in ONE query
        var ids = lines.Select(l => l.MenuItemId).ToList();
        var menuItems = await _db.MenuItems
            .Include(m => m.Category)
            .Where(mi => ids.Contains(mi.Id))
            .ToListAsync();

        // 3. Validate
        var missing = ids.Except(menuItems.Select(m => m.Id)).ToList();
        if (missing.Count > 0)
            return BadRequest($"Menu items not found: {string.Join(", ", missing)}");

        var archived = menuItems
            .Where(m => m.IsArchived || (m.Category?.IsArchived ?? false))
            .Select(m => m.Name)
            .ToList();
        if (archived.Count > 0)
            return BadRequest($"These items are no longer on the menu: {string.Join(", ", archived)}");

        var unavailable = menuItems.Where(m => !m.IsAvailable).Select(m => m.Name).ToList();
        if (unavailable.Count > 0)
            return BadRequest($"Currently unavailable: {string.Join(", ", unavailable)}");

        // a friendly message; the atomic update below is the real guard
        var shortLines = lines
            .Select(l => new { Item = menuItems.First(m => m.Id == l.MenuItemId), l.Quantity })
            .Where(x => x.Item.Stock != null && x.Item.Stock < x.Quantity)
            .Select(x => x.Item.Stock == 0
                ? $"{x.Item.Name} is sold out"
                : $"{x.Item.Name} (only {x.Item.Stock} left)")
            .ToList();
        if (shortLines.Count > 0)
            return BadRequest($"Not enough stock: {string.Join("; ", shortLines)}");

        // 4. Price every line from DATABASE prices, with the best active discount applied
        var activeDiscounts = await _discounts.GetActiveAsync(DateTime.UtcNow);
        var quotes = menuItems.ToDictionary(
            m => m.Id,
            m => DiscountService.Quote(m.Price, m.Id, m.CategoryId, activeDiscounts));

        // the customer must only be charged prices they have seen
        if (request.Items.Any(i => i.ExpectedUnitPrice != null
                                   && i.ExpectedUnitPrice != quotes[i.MenuItemId].UnitPrice))
            return Conflict("Some prices have changed. Please review your cart and try again.");

        var order = new Order
        {
            CustomerId = User.GetCustomerId(),   // null for guests
            CreatedAt = DateTime.UtcNow,
            Status = OrderStatus.Received,
            IdempotencyKey = idempotencyKey,
            OrderType = request.OrderType!.Value,
            TableLabel = request.OrderType == OrderType.DineIn
                ? request.TableLabel!.Trim().ToUpperInvariant()
                : null,
            CustomerName = string.IsNullOrWhiteSpace(request.CustomerName)
                ? null
                : request.CustomerName.Trim()
        };

        foreach (var line in lines)
        {
            var quote = quotes[line.MenuItemId];
            order.Items.Add(new OrderItem
            {
                MenuItemId = line.MenuItemId,
                Quantity = line.Quantity,
                UnitPrice = quote.UnitPrice,
                OriginalUnitPrice = quote.OriginalPrice,
                DiscountName = quote.DiscountName
            });
        }

        order.Total = order.Items.Sum(oi => oi.UnitPrice * oi.Quantity);

        var names = menuItems.ToDictionary(m => m.Id, m => m.Name);

        // 4b. Online payment: create the Stripe session BEFORE touching stock,
        //     so a Stripe failure leaves nothing to undo
        PaymentSession? payment = null;
        var payOnline = _config.GetValue("Payments:RequireOnline", true) || request.PayOnline;
        if (payOnline)
        {
            order.Status = OrderStatus.PendingPayment;
            order.PaymentExpiresAt = DateTime.UtcNow.AddMinutes(31);   // Stripe wants at least 30 minutes ahead

            var baseUrl = (_config["Frontend:BaseUrl"] ?? "http://localhost:5173").TrimEnd('/');
            var trackUrl = $"{baseUrl}/track/{order.TrackingCode}";
            var paymentLines = order.Items
                .Select(oi => new PaymentLine(
                    oi.DiscountName != null
                        ? $"{names[oi.MenuItemId]} ({oi.DiscountName})"
                        : names[oi.MenuItemId],
                    (long)Math.Round(oi.UnitPrice * 100m, MidpointRounding.AwayFromZero),
                    oi.Quantity))
                .ToList();

            try
            {
                payment = await _payments.CreateCheckoutAsync(
                    order.TrackingCode, paymentLines, trackUrl, trackUrl, order.PaymentExpiresAt.Value);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not create a checkout session");
                return StatusCode(StatusCodes.Status502BadGateway,
                    "Online payment is unavailable right now.");
            }

            order.PaymentRef = payment.SessionId;
            order.PaymentUrl = payment.Url;
        }

        // 5. Take the stock and save the order in ONE transaction (reads all happen above)
        await using var tx = await _db.Database.BeginTransactionAsync();

        foreach (var line in lines)
        {
            var item = menuItems.First(m => m.Id == line.MenuItemId);
            if (item.Stock == null) continue;

            var changed = await _db.MenuItems
                .Where(m => m.Id == item.Id && m.Stock != null && m.Stock >= line.Quantity)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Stock, m => m.Stock - line.Quantity));

            if (changed == 0)
            {
                await AbandonAsync(payment);   // the session is unpaid, so close it
                return Conflict($"Stock for {item.Name} changed while you were ordering. Please check your cart and try again.");
            }
        }

        try
        {
            _db.Orders.Add(order);
            await _db.SaveChangesAsync();

            _db.OrderEvents.Add(OrderEvent.Of(order.Id, OrderEventTypes.Created, "customer",
                order.Status == OrderStatus.PendingPayment ? "Awaiting payment" : null));
            await _db.SaveChangesAsync();

            await tx.CommitAsync();
        }
        catch (DbUpdateException) when (idempotencyKey != null)
        {
            await tx.RollbackAsync();
            _db.ChangeTracker.Clear();
            await AbandonAsync(payment);

            var winner = await FindByKeyAsync(idempotencyKey);
            if (winner != null)
                return Ok(ToResponse(winner));

            throw;
        }

        await _menu.NotifyAsync();   // stock changed

        var response = new OrderResponse
        {
            Id = order.Id,
            CreatedAt = order.CreatedAt,
            Status = order.Status,
            Total = order.Total,
            TrackingCode = order.TrackingCode,
            PaymentUrl = order.PaymentUrl,
            Items = order.Items.Select(oi => new OrderItemResponse
            {
                Name = names[oi.MenuItemId],
                MenuItemId = oi.MenuItemId,
                Quantity = oi.Quantity,
                UnitPrice = oi.UnitPrice,
                OriginalUnitPrice = oi.OriginalUnitPrice,
                DiscountName = oi.DiscountName
            }).ToList(),
            OrderType = order.OrderType,
            TableLabel = order.TableLabel,
            CustomerName = order.CustomerName,
        };

        // staff only hear about an order once it's real; an unpaid one waits for its webhook
        if (order.Status == OrderStatus.Received)
        {
            try
            {
                await _hub.Clients.All.SendAsync("OrderCreated", response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Push failed for order {OrderId}", order.Id);
            }
        }

        return Ok(response);
    }

    [Authorize(Roles = "Staff")]
    [HttpGet]
    public async Task<IActionResult> GetOrders([FromQuery] int closedLimit = 30)
    {
        closedLimit = Math.Clamp(closedLimit, 0, 200);

        var active = await _db.Orders
            .Include(o => o.Items).ThenInclude(oi => oi.MenuItem)
            .Where(o => o.Status == OrderStatus.Received || o.Status == OrderStatus.Preparing)
            .ToListAsync();

        var closed = await _db.Orders
            .Include(o => o.Items).ThenInclude(oi => oi.MenuItem)
            .Where(o => o.Status == OrderStatus.Completed || o.Status == OrderStatus.Cancelled)
            .OrderByDescending(o => o.CreatedAt)
            .Take(closedLimit)
            .ToListAsync();

        var response = active.Concat(closed)
            .OrderByDescending(o => o.CreatedAt)
            .Select(ToResponse)
            .ToList();

        return Ok(response);
    }
}
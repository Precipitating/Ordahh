using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Ordahh.Api.Data;
using Ordahh.Api.Dtos;
using Ordahh.Api.Models;
using Ordahh.Api.Services;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
namespace Ordahh.Api.Controllers;

public class OrderHistoryQuery
{
    public string? Search { get; set; }
    public OrderStatus? Status { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public bool? Paid { get; set; }
    public string? Refund { get; set; }   // none | succeeded | needs-action
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 25;
}

[ApiController]
[Authorize(Roles = "Staff")]
[Route("api/staff")]
public class StaffOrdersController : ControllerBase
{
    private static readonly Regex GuidPattern =
        new(@"[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}", RegexOptions.Compiled);

    // One definition of "needs a refund", matching RefundStatuses.CanRetry:
    // paid and cancelled, and either no refund exists yet or the last one failed or was cancelled.
    // An order that already has a RefundId in any other state is NOT listed, because a retry
    // would be refused. Keep this expression and NeedsRefundNow identical.
    private static readonly Expression<Func<Order, bool>> NeedsRefundExpr = o =>
        o.Status == OrderStatus.Cancelled &&
        o.PaidAt != null &&
        (o.RefundId == null ||
         o.RefundStatus == RefundStatuses.Failed ||
         o.RefundStatus == RefundStatuses.Canceled);

    private static bool NeedsRefundNow(OrderStatus status, DateTime? paidAt, string? refundId, string? refundStatus) =>
        status == OrderStatus.Cancelled &&
        paidAt != null &&
        (refundId == null ||
         refundStatus == RefundStatuses.Failed ||
         refundStatus == RefundStatuses.Canceled);

    private readonly AppDBContext _db;
    private readonly PaymentService _payments;

    public StaffOrdersController(AppDBContext db, PaymentService payments)
    {
        _db = db;
        _payments = payments;
    }



    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    private static DateTime? Utc(DateTime? d) => d.HasValue ? Utc(d.Value) : null;

    // escape LIKE wildcards so a search for "50%" means 50%
    private static string Like(string s) =>
        "%" + s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";


    [HttpPost("orders/{id:int}/reconcile")]
    public async Task<IActionResult> Reconcile(int id)
    {
        var order = await _db.Orders.AsNoTracking()
            .Where(o => o.Id == id)
            .Select(o => new { o.Status, o.PaymentRef })
            .FirstOrDefaultAsync();

        if (order == null) return NotFound();

        if (order.Status != OrderStatus.PendingPayment || string.IsNullOrWhiteSpace(order.PaymentRef))
            return Conflict("This order is not waiting for a payment.");

        var outcome = await _payments.ReconcileAsync(order.PaymentRef);

        return Ok(new { outcome = outcome.ToString() });
    }

    [HttpGet("orders")]
    public async Task<IActionResult> History([FromQuery] OrderHistoryQuery q)
    {
        IQueryable<Order> query = _db.Orders.AsNoTracking();

        if (q.Status is { } status)
            query = query.Where(o => o.Status == status);

        if (q.From is { } fromDate)
        {
            var start = Utc(fromDate.Date);
            query = query.Where(o => o.CreatedAt >= start);
        }

        if (q.To is { } toDate)
        {
            var end = Utc(toDate.Date.AddDays(1));
            query = query.Where(o => o.CreatedAt < end);
        }

        if (q.Paid == true) query = query.Where(o => o.PaidAt != null);
        if (q.Paid == false) query = query.Where(o => o.PaidAt == null);

        switch (q.Refund)
        {
            case "none":
                query = query.Where(o => o.RefundId == null);
                break;
            case "succeeded":
                query = query.Where(o => o.RefundStatus == RefundStatuses.Succeeded);
                break;
            case "needs-action":
                query = query.Where(NeedsRefundExpr);
                break;
        }

        var s = q.Search?.Trim();
        if (!string.IsNullOrEmpty(s))
        {
            var guid = GuidPattern.Match(s);
            if (guid.Success && Guid.TryParse(guid.Value, out var code))
            {
                query = query.Where(o => o.TrackingCode == code);   // also matches a pasted /track/<code> link
            }
            else if (int.TryParse(s.TrimStart('#'), out var id))
            {
                var table = s.TrimStart('#').ToUpperInvariant();
                query = query.Where(o => o.Id == id || o.TableLabel == table);
            }
            else if (s.StartsWith("cs_", StringComparison.Ordinal))
            {
                query = query.Where(o => o.PaymentRef == s);
            }
            else if (s.StartsWith("re_", StringComparison.Ordinal))
            {
                query = query.Where(o => o.RefundId == s);
            }
            else
            {
                var like = Like(s);
                query = query.Where(o =>
                    EF.Functions.Like(o.CustomerName!, like, "\\") ||
                    EF.Functions.Like(o.TableLabel!, like, "\\"));
            }
        }

        var total = await query.CountAsync();
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 5, 100);

        var items = await SummariesAsync(query, (page - 1) * size, size);

        return Ok(new PagedResult<OrderSummaryDto>(items, total, page, size));
    }

    [HttpGet("orders/{id:int}")]
    public async Task<IActionResult> Detail(int id)
    {
        var o = await _db.Orders.AsNoTracking()
            .Include(x => x.Items).ThenInclude(i => i.MenuItem)
            .FirstOrDefaultAsync(x => x.Id == id);

        if (o == null) return NotFound();

        var events = await _db.OrderEvents.AsNoTracking()
            .Where(e => e.OrderId == id)
            .OrderBy(e => e.At).ThenBy(e => e.Id)
            .ToListAsync();

        var timeline = events
            .Select(e => new TimelineEntryDto(Utc(e.At), e.Type, e.Actor, e.Detail))
            .ToList();

        var reconstructed = false;
        if (timeline.Count == 0)
        {
            // an order from before the audit log existed: rebuild what the timestamps allow
            reconstructed = true;
            timeline.Add(new TimelineEntryDto(Utc(o.CreatedAt), OrderEventTypes.Created, "customer", null));
            if (o.PaidAt != null)
                timeline.Add(new TimelineEntryDto(Utc(o.PaidAt.Value), OrderEventTypes.Paid, "stripe", null));
            if (o.CompletedAt != null)
                timeline.Add(new TimelineEntryDto(Utc(o.CompletedAt.Value), OrderEventTypes.StatusChanged, "staff", "Completed"));
            if (o.RefundedAt != null)
                timeline.Add(new TimelineEntryDto(Utc(o.RefundedAt.Value), OrderEventTypes.RefundUpdated, "stripe", o.RefundId));
            timeline = timeline.OrderBy(t => t.At).ToList();
        }

        var others = new List<RelatedOrderDto>();
        if (!string.IsNullOrWhiteSpace(o.CustomerName))
        {
            var key = o.CustomerName.Trim().ToLower();
            var rows = await _db.Orders.AsNoTracking()
                .Where(x => x.Id != o.Id && x.CustomerName != null && x.CustomerName.ToLower() == key)
                .OrderByDescending(x => x.CreatedAt).Take(10)
                .Select(x => new { x.Id, x.CreatedAt, x.Status, x.Total })
                .ToListAsync();

            others = rows.Select(x => new RelatedOrderDto(x.Id, Utc(x.CreatedAt), x.Status, x.Total)).ToList();
        }

        var dto = new OrderDetailDto(
            o.Id, o.TrackingCode, Utc(o.CreatedAt), o.Status, o.OrderType,
            o.TableLabel, o.CustomerName, o.Total,
            Utc(o.PaidAt), Utc(o.CompletedAt), o.PaymentRef,
            o.RefundId, o.RefundStatus, Utc(o.RefundedAt), o.RefundRetryCount,
            o.Items.Select(i => new OrderItemResponse
            {
                Name = i.MenuItem?.Name ?? "Unknown",
                MenuItemId = i.MenuItemId,
                Quantity = i.Quantity,
                UnitPrice = i.UnitPrice
            }).ToList(),
            timeline, reconstructed, others);

        return Ok(dto);
    }

    [HttpGet("attention")]
    public async Task<IActionResult> Attention()
    {
        var staleCutoff = DateTime.UtcNow.AddMinutes(-10);

        // paid, cancelled, and a retry would actually be accepted
        var needsRefund = await SummariesAsync(
            _db.Orders.AsNoTracking().Where(NeedsRefundExpr), 0, 100);

        // Stripe accepted the refund but hasn't finished it
        var inFlight = await SummariesAsync(_db.Orders.AsNoTracking().Where(o =>
            o.RefundStatus == RefundStatuses.Pending ||
            o.RefundStatus == RefundStatuses.RequiresAction), 0, 100);

        // the payment window ended but nothing arrived to confirm or expire the order
        var stale = await SummariesAsync(_db.Orders.AsNoTracking().Where(o =>
            o.Status == OrderStatus.PendingPayment &&
            o.PaymentExpiresAt != null &&
            o.PaymentExpiresAt < staleCutoff), 0, 100);

        return Ok(new AttentionDto(needsRefund, inFlight, stale));
    }

    private static async Task<List<OrderSummaryDto>> SummariesAsync(IQueryable<Order> query, int skip, int take)
    {
        var rows = await query
            .OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id)
            .Skip(skip).Take(take)
            .Select(o => new
            {
                o.Id,
                o.CreatedAt,
                o.Status,
                o.OrderType,
                o.TableLabel,
                o.CustomerName,
                o.Total,
                o.PaidAt,
                o.RefundId,
                o.RefundStatus,
                o.RefundedAt,
                ItemCount = o.Items.Sum(i => i.Quantity)
            })
            .ToListAsync();

        return rows.Select(r => new OrderSummaryDto(
            r.Id, Utc(r.CreatedAt), r.Status, r.OrderType, r.TableLabel, r.CustomerName,
            r.Total, Utc(r.PaidAt), r.RefundStatus, Utc(r.RefundedAt), r.ItemCount,
            NeedsRefundNow(r.Status, r.PaidAt, r.RefundId, r.RefundStatus))).ToList();
    }
}
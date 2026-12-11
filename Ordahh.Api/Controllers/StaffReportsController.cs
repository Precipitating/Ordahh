using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Ordahh.Api.Data;
using Ordahh.Api.Dtos;
using Ordahh.Api.Models;

namespace Ordahh.Api.Controllers;

// Change Roles to "Manager" once that role exists, so only managers see staff-level reports.
[ApiController]
[Authorize(Roles = "Staff")]
[Route("api/staff/reports")]
public class StaffReportsController : ControllerBase
{
    private static readonly string[] NonStaffActors = { "customer", "stripe", "system" };

    private static readonly string[] ActivityTypes =
    {
        OrderEventTypes.StatusChanged,
        OrderEventTypes.RefundRequested,
        OrderEventTypes.RefundError
    };

    private const int MaxActivityEvents = 20000;

    private readonly AppDBContext _db;

    public StaffReportsController(AppDBContext db) => _db = db;

    private sealed record DateRange(DateTime FromDate, DateTime ToDate, DateTime StartUtc, DateTime EndUtc);

    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    // The browser sends its UTC offset so "a day" means the staff's local day.
    // A single offset is used for the whole range, so days either side of a clock change can be an hour off.
    private static DateRange? ParseRange(DateTime? rangeFrom, DateTime? rangeTo, int offsetMinutes, out string? error)
    {
        offsetMinutes = Math.Clamp(offsetMinutes, -840, 840);
        var today = DateTime.UtcNow.AddMinutes(offsetMinutes).Date;
        var fromDate = (rangeFrom ?? today.AddDays(-6)).Date;
        var toDate = (rangeTo ?? today).Date;

        if (toDate < fromDate)
        {
            error = "The end date is before the start date.";
            return null;
        }

        if ((toDate - fromDate).TotalDays > 366)
        {
            error = "Choose a range of at most one year.";
            return null;
        }

        error = null;
        return new DateRange(
            fromDate,
            toDate,
            Utc(fromDate.AddMinutes(-offsetMinutes)),
            Utc(toDate.AddDays(1).AddMinutes(-offsetMinutes)));
    }

    [HttpGet("activity")]
    public async Task<IActionResult> Activity(
        [FromQuery(Name = "from")] DateTime? rangeFrom,
        [FromQuery(Name = "to")] DateTime? rangeTo,
        [FromQuery] int offsetMinutes = 0)
    {
        var range = ParseRange(rangeFrom, rangeTo, offsetMinutes, out var error);
        if (range == null) return BadRequest(error);

        var start = range.StartUtc;
        var end = range.EndUtc;

        var events = await (
            from e in _db.OrderEvents.AsNoTracking()
            join o in _db.Orders.AsNoTracking() on e.OrderId equals o.Id
            where e.At >= start && e.At < end
                && ActivityTypes.Contains(e.Type)
                && !NonStaffActors.Contains(e.Actor)
            select new { e.OrderId, e.At, e.Type, e.Actor, e.Detail, e.Reason, o.Total })
            .Take(MaxActivityEvents)
            .ToListAsync();

        var staff = events
            .GroupBy(e => e.Actor)
            .Select(g =>
            {
                // only cancellations carry a reason
                var cancels = g.Where(e => e.Type == OrderEventTypes.StatusChanged && e.Reason != null).ToList();

                return new StaffActivityDto(
                    Actor: g.Key,
                    Completed: g.Count(e =>
                        e.Type == OrderEventTypes.StatusChanged && e.Reason == null &&
                        e.Detail != null && e.Detail.EndsWith("to Completed")),
                    Cancelled: cancels.Count,
                    CancelledAfterPreparing: cancels.Count(e =>
                        e.Detail != null && e.Detail.StartsWith("Preparing to Cancelled")),
                    CancelledValue: cancels.Sum(e => e.Total),
                    RefundsRequested: g.Count(e => e.Type == OrderEventTypes.RefundRequested),
                    RefundErrors: g.Count(e => e.Type == OrderEventTypes.RefundError),
                    Reasons: cancels.GroupBy(e => e.Reason!).ToDictionary(r => r.Key, r => r.Count()));
            })
            .OrderByDescending(s => s.Cancelled)
            .ThenBy(s => s.Actor)
            .ToList();

        var recent = events
            .Where(e => e.Type == OrderEventTypes.StatusChanged && e.Reason != null)
            .OrderByDescending(e => e.At)
            .Take(50)
            .Select(e => new CancellationDto(e.OrderId, Utc(e.At), e.Actor, e.Reason!, e.Detail, e.Total))
            .ToList();

        return Ok(new ActivityReportDto(
            range.FromDate.ToString("yyyy-MM-dd"),
            range.ToDate.ToString("yyyy-MM-dd"),
            staff,
            recent,
            events.Count >= MaxActivityEvents));
    }

    [HttpGet("sales")]
    public async Task<IActionResult> Sales(
        [FromQuery(Name = "from")] DateTime? rangeFrom,
        [FromQuery(Name = "to")] DateTime? rangeTo,
        [FromQuery] int offsetMinutes = 0)
    {
        var range = ParseRange(rangeFrom, rangeTo, offsetMinutes, out var error);
        if (range == null) return BadRequest(error);

        var offset = Math.Clamp(offsetMinutes, -840, 840);
        var start = range.StartUtc;
        var end = range.EndUtc;

        // money in: orders paid in the range
        var paid = await _db.Orders.AsNoTracking()
            .Where(o => o.PaidAt != null && o.PaidAt >= start && o.PaidAt < end)
            .Select(o => new { PaidAt = o.PaidAt!.Value, o.Total, o.OrderType })
            .ToListAsync();

        // money out: refunds that completed in the range
        var refunds = await _db.Orders.AsNoTracking()
            .Where(o => o.RefundStatus == RefundStatuses.Succeeded &&
                        o.RefundedAt != null && o.RefundedAt >= start && o.RefundedAt < end)
            .Select(o => new { RefundedAt = o.RefundedAt!.Value, o.Total })
            .ToListAsync();

        // checkouts that were started and never paid
        var abandoned = await _db.Orders.AsNoTracking()
            .CountAsync(o => o.Status == OrderStatus.Cancelled && o.PaidAt == null &&
                             o.CreatedAt >= start && o.CreatedAt < end);

        // what actually sold: paid orders that were not refunded
        var lines = await (
            from i in _db.OrderItems.AsNoTracking()
            where i.Order!.PaidAt != null && i.Order.PaidAt >= start && i.Order.PaidAt < end
                && i.Order.RefundStatus != RefundStatuses.Succeeded
            select new { i.MenuItemId, Name = i.MenuItem!.Name, i.Quantity, i.UnitPrice })
            .ToListAsync();

        // discounts given on paid orders (the same orders that make up gross)
        var discountLines = await (
            from i in _db.OrderItems.AsNoTracking()
            where i.Order!.PaidAt != null && i.Order.PaidAt >= start && i.Order.PaidAt < end
                && i.OriginalUnitPrice != null
            select new { i.OrderId, i.Quantity, i.UnitPrice, i.DiscountName, Original = i.OriginalUnitPrice!.Value })
            .ToListAsync();

        var discountsGiven = discountLines.Sum(l => (l.Original - l.UnitPrice) * l.Quantity);
        var discountedOrders = discountLines.Select(l => l.OrderId).Distinct().Count();
        var byDiscount = discountLines
            .GroupBy(l => l.DiscountName ?? "Discount")
            .Select(g => new DiscountUseDto(
                g.Key,
                g.Sum(l => l.Quantity),
                g.Sum(l => (l.Original - l.UnitPrice) * l.Quantity)))
            .OrderByDescending(x => x.Amount)
            .ToList();

        DateTime Local(DateTime utc) => utc.AddMinutes(offset).Date;

        var days = new List<SalesDayDto>();
        for (var day = range.FromDate; day <= range.ToDate; day = day.AddDays(1))
        {
            var current = day;
            var ordersThatDay = paid.Where(p => Local(p.PaidAt) == current).ToList();
            var refundedThatDay = refunds.Where(r => Local(r.RefundedAt) == current).Sum(r => r.Total);

            days.Add(new SalesDayDto(
                current.ToString("yyyy-MM-dd"),
                ordersThatDay.Count,
                ordersThatDay.Sum(p => p.Total),
                refundedThatDay));
        }

        var gross = paid.Sum(p => p.Total);
        var refunded = refunds.Sum(r => r.Total);

        var topItems = lines
            .GroupBy(l => l.MenuItemId)
            .Select(g => new TopItemDto(
                g.Key,
                g.First().Name,
                g.Sum(l => l.Quantity),
                g.Sum(l => l.UnitPrice * l.Quantity)))
            .OrderByDescending(t => t.Quantity)
            .ThenBy(t => t.Name)
            .Take(10)
            .ToList();

        var byType = paid
            .GroupBy(p => p.OrderType)
            .Select(g => new SalesByTypeDto(g.Key, g.Count(), g.Sum(p => p.Total)))
            .OrderByDescending(t => t.Gross)
            .ToList();

        return Ok(new SalesReportDto(
            range.FromDate.ToString("yyyy-MM-dd"),
            range.ToDate.ToString("yyyy-MM-dd"),
            paid.Count,
            gross,
            refunds.Count,
            refunded,
            gross - refunded,
            paid.Count > 0 ? Math.Round(gross / paid.Count, 2) : 0m,
            abandoned,
            days,
            topItems,
            byType,
            discountsGiven,
            discountedOrders,
            byDiscount));
    }
}
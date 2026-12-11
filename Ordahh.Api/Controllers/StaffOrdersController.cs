using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Ordahh.Api.Data;
using Ordahh.Api.Dtos;
using Ordahh.Api.Models;
using Ordahh.Api.Services;
using System.Linq.Expressions;
using System.Security.Claims;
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
    private const int MaxExportRows = 10000;

    private static readonly Regex GuidPattern =
        new(@"[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}", RegexOptions.Compiled);

    // One definition of "needs a refund", matching RefundStatuses.CanRetry:
    // paid and cancelled, and either no refund exists yet or the last one failed or was cancelled.
    // Keep this expression and NeedsRefundNow identical.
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
    private readonly ILogger<StaffOrdersController> _logger;

    public StaffOrdersController(
        AppDBContext db,
        PaymentService payments,
        ILogger<StaffOrdersController> logger)
    {
        _db = db;
        _payments = payments;
        _logger = logger;
    }

    private string Actor =>
        User.Identity?.Name
        ?? User.FindFirst("name")?.Value
        ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value
        ?? "staff";

    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    private static DateTime? Utc(DateTime? d) => d.HasValue ? Utc(d.Value) : null;

    // escape LIKE wildcards so a search for "50%" means 50%
    private static string Like(string s) =>
        "%" + s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    // the filters shared by the list and the Excel export
    private static IQueryable<Order> ApplyFilters(IQueryable<Order> query, OrderHistoryQuery q)
    {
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

        return query;
    }

    [HttpGet("orders")]
    public async Task<IActionResult> History([FromQuery] OrderHistoryQuery q)
    {
        var query = ApplyFilters(_db.Orders.AsNoTracking(), q);

        var total = await query.CountAsync();
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 5, 100);

        var items = await SummariesAsync(query, (page - 1) * size, size);

        return Ok(new PagedResult<OrderSummaryDto>(items, total, page, size));
    }

    [HttpGet("orders/export")]
    public async Task<IActionResult> Export([FromQuery] OrderHistoryQuery q)
    {
        var query = ApplyFilters(_db.Orders.AsNoTracking(), q);

        var rows = await query
            .OrderBy(o => o.CreatedAt).ThenBy(o => o.Id)
            .Take(MaxExportRows)
            .Select(o => new
            {
                o.Id,
                o.CreatedAt,
                o.OrderType,
                o.TableLabel,
                o.CustomerName,
                o.Status,
                o.PaidAt,
                o.Total,
                o.RefundStatus,
                o.RefundedAt,
                o.PaymentRef,
                o.RefundId,
                ItemCount = o.Items.Sum(i => i.Quantity)
            })
            .ToListAsync();

        // computed in memory: SQLite cannot sum decimals in SQL
        var orderIds = rows.Select(r => r.Id).ToList();
        var discountByOrder = (await _db.OrderItems.AsNoTracking()
                .Where(i => orderIds.Contains(i.OrderId) && i.OriginalUnitPrice != null)
                .Select(i => new { i.OrderId, i.Quantity, i.UnitPrice, Original = i.OriginalUnitPrice!.Value })
                .ToListAsync())
            .GroupBy(i => i.OrderId)
            .ToDictionary(g => g.Key, g => g.Sum(i => (i.Original - i.UnitPrice) * i.Quantity));

        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add("Orders");

        // Headers
        var headers = new[]
        {
        "Order", "Placed (UTC)", "Type", "Table", "Customer", "Status",
        "Paid (UTC)", "Total", "Refund", "Refunded (UTC)", "Items",
        "Stripe Session", "Refund ID", "Discount"
    };

        for (var i = 0; i < headers.Length; i++)
            worksheet.Cell(1, i + 1).Value = headers[i];

        // Data
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var row = i + 2;

            worksheet.Cell(row, 1).Value = r.Id;
            worksheet.Cell(row, 2).Value = r.CreatedAt;
            worksheet.Cell(row, 3).Value = r.OrderType.ToString();
            worksheet.Cell(row, 4).Value = r.TableLabel ?? "";
            worksheet.Cell(row, 5).Value = r.CustomerName ?? "";
            worksheet.Cell(row, 6).Value = r.Status.ToString();

            if (r.PaidAt.HasValue)
                worksheet.Cell(row, 7).Value = r.PaidAt.Value;

            worksheet.Cell(row, 8).Value = r.Total;

            worksheet.Cell(row, 9).Value = r.RefundStatus?.ToString() ?? "";

            if (r.RefundedAt.HasValue)
                worksheet.Cell(row, 10).Value = r.RefundedAt.Value;

            worksheet.Cell(row, 11).Value = r.ItemCount;
            worksheet.Cell(row, 12).Value = r.PaymentRef ?? "";
            worksheet.Cell(row, 13).Value = r.RefundId ?? "";
            worksheet.Cell(row, 14).Value = discountByOrder.GetValueOrDefault(r.Id, 0m);
        }

        var lastRow = rows.Count + 1;
        var lastColumn = headers.Length;


        // Header styling
        var header = worksheet.Range(1, 1, 1, lastColumn);

        header.Style.Font.Bold = true;
        header.Style.Font.FontSize = 12;
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#172B4D");
        header.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        // Date and number formatting
        worksheet.Column(2).Style.DateFormat.Format = "dd MMM yyyy, hh:mm";
        worksheet.Column(7).Style.DateFormat.Format = "dd MMM yyyy, hh:mm";
        worksheet.Column(10).Style.DateFormat.Format = "dd MMM yyyy, hh:mm";
        worksheet.Column(8).Style.NumberFormat.Format = "#,##0.00";

        // Data row styling
        for (var row = 2; row <= lastRow; row++)
        {
            var range = worksheet.Range(row, 1, row, lastColumn);

            range.Style.Font.FontSize = 11;
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            range.Style.Border.BottomBorder = XLBorderStyleValues.Hair;
            range.Style.Border.BottomBorderColor = XLColor.FromHtml("#D9E1EA");

            if (row % 2 == 0)
                range.Style.Fill.BackgroundColor = XLColor.FromHtml("#F1F5F9");

            // Emphasise order ID and total
            worksheet.Cell(row, 1).Style.Font.Bold = true;
            worksheet.Cell(row, 8).Style.Font.Bold = true;


            // Highlight totals
            worksheet.Cell(row, 8).Style.Font.FontColor = XLColor.FromHtml("#14532D");
        }

        // Column widths
        worksheet.Column(1).Width = 12;
        worksheet.Column(2).Width = 23;
        worksheet.Column(3).Width = 16;
        worksheet.Column(4).Width = 16;
        worksheet.Column(5).Width = 24;
        worksheet.Column(6).Width = 18;
        worksheet.Column(7).Width = 23;
        worksheet.Column(8).Width = 16;
        worksheet.Column(9).Width = 16;
        worksheet.Column(10).Width = 23;
        worksheet.Column(11).Width = 12;
        worksheet.Column(12).Width = 34;
        worksheet.Column(13).Width = 34;

        // Row spacing
        worksheet.Row(1).Height = 32;

        for (var row = 2; row <= lastRow; row++)
            worksheet.Row(row).Height = 25;

        // Layout
        worksheet.SheetView.FreezeRows(1);
        worksheet.Range(1, 1, lastRow, lastColumn).SetAutoFilter();

        // Centre all cells horizontally and vertically
        worksheet.Range(1, 1, lastRow, lastColumn).Style.Alignment.Horizontal =
            XLAlignmentHorizontalValues.Center;

        worksheet.Range(1, 1, lastRow, lastColumn).Style.Alignment.Vertical =
            XLAlignmentVerticalValues.Center;

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);

        _logger.LogInformation(
            "{Actor} exported {Count} orders to Excel",
            Actor,
            rows.Count);

        return File(
            stream.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"orders-{DateTime.UtcNow:yyyy-MM-dd}.xlsx");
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
                UnitPrice = i.UnitPrice,
                OriginalUnitPrice = i.OriginalUnitPrice,
                DiscountName = i.DiscountName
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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Ordahh.Api.Data;
using Ordahh.Api.Dtos;
using Ordahh.Api.Models;

namespace Ordahh.Api.Controllers;

[ApiController]
[Authorize(Roles = "Staff")]
[Route("api/admin/reports")]
public class AdminReportsController : ControllerBase
{
    private readonly AppDBContext _db;

    public AdminReportsController(AppDBContext db)
    {
        _db = db;
    }

    [HttpGet("sales")]
    public async Task<IActionResult> Sales([FromQuery] int days = 7)
    {
        days = Math.Clamp(days, 1, 90);
        var from = DateTime.UtcNow.Date.AddDays(-(days - 1));

        // SQLite can't Sum decimals in SQL, so fetch small projections and group in memory
        var orders = await _db.Orders
              .Where(o => o.Status == OrderStatus.Completed && o.CompletedAt >= from)
              .Select(o => new { CompletedAt = o.CompletedAt!.Value, o.Total })
              .ToListAsync();

        var lines = await _db.OrderItems
            .Where(oi => oi.Order!.Status == OrderStatus.Completed && oi.Order.CompletedAt >= from)
            .Select(oi => new { oi.MenuItemId, Name = oi.MenuItem!.Name, oi.Quantity, oi.UnitPrice })
            .ToListAsync();

        var byDay = orders
            .GroupBy(o => DateOnly.FromDateTime(o.CompletedAt))
            .ToDictionary(g => g.Key, g => g.ToList());

        var daily = Enumerable.Range(0, days)
            .Select(i => DateOnly.FromDateTime(from.AddDays(i)))
            .Select(d =>
            {
                byDay.TryGetValue(d, out var list);
                return new DailySales
                {
                    Date = d,
                    Orders = list?.Count ?? 0,
                    Revenue = list?.Sum(o => o.Total) ?? 0m
                };
            })
            .ToList();

        var topItems = lines
            .GroupBy(l => l.MenuItemId)
            .Select(g => new TopItem
            {
                Name = g.First().Name,
                Quantity = g.Sum(l => l.Quantity),
                Revenue = g.Sum(l => l.UnitPrice * l.Quantity)
            })
            .OrderByDescending(t => t.Quantity)
            .ThenByDescending(t => t.Revenue)
            .Take(5)
            .ToList();

        return Ok(new SalesReportResponse
        {
            Orders = orders.Count,
            Revenue = orders.Sum(o => o.Total),
            Daily = daily,
            TopItems = topItems
        });
    }
}
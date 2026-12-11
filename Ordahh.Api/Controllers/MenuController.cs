using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Ordahh.Api.Data;
using Ordahh.Api.Services;

namespace Ordahh.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class MenuController : ControllerBase
{
    private readonly AppDBContext _db;
    private readonly DiscountService _discounts;

    public MenuController(AppDBContext db, DiscountService discounts)
    {
        _db = db;
        _discounts = discounts;
    }

    [HttpGet]
    public async Task<IActionResult> GetMenu()
    {
        var menu = await _db.Categories
            .Where(c => !c.IsArchived)
            .Select(c => new
            {
                c.Id,
                c.Name,
                Items = c.Items
                .Where(i => !i.IsArchived)
                .Select(i => new
                {
                    i.Id,
                    i.Name,
                    i.Description,
                    i.Price,
                    IsAvailable = i.IsAvailable && (i.Stock == null || i.Stock > 0),
                    MaxPerOrder = (i.Stock == null || i.Stock >= 10) ? 10 : i.Stock!.Value,
                    LowStock = i.Stock != null && i.Stock > 0 && i.Stock <= 5
                })
            })
            .Where(c => c.Items.Any())
            .ToListAsync();

        var active = await _discounts.GetActiveAsync(DateTime.UtcNow);

        var result = menu.Select(c => new
        {
            c.Id,
            c.Name,
            Items = c.Items.Select(i =>
            {
                var q = DiscountService.Quote(i.Price, i.Id, c.Id, active);
                return new
                {
                    i.Id,
                    i.Name,
                    i.Description,
                    Price = q.UnitPrice,
                    OriginalPrice = q.OriginalPrice,
                    DiscountName = q.DiscountName,
                    DiscountLabel = q.Label,
                    DiscountEndsAt = q.EndsAt,
                    i.IsAvailable,
                    i.MaxPerOrder,
                    i.LowStock
                };
            }).ToList()
        });

        return Ok(result);
    }
}
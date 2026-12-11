using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Ordahh.Api.Data;
using Ordahh.Api.Dtos;
using Ordahh.Api.Models;
using Ordahh.Api.Services;

namespace Ordahh.Api.Controllers;

[ApiController]
[Authorize(Roles = "Staff")]
[Route("api/admin/discounts")]
public class AdminDiscountsController : ControllerBase
{
    private readonly AppDBContext _db;
    private readonly MenuNotifier _menu;
    private readonly DiscountService _discounts;

    public AdminDiscountsController(AppDBContext db, MenuNotifier menu, DiscountService discounts)
    {
        _db = db;
        _menu = menu;
        _discounts = discounts;
    }

    // stored values come back from SQLite as Kind=Unspecified, and clients may send offsets
    private static DateTime? AsUtc(DateTime? d) => d switch
    {
        null => null,
        { Kind: DateTimeKind.Local } v => v.ToUniversalTime(),
        { } v => DateTime.SpecifyKind(v, DateTimeKind.Utc)
    };

    private string StatusOf(Discount d, DateTime now) =>
        d.EndsAt != null && d.EndsAt <= now ? "Expired"
        : !d.IsEnabled ? "Disabled"
        : _discounts.IsActive(d, now) ? "Active"
        : "Scheduled";

    private async Task<List<DiscountResponse>> BuildAsync(IEnumerable<Discount> discounts)
    {
        var now = DateTime.UtcNow;
        var items = await _db.MenuItems.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name);
        var cats = await _db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name);

        return discounts.Select(d => new DiscountResponse(
            d.Id, d.Name, d.Type, d.Value, d.MenuItemId, d.CategoryId,
            d.MenuItemId != null ? items.GetValueOrDefault(d.MenuItemId.Value, "Unknown item")
            : d.CategoryId != null ? "All of " + cats.GetValueOrDefault(d.CategoryId.Value, "unknown category")
            : "Whole menu",
            d.IsEnabled, AsUtc(d.StartsAt), AsUtc(d.EndsAt),
            d.DaysOfWeek, d.DailyStartMinute, d.DailyEndMinute, DiscountService.DescribeSchedule(d),
            StatusOf(d, now), DiscountService.Label(d))).ToList();
    }

    private async Task<string?> ValidateAsync(DiscountRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Name))
            return "Enter a name for the discount.";

        var starts = AsUtc(r.StartsAt);
        var ends = AsUtc(r.EndsAt);
        if (starts != null && ends != null && ends <= starts)
            return "The end time must be after the start time.";
        if (ends != null && ends <= DateTime.UtcNow)
            return "The end time is already in the past.";

        if ((r.DailyStartMinute == null) != (r.DailyEndMinute == null))
            return "Set both a daily start and a daily end, or neither.";

        if (r.MenuItemId != null &&
            !await _db.MenuItems.AnyAsync(m => m.Id == r.MenuItemId && !m.IsArchived))
            return "That menu item does not exist or is archived.";

        if (r.CategoryId != null &&
            !await _db.Categories.AnyAsync(c => c.Id == r.CategoryId && !c.IsArchived))
            return "That category does not exist or is archived.";

        return null;
    }

    private static void Fill(Discount d, DiscountRequest r)
    {
        d.Name = r.Name.Trim();
        d.Type = r.Type!.Value;
        d.Value = Math.Round(r.Value, 2, MidpointRounding.AwayFromZero);
        d.MenuItemId = r.MenuItemId;
        d.CategoryId = r.CategoryId;
        d.IsEnabled = r.IsEnabled;
        d.StartsAt = AsUtc(r.StartsAt);
        d.EndsAt = AsUtc(r.EndsAt);
        d.DaysOfWeek = r.DaysOfWeek == 127 ? 0 : r.DaysOfWeek;   // all seven days = every day
        d.DailyStartMinute = r.DailyStartMinute;
        d.DailyEndMinute = r.DailyEndMinute;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var all = await _db.Discounts.AsNoTracking().OrderByDescending(d => d.Id).ToListAsync();
        return Ok(await BuildAsync(all));
    }

    [HttpPost]
    public async Task<IActionResult> Create(DiscountRequest request)
    {
        var error = await ValidateAsync(request);
        if (error != null) return BadRequest(error);

        var discount = new Discount();
        Fill(discount, request);

        _db.Discounts.Add(discount);
        await _db.SaveChangesAsync();
        await _menu.NotifyAsync();

        return Ok((await BuildAsync([discount]))[0]);
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int id, DiscountRequest request)
    {
        var discount = await _db.Discounts.FindAsync(id);
        if (discount == null) return NotFound();

        var error = await ValidateAsync(request);
        if (error != null) return BadRequest(error);

        Fill(discount, request);
        await _db.SaveChangesAsync();
        await _menu.NotifyAsync();

        return Ok((await BuildAsync([discount]))[0]);
    }

    // the manual on/off switch
    [HttpPatch("{id}/enabled")]
    public async Task<IActionResult> SetEnabled(int id, DiscountEnabledRequest request)
    {
        var discount = await _db.Discounts.FindAsync(id);
        if (discount == null) return NotFound();

        discount.IsEnabled = request.IsEnabled;
        await _db.SaveChangesAsync();
        await _menu.NotifyAsync();

        return Ok((await BuildAsync([discount]))[0]);
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int id)
    {
        var discount = await _db.Discounts.FindAsync(id);
        if (discount == null) return NotFound();

        // past orders keep their own copy of the discount name and prices
        _db.Discounts.Remove(discount);
        await _db.SaveChangesAsync();
        await _menu.NotifyAsync();

        return NoContent();
    }
}
using Microsoft.EntityFrameworkCore;
using Ordahh.Api.Data;
using Ordahh.Api.Models;
using System.Globalization;

namespace Ordahh.Api.Services;

public record PriceQuote(
    decimal UnitPrice,
    decimal? OriginalPrice,
    int? DiscountId,
    string? DiscountName,
    string? Label,
    DateTime? EndsAt);

public class DiscountService
{
    private readonly AppDBContext _db;
    public TimeZoneInfo Zone { get; }

    public DiscountService(AppDBContext db, IConfiguration config)
    {
        _db = db;
        var id = config["Business:TimeZone"];
        Zone = string.IsNullOrWhiteSpace(id) ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(id);
    }

    // Is this discount in force right now?
    public bool IsActive(Discount d, DateTime nowUtc)
    {
        if (!d.IsEnabled) return false;
        if (d.StartsAt != null && d.StartsAt > nowUtc) return false;
        if (d.EndsAt != null && d.EndsAt <= nowUtc) return false;

        if (d.DaysOfWeek == 0 && d.DailyStartMinute == null) return true;

        var local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, Zone);
        bool DayOk(DayOfWeek day) => d.DaysOfWeek == 0 || (d.DaysOfWeek & (1 << (int)day)) != 0;

        if (d.DailyStartMinute is not int s || d.DailyEndMinute is not int e)
            return DayOk(local.DayOfWeek);                       // chosen days, all day

        var minute = local.Hour * 60 + local.Minute;
        if (s < e)
            return DayOk(local.DayOfWeek) && minute >= s && minute < e;

        // overnight (e.g. 22:00-02:00): the late part belongs to the day it started on
        return (minute >= s && DayOk(local.DayOfWeek))
            || (minute < e && DayOk(local.AddDays(-1).DayOfWeek));
    }

    public async Task<List<Discount>> GetActiveAsync(DateTime nowUtc)
    {
        // dates are filtered in SQL; the recurring window and the money maths happen in memory
        var candidates = await _db.Discounts.AsNoTracking()
            .Where(d => d.IsEnabled
                && (d.StartsAt == null || d.StartsAt <= nowUtc)
                && (d.EndsAt == null || d.EndsAt > nowUtc))
            .ToListAsync();

        var active = candidates.Where(d => IsActive(d, nowUtc)).ToList();
        foreach (var d in active)
            d.EffectiveEndsAt = EffectiveEnd(d, nowUtc);
        return active;
    }

    // the earlier of the discount's end date and the end of today's daily window
    private DateTime? EffectiveEnd(Discount d, DateTime nowUtc)
    {
        var end = Utc(d.EndsAt);

        if (d.DailyEndMinute != null)
        {
            var local = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, Zone);
            var windowEnd = local.Date.AddMinutes(d.DailyEndMinute.Value);
            if (windowEnd <= local) windowEnd = windowEnd.AddDays(1);

            try
            {
                var utc = TimeZoneInfo.ConvertTimeToUtc(
                    DateTime.SpecifyKind(windowEnd, DateTimeKind.Unspecified), Zone);
                if (end == null || utc < end) end = utc;
            }
            catch (ArgumentException) { /* the local time falls in a daylight-saving gap */ }
        }

        return end;
    }

    private static DateTime? Utc(DateTime? d) =>
        d.HasValue ? DateTime.SpecifyKind(d.Value, DateTimeKind.Utc) : (DateTime?)null;

    public static bool Applies(Discount d, int menuItemId, int categoryId) =>
        d.MenuItemId == menuItemId
        || d.CategoryId == categoryId
        || (d.MenuItemId == null && d.CategoryId == null);

    public static decimal Apply(Discount d, decimal basePrice)
    {
        var discounted = d.Type == DiscountType.Percent
            ? basePrice * (1m - d.Value / 100m)
            : basePrice - d.Value;

        discounted = Math.Round(discounted, 2, MidpointRounding.AwayFromZero);
        return Math.Max(discounted, 0.01m);
    }

    public static string Label(Discount d) =>
        d.Type == DiscountType.Percent
            ? $"{d.Value.ToString("0.##", CultureInfo.InvariantCulture)}% off"
            : $"${d.Value.ToString("0.00", CultureInfo.InvariantCulture)} off";

    // e.g. "Mon, Tue 16:00-18:00"; null when there is no recurring window
    public static string? DescribeSchedule(Discount d)
    {
        if (d.DaysOfWeek == 0 && d.DailyStartMinute == null) return null;

        string[] names = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
        var days = d.DaysOfWeek is 0 or 127
            ? "Every day"
            : string.Join(", ", Enumerable.Range(0, 7)
                .Where(i => (d.DaysOfWeek & (1 << i)) != 0).Select(i => names[i]));

        if (d.DailyStartMinute is not int s || d.DailyEndMinute is not int e) return days;
        return $"{days} {Clock(s)}-{Clock(e)}";
    }

    private static string Clock(int m) => $"{m / 60:00}:{m % 60:00}";

    // Best single discount wins (no stacking). Ties go to the lowest Id.
    public static PriceQuote Quote(decimal basePrice, int menuItemId, int categoryId, IEnumerable<Discount> active)
    {
        var best = new PriceQuote(basePrice, null, null, null, null, null);

        foreach (var d in active.Where(d => Applies(d, menuItemId, categoryId)).OrderBy(d => d.Id))
        {
            var price = Apply(d, basePrice);
            if (price < best.UnitPrice)
                best = new PriceQuote(price, basePrice, d.Id, d.Name, Label(d), d.EffectiveEndsAt ?? Utc(d.EndsAt));
        }

        return best;
    }
}
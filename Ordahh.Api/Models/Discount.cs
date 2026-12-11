using System.ComponentModel.DataAnnotations.Schema;

namespace Ordahh.Api.Models;

public enum DiscountType { Percent, FixedAmount }

public class Discount
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;   // shown to customers
    public DiscountType Type { get; set; }
    public decimal Value { get; set; }                  // percent (1-90) or amount off per unit

    // both null = whole menu; set at most one
    public int? MenuItemId { get; set; }
    public int? CategoryId { get; set; }

    public bool IsEnabled { get; set; } = true;
    public DateTime? StartsAt { get; set; }            // UTC
    public DateTime? EndsAt { get; set; }              // UTC

    // Recurring window, in the restaurant's time zone (Business:TimeZone).
    // DaysOfWeek: bit i = DayOfWeek i (Sunday = bit 0); 0 means every day.
    public int DaysOfWeek { get; set; }
    public int? DailyStartMinute { get; set; }          // minutes after midnight, 0-1439
    public int? DailyEndMinute { get; set; }            // earlier than the start = overnight window

    // set by DiscountService for the current moment; never stored
    [NotMapped] public DateTime? EffectiveEndsAt { get; set; }
}
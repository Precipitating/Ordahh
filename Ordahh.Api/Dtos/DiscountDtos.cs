using Ordahh.Api.Models;
using System.ComponentModel.DataAnnotations;

namespace Ordahh.Api.Dtos;

public class DiscountRequest : IValidatableObject
{
    [Required, MaxLength(60)]
    public string Name { get; set; } = string.Empty;

    [Required(ErrorMessage = "Choose a discount type.")]
    public DiscountType? Type { get; set; }

    public decimal Value { get; set; }
    public int? MenuItemId { get; set; }
    public int? CategoryId { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTime? StartsAt { get; set; }
    public DateTime? EndsAt { get; set; }

    public int DaysOfWeek { get; set; }
    public int? DailyStartMinute { get; set; }
    public int? DailyEndMinute { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (Type == DiscountType.Percent && (Value < 1 || Value > 90))
            yield return new ValidationResult("Percent must be between 1 and 90.", [nameof(Value)]);

        if (Type == DiscountType.FixedAmount && (Value < 0.01m || Value > 1000m))
            yield return new ValidationResult("Amount must be between 0.01 and 1000.", [nameof(Value)]);

        if (MenuItemId != null && CategoryId != null)
            yield return new ValidationResult("Choose an item or a category, not both.", [nameof(MenuItemId)]);

        if (DaysOfWeek < 0 || DaysOfWeek > 127)
            yield return new ValidationResult("Days of the week are invalid.", [nameof(DaysOfWeek)]);

        if (DailyStartMinute is < 0 or > 1439 || DailyEndMinute is < 0 or > 1439)
            yield return new ValidationResult("Daily times must be between 00:00 and 23:59.", [nameof(DailyStartMinute)]);

        if (DailyStartMinute != null && DailyStartMinute == DailyEndMinute)
            yield return new ValidationResult("The daily start and end cannot be the same time.", [nameof(DailyEndMinute)]);
    }
}

public record DiscountEnabledRequest(bool IsEnabled);

public record DiscountResponse(
    int Id, string Name, DiscountType Type, decimal Value,
    int? MenuItemId, int? CategoryId, string Target,
    bool IsEnabled, DateTime? StartsAt, DateTime? EndsAt,
    int DaysOfWeek, int? DailyStartMinute, int? DailyEndMinute, string? Schedule,
    string Status, string Label);
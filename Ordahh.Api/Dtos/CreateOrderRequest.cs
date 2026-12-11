namespace Ordahh.Api.Dtos;

using global::Ordahh.Api.Models;
using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;


public class CreateOrderRequest : IValidatableObject
{
    [Required, MinLength(1)]
    public List<CreateOrderItemRequest> Items { get; set; } = new();

    public bool PayOnline { get; set; }

    [Required(ErrorMessage = "Choose dine in or takeaway.")]
    public OrderType? OrderType { get; set; }

    [MaxLength(10, ErrorMessage = "Table can be at most 10 characters.")]
    public string? TableLabel { get; set; }

    [MaxLength(60, ErrorMessage = "Name can be at most 60 characters.")]
    public string? CustomerName { get; set; }

    private static readonly Regex TablePattern = new(@"^[A-Za-z0-9][A-Za-z0-9 \-]*$");

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        var table = TableLabel?.Trim();
        var name = CustomerName?.Trim();

        // `Models.OrderType` because the property above shadows the enum's name
        if (OrderType == Models.OrderType.DineIn)
        {
            if (string.IsNullOrEmpty(table))
                yield return new ValidationResult("Choose your table.", [nameof(TableLabel)]);
            else if (!TablePattern.IsMatch(table))
                yield return new ValidationResult(
                    "Table can only contain letters, numbers, spaces and dashes.", [nameof(TableLabel)]);
        }

        if (OrderType == Models.OrderType.Takeaway && string.IsNullOrEmpty(name))
            yield return new ValidationResult(
                "Enter a name so staff can call your order.", [nameof(CustomerName)]);

        if (!string.IsNullOrEmpty(name) && name.Any(char.IsControl))
            yield return new ValidationResult("Name contains invalid characters.", [nameof(CustomerName)]);
    }
}

public class CreateOrderItemRequest
{
    [Range(1, int.MaxValue, ErrorMessage = "MenuItemId must be a positive integer.")]
    public int MenuItemId { get; set; }

    [Range(1, 10, ErrorMessage = "Quantity must be between 1 and 10.")]
    public int Quantity { get; set; }

    // optional: the unit price the customer saw; a mismatch returns 409
    public decimal? ExpectedUnitPrice { get; set; }
}
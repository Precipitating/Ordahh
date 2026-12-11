namespace Ordahh.Api.Models;

public class OrderItem
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public Order? Order { get; set; }
    public int Quantity { get; set; } = 1;

    public decimal UnitPrice { get; set; }

    // null when no discount was applied (and for all older orders)
    public decimal? OriginalUnitPrice { get; set; }
    public string? DiscountName { get; set; }

    public int MenuItemId { get; set; }
    public MenuItem? MenuItem { get; set; }
}
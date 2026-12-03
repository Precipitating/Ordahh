using Ordahh.Api.Models;
namespace Ordahh.Api.Dtos;

public class OrderResponse    
{
    public List<OrderItemResponse> Items { get; set; } = new();

    public int Id { get; set; }
    public Guid TrackingCode { get; set; }
    public string? PaymentUrl { get; set; }
    public DateTime CreatedAt { get; set; }
    public decimal Total { get; set; }

    public OrderType OrderType { get; set; }

    public string? TableLabel { get; set; }

    public string? CustomerName { get; set; } 

    public OrderStatus Status { get; set; }


}


public class OrderItemResponse
{
    public string Name { get; set; } = string.Empty;
    public int MenuItemId { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

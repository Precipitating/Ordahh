using Ordahh.Api.Models;

namespace Ordahh.Api.Dtos;

public class TrackingResponse
{
    public OrderStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }
    public decimal Total { get; set; }

    public OrderType OrderType { get; set; }

    public string? TableLabel { get; set; }
    public string? PaymentUrl { get; set; }
    public DateTime? PaymentExpiresAt { get; set; }
    public string? RefundState { get; set; }
    public DateTime? RefundedAt { get; set; }
    public List<OrderItemResponse> Items { get; set; } = new();
}
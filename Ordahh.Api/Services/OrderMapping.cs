using Ordahh.Api.Dtos;
using Ordahh.Api.Models;

namespace Ordahh.Api.Services;

public static class OrderMapping
{
    public static OrderResponse ToResponse(Order o) => new OrderResponse
    {
        Id = o.Id,
        CreatedAt = DateTime.SpecifyKind(o.CreatedAt, DateTimeKind.Utc),
        Status = o.Status,
        PaidAt = o.PaidAt,
        RefundId = o.RefundId,
        RefundStatus = o.RefundStatus,
        RefundedAt = o.RefundedAt,
        Total = o.Total,
        TrackingCode = o.TrackingCode,
        PaymentUrl = o.Status == OrderStatus.PendingPayment ? o.PaymentUrl : null,
        Items = o.Items.Select(ToLine).ToList(),
        OrderType = o.OrderType,
        TableLabel = o.TableLabel,
        CustomerName = o.CustomerName,
    };
    public static TrackingResponse ToTracking(Order o) => new TrackingResponse
    {
        Status = o.Status,
        CreatedAt = DateTime.SpecifyKind(o.CreatedAt, DateTimeKind.Utc),
        Total = o.Total,
        PaymentUrl = o.Status == OrderStatus.PendingPayment ? o.PaymentUrl : null,
        PaymentExpiresAt = o.Status == OrderStatus.PendingPayment && o.PaymentExpiresAt != null
            ? DateTime.SpecifyKind(o.PaymentExpiresAt.Value, DateTimeKind.Utc)
            : null,
        Items = o.Items.Select(ToLine).ToList(),
        OrderType = o.OrderType,
        TableLabel = o.TableLabel
    };

    private static OrderItemResponse ToLine(OrderItem oi) => new OrderItemResponse
    {
        Name = oi.MenuItem?.Name ?? "Unknown",
        MenuItemId = oi.MenuItemId,
        Quantity = oi.Quantity,
        UnitPrice = oi.UnitPrice
    };
}
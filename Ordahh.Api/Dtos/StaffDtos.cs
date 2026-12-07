using Ordahh.Api.Models;

namespace Ordahh.Api.Dtos;

public record OrderSummaryDto(
    int Id, DateTime CreatedAt, OrderStatus Status, OrderType OrderType,
    string? TableLabel, string? CustomerName, decimal Total, DateTime? PaidAt,
    string? RefundStatus, DateTime? RefundedAt, int ItemCount, bool NeedsRefund);

public record PagedResult<T>(List<T> Items, int Total, int Page, int PageSize);

public record TimelineEntryDto(DateTime At, string Type, string Actor, string? Detail);

public record RelatedOrderDto(int Id, DateTime CreatedAt, OrderStatus Status, decimal Total);

public record OrderDetailDto(
    int Id, Guid TrackingCode, DateTime CreatedAt, OrderStatus Status, OrderType OrderType,
    string? TableLabel, string? CustomerName, decimal Total,
    DateTime? PaidAt, DateTime? CompletedAt, string? PaymentRef,
    string? RefundId, string? RefundStatus, DateTime? RefundedAt, int RefundAttempts,
    List<OrderItemResponse> Items, List<TimelineEntryDto> Timeline, bool TimelineReconstructed,
    List<RelatedOrderDto> OtherOrdersByName);

public record AttentionDto(
    List<OrderSummaryDto> NeedsRefund,
    List<OrderSummaryDto> RefundsInFlight,
    List<OrderSummaryDto> StalePayments);
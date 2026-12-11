using Ordahh.Api.Models;

namespace Ordahh.Api.Dtos;

public record StaffActivityDto(
    string Actor,
    int Completed,
    int Cancelled,
    int CancelledAfterPreparing,
    decimal CancelledValue,
    int RefundsRequested,
    int RefundErrors,
    Dictionary<string, int> Reasons);

public record CancellationDto(
    int OrderId, DateTime At, string Actor, string Reason, string? Detail, decimal OrderTotal);

public record ActivityReportDto(
    string From, string To, List<StaffActivityDto> Staff, List<CancellationDto> Recent, bool Truncated);

public record SalesDayDto(string Day, int Orders, decimal Gross, decimal Refunded);

public record TopItemDto(int MenuItemId, string Name, int Quantity, decimal Revenue);

public record SalesByTypeDto(OrderType OrderType, int Orders, decimal Gross);

public record DiscountUseDto(string Name, int Units, decimal Amount);

public record SalesReportDto(
    string From, string To,
    int PaidOrders, decimal Gross,
    int RefundedOrders, decimal Refunded,
    decimal Net, decimal AverageOrder,
    int AbandonedPayments,
    List<SalesDayDto> Days, List<TopItemDto> TopItems, List<SalesByTypeDto> ByType,
    decimal DiscountsGiven, int DiscountedOrders, List<DiscountUseDto> ByDiscount);
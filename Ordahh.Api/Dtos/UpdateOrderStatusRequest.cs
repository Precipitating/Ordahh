using Ordahh.Api.Models;

namespace Ordahh.Api.Dtos;

public class UpdateOrderStatusRequest
{
    public OrderStatus Status { get; set; }

    public string? Reason { get; set; }
    public string? Note { get; set; }
}
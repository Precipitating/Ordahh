namespace Ordahh.Api.Models;

public enum OrderType
{
    Takeaway,
    DineIn
}

public class Order
{
    public int Id { get; set; }
    public Guid TrackingCode { get; set; } = Guid.NewGuid();
    public List<OrderItem> Items { get; set; } = new();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public string? IdempotencyKey { get; set; }
    public OrderStatus Status { get; set; } = OrderStatus.Received;
    public decimal Total { get; set; }

    public DateTime? CompletedAt { get; set; }

    public string? PaymentRef { get; set; }          // the Stripe Checkout session id
    public string? PaymentUrl { get; set; }          // lets the customer resume paying
    public DateTime? PaymentExpiresAt { get; set; }
    public DateTime? PaidAt { get; set; }

    public OrderType OrderType { get; set; }     // Takeaway = 0, so existing orders stay valid
    public string? TableLabel { get; set; }
    public string? CustomerName { get; set; }

    // set when a signed-in customer placed the order; null for guests
    public int? CustomerId { get; set; }

    public string? RefundId { get; set; }
    public int RefundRetryCount { get; set; }
    public string? RefundStatus { get; set; }

    public DateTime? RefundedAt { get; set; }

}
public enum OrderStatus
{
    Received,
    Preparing,
    Completed,
    Cancelled,
    PendingPayment
}
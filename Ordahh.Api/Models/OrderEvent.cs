namespace Ordahh.Api.Models;

public class OrderEvent
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
    public string Type { get; set; } = "";
    public string Actor { get; set; } = "";   // "customer", "stripe", "system" or a staff name
    public string? Detail { get; set; }
    public string? Reason { get; set; }       // machine-readable, for reports

    public static OrderEvent Of(int orderId, string type, string actor,
        string? detail = null, string? reason = null) =>
        new() { OrderId = orderId, Type = type, Actor = actor, Detail = detail, Reason = reason };
}

public static class OrderEventTypes
{
    public const string Created = "Created";
    public const string Paid = "Paid";
    public const string PaymentExpired = "PaymentExpired";
    public const string StatusChanged = "StatusChanged";
    public const string RefundRequested = "RefundRequested";
    public const string RefundUpdated = "RefundUpdated";
    public const string RefundError = "RefundError";
}

public static class CancelReasons
{
    public const string CustomerChangedMind = "CustomerChangedMind";
    public const string KitchenError = "KitchenError";
    public const string OutOfStock = "OutOfStock";
    public const string WrongOrder = "WrongOrder";
    public const string Duplicate = "Duplicate";
    public const string Other = "Other";

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [CustomerChangedMind] = "Customer changed their mind",
        [KitchenError] = "Kitchen error",
        [OutOfStock] = "Item out of stock",
        [WrongOrder] = "Wrong or mistaken order",
        [Duplicate] = "Duplicate order",
        [Other] = "Other",
    };
}
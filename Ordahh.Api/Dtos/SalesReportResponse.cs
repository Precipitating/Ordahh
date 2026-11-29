namespace Ordahh.Api.Dtos;

public class SalesReportResponse
{
    public int Orders { get; set; }
    public decimal Revenue { get; set; }
    public List<DailySales> Daily { get; set; } = new();
    public List<TopItem> TopItems { get; set; } = new();
}

public class DailySales
{
    public DateOnly Date { get; set; }
    public int Orders { get; set; }
    public decimal Revenue { get; set; }
}

public class TopItem
{
    public string Name { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal Revenue { get; set; }
}
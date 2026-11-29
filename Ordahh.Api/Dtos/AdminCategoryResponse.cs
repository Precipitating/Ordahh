namespace Ordahh.Api.Dtos;

public class AdminCategoryResponse
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsArchived { get; set; }
    public int ItemCount { get; set; }
}
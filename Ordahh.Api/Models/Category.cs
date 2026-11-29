namespace Ordahh.Api.Models;
public class Category
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;

    public bool IsArchived { get; set; }
    public List<MenuItem> Items { get; set; } = new();


}
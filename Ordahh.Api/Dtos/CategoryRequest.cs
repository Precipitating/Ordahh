using System.ComponentModel.DataAnnotations;

namespace Ordahh.Api.Dtos;

public class CategoryRequest
{
    [Required, MaxLength(50)]
    public string Name { get; set; } = string.Empty;
}
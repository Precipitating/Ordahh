using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Ordahh.Api.Data;
using Ordahh.Api.Dtos;
using Ordahh.Api.Models;
using Ordahh.Api.Services;

namespace Ordahh.Api.Controllers;

[ApiController]
[Authorize(Roles = "Staff")]
[Route("api/admin/categories")]
public class AdminCategoriesController : ControllerBase
{
    private readonly AppDBContext _db;
    private readonly MenuNotifier _menu;   // remove this field and the NotifyAsync calls if you skipped live refresh

    public AdminCategoriesController(AppDBContext db, MenuNotifier menu)
    {
        _db = db;
        _menu = menu;
    }

    private async Task<AdminCategoryResponse> ToResponseAsync(Category c) => new AdminCategoryResponse
    {
        Id = c.Id,
        Name = c.Name,
        IsArchived = c.IsArchived,
        ItemCount = await _db.MenuItems.CountAsync(m => m.CategoryId == c.Id && !m.IsArchived)
    };

    private Task<bool> NameTakenAsync(string name, int? exceptId = null) =>
        _db.Categories.AnyAsync(c =>
            !c.IsArchived &&
            c.Id != exceptId &&
            c.Name.ToLower() == name.ToLower());

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var categories = await _db.Categories
            .OrderBy(c => c.Name)
            .Select(c => new AdminCategoryResponse
            {
                Id = c.Id,
                Name = c.Name,
                IsArchived = c.IsArchived,
                ItemCount = c.Items.Count(i => !i.IsArchived)
            })
            .ToListAsync();

        return Ok(categories);
    }

    [HttpPost]
    public async Task<IActionResult> Create(CategoryRequest request)
    {
        var name = request.Name.Trim();

        if (await NameTakenAsync(name))
            return Conflict($"A category named '{name}' already exists.");

        var category = new Category { Name = name };
        _db.Categories.Add(category);
        await _db.SaveChangesAsync();

        // an empty category isn't shown to customers, so no menu push is needed
        return Ok(await ToResponseAsync(category));
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> Rename(int id, CategoryRequest request)
    {
        var category = await _db.Categories.FindAsync(id);
        if (category == null)
            return NotFound();

        var name = request.Name.Trim();

        if (await NameTakenAsync(name, exceptId: id))
            return Conflict($"A category named '{name}' already exists.");

        category.Name = name;
        await _db.SaveChangesAsync();
        await _menu.NotifyAsync();

        return Ok(await ToResponseAsync(category));
    }

    [HttpPatch("{id}/archive")]
    public async Task<IActionResult> Archive(int id, MenuItemArchiveRequest request)
    {
        var category = await _db.Categories.FindAsync(id);
        if (category == null)
            return NotFound();

        // restoring must not create two active categories with the same name
        if (!request.IsArchived && category.IsArchived && await NameTakenAsync(category.Name, exceptId: id))
            return Conflict($"Another category named '{category.Name}' exists. Rename one of them first.");

        category.IsArchived = request.IsArchived;
        await _db.SaveChangesAsync();
        await _menu.NotifyAsync();

        return Ok(await ToResponseAsync(category));
    }
}
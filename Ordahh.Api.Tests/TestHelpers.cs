using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ordahh.Api.Data;
using Ordahh.Api.Models;

public static class TestHelpers
{
    public const string StaffUsername = "testadmin";
    public const string StaffPassword = "TestPassword123!";

    public static async Task<string> LoginAsync(HttpClient client, string username, string password)
    {
        var response = await client.PostAsJsonAsync("/api/auth/login", new { username, password });
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("token").GetString()!;
    }

    public static async Task<HttpClient> CreateStaffClientAsync(TestFactory factory)
    {
        var client = factory.CreateClient();
        var token = await LoginAsync(client, StaffUsername, StaffPassword);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    // Adds a menu item to the database and returns its ID.
    public static async Task<int> AddMenuItemAsync(
        TestFactory factory, string name, decimal price,
        bool available = true, bool archived = false, int? stock = null,  int categoryId = 1)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var item = new MenuItem
        {
            Name = name,
            Price = price,
            IsAvailable = available,
            IsArchived = archived,
            CategoryId = categoryId,
            Stock = stock
        };
        db.MenuItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    public static async Task<int> AddCategoryAsync(TestFactory factory, string name)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var category = new Category { Name = name };
        db.Categories.Add(category);
        await db.SaveChangesAsync();
        return category.Id;
    }

    public static async Task<int?> GetStockAsync(TestFactory factory, int menuItemId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        return (await db.MenuItems.SingleAsync(m => m.Id == menuItemId)).Stock;
    }

    public static Task<HttpResponseMessage> SendJsonAsync(HttpClient client, HttpMethod method, string url, object body)
    {
        var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        return client.SendAsync(request);
    }

    public static async Task SetPriceAsync(TestFactory factory, int menuItemId, decimal price)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var item = await db.MenuItems.SingleAsync(m => m.Id == menuItemId);
        item.Price = price;
        await db.SaveChangesAsync();
    }

    public static async Task AddUserAsync(TestFactory factory, string username, string password, string role)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var user = new User { Username = username, Role = role };
        user.PasswordHash = new PasswordHasher<User>().HashPassword(user, password);
        db.Users.Add(user);
        await db.SaveChangesAsync();
    }

    public static async Task<int> CountOrdersAsync(TestFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        return await db.Orders.CountAsync();
    }

    public static async Task<OrderStatus> GetStatusAsync(TestFactory factory, int orderId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        return (await db.Orders.SingleAsync(o => o.Id == orderId)).Status;
    }

    public static Task<HttpResponseMessage> PostOrderAsync(HttpClient client, params (int menuItemId, int quantity)[] lines)
    {
        var body = new
        {
            items = lines.Select(l => new { menuItemId = l.menuItemId, quantity = l.quantity }).ToArray(),
            orderType = "DineIn",
            tableLabel = "T1"
        };


        return client.PostAsJsonAsync("/api/orders", body);
    }

    public static async Task<int> CreateOrderAsync(HttpClient client, int menuItemId = 1, int quantity = 1)
    {
        var response = await PostOrderAsync(client, (menuItemId, quantity));
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("id").GetInt32();
    }

    public static Task<HttpResponseMessage> PatchStatusAsync(HttpClient client, int orderId, object status)
    {
        var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/orders/{orderId}/status")
        {
            Content = JsonContent.Create(new { status })
        };
        return client.SendAsync(request);
    }


    public static async Task<DateTime?> GetCompletedAtAsync(TestFactory factory, int orderId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        return (await db.Orders.SingleAsync(o => o.Id == orderId)).CompletedAt;
    }

    // lets a test put an order at any point in time without waiting for it
    public static async Task SetOrderTimesAsync(
        TestFactory factory, int orderId, DateTime createdAt,
        OrderStatus? status = null, DateTime? completedAt = null)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var order = await db.Orders.SingleAsync(o => o.Id == orderId);
        order.CreatedAt = createdAt;
        if (status != null) order.Status = status.Value;
        order.CompletedAt = completedAt;
        await db.SaveChangesAsync();
    }

    public static async Task SetStockAsync(TestFactory factory, int menuItemId, int? stock)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var item = await db.MenuItems.SingleAsync(m => m.Id == menuItemId);
        item.Stock = stock;
        await db.SaveChangesAsync();
    }

}
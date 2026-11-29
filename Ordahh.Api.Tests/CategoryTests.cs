using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

public class CategoryTests : IClassFixture<TestFactory>
{
    private readonly TestFactory _factory;

    public CategoryTests(TestFactory factory)
    {
        _factory = factory;
    }

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    private static Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, object body)
        => TestHelpers.SendJsonAsync(client, method, url, body);

    private static async Task<int> CreateCategory(HttpClient staff, string name)
    {
        var response = await Send(staff, HttpMethod.Post, "/api/admin/categories", new { name });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private static Task<HttpResponseMessage> SetArchived(HttpClient staff, int id, bool archived)
        => Send(staff, HttpMethod.Patch, $"/api/admin/categories/{id}/archive", new { isArchived = archived });

    private static Task<HttpResponseMessage> CreateItem(HttpClient staff, string name, int categoryId)
        => Send(staff, HttpMethod.Post, "/api/admin/menu-items",
            new { name, description = "x", price = 5.00m, categoryId });

    // ---- authorization ----

    [Fact]
    public async Task List_WithoutToken_Returns401()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/admin/categories");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("POST", "/api/admin/categories")]
    [InlineData("PUT", "/api/admin/categories/1")]
    [InlineData("PATCH", "/api/admin/categories/1/archive")]
    public async Task EveryWriteEndpoint_WithoutToken_Returns401(string method, string url)
    {
        var client = _factory.CreateClient();

        var response = await Send(client, new HttpMethod(method), url, new { name = "x", isArchived = true });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---- create ----

    [Fact]
    public async Task Create_ReturnsTheCategory_AndItAppearsInTheListWithNoItems()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var name = Unique("Desserts");

        var response = await Send(staff, HttpMethod.Post, "/api/admin/categories", new { name = "  " + name + "  " });
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        var list = await staff.GetFromJsonAsync<JsonElement>("/api/admin/categories");
        var listed = list.EnumerateArray()
            .Single(c => c.GetProperty("id").GetInt32() == created.GetProperty("id").GetInt32());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(name, created.GetProperty("name").GetString());   // trimmed
        Assert.Equal(0, listed.GetProperty("itemCount").GetInt32());
        Assert.False(listed.GetProperty("isArchived").GetBoolean());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Create_BlankName_Returns400(string name)
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var response = await Send(staff, HttpMethod.Post, "/api/admin/categories", new { name });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_TooLongName_Returns400()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var response = await Send(staff, HttpMethod.Post, "/api/admin/categories", new { name = new string('x', 51) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_DuplicateName_Returns409_EvenWithDifferentCase()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var name = Unique("Specials");
        await CreateCategory(staff, name);

        var response = await Send(staff, HttpMethod.Post, "/api/admin/categories", new { name = name.ToUpper() });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Create_SameNameAsAnArchivedCategory_Succeeds()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var name = Unique("Revived");
        var id = await CreateCategory(staff, name);
        await SetArchived(staff, id, true);

        var response = await Send(staff, HttpMethod.Post, "/api/admin/categories", new { name });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ANewCategory_CanReceiveAnItem_ThenAppearsOnTheCustomerMenu()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var customer = _factory.CreateClient();
        var categoryName = Unique("Brunch");
        var categoryId = await CreateCategory(staff, categoryName);

        var before = await customer.GetStringAsync("/api/menu");
        var item = await CreateItem(staff, Unique("Pancakes"), categoryId);
        var after = await customer.GetStringAsync("/api/menu");

        Assert.DoesNotContain(categoryName, before);   // an empty category stays hidden
        Assert.Equal(HttpStatusCode.OK, item.StatusCode);
        Assert.Contains(categoryName, after);
    }

    // ---- rename ----

    [Fact]
    public async Task Rename_ChangesTheName_AndTheCustomerMenuShowsIt()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var customer = _factory.CreateClient();
        var id = await CreateCategory(staff, Unique("Old"));
        await TestHelpers.AddMenuItemAsync(_factory, Unique("Thing"), 4.00m, categoryId: id);
        var newName = Unique("New");

        var response = await Send(staff, HttpMethod.Put, $"/api/admin/categories/{id}", new { name = newName });
        var menu = await customer.GetStringAsync("/api/menu");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(newName, menu);
    }

    [Fact]
    public async Task Rename_ToItsOwnCurrentName_DoesNotClashWithItself()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var name = Unique("Same");
        var id = await CreateCategory(staff, name);

        var response = await Send(staff, HttpMethod.Put, $"/api/admin/categories/{id}", new { name });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Rename_ToAnExistingName_Returns409()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var taken = Unique("Taken");
        await CreateCategory(staff, taken);
        var id = await CreateCategory(staff, Unique("Other"));

        var response = await Send(staff, HttpMethod.Put, $"/api/admin/categories/{id}", new { name = taken });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Rename_UnknownCategory_Returns404()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var response = await Send(staff, HttpMethod.Put, "/api/admin/categories/99999", new { name = Unique("X") });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- archive and restore ----

    [Fact]
    public async Task Archive_HidesTheCategoryAndItsItems_AndRestoreBringsThemBack()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var customer = _factory.CreateClient();
        var categoryName = Unique("Seasonal");
        var itemName = Unique("Special");
        var id = await CreateCategory(staff, categoryName);
        await TestHelpers.AddMenuItemAsync(_factory, itemName, 4.00m, categoryId: id);

        var archive = await SetArchived(staff, id, true);
        var whileArchived = await customer.GetStringAsync("/api/menu");
        var restore = await SetArchived(staff, id, false);
        var afterRestore = await customer.GetStringAsync("/api/menu");

        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
        Assert.DoesNotContain(categoryName, whileArchived);
        Assert.DoesNotContain(itemName, whileArchived);
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        Assert.Contains(categoryName, afterRestore);
        Assert.Contains(itemName, afterRestore);
    }

    [Fact]
    public async Task Archiving_DoesNotChangeTheItemsOwnFlags()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var customer = _factory.CreateClient();
        var id = await CreateCategory(staff, Unique("Flags"));
        var itemId = await TestHelpers.AddMenuItemAsync(_factory, Unique("SoldOut"), 4.00m, available: false, categoryId: id);

        await SetArchived(staff, id, true);
        await SetArchived(staff, id, false);
        var menu = await customer.GetFromJsonAsync<JsonElement>("/api/menu");
        var item = menu.EnumerateArray()
            .SelectMany(c => c.GetProperty("items").EnumerateArray())
            .Single(i => i.GetProperty("id").GetInt32() == itemId);

        Assert.False(item.GetProperty("isAvailable").GetBoolean());
    }

    [Fact]
    public async Task Restore_WhenAnActiveCategoryHasTheSameName_Returns409()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var name = Unique("Clash");
        var oldId = await CreateCategory(staff, name);
        await SetArchived(staff, oldId, true);
        await CreateCategory(staff, name);

        var response = await SetArchived(staff, oldId, false);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Archive_UnknownCategory_Returns404()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var response = await SetArchived(staff, 99999, true);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- the leak points ----

    [Fact]
    public async Task Order_ForAnItemInAnArchivedCategory_IsRejectedAndNothingIsSaved()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var customer = _factory.CreateClient();
        var id = await CreateCategory(staff, Unique("Gone"));
        var itemId = await TestHelpers.AddMenuItemAsync(_factory, Unique("Stale"), 4.00m, categoryId: id);
        await SetArchived(staff, id, true);
        var before = await TestHelpers.CountOrdersAsync(_factory);

        var response = await TestHelpers.PostOrderAsync(customer, (itemId, 1));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await TestHelpers.CountOrdersAsync(_factory));
    }

    [Fact]
    public async Task CreatingAnItem_InAnArchivedCategory_Returns400()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var id = await CreateCategory(staff, Unique("Closed"));
        await SetArchived(staff, id, true);

        var response = await CreateItem(staff, Unique("Nope"), id);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task MovingAnItem_IntoAnArchivedCategory_Returns400()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var archivedId = await CreateCategory(staff, Unique("Closed"));
        await SetArchived(staff, archivedId, true);
        var itemId = await TestHelpers.AddMenuItemAsync(_factory, Unique("Mover"), 4.00m);

        var response = await Send(staff, HttpMethod.Put, $"/api/admin/menu-items/{itemId}",
            new { name = Unique("Mover"), description = "x", price = 4.00m, categoryId = archivedId });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task EditingAnItem_InAnArchivedCategory_WithoutMovingIt_Succeeds()
    {
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var id = await CreateCategory(staff, Unique("Closed"));
        var itemId = await TestHelpers.AddMenuItemAsync(_factory, Unique("Typo"), 4.00m, categoryId: id);
        await SetArchived(staff, id, true);

        var response = await Send(staff, HttpMethod.Put, $"/api/admin/menu-items/{itemId}",
            new { name = Unique("Fixed"), description = "x", price = 4.00m, categoryId = id });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
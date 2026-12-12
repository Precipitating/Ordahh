using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ordahh.Api.Services;
public class TestFactory : WebApplicationFactory<Program>
{
    public FakePaymentGateway Gateway { get; } = new();

    protected virtual int OrderLimit => 1000;

    public FakeEmailSender Emails { get; } = new();

    protected virtual bool RequireOnline => false;
    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(),
        $"ordahh-tests-{Guid.NewGuid():N}.db"
    );

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Do not load Development user secrets.
        builder.UseEnvironment("Testing");

        // Supply configuration through host settings.
        builder.UseSetting("Jwt:Key",
            "test-only-secret-key-that-is-at-least-32-characters-long");

        builder.UseSetting("Stripe:WebhookSecret", "whsec_test_secret_for_tests");
        builder.UseSetting("Jwt:Issuer", "Ordahh.Tests");
        builder.UseSetting("Jwt:Audience", "Ordahh.Tests");
        builder.UseSetting("RateLimit:LoginPermitLimit", "1000");
        builder.UseSetting("RateLimit:AccountPermitLimit", "1000");
        // Required by the database seeding process.
        builder.UseSetting("Seed:StaffUsername", "testadmin");
        builder.UseSetting("Seed:StaffPassword", "TestPassword123!");
        builder.UseSetting("RateLimit:OrderPermitLimit", OrderLimit.ToString());
        builder.UseSetting("Payments:RequireOnline", RequireOnline ? "true" : "false");

        // Give this factory its own SQLite database.
        builder.UseSetting(
            "ConnectionStrings:Default",
            $"Data Source={_databasePath}"
        );

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IPaymentGateway>();
            services.AddSingleton<IPaymentGateway>(Gateway);
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Emails);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (!disposing)
            return;

        // Release SQLite connections before deleting the file.
        SqliteConnection.ClearAllPools();

        if (File.Exists(_databasePath))
            File.Delete(_databasePath);
    }
}

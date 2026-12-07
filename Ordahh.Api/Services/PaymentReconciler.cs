using Microsoft.EntityFrameworkCore;
using Ordahh.Api.Data;
using Ordahh.Api.Models;

namespace Ordahh.Api.Services;

// Every few minutes, resolves orders whose payment window has ended without a webhook.
public class PaymentReconciler : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _config;
    private readonly ILogger<PaymentReconciler> _logger;

    public PaymentReconciler(
        IServiceScopeFactory scopes,
        IConfiguration config,
        ILogger<PaymentReconciler> logger)
    {
        _scopes = scopes;
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var minutes = _config.GetValue("Payments:ReconcileIntervalMinutes", 2);
        if (minutes <= 0) return;   // 0 switches the job off

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);   // let the app finish starting
        }
        catch (OperationCanceledException)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes));
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogError(e, "Payment reconciliation run failed");
            }
        }
        while (await NextTickAsync(timer, stoppingToken));
    }

    private static async Task<bool> NextTickAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var payments = scope.ServiceProvider.GetRequiredService<PaymentService>();

        var graceCutoff = DateTime.UtcNow.AddMinutes(-2);   // give the normal webhook time to arrive first
        var oldest = DateTime.UtcNow.AddDays(-14);          // very old rows are left for staff to check by hand

        var sessions = await db.Orders
            .AsNoTracking()
            .Where(o =>
                o.Status == OrderStatus.PendingPayment &&
                o.PaymentRef != null &&
                o.PaymentExpiresAt != null &&
                o.PaymentExpiresAt < graceCutoff &&
                o.PaymentExpiresAt > oldest)
            .OrderBy(o => o.PaymentExpiresAt)
            .Select(o => o.PaymentRef!)
            .Take(50)
            .ToListAsync(ct);

        foreach (var sessionId in sessions)
        {
            ct.ThrowIfCancellationRequested();

            var outcome = await payments.ReconcileAsync(sessionId);

            if (outcome is ReconcileOutcome.Paid or ReconcileOutcome.Expired)
                _logger.LogInformation("Reconciled session {SessionId}: {Outcome}", sessionId, outcome);
        }
    }
}
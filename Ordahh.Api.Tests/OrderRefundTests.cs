using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ordahh.Api.Data;
using Ordahh.Api.Models;
using Ordahh.Api.Services;
using System.Net;
using System.Net.Http.Json;

public class OrderRefundTests : IClassFixture<TestFactory>
{
    private readonly TestFactory _factory;

    public OrderRefundTests(TestFactory factory)
    {
        _factory = factory;
    }


    private async Task<int> CreateCancelledPaidOrderAsync()
    {
        var customer = _factory.CreateClient();

        var orderId = await TestHelpers.CreateOrderAsync(customer);

        using var scope = _factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();

        var order = await db.Orders.FirstAsync(o => o.Id == orderId);

        order.Status = OrderStatus.Cancelled;
        order.PaidAt = DateTime.UtcNow;
        order.PaymentRef = "cs_test_refund_" + Guid.NewGuid().ToString("N");

        await db.SaveChangesAsync();

        return orderId;
    }

    private async Task<(int OrderId, string SessionId)> CreatePaidOrderAsync(
    OrderStatus status = OrderStatus.Received)
    {
        var customer = _factory.CreateClient();
        var orderId = await TestHelpers.CreateOrderAsync(customer);
        var sessionId = "cs_test_paid_" + Guid.NewGuid().ToString("N");

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();

        var order = await db.Orders.FirstAsync(o => o.Id == orderId);

        order.Status = status;
        order.PaidAt = status is OrderStatus.Received or OrderStatus.Preparing
            ? DateTime.UtcNow
            : null;
        order.PaymentRef = sessionId;

        await db.SaveChangesAsync();

        return (orderId, sessionId);
    }

    [Fact]
    public async Task StaffCancelsPreparingPaidOrder_Refunds()
    {
        var (orderId, sessionId) = await CreatePaidOrderAsync(OrderStatus.Preparing);
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var callsBefore = _factory.Gateway.RefundCalls.Count;

        var response = await staff.PatchAsJsonAsync(
            $"/api/orders/{orderId}/status",
            new { status = OrderStatus.Cancelled, reason = "KitchenError" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(callsBefore + 1, _factory.Gateway.RefundCalls.Count);
        Assert.Equal(sessionId, _factory.Gateway.RefundCalls.Last().SessionId);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var order = await db.Orders.FirstAsync(o => o.Id == orderId);

        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Equal("succeeded", order.RefundStatus);
    }

    [Fact]
    public async Task CancellingAPreparingOrder_ReturnsStock()
    {
        var customer = _factory.CreateClient();
        var itemId = await TestHelpers.AddMenuItemAsync(_factory, $"Prep-{Guid.NewGuid():N}", 4.00m, stock: 5);
        var orderId = await TestHelpers.CreateOrderAsync(customer, itemId, 2);
        Assert.Equal(3, await TestHelpers.GetStockAsync(_factory, itemId));

        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        var preparing = await staff.PatchAsJsonAsync(
            $"/api/orders/{orderId}/status", new { status = OrderStatus.Preparing });
        Assert.Equal(HttpStatusCode.OK, preparing.StatusCode);

        var response = await staff.PatchAsJsonAsync(
            $"/api/orders/{orderId}/status", new { status = OrderStatus.Cancelled, reason = "KitchenError" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(5, await TestHelpers.GetStockAsync(_factory, itemId));
    }

    [Fact]
    public async Task StaffCancelsPreparingUnpaidOrder_DoesNotRequestRefund()
    {
        var customer = _factory.CreateClient();
        var orderId = await TestHelpers.CreateOrderAsync(customer);
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        await staff.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = OrderStatus.Preparing });
        var callsBefore = _factory.Gateway.RefundCalls.Count;

        var response = await staff.PatchAsJsonAsync(
            $"/api/orders/{orderId}/status",
            new { status = OrderStatus.Cancelled, reason = "KitchenError" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(callsBefore, _factory.Gateway.RefundCalls.Count);
    }

    [Fact]
    public async Task CancellingAReceivedOrder_StillReturnsStock()
    {
        var customer = _factory.CreateClient();
        var itemId = await TestHelpers.AddMenuItemAsync(_factory, $"Recv-{Guid.NewGuid():N}", 4.00m, stock: 5);
        var orderId = await TestHelpers.CreateOrderAsync(customer, itemId, 2);

        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        await staff.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = OrderStatus.Cancelled, reason = "KitchenError" });

        Assert.Equal(5, await TestHelpers.GetStockAsync(_factory, itemId));
    }

    [Fact]
    public async Task ACompletedOrder_CannotBeCancelled()
    {
        var customer = _factory.CreateClient();
        var orderId = await TestHelpers.CreateOrderAsync(customer);
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        await staff.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = OrderStatus.Preparing });
        await staff.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = OrderStatus.Completed });

        var response = await staff.PatchAsJsonAsync($"/api/orders/{orderId}/status", new { status = OrderStatus.Cancelled, reason = "KitchenError" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task RetryRefund_CancelledPaidOrder_ReturnsSuccess()
    {
        // Arrange
        var orderId = await CreateCancelledPaidOrderAsync();
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);


        var callsBefore = _factory.Gateway.RefundCalls.Count;

        // Act
        var response = await staff.PostAsync(
            $"/api/orders/{orderId}/refund",
            null);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Assert.Equal(callsBefore + 1, _factory.Gateway.RefundCalls.Count);

        var refundCall = _factory.Gateway.RefundCalls.Last();

        Assert.StartsWith("cs_test_refund_", refundCall.SessionId);
        Assert.StartsWith("refund-", refundCall.IdempotencyKey);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();

        var order = await db.Orders.FirstAsync(o => o.Id == orderId);

        Assert.Equal($"re_test_refund-{order.TrackingCode}-1", order.RefundId);
        Assert.NotNull(order.RefundedAt);
    }


    [Fact]
    public async Task RetryRefund_CancelledUnpaidOrder_ReturnsConflict()
    {
        // Arrange
        var customer = _factory.CreateClient();
        var orderId = await TestHelpers.CreateOrderAsync(customer);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
            var order = await db.Orders.FirstAsync(o => o.Id == orderId);

            order.Status = OrderStatus.Cancelled;
            await db.SaveChangesAsync();
        }

        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var callsBefore = _factory.Gateway.RefundCalls.Count;

        // Act
        var response = await staff.PostAsync(
            $"/api/orders/{orderId}/refund",
            null);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(callsBefore, _factory.Gateway.RefundCalls.Count);
    }

    [Fact]
    public async Task StaffCancelsPaidOrder_WhenGatewayThrows_StillCancels_AndRetryReusesTheSameKey()
    {
        var (orderId, sessionId) = await CreatePaidOrderAsync();
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        _factory.Gateway.RefundException = new HttpRequestException("Simulated network failure");

        try
        {
            var cancel = await staff.PatchAsJsonAsync(
                $"/api/orders/{orderId}/status",
                new { status = OrderStatus.Cancelled, reason = "KitchenError" });

            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
                var order = await db.Orders.FirstAsync(o => o.Id == orderId);

                Assert.Equal(OrderStatus.Cancelled, order.Status);
                Assert.NotNull(order.PaidAt);
                Assert.Null(order.RefundId);
                Assert.Equal(0, order.RefundRetryCount);   // no answer from Stripe, so the key is not burned
            }

            _factory.Gateway.RefundException = null;

            var retry = await staff.PostAsync($"/api/orders/{orderId}/refund", null);
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
                var order = await db.Orders.FirstAsync(o => o.Id == orderId);

                Assert.Equal("succeeded", order.RefundStatus);

                var keys = _factory.Gateway.RefundCalls
                    .Where(c => c.SessionId == sessionId)
                    .Select(c => c.IdempotencyKey)
                    .ToList();

                Assert.Equal(2, keys.Count);
                Assert.All(keys, k => Assert.Equal($"refund-{order.TrackingCode}-1", k));
            }
        }
        finally
        {
            _factory.Gateway.RefundException = null;
        }
    }

    [Fact]
    public async Task RefundWebhook_CannotDowngradeASucceededRefund()
    {
        var (orderId, _) = await CreatePaidOrderAsync();
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        await staff.PatchAsJsonAsync(
            $"/api/orders/{orderId}/status",
            new { status = OrderStatus.Cancelled, reason = "KitchenError" });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var service = scope.ServiceProvider.GetRequiredService<PaymentService>();

        var before = await db.Orders.AsNoTracking().FirstAsync(o => o.Id == orderId);
        Assert.Equal("succeeded", before.RefundStatus);

        await service.UpdateRefundStatusAsync(before.RefundId!, "pending");   // a late, out-of-order event

        var after = await db.Orders.AsNoTracking().FirstAsync(o => o.Id == orderId);
        Assert.Equal("succeeded", after.RefundStatus);
        Assert.Equal(before.RefundedAt, after.RefundedAt);
    }

    [Fact]
    public async Task RefundWebhook_ForARefundNotStoredYet_Throws_SoStripeRetries()
    {
        using var scope = _factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<PaymentService>();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateRefundStatusAsync("re_not_stored_yet", "succeeded"));
    }

    [Fact]
    public async Task RetryRefund_AlreadyRefundedOrder_DoesNotRefundAgain()
    {
        // Arrange
        var orderId = await CreateCancelledPaidOrderAsync();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
            var order = await db.Orders.FirstAsync(o => o.Id == orderId);

            order.RefundId = "re_existing_refund";
            order.RefundStatus = "succeeded";
            order.RefundedAt = DateTime.UtcNow;

            await db.SaveChangesAsync();
        }

        var callsBefore = _factory.Gateway.RefundCalls.Count;
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        // Act
        var response = await staff.PostAsync(
            $"/api/orders/{orderId}/refund",
            null);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(callsBefore, _factory.Gateway.RefundCalls.Count);
    }

    [Fact]
    public async Task RetryRefund_UnknownOrder_ReturnsNotFound()
    {
        // Arrange
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var callsBefore = _factory.Gateway.RefundCalls.Count;

        // Act
        var response = await staff.PostAsync(
            "/api/orders/999999/refund",
            null);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(callsBefore, _factory.Gateway.RefundCalls.Count);
    }


    [Fact]
    public async Task RetryRefund_GatewayReturnsFailed_RecordsFailedRefund()
    {
        // Arrange
        var orderId = await CreateCancelledPaidOrderAsync();
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var callsBefore = _factory.Gateway.RefundCalls.Count;

        _factory.Gateway.ShouldFailRefund = true;

        try
        {
            // Act
            var response = await staff.PostAsync(
                $"/api/orders/{orderId}/refund", null);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(callsBefore + 1, _factory.Gateway.RefundCalls.Count);

            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();

            var order = await db.Orders.FirstAsync(o => o.Id == orderId);

            Assert.Equal("failed", order.RefundStatus);
            Assert.Equal($"re_test_refund-{order.TrackingCode}-1", order.RefundId);
            Assert.Null(order.RefundedAt);
            Assert.Equal(1, order.RefundRetryCount);
        }
        finally
        {
            _factory.Gateway.ShouldFailRefund = false;
        }
    }



    [Fact]
    public async Task StaffCancelsPaidOrder_RequestsRefund()
    {
        var (orderId, sessionId) = await CreatePaidOrderAsync();
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var callsBefore = _factory.Gateway.RefundCalls.Count;

        var response = await staff.PatchAsJsonAsync(
            $"/api/orders/{orderId}/status",
            new { status = OrderStatus.Cancelled, reason = "KitchenError" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(callsBefore + 1, _factory.Gateway.RefundCalls.Count);
        Assert.Equal(sessionId, _factory.Gateway.RefundCalls.Last().SessionId);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var order = await db.Orders.FirstAsync(o => o.Id == orderId);

        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.NotNull(order.PaidAt);
        Assert.Equal($"re_test_refund-{order.TrackingCode}-1", order.RefundId);
        Assert.NotNull(order.RefundedAt);
    }


    [Fact]
    public async Task StaffCancelsUnpaidOrder_DoesNotRequestRefund()
    {
        var customer = _factory.CreateClient();
        var orderId = await TestHelpers.CreateOrderAsync(customer);

        var staff = await TestHelpers.CreateStaffClientAsync(_factory);
        var callsBefore = _factory.Gateway.RefundCalls.Count;

        var response = await staff.PatchAsJsonAsync(
            $"/api/orders/{orderId}/status",
            new { status = OrderStatus.Cancelled, reason = "KitchenError" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(callsBefore, _factory.Gateway.RefundCalls.Count);
    }
    [Fact]
    public async Task ConfirmPaid_CancelledOrder_RecordsPaymentAndRefunds()
    {
        var (orderId, sessionId) =
            await CreatePaidOrderAsync(OrderStatus.Cancelled);

        var callsBefore = _factory.Gateway.RefundCalls.Count;

        using var scope = _factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<PaymentService>();

        var result = await service.ConfirmPaidAsync(sessionId);

        Assert.True(result);
        Assert.Equal(callsBefore + 1, _factory.Gateway.RefundCalls.Count);
        Assert.Equal(sessionId, _factory.Gateway.RefundCalls.Last().SessionId);

        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var order = await db.Orders.FirstAsync(o => o.Id == orderId);

        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.NotNull(order.PaidAt);
        Assert.Equal($"re_test_refund-{order.TrackingCode}-1", order.RefundId);
        Assert.NotNull(order.RefundedAt);
    }


    [Fact]
    public async Task ConfirmPaid_DuplicateLateConfirmation_DoesNotRefundTwice()
    {
        var (_, sessionId) =
            await CreatePaidOrderAsync(OrderStatus.Cancelled);

        using var scope = _factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<PaymentService>();

        var firstResult = await service.ConfirmPaidAsync(sessionId);
        var callsAfterFirst = _factory.Gateway.RefundCalls.Count;

        var secondResult = await service.ConfirmPaidAsync(sessionId);

        Assert.True(firstResult);
        Assert.False(secondResult);
        Assert.Equal(callsAfterFirst, _factory.Gateway.RefundCalls.Count);
    }

    [Fact]
    public async Task ConfirmPaid_DuplicateConfirmation_OnlyProcessesOnce()
    {
        var (orderId, sessionId) =
            await CreatePaidOrderAsync(OrderStatus.PendingPayment);

        using var scope = _factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<PaymentService>();

        var firstResult = await service.ConfirmPaidAsync(sessionId);
        var secondResult = await service.ConfirmPaidAsync(sessionId);

        Assert.True(firstResult);
        Assert.False(secondResult);

        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var order = await db.Orders.FirstAsync(o => o.Id == orderId);

        Assert.Equal(OrderStatus.Received, order.Status);
        Assert.NotNull(order.PaidAt);
        Assert.Null(order.RefundId);
    }


    [Fact]
    public async Task CancelUnpaid_ExpiredCheckout_DoesNotRefund()
    {
        var (orderId, sessionId) =
            await CreatePaidOrderAsync(OrderStatus.PendingPayment);

        var callsBefore = _factory.Gateway.RefundCalls.Count;

        using var scope = _factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<PaymentService>();

        var result = await service.CancelUnpaidAsync(sessionId);

        Assert.True(result);
        Assert.Equal(callsBefore, _factory.Gateway.RefundCalls.Count);

        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var order = await db.Orders.FirstAsync(o => o.Id == orderId);

        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Null(order.PaidAt);
        Assert.Null(order.RefundId);
    }


    [Fact]
    public async Task ConfirmPaid_AfterCheckoutExpiry_RecordsPaymentAndRefunds()
    {
        var (orderId, sessionId) =
            await CreatePaidOrderAsync(OrderStatus.PendingPayment);

        using var scope = _factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<PaymentService>();

        var expiryResult = await service.CancelUnpaidAsync(sessionId);
        Assert.True(expiryResult);

        var callsBefore = _factory.Gateway.RefundCalls.Count;

        var paymentResult = await service.ConfirmPaidAsync(sessionId);

        Assert.True(paymentResult);
        Assert.Equal(callsBefore + 1, _factory.Gateway.RefundCalls.Count);

        var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
        var order = await db.Orders.FirstAsync(o => o.Id == orderId);

        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.NotNull(order.PaidAt);
        Assert.Equal($"re_test_refund-{order.TrackingCode}-1", order.RefundId);
        Assert.NotNull(order.RefundedAt);
    }

    [Fact]
    public async Task ConfirmPaid_RefundFails_RetryConfirmationRetriesRefund()
    {
        var (_, sessionId) =
            await CreatePaidOrderAsync(OrderStatus.Cancelled);

        using var scope = _factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<PaymentService>();

        _factory.Gateway.ShouldFailRefund = true;

        try
        {
            var firstResult = await service.ConfirmPaidAsync(sessionId);

            Assert.True(firstResult);

            var callsAfterFirst = _factory.Gateway.RefundCalls.Count;

            // Stripe becomes available again
            _factory.Gateway.ShouldFailRefund = false;

            var secondResult = await service.ConfirmPaidAsync(sessionId);

            Assert.False(secondResult);
            Assert.Equal(callsAfterFirst + 1, _factory.Gateway.RefundCalls.Count);

            var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
            var order = await db.Orders.FirstAsync(o => o.PaymentRef == sessionId);

            Assert.Equal(OrderStatus.Cancelled, order.Status);
            Assert.NotNull(order.PaidAt);
            Assert.Equal($"re_test_refund-{order.TrackingCode}-2", order.RefundId);
            Assert.NotNull(order.RefundedAt);
        }
        finally
        {
            _factory.Gateway.ShouldFailRefund = false;
        }

    }

    [Fact]
    public async Task RetryRefund_FailedRefund_CanSucceedOnSecondAttempt()
    {
        // Arrange
        var orderId = await CreateCancelledPaidOrderAsync();
        var staff = await TestHelpers.CreateStaffClientAsync(_factory);

        _factory.Gateway.ShouldFailRefund = true;

        try
        {
            // First attempt: refund returns failed.
            var firstResponse = await staff.PostAsync(
                $"/api/orders/{orderId}/refund", null);

            Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
                var order = await db.Orders.FirstAsync(o => o.Id == orderId);

                Assert.Equal("failed", order.RefundStatus);
                Assert.Equal($"re_test_refund-{order.TrackingCode}-1", order.RefundId);
                Assert.Equal(1, order.RefundRetryCount);
            }

            var firstKey = _factory.Gateway.RefundCalls.Last().IdempotencyKey;

            // Second attempt: refund succeeds.
            _factory.Gateway.ShouldFailRefund = false;

            var secondResponse = await staff.PostAsync(
                $"/api/orders/{orderId}/refund", null);

            Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);

            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDBContext>();
                var order = await db.Orders.FirstAsync(o => o.Id == orderId);

                Assert.Equal("succeeded", order.RefundStatus);
                Assert.Equal($"re_test_refund-{order.TrackingCode}-2", order.RefundId);
                Assert.NotNull(order.RefundedAt);
                Assert.Equal(2, order.RefundRetryCount);
            }

            var secondKey = _factory.Gateway.RefundCalls.Last().IdempotencyKey;

            Assert.NotEqual(firstKey, secondKey);
            Assert.Equal(2, _factory.Gateway.RefundCalls.Count);
        }
        finally
        {
            _factory.Gateway.ShouldFailRefund = false;
        }
    }

}
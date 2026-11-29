using System.Net;
using System.Text.Json;
using FluentAssertions;
using Khyout.Domain.Enums;
using Khyout.Infrastructure.BackgroundJobs;
using Khyout.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Khyout.Api.IntegrationTests;

public class ExpiryTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public ExpiryTests(TestAppFactory factory)
    {
        _factory = factory;
        _factory.InitializeDatabase();
    }

    [Fact]
    public async Task Expiration_processor_expires_overdue_bids_and_rfqs()
    {
        var (buyerClient, _) = await TestApi.VerifiedBuyerAsync(_factory, "+963900500001", "Expiry Buyers", "damascus");
        var supplier = await TestApi.VerifiedSupplierClientAsync(_factory, "+963900500002", "Expiry Mills", "homs");

        var categoryId = (await TestApi.SendAsync(buyerClient, HttpMethod.Get, "/api/v1/categories"))
            .Data!.Value[0].GetProperty("id").GetGuid();

        var (_, createData, _) = await TestApi.SendAsync(buyerClient, HttpMethod.Post, "/api/v1/rfqs",
            new
            {
                categoryId,
                title = "Expiry probe RFQ",
                description = (string?)null,
                quantityNeeded = 10m,
                unitOfMeasure = "Kg",
                targetDeliveryDate = "2026-12-01",
                closingDate = "2026-12-15T00:00:00+00:00"
            });
        var rfqId = createData!.Value.GetProperty("id").GetGuid();

        // Bid valid for 1 minute (TestClock starts at 12:00Z).
        var (bidStatus, bidData, bidError) = await TestApi.SendAsync(supplier, HttpMethod.Post, $"/api/v1/rfqs/{rfqId}/quotations",
            new { unitPrice = 2m, currency = "USD", validUntil = "2026-09-29T12:01:00+00:00", leadTimeDays = 5, note = (string?)null });
        bidStatus.Should().Be(HttpStatusCode.OK, "bid should be accepted ({0})", bidError?.ToString());
        var quoteId = bidData!.Value.GetProperty("quotationId").GetGuid();

        // Advance past validity: BEFORE the worker runs, accepting must already fail with
        // quotation_expired (accept-time re-validation).
        _factory.Clock.Advance(TimeSpan.FromMinutes(2));
        var (acceptStatus, _, acceptError) = await TestApi.SendAsync(buyerClient, HttpMethod.Post, $"/api/v1/quotations/{quoteId}/accept");
        acceptStatus.Should().Be(HttpStatusCode.Conflict);
        acceptError!.Value.GetProperty("code").GetString().Should().Be("quotation_expired");

        // Run the processor: the bid is marked Expired and the supplier can see it.
        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ExpirationProcessor>().ProcessAsync();
        }

        var (listStatus, listData, _) = await TestApi.SendAsync(supplier, HttpMethod.Get, $"/api/v1/rfqs/{rfqId}/quotations");
        listStatus.Should().Be(HttpStatusCode.OK);
        listData!.Value.GetProperty("items")[0].GetProperty("status").GetString().Should().Be("Expired");

        // Advance past RFQ closing and run again: the RFQ expires.
        _factory.Clock.Advance(TimeSpan.FromDays(120));
        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ExpirationProcessor>().ProcessAsync();
        }

        // The clock jump also outlived the 15-minute access token, so sign in again rather than
        // sending a token that is now genuinely expired.
        var refreshedTokens = await TestApi.LoginAsync(_factory, "+963900500001");
        var freshBuyer = _factory.WithToken(refreshedTokens.AccessToken);

        var (rfqStatus, rfqData, _) = await TestApi.SendAsync(freshBuyer, HttpMethod.Get, $"/api/v1/rfqs/{rfqId}");
        rfqStatus.Should().Be(HttpStatusCode.OK);
        rfqData!.Value.GetProperty("rfq").GetProperty("status").GetString().Should().Be("Expired");
    }
}

public class OutboxTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public OutboxTests(TestAppFactory factory)
    {
        _factory = factory;
        _factory.InitializeDatabase();
    }

    [Fact]
    public async Task Retry_resends_only_to_recipients_that_failed()
    {
        var supplierA = await TestApi.VerifiedSupplierClientAsync(_factory, "+963900600001", "Fanout A", "homs");
        var productA = await TestApi.CreateActiveProductAsync(_factory, supplierA);
        var supplierB = await TestApi.VerifiedSupplierClientAsync(_factory, "+963900600002", "Fanout B", "homs");
        await TestApi.CreateActiveProductAsync(_factory, supplierB);
        var (buyerClient, _) = await TestApi.VerifiedBuyerAsync(_factory, "+963900600003", "Fanout Buyers", "damascus");

        var categoryId = (await TestApi.SendAsync(buyerClient, HttpMethod.Get, "/api/v1/categories"))
            .Data!.Value[0].GetProperty("id").GetGuid();
        const string title = "Per-recipient RFQ";
        await TestApi.SendAsync(buyerClient, HttpMethod.Post, "/api/v1/rfqs",
            new
            {
                categoryId,
                title,
                description = (string?)null,
                quantityNeeded = 5m,
                unitOfMeasure = "Kg",
                targetDeliveryDate = "2026-12-01",
                closingDate = "2026-12-15T00:00:00+00:00"
            });

        await _factory.WithDbAsync(async db =>
        {
            (await db.Users.FirstAsync(u => u.PhoneNumber == "+963900600001")).SetTelegramChatId("963900601", _factory.Clock.UtcNow);
            (await db.Users.FirstAsync(u => u.PhoneNumber == "+963900600002")).SetTelegramChatId("963900602", _factory.Clock.UtcNow);
            await db.SaveChangesAsync();
            return true;
        });

        // First pass: chat B fails, chat A succeeds. The message must stay pending for B only.
        _factory.Telegram.FailingTargets.Add("963900602");
        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().ProcessAsync();
        }

        var stillPending = await _factory.WithDbAsync(async db =>
        {
            var message = await db.OutboxMessages
                .Where(m => m.Type == OutboxMessageType.RfqCreated && m.Payload.Contains(title))
                .SingleAsync();
            message.DeliveredRecipients.Should().Contain("963900601").And.NotContain("963900602");
            return message.Status == OutboxMessageStatus.Pending;
        });
        stillPending.Should().BeTrue();

        // Retry after backoff with B healthy: B receives it once, A is not sent again.
        _factory.Clock.Advance(TimeSpan.FromHours(1));
        _factory.Telegram.FailingTargets.Clear();
        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().ProcessAsync();
        }

        var sends = _factory.Telegram.Sent.Where(s => s.Text.Contains(title)).ToList();
        sends.Count(s => s.Target == "963900601").Should().Be(1, "chat A already received it");
        sends.Count(s => s.Target == "963900602").Should().Be(2, "chat B failed once, then succeeded");

        var finished = await _factory.WithDbAsync(async db =>
            (await db.OutboxMessages.SingleAsync(m => m.Payload.Contains(title))).Status == OutboxMessageStatus.Sent);
        finished.Should().BeTrue();
    }

    [Fact]
    public async Task Outbox_dispatch_resolves_linked_supplier_and_retries_on_failure()
    {
        // Verified supplier with an active product in the seeded category + linked chat id.
        var supplier = await TestApi.VerifiedSupplierClientAsync(_factory, "+963900500004", "Outbox Supplier", "homs");
        var productId = await TestApi.CreateActiveProductAsync(_factory, supplier);

        var (buyerClient, _) = await TestApi.VerifiedBuyerAsync(_factory, "+963900500003", "Outbox Buyers", "damascus");

        var categoryId = (await TestApi.SendAsync(buyerClient, HttpMethod.Get, "/api/v1/categories"))
            .Data!.Value[0].GetProperty("id").GetGuid();

        await TestApi.SendAsync(buyerClient, HttpMethod.Post, "/api/v1/rfqs",
            new
            {
                categoryId,
                title = "Outbox RFQ",
                description = (string?)null,
                quantityNeeded = 5m,
                unitOfMeasure = "Kg",
                targetDeliveryDate = "2026-12-01",
                closingDate = "2026-12-15T00:00:00+00:00"
            });

        await _factory.WithDbAsync(async db =>
        {
            var user = await db.Users.FirstAsync(u => u.PhoneNumber == "+963900500004");
            user.SetTelegramChatId("963900004", _factory.Clock.UtcNow);
            await db.SaveChangesAsync();
            return true;
        });

        // Failure pass: attempts increment, message stays Pending.
        _factory.Telegram.FailAll = true;
        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().ProcessAsync();
        }

        var (attempts, stillPending, sentYet) = await _factory.WithDbAsync(async db =>
        {
            var message = await db.OutboxMessages
                .Where(m => m.Type == OutboxMessageType.RfqCreated)
                .OrderByDescending(m => m.CreatedAt)
                .FirstAsync();
            return (message.Attempts, message.Status == OutboxMessageStatus.Pending, message.Status == OutboxMessageStatus.Sent);
        });

        attempts.Should().BeGreaterThanOrEqualTo((short)1);
        stillPending.Should().BeTrue("a failed delivery must not drop the message");
        sentYet.Should().BeFalse();

        // Move past the retry backoff and deliver.
        _factory.Clock.Advance(TimeSpan.FromMinutes(1));
        _factory.Telegram.FailAll = false;
        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().ProcessAsync();
        }

        var delivered = await _factory.WithDbAsync(async db =>
            await db.OutboxMessages.AnyAsync(m =>
                m.Type == OutboxMessageType.RfqCreated && m.Status == OutboxMessageStatus.Sent));
        delivered.Should().BeTrue();

        _factory.Telegram.Sent.Should().Contain(s => s.Target == "963900004");
        _factory.Telegram.Sent[0].Text.Should().Contain("Outbox RFQ");
    }
}

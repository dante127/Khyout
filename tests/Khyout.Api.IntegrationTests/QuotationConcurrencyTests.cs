using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Khyout.Api.IntegrationTests;

/// <summary>
/// Guards the award path against concurrent accepts. Without serialization two bids on the same
/// RFQ can both be marked Accepted and both award the RFQ, notifying two different winners.
/// </summary>
public class QuotationConcurrencyTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public QuotationConcurrencyTests(TestAppFactory factory)
    {
        _factory = factory;
        _factory.InitializeDatabase();
    }

    [Fact]
    public async Task Concurrent_accepts_of_different_bids_award_exactly_one()
    {
        var (buyerClient, _) = await TestApi.VerifiedBuyerAsync(
            _factory, "+963900500001", "Concurrent Buyers", "damascus");

        var categoryId = (await TestApi.SendAsync(buyerClient, HttpMethod.Get, "/api/v1/categories"))
            .Data!.Value[0].GetProperty("id").GetGuid();

        var (createStatus, createData, createError) = await TestApi.SendAsync(buyerClient, HttpMethod.Post, "/api/v1/rfqs",
            new
            {
                categoryId,
                title = "Concurrency RFQ 200kg",
                description = (string?)null,
                quantityNeeded = 200m,
                unitOfMeasure = "Kg",
                targetDeliveryDate = "2026-12-01",
                closingDate = "2026-12-15T00:00:00+00:00"
            });

        createStatus.Should().Be(HttpStatusCode.OK, "RFQ creation should succeed ({0})", createError?.ToString());
        var rfqId = createData!.Value.GetProperty("id").GetGuid();

        var supplierA = await TestApi.VerifiedSupplierClientAsync(_factory, "+963900500002", "Concurrent Alpha", "homs");
        var supplierB = await TestApi.VerifiedSupplierClientAsync(_factory, "+963900500003", "Concurrent Beta", "homs");

        await TestApi.SendAsync(supplierA, HttpMethod.Post, $"/api/v1/rfqs/{rfqId}/quotations",
            new { unitPrice = 4.2m, currency = "USD", validUntil = "2026-12-10T00:00:00+00:00", leadTimeDays = 14, note = (string?)null });
        await TestApi.SendAsync(supplierB, HttpMethod.Post, $"/api/v1/rfqs/{rfqId}/quotations",
            new { unitPrice = 3.9m, currency = "USD", validUntil = "2026-12-09T00:00:00+00:00", leadTimeDays = 10, note = (string?)null });

        var bids = await _factory.WithDbAsync(async db => await db.RfqQuotations
            .Where(q => q.RfqRequestId == rfqId)
            .Select(q => q.Id)
            .ToListAsync());
        bids.Should().HaveCount(2);

        // Fire both accepts at the same instant. Both target the same RFQ, so they must serialize.
        var accepts = bids
            .Select(bidId => TestApi.SendAsync(buyerClient, HttpMethod.Post, $"/api/v1/quotations/{bidId}/accept"))
            .ToArray();

        var results = await Task.WhenAll(accepts);

        results.Count(r => r.Status == HttpStatusCode.OK)
            .Should().Be(1, "exactly one bid may win the award");

        results.Count(r => r.Status == HttpStatusCode.Conflict)
            .Should().Be(1, "the losing accept must be rejected as a conflict, not silently applied");

        // The persisted state must agree: one Accepted, one Rejected, RFQ awarded once.
        await _factory.WithDbAsync(async db =>
        {
            var rfq = await db.RfqRequests.Include(r => r.Quotations).FirstAsync(r => r.Id == rfqId);

            rfq.Quotations.Count(q => q.Status == Khyout.Domain.Enums.QuotationStatus.Accepted)
                .Should().Be(1, "only one quotation may be Accepted");
            rfq.Quotations.Count(q => q.Status == Khyout.Domain.Enums.QuotationStatus.Rejected)
                .Should().Be(1, "the competing bid must be Rejected");
            rfq.AcceptedQuotationId.Should().NotBeNull("the RFQ must record the winning bid");

            var accepted = rfq.Quotations.Single(q => q.Status == Khyout.Domain.Enums.QuotationStatus.Accepted);
            rfq.AcceptedQuotationId.Should().Be(accepted.Id, "the award must point at the accepted bid");

            return true;
        });

        // Only one winner notification may be queued.
        var acceptedNotifications = await _factory.WithDbAsync(async db => await db.OutboxMessages
            .CountAsync(m => m.Type == Khyout.Domain.Enums.OutboxMessageType.QuotationAccepted));
        acceptedNotifications.Should().Be(1, "exactly one supplier may be told they won");
    }
}

using Khyout.Application.Abstractions;
using Khyout.Application.Common;
using Khyout.Application.Common.Cqrs;
using Khyout.Domain.Common;
using Khyout.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Khyout.Application.Features.Samples;

public sealed record ListSampleRequestsQuery(int PageNumber = 1, int PageSize = 20, string? Status = null)
    : IQuery<PagedResult<SampleDto>>;

public sealed class ListSampleRequestsQueryHandler(IAppDbContext db, ICurrentUser currentUser)
    : IQueryHandler<ListSampleRequestsQuery, PagedResult<SampleDto>>
{
    public async Task<PagedResult<SampleDto>> Handle(
        ListSampleRequestsQuery query,
        CancellationToken cancellationToken)
    {
        var companyId = currentUser.CompanyId
            ?? throw new ForbiddenException("No company is associated with this account.");

        var isAdmin = currentUser.Role == UserRole.Admin;

        var samples = db.SampleRequests
            .AsNoTracking()
            .AsQueryable();

        if (!isAdmin)
        {
            samples = currentUser.Role == UserRole.Supplier
                ? samples.Where(s => s.SupplierCompanyId == companyId)
                : samples.Where(s => s.BuyerCompanyId == companyId);
        }

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            if (!Enum.TryParse<SampleStatus>(query.Status, ignoreCase: true, out var status))
            {
                throw new DomainRuleException("sample_status_invalid", $"'{query.Status}' is not a valid sample status.");
            }

            samples = samples.Where(s => s.Status == status);
        }

        var (page, size) = Pagination.Normalize(query.PageNumber, query.PageSize);
        var total = await samples.LongCountAsync(cancellationToken);

        // Project only the columns the DTO needs (names come from the joined navigations),
        // instead of materialising full entities with their includes.
        var rows = await samples
            .OrderByDescending(s => s.CreatedAt)
            .Skip((page - 1) * size)
            .Take(size)
            .Select(s => new
            {
                s.Id,
                s.BuyerCompanyId,
                BuyerCompanyName = s.BuyerCompany!.Name,
                s.SupplierCompanyId,
                SupplierCompanyName = s.SupplierCompany!.Name,
                s.ProductId,
                ProductTitle = s.Product!.Title,
                s.RfqQuotationId,
                s.Status,
                s.Quantity,
                s.DeliveryCity,
                s.Note,
                s.CreatedAt,
                s.UpdatedAt,
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(r => new SampleDto(
            r.Id,
            r.BuyerCompanyId,
            r.BuyerCompanyName,
            r.SupplierCompanyId,
            r.SupplierCompanyName,
            r.ProductId,
            r.ProductTitle,
            r.RfqQuotationId,
            r.Status.ToString(),
            r.Quantity,
            r.DeliveryCity,
            r.Note,
            r.CreatedAt,
            r.UpdatedAt)).ToList();

        return PagedResult<SampleDto>.Create(items, page, size, total);
    }
}

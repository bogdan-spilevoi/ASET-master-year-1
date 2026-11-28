using FluentValidation;
using SmartLost.BuildingBlocks.Application.Validation;

namespace SmartLost.ListingsService.Application.Queries.GetListings;

public sealed class GetListingsQueryValidator : BasePaginatedValidator<GetListingsQuery>
{
    public GetListingsQueryValidator()
    {
        RuleFor(query => query).Must(query =>
            (query.Latitude is null && query.Longitude is null && query.RadiusMeters is null) ||
            (SmartLost.Contracts.Listings.GeoCoordinates.IsValid(query.Latitude, query.Longitude) && query.RadiusMeters is >= 1 and <= 50000))
            .WithMessage("Supply latitude, longitude and a radius from 1 to 50000 metres together.").WithErrorCode("listings.invalid_radius");
        RuleFor(query => query.Type).IsInEnum().WithErrorCode("listings.invalid_type");
        RuleFor(query => query.AuthorId).NotEqual(Guid.Empty).WithErrorCode("listings.invalid_author_id");
        RuleFor(query => query.CategoryId).NotEqual(Guid.Empty).WithErrorCode("listings.invalid_category_id");
        RuleFor(query => query.PageIndex).Must((query, index) => (long)index * query.PageSize <= int.MaxValue)
            .WithMessage("The requested page offset is too large.").WithErrorCode("pagination.offset_invalid");
    }
}

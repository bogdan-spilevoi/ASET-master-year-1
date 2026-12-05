using FluentValidation;

namespace SmartLost.MatchingService.Application.Queries.GetSuggestionUpdates;

public sealed class GetSuggestionUpdatesQueryValidator : AbstractValidator<GetSuggestionUpdatesQuery>
{
    public GetSuggestionUpdatesQueryValidator()
    {
        RuleFor(query => query.ListingId).NotEmpty().WithErrorCode("matching.listing_id_required");
        RuleFor(query => query.Revision).GreaterThan(0).WithErrorCode("matching.invalid_source_revision");
    }
}

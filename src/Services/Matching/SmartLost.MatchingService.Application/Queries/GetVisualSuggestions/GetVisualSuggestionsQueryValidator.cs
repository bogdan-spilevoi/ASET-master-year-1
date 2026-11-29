using FluentValidation;
using SmartLost.MatchingService.Application.Contracts;

namespace SmartLost.MatchingService.Application.Queries.GetVisualSuggestions;

public sealed class GetVisualSuggestionsQueryValidator : AbstractValidator<GetVisualSuggestionsQuery>
{
    public GetVisualSuggestionsQueryValidator()
    {
        RuleFor(query => query.ListingId).NotEmpty().WithErrorCode("matching.listing_id_required");
        RuleFor(query => query.ExpectedSourceRevision).GreaterThan(0).WithErrorCode("matching.invalid_source_revision");
        RuleFor(query => query.PageSize).InclusiveBetween(1, 100).WithErrorCode("matching.invalid_page_size");
        RuleFor(query => query.Cursor).MaximumLength(VisualSearchCursor.MaximumLength).WithErrorCode("matching.invalid_visual_cursor");
    }
}

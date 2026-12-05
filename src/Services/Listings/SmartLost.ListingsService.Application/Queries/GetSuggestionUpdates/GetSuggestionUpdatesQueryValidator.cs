using FluentValidation;

namespace SmartLost.ListingsService.Application.Queries.GetSuggestionUpdates;

public sealed class GetSuggestionUpdatesQueryValidator : AbstractValidator<GetSuggestionUpdatesQuery>
{
    public GetSuggestionUpdatesQueryValidator()
    {
        RuleFor(query => query.ListingId).NotEmpty();
    }
}

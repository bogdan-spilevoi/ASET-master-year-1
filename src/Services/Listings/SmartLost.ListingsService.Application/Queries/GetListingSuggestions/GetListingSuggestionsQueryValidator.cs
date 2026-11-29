using FluentValidation;

namespace SmartLost.ListingsService.Application.Queries.GetListingSuggestions;

public sealed class GetListingSuggestionsQueryValidator : AbstractValidator<GetListingSuggestionsQuery>
{
    public GetListingSuggestionsQueryValidator()
    {
        RuleFor(query => query.ListingId).NotEmpty();
        RuleFor(query => query.Cursor).MaximumLength(256);
    }
}

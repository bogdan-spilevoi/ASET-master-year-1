using FluentValidation;

namespace SmartLost.ListingsService.Application.Commands.DismissSuggestion;

public sealed class DismissSuggestionCommandValidator : AbstractValidator<DismissSuggestionCommand>
{
    public DismissSuggestionCommandValidator()
    {
        RuleFor(command => command.ListingId).NotEmpty();
        RuleFor(command => command.CandidateId).NotEmpty().NotEqual(command => command.ListingId);
        RuleFor(command => command.SourcePhotoId).NotEmpty();
        RuleFor(command => command.CandidatePhotoId).NotEmpty();
        RuleFor(command => command.SourcePhotoRevision).GreaterThan(0);
        RuleFor(command => command.CandidatePhotoRevision).GreaterThan(0);
    }
}

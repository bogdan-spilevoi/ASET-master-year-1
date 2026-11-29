using MediatR;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Application.Commands.EditOpenListing;

public sealed class EditOpenListingCommandHandler(IListingLifecycleStore store, ICurrentUser user, TimeProvider clock)
    : IRequestHandler<EditOpenListingCommand, Result>
{
    public async Task<Result> Handle(EditOpenListingCommand request, CancellationToken cancellationToken)
    {
        Guid owner = user.GetRequiredUserId();
        Listing listing = await store.GetOwnedOpenAsync(request.ListingId, owner, cancellationToken);
        EditOpenListingDto edit = request.Edit;
        if (edit.CategoryIds is not { Length: > 0 } || edit.Traits is null)
        {
            return Result.Failure(ListingErrors.InvalidPatch);
        }

        List<Category> categories = await store.GetCategoriesAsync(edit.CategoryIds, cancellationToken);
        listing.UpdateDetails(owner, edit.ExpectedRevision, edit.Title, edit.Description, edit.Location ?? string.Empty,
            edit.OccurredOn, clock.GetUtcNow().UtcDateTime, edit.Colour, edit.Traits, categories, edit.Latitude, edit.Longitude);
        if (listing.Revision != edit.ExpectedRevision)
        {
            foreach (MatchDecision decision in await store.GetUnconfirmedAsync(listing.Id, cancellationToken))
            {
                decision.Invalidate();
            }
        }
        return Result.Success();
    }
}

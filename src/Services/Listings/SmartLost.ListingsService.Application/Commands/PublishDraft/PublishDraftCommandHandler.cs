using MediatR;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Application.Monitoring;
using SmartLost.ListingsService.Domain.Entities;

namespace SmartLost.ListingsService.Application.Commands.PublishDraft;

public sealed class PublishDraftCommandHandler(IListingLifecycleStore store, ICategoryCatalog catalog, ICurrentUser user,
    TimeProvider clock, PublicationObservation observation)
    : IRequestHandler<PublishDraftCommand, Result>
{
    public async Task<Result> Handle(PublishDraftCommand request, CancellationToken cancellationToken)
    {
        Guid authorId = user.GetRequiredUserId();
        Listing draft = await store.GetOwnedDraftForPublicationAsync(request.ListingId, authorId, cancellationToken);
        if (draft.Latitude is null)
        {
            return Result.Failure(SmartLost.ListingsService.Domain.Errors.ListingErrors.InvalidPin);
        }

        Category? category = draft.DraftCategoryName is null ? null :
            await catalog.ResolveAsync(draft.DraftCategoryName, draft.DraftBroadClass, cancellationToken);
        observation.LoadedRevision = draft.Revision;
        draft.Publish(authorId, request.ExpectedRevision, clock.GetUtcNow().UtcDateTime, category);
        return Result.Success();
    }
}

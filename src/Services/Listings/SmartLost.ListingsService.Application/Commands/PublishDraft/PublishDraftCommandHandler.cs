using MediatR;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Entities;

namespace SmartLost.ListingsService.Application.Commands.PublishDraft;

public sealed class PublishDraftCommandHandler(IListingLifecycleStore store, ICurrentUser user, TimeProvider clock)
    : IRequestHandler<PublishDraftCommand, Result>
{
    public async Task<Result> Handle(PublishDraftCommand request, CancellationToken cancellationToken)
    {
        Guid authorId = user.GetRequiredUserId();
        Listing draft = await store.GetOwnedDraftForPublicationAsync(request.ListingId, authorId, cancellationToken);
        Category? resolved = draft.DraftCategoryName is string name
            ? await store.ResolveCategoryAsync(name, draft.DraftBroadClass, cancellationToken)
            : null;
        draft.Publish(authorId, request.ExpectedRevision, clock.GetUtcNow().UtcDateTime, resolved);
        return Result.Success();
    }
}

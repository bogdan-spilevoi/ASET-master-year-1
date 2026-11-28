using MediatR;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Application.Commands.DismissSuggestion;

public sealed class DismissSuggestionCommandHandler(ICurrentUser user, ISuggestionStore store)
    : IRequestHandler<DismissSuggestionCommand, Result>
{
    public async Task<Result> Handle(DismissSuggestionCommand request, CancellationToken cancellationToken)
    {
        Guid ownerId = user.GetRequiredUserId();
        SuggestionSnapshot? snapshot = await store.ReadAsync(ownerId, request.ListingId, [request.CandidateId], cancellationToken);
        if (snapshot is null)
        {
            return Result.Failure(ListingErrors.NotFound);
        }

        SuggestionCandidate? candidate = snapshot.Candidates.SingleOrDefault();
        if (!snapshot.Source.Eligible || snapshot.Source.Photo is not PhotoDto sourcePhoto || candidate is null ||
            sourcePhoto.Id != request.SourcePhotoId || sourcePhoto.Revision != request.SourcePhotoRevision ||
            candidate.Photo.Id != request.CandidatePhotoId || candidate.Photo.Revision != request.CandidatePhotoRevision)
        {
            return Result.Failure(ListingErrors.StaleSuggestion);
        }

        await store.DismissAsync(new SuggestionDismissal(ownerId, request.ListingId, request.CandidateId, sourcePhoto.Id,
            sourcePhoto.Revision, candidate.Photo.Id, candidate.Photo.Revision), cancellationToken);
        return Result.Success();
    }
}

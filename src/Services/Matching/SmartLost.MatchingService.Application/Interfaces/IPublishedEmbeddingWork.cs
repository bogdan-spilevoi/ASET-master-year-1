using SmartLost.MatchingService.Domain.ValueObjects;

namespace SmartLost.MatchingService.Application.Interfaces;

public interface IPublishedEmbeddingWork
{
    Task<bool> ScheduleAsync(Guid listingId, EmbeddingVersion version, DateTime nowUtc, DateTime? publicationStartedAtUtc,
        CancellationToken cancellationToken);

    Task<bool> LockCurrentPhotoAsync(Guid listingId, PhotoReference photo, CancellationToken cancellationToken);
}

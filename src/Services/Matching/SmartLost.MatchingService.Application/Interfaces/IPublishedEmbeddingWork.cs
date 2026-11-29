using SmartLost.MatchingService.Domain.ValueObjects;

namespace SmartLost.MatchingService.Application.Interfaces;

public interface IPublishedEmbeddingWork
{
    Task ScheduleAsync(Guid listingId, EmbeddingVersion version, DateTime nowUtc, CancellationToken cancellationToken);

    Task<bool> LockCurrentPhotoAsync(Guid listingId, PhotoReference photo, CancellationToken cancellationToken);
}

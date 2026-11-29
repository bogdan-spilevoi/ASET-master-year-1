using SmartLost.MatchingService.Domain.ValueObjects;

namespace SmartLost.MatchingService.Application.Interfaces;

/// <summary>Coordinates inference for an exact photo and model target across worker replicas.</summary>
public interface IEmbeddingTargetLock
{
    Task<IAsyncDisposable?> TryAcquireAsync(Guid listingId, PhotoReference photo, EmbeddingVersion version,
        CancellationToken cancellationToken);
}

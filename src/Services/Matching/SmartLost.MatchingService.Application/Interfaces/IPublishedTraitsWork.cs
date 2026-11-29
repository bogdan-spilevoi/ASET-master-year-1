namespace SmartLost.MatchingService.Application.Interfaces;

public interface IPublishedTraitsWork
{
    Task StageCurrentAsync(Guid listingId, DateTime now, CancellationToken cancellationToken);
}

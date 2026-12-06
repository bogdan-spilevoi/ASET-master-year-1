using MediatR;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Commands.PublishDraft;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Application.Monitoring;

// Wrap the transaction behavior. Its successful result is only returned after commit.
public sealed class PublicationMonitoringBehavior(PublicationObservation observation, PublicationMonitor monitor)
    : IPipelineBehavior<PublishDraftCommand, Result>
{
    public async Task<Result> Handle(PublishDraftCommand request, RequestHandlerDelegate<Result> next,
        CancellationToken cancellationToken)
    {
        observation.LoadedRevision = null;
        Result result = await next(cancellationToken);
        if (observation.LoadedRevision is int revision)
        {
            monitor.Observe(request.ListingId, request.ExpectedRevision, revision,
                committed: result.IsSuccess, rejectedForRevision: result.Errors.Contains(ListingErrors.RevisionConflict));
        }

        return result;
    }
}

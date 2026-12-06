using System.Text.Json;
using MediatR;
using Microsoft.Extensions.Logging;
using SmartLost.BuildingBlocks.Application.Outbox;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.BuildingBlocks.Messaging.RabbitMq;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Commands.ApplyListingSnapshot;
using SmartLost.MatchingService.Application.Contracts;

namespace SmartLost.MatchingService.Infrastructure.Projection;

/// <summary>
/// Reads Listings snapshot envelopes from RabbitMQ. The projection and embedding schedule commit before this returns true,
/// so the delivery is acknowledged only after commit; database failures propagate and cause redelivery.
/// </summary>
public sealed class ListingSnapshotInbox(ISender sender, ILogger<ListingSnapshotInbox> logger) : IRabbitMqMessageHandler
{
    private static readonly Action<ILogger, Guid, long, string, Exception?> _outcome = LoggerMessage.Define<Guid, long, string>(
        LogLevel.Information, new EventId(1530, "ListingSnapshotHandled"),
        "Listing {ListingId} snapshot at change sequence {ChangeSequence}: {Outcome}.");
    private static readonly Action<ILogger, string, Exception?> _invalid = LoggerMessage.Define<string>(LogLevel.Warning,
        new EventId(1531, "ListingSnapshotInvalid"), "Rejected a listing snapshot message: {Reason}.");

    public async Task<bool> HandleAsync(ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        ListingSearchSnapshot? snapshot;
        DateTime? publicationStartedAtUtc = null;
        try
        {
            OutboxEnvelope? envelope = JsonSerializer.Deserialize<OutboxEnvelope>(body.Span, JsonSerializerOptions.Web);
            if (envelope is not { Type: ListingSearchSnapshot.RoutingKey, Version: ListingSearchSnapshot.Version })
            {
                _invalid(logger, "unsupported type or version", null);
                return false;
            }

            snapshot = JsonSerializer.Deserialize<ListingSearchSnapshot>(envelope.Payload, JsonSerializerOptions.Web);
            if (snapshot is { ChangeSequence: 1, Eligible: true } &&
                envelope.Id != ListingSearchSnapshot.BackfillMessageId(snapshot.ListingId, snapshot.ChangeSequence))
            {
                publicationStartedAtUtc = envelope.OccurredOn.UtcDateTime;
            }
        }
        catch (Exception error) when (error is JsonException or ArgumentException or NotSupportedException)
        {
            _invalid(logger, "malformed JSON", error);
            return false;
        }

        if (snapshot is null)
        {
            _invalid(logger, "empty payload", null);
            return false;
        }

        Result<ListingSnapshotOutcome> result = await sender.Send(new ApplyListingSnapshotCommand(snapshot, publicationStartedAtUtc), cancellationToken);
        if (result.IsFailure)
        {
            _invalid(logger, string.Join(", ", result.Errors.Select(error => error.Code)), null);
            return false;
        }

        _outcome(logger, snapshot.ListingId, snapshot.ChangeSequence, result.Value.ToString(), null);
        return true;
    }
}

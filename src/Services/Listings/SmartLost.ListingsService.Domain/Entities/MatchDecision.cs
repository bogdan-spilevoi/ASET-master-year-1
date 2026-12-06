using SmartLost.BuildingBlocks.Core.Entities;
using SmartLost.BuildingBlocks.Core.Validation;
using SmartLost.ListingsService.Domain.Enums;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Domain.Entities;

public partial class MatchDecision : AggregateRoot<Guid>
{
    private MatchDecision()
    {
    }

    public Guid LostListingId
    {
        get; private set;
    }

    public Listing LostListing { get; private set; } = null!;

    public Guid FoundListingId
    {
        get; private set;
    }

    public Listing FoundListing { get; private set; } = null!;

    public int LostRevision { get; private set; } = 1;

    public int FoundRevision { get; private set; } = 1;

    public MatchDecisionState State { get; private set; } = MatchDecisionState.Suggested;

    public Guid? DecidedBy
    {
        get; private set;
    }

    public DateTime? DecidedAt
    {
        get; private set;
    }

    public Recovery? Recovery
    {
        get; private set;
    }

    public static MatchDecision CreateSuggested(Listing lostListing, Listing foundListing)
    {
        ListingRules.Pair(lostListing, foundListing);
        return new MatchDecision
        {
            Id = Guid.NewGuid(),
            LostListing = lostListing,
            LostListingId = lostListing.Id,
            FoundListing = foundListing,
            FoundListingId = foundListing.Id,
            LostRevision = lostListing.Revision,
            FoundRevision = foundListing.Revision
        };
    }

    // Existing Accepted rows were accepted by the Lost owner. The finder must still respond.
    private bool IsLegacyReservation => State == MatchDecisionState.Accepted && DecidedBy != FoundListing.AuthorId;

    public MatchDecisionState ReviewState => IsLegacyReservation ? MatchDecisionState.Requested : State;

    public void Request(Guid actorId, DateTime requestedAtUtc)
    {
        DecideAsLost(actorId, requestedAtUtc, MatchDecisionState.Requested);
    }

    public void Reject(Guid actorId, DateTime decidedAtUtc)
    {
        DecideAsLost(actorId, decidedAtUtc, MatchDecisionState.Rejected);
    }

    public void Respond(Guid actorId, DateTime decidedAtUtc, bool approve)
    {
        ListingRules.Identity(Id);
        (Listing lost, Listing found) = ListingRules.CurrentPair(this);
        ListingRules.Owner(found.AuthorId, actorId);
        ListingRules.Utc(decidedAtUtc);
        Guard.Against(ReviewState != MatchDecisionState.Requested || Recovery is not null ||
            decidedAtUtc < DecidedAt, ListingErrors.InvalidState);
        bool hasReservation = IsLegacyReservation;
        if (approve && !hasReservation)
        {
            EnsurePairAvailable(lost, found);
        }

        EnsureSequencesAvailable(lost, found);
        if (approve)
        {
            lost.Reserve();
            found.Reserve();
        }
        else if (hasReservation)
        {
            lost.Release();
            found.Release();
        }

        RecordDecision(lost, found, actorId, decidedAtUtc, approve ? MatchDecisionState.Accepted : MatchDecisionState.Rejected);
    }

    public void CancelAcceptance(Guid actorId)
    {
        ListingRules.Identity(Id);
        Guard.Against(State is not (MatchDecisionState.Requested or MatchDecisionState.Accepted) ||
            Recovery is not null, ListingErrors.InvalidState);
        (Listing lost, _) = ListingRules.CurrentPair(this);
        ListingRules.Owner(lost.AuthorId, actorId);
        Invalidate();
    }

    /// <summary>Invalidates an unconfirmed decision after a source change, even when its reviewed revisions are stale.</summary>
    public void Invalidate()
    {
        ListingRules.Identity(Id);
        Guard.Against(State is not (MatchDecisionState.Suggested or MatchDecisionState.Requested or MatchDecisionState.Accepted or MatchDecisionState.Rejected) ||
            Recovery is not null, ListingErrors.InvalidState);
        Guard.NotNull(LostListing, ListingErrors.InvalidPair);
        Guard.NotNull(FoundListing, ListingErrors.InvalidPair);
        Guard.Against(LostListing.Id == FoundListing.Id, ListingErrors.InvalidPair);
        Listing lost = LostListing;
        Listing found = FoundListing;
        EnsureSequencesAvailable(lost, found);
        if (State == MatchDecisionState.Accepted)
        {
            lost.Release();
            found.Release();
        }

        State = MatchDecisionState.Invalidated;
        AdvanceSequences(lost, found);
        RecordChange();
    }

    private void DecideAsLost(Guid actorId, DateTime decidedAtUtc, MatchDecisionState state)
    {
        ListingRules.Identity(Id);
        (Listing lost, Listing found) = ListingRules.CurrentPair(this);
        ListingRules.Owner(lost.AuthorId, actorId);
        ListingRules.Utc(decidedAtUtc);
        Guard.Against(State != MatchDecisionState.Suggested || Recovery is not null, ListingErrors.InvalidState);
        if (state == MatchDecisionState.Requested)
        {
            EnsurePairAvailable(lost, found);
        }

        EnsureSequencesAvailable(lost, found);
        RecordDecision(lost, found, actorId, decidedAtUtc, state);
    }

    private void RecordDecision(Listing lost, Listing found, Guid actorId, DateTime decidedAtUtc, MatchDecisionState state)
    {
        State = state;
        DecidedBy = actorId;
        DecidedAt = decidedAtUtc;
        AdvanceSequences(lost, found);
        RecordChange();
    }

    private static void EnsurePairAvailable(Listing lost, Listing found)
    {
        Guard.Against(lost.MatchingAvailability != MatchingAvailability.Available ||
            found.MatchingAvailability != MatchingAvailability.Available, ListingErrors.PairUnavailable);
    }

    internal void ConfirmRecovery(Recovery recovery)
    {
        Recovery = recovery;
        State = MatchDecisionState.Confirmed;
        RecordChange();
    }

    private void RecordChange()
    {
        AddDomainEvent(new Events.MatchDecisionChanged(Id, State, Recovery?.Id));
    }

    internal static void EnsureSequencesAvailable(Listing lost, Listing found)
    {
        ListingRules.SequenceAvailable(lost);
        ListingRules.SequenceAvailable(found);
    }

    internal static void AdvanceSequences(Listing lost, Listing found)
    {
        lost.AdvanceSequence();
        found.AdvanceSequence();
    }
}

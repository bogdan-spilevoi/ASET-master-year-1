using SmartLost.BuildingBlocks.Core.Results;

namespace SmartLost.ListingsService.Domain.Errors;

/// <summary>Business errors used by the hand-written Domain operations.</summary>
public static class ListingErrors
{
    public static readonly Error NotFound = new("listings.not_found", "The listing was not found.", ErrorKind.NotFound);
    public static readonly Error DecisionNotFound = new("listings.decision_not_found", "The decision was not found.", ErrorKind.NotFound);
    public static readonly Error MatchChatClosed = new("listings.match_chat_closed", "This handover chat is closed.", ErrorKind.Conflict);
    public static readonly Error InvalidChatCursor = new("listings.invalid_chat_cursor", "Supply either a positive before or after message ID.", ErrorKind.Validation);
    public static readonly Error InvalidChatMessage = new("listings.invalid_chat_message", "A message ID and 1 to 1000 characters are required.", ErrorKind.Validation);
    public static readonly Error PairUnavailable = new("listings.pair_unavailable", "A listing is reserved or already recovered.", ErrorKind.Conflict);
    public static readonly Error InvalidPatch = new("listings.empty_patch", "Supply at least one draft field.", ErrorKind.Validation);
    public static readonly Error InvalidChoice = new("listings.invalid_choice", "Choose Accept or Reject.", ErrorKind.Validation);
    public static readonly Error InvalidIdentity = new("listings.invalid_identity", "A nonempty identifier is required.", ErrorKind.Validation);
    public static readonly Error InvalidPin = new("listings.invalid_pin", "Select a valid map location.", ErrorKind.Validation);
    public static readonly Error RequiredText = new("listings.required_text", "A nonblank value is required.", ErrorKind.Validation);
    public static readonly Error InvalidType = new("listings.invalid_type", "The listing type is invalid.", ErrorKind.Validation);
    public static readonly Error InvalidDate = new("listings.invalid_date", "A non-future occurrence date is required.", ErrorKind.Validation);
    public static readonly Error InvalidTimestamp = new("listings.invalid_timestamp", "A nonempty UTC timestamp is required.", ErrorKind.Validation);
    public static readonly Error NotOwner = new("listings.not_owner", "Only the owner can perform this operation.", ErrorKind.Forbidden);
    public static readonly Error RevisionConflict = new("listings.revision_conflict", "The listing revision has changed.", ErrorKind.Conflict);
    public static readonly Error InvalidState = new("listings.invalid_state", "The current state does not permit this operation.", ErrorKind.Conflict);
    public static readonly Error CounterExhausted = new("listings.counter_exhausted", "The revision or change sequence cannot be advanced.", ErrorKind.Conflict);
    public static readonly Error CategoriesRequired = new("listings.categories_required", "Publication requires at least one confirmed category.", ErrorKind.Validation);
    public static readonly Error InvalidCategory = new("listings.invalid_category", "A category must have an identity and a normalized name.", ErrorKind.Validation);
    public static readonly Error InvalidPhoto = new("listings.invalid_photo", "A private JPEG/PNG photo of at most 10 MiB is required.", ErrorKind.Validation);
    public static readonly Error PhotoAlreadyAttached = new("listings.photo_attached", "Use a new, unattached photo for replacement.", ErrorKind.Conflict);
    public static readonly Error InvalidPair = new("listings.invalid_pair", "A decision requires distinct Open Lost/Found listings from different authors.", ErrorKind.Validation);
    public static readonly Error StaleDecision = new("listings.stale_decision", "The reviewed listing revisions are no longer current.", ErrorKind.Conflict);
    public static readonly Error RecoveryExists = new("listings.recovery_exists", "The decision already has a recovery.", ErrorKind.Conflict);
    public static readonly Error FocusSelectionConflict = new("listings.focus_selection_conflict", "The selected focus has changed. Reload it before confirming.",
        ErrorKind.Conflict);
    public static readonly Error StaleSuggestionCursor = new("listings.stale_suggestion_cursor",
        "The source listing or its representation has changed. Start a fresh suggestions search.", ErrorKind.Conflict);
    public static readonly Error InvalidSuggestionCursor = new("listings.invalid_suggestion_cursor", "The suggestions cursor is invalid.", ErrorKind.Validation);
    public static readonly Error StaleSuggestion = new("listings.stale_suggestion", "The reviewed photo pair is no longer available.", ErrorKind.Conflict);
    public static readonly Error SuggestionsUnavailable = new("listings.suggestions_unavailable", "Matching is temporarily unavailable.", ErrorKind.Unavailable);
}

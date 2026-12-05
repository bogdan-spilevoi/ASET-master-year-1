# Listings contracts

Framework-free .NET 10 contract types shared by Listings and Matching. This project
has no project references, NuGet dependencies, entities, persistence or runtime host.

`ListingType` is the single runtime definition of `Lost = 0` and `Found = 1`.
Both Listings and Matching Domain reference this library and use this enum. Neither
service references the other's implementation projects.

Do not renumber or reuse existing values. New values require compatible consumers;
a shared source definition does not upgrade deployed services automatically. Validate
incoming values before using them in domain operations.

NMF Modeling projects retain generated enums as separate structural models, without
runtime references from services. The existing model tests check both generated enums
against this contract, including names and numeric values. No message delivery or API
integration is implemented by this library; it only defines payloads and identifiers.

The project is listed in the root, Listings and Matching solutions. See the
[root developer guide](../../../README.md), [Listings](../../Services/Listings/README.md)
and [Matching](../../Services/Matching/README.md) for build and data ownership.

[ListingSearchSnapshot](ListingSearchSnapshot.cs) is the version-1 Outbox payload of
`listings.listing.search-snapshot`, consumed by Matching from `smartlost.matching.listing-snapshots`.
It carries the complete searchable state of a published listing at one `ChangeSequence`: listing,
owner, type, occurrence date, source revision, current photo ID/revision, `Eligible`, category
keys, colour, traits and location. Consumers must apply only a strictly newer sequence.
`BackfillMessageId` derives the stable message ID used by the Listings backfill.

DraftPhotoTarget identifies one immutable Listings photo revision. DraftAnalysisRequest is the version-1 Outbox payload. DraftAnalysisDto carries independent operation states, embedding metadata and optional PhotoAnalysis suggestions shared by the service APIs.

`GeoCoordinates` defines WGS84 point validation and the spherical distance convention shared by Listings and Matching. Distances use metres.

[VisualSuggestionsResponse](VisualSuggestionsResponse.cs) is the internal HTTP response from
Matching. Ranked hits carry candidate listing and photo revisions and cosine similarity. The
owner-facing Listings feed uses these revisions to check the authoritative listing and photo
before displaying each hit.

[VisualSuggestionLimits](VisualSuggestionLimits.cs) defines shared candidate batch limits
and the 30-calendar-day Found-before-Lost tolerance used by the Listings feed and Matching defaults.

Publication snapshots include optional latitude and longitude. Older payloads may omit both fields.

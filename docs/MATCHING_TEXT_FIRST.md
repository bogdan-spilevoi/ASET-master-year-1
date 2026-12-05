# Published text-first matching

The owner feed uses committed Listings data. Publishing resolves a named category in the
catalog and stages `listings.listing.search-snapshot` in the Listings transaction. It also accepts
category IDs already saved on older drafts. The v1 contract gained optional `broadClasses`,
so earlier messages still project. Draft edits never stage a search snapshot.
Bogdan’s reference branch emits `listings.listing-changed` with ID, revision, change sequence and state.
This branch keeps the full `search-snapshot` contract so Matching can prepare vectors without reading
the Listings database.

Matching indexes the published category, optional broad class and owner-saved traits.
Titles, locations, fixture identities and unchecked Qwen suggestions are outside the input.
The local tokenizer folds Unicode, case and diacritics, separates punctuation and maps
a small explicit bilingual vocabulary such as `rucsac → backpack` and `fermoar → zipper`.
Unknown words, numbers and inscriptions remain searchable.

## Local setup

1. Apply Listings migrations through `RefreshMergedCategories` and Matching migrations through
   `AutomaticSuggestions`. For local Kind, use `./k8s.sh deploy matching` and
   `./k8s.sh deploy listings` to run the respective migration Jobs. Keep the Listings
   Outbox Publish worker and Matching snapshot consumer enabled.
2. The text stage runs in PostgreSQL. The example configuration has no external encoder.
   An upgrade retains the archived BGE-M3 table for rollback and disables its triggers.
   The Matching backfill indexes existing projections in batches of 100. A fingerprint is
   available as soon as the projection or backfill transaction commits.
3. Leave `Matching__UseTextFirstSuggestions` enabled. `Matching__TextSimilarityWeight=0.35`
   sets 35% TF-IDF and 65% visual similarity. Setting text-first to `false` selects the
   earlier visual ranker. Use one configuration across all replicas.

## Listing editor and suggestions panel

The Angular reference is `origin/lab09/bogdan/frontend_scaffold`. Its editor already
uploads the draft, optionally asks for traits and the photo embedding, then publishes the
PATCH response revision. The APIs on this branch use that sequence.

| Client action | HTTP operation |
|---|---|
| Upload as owner | `POST /api/listings/drafts` with multipart `type` and `photo` |
| Save the user's selection | `PATCH /api/listings/drafts/{id}` with `expectedRevision`, details, `categoryName`, optional `broadClass`, `traits` and the optional latitude/longitude pair. Older clients can send `categoryIds` instead. |
| Publish | `POST /api/listings/drafts/{id}/publish` with the revision returned by PATCH. Expect 204 and navigate to `/listings/{id}`. |
| Edit an Open listing | `PUT /api/listings/{id}` with the current `expectedRevision`, title, description, occurrence date, category IDs, selected traits and optional location, colour and coordinate pair. Expect 204. |
| Reopen from My listings | `GET /api/listings/mine?state=Open&pageIndex=0&pageSize=12` with the owner token. Navigate with the selected row ID. |
| Check for automatic suggestions | `GET /api/listings/{id}/suggestions/updates` using the Lost owner's bearer token. Read the decimal version at panel opening, while the tab is visible and before a fresh search. |
| Open suggestions | `GET /api/listings/{id}/suggestions` using the Lost owner's bearer token automatically on opening the detail route, including from My listings. |
| Load more | Repeat GET with the returned `nextCursor` and append results. On 409 keep the displayed results and offer **Reload suggestions** to get a new cursor. |
| Show a preview | GET the relative `thumbnailUrl` with the same bearer token. In Angular request a blob and use an object URL. |
| Dismiss | `PUT /api/listings/{id}/suggestions/{candidateId}/dismissal` with `sourcePhotoId`, `sourcePhotoRevision`, `candidatePhotoId` and `candidatePhotoRevision`. Refresh the feed after 204. |

The result contains `status`, `sourceRevision`, `sourcePhoto`, `items`, `nextCursor` and
`hasUnreviewed`. Each item contains `listingId`, `listingRevision`, `title`, `photo`,
`thumbnailUrl`, raw visual `similarity` and `matchScore`. The weighted score is for ranking.
It has not been calibrated as a probability. `matchScore` is null in the legacy mode.

A public page returns zero to three reviewable items, using up to three text batches by default.
An empty `Ready` page with `hasMoreCandidates: true` still offers **Load more** using
`nextCursor`. A 429 preserves that cursor for retry after `Retry-After`. `Pending` means the source projection, lexical backfill or image vector
is being prepared. `Failed` means current DINO preparation exhausted retries. `CaughtUp` means a
fresh read found no reviewable items. `EndOfResults` is an exhausted continuation.
`Unavailable` means the source cannot participate. Use a fresh request without a cursor to
discover newly published or newly embedded candidates. Listings rechecks ownership, visibility,
photo and listing revisions, reservations, and dismissals. The Angular panel shows
**Sugestii noi disponibile** when the stored version advances. A version check keeps the
displayed cards and their order. The owner can append the next group or select **Show new suggestions**
to rank from the latest data. The update endpoint has its own rate limit and leaves the search
and continuation budget available.

## TF-IDF, updates and query plan

The corpus is all indexed, eligible published Matching projections with current photos,
including both Lost and Found. `N` is the number of documents in that corpus. `df(t)`
counts each document once for a given term. The sparse weight for a term occurring `n`
times in a document is

```
TF(n) = 1 + ln(n)
IDF(t) = 1 + ln((N + 1) / (df(t) + 1))
weight(d,t) = TF(n) * IDF(t)
textSimilarity = dot(source, candidate) / (norm(source) * norm(candidate))
matchScore = textWeight * textSimilarity + (1 - textWeight) * visualSimilarity
```

The inverted index on `LexicalPostings(Term, ListingId)` discovers documents with at least
one token in common. The shortlist joins dates, authors, availability and compatible
current photo representations. A Found incident date may be up to 30 calendar days before
the Lost incident date. The text similarity numerator uses shared terms. Each norm includes every
term in its document. Stored counts update per affected document in the snapshot transaction,
including edits, withdrawals and release from reservation. Searches read one MVCC version of
the counts and compute norms only for the source and the eligible overlapping candidates.
Two different categories can match through any shared lexical term. An indexed source
with no overlap returns a ready search with zero hits.

The top ten are reranked by saved DINO similarity and the combined score, breaking ties by
listing ID. A refill can fetch several independently reranked groups of ten in one SQL
statement. The cursor binds the source text fingerprint, crop or original image embedding,
revision, ranking settings and corpus version. An incompatible cursor returns 409. Fresh
reads discover new candidates. Reading the feed calls no model.

### Automatic pairing

Meaningful projection, embedding and active crop changes queue one affected report in the
same PostgreSQL transaction. When the snapshot consumer is enabled, the worker evaluates
that Lost or Found report against eligible reports of the opposite type. It uses the same
text and visual evidence and score configuration as the ranked feed. It saves one canonical
Lost–Found pair and increments the Lost report's version for a newly matched photo pair.
Recalculating the score for the same photo revisions keeps the version. The queue is populated
by committed changes. Migrations do not scan historical pairs, and the worker only evaluates
queued reports. [Worker and update endpoint](../src/Services/Matching/README.md#automatic-suggestions-and-update-versions)

### Catalog changes

Updating the name or broad class of a catalog row queues a refresh by its stable
category ID in the same Listings transaction. The Publish worker visits open listings
through their category assignments in bounded UUID pages. Each batch locks its listings,
increments their search sequence, stages current snapshots through the same Outbox mapper
and commits its cursor together. A subsequent catalog change resets the cursor. The
publisher holds the category metadata stable while committing a newly published draft,
so overlapping renames either precede that snapshot or queue its refresh afterward.
No owner edit is required. Listing and photo revisions stay unchanged during a catalog
refresh and Matching reuses the DINO vectors. Owner-entered traits belong to the listing,
so editing them refreshes only that listing. Duplicate and older snapshots are discarded
by change sequence before entering the lexical index.

## Real-photo comparison against historical BGE-M3

Both evaluations used the same 32 photos, saved DINO vectors and selected category and
trait inputs. The fixture selection stands in for owner confirmation. Titles, filenames
and physical-pair identity were excluded from ranking. The BGE-M3 figures below are
historical results from the prior run.

| Direction | BGE-M3 → TF-IDF true pair in text top 10 | BGE-M3 → TF-IDF true pair in final top 3 | BGE-M3 → TF-IDF rank 1 |
|---|---:|---:|---:|
| Lost → Found | 10/10 → 10/10 | 10/10 → 10/10 | 9/10 → 9/10 |
| Found → Lost | 10/10 → 10/10 | 10/10 → 10/10 | 9/10 → 9/10 |

No pair was lost or gained at either cutoff, including the mislabeled stapler. With TF-IDF,
the unmatched `lost-094` and `found-012` returned zero items. The other ten unmatched sources
still returned suggestions. Text weight trials at 0.20, 0.35 and 0.50 all kept the same 20/20
top-three and 18/20 first-place results on this fixture. The default remains 0.35. This small fixture gives no
estimate of recall for descriptions outside the bilingual vocabulary.

The actual SQL on this fixture measured **1.292 / 1.593 ms p50/p95** for TF-IDF. The historical
BGE-M3 SQL run measured **1.107 / 1.450 ms p50/p95**. These figures are from separate local runs.
A separate TF-IDF replay during concurrent .NET verification measured 1.706 / 5.037 ms.

## Repeat the HTTP benchmark

```sh
SMARTLOST_SEARCH_BENCHMARK=1 SMARTLOST_SEARCH_TEXT_BENCHMARK=1 dotnet test \
  tests/Matching/SmartLost.MatchingService.IntegrationTests -c Release --no-build \
  --filter FullyQualifiedName~BenchmarkExactSearch --logger 'console;verbosity=detailed'
```

The timings below predate the public request batch limit. The current benchmark first
walks three empty pages covering 90 dismissals, then times the fourth HTTP continuation.
See the [current endpoint contract](../src/Services/Listings/SmartLost.ListingsService.Api/README.md#suggestions-and-not-my-item).

The controlled HTTP fixture used 10,000 date-eligible candidates and 10,000 outside the date
window. Each scenario used five warmups and twenty timed samples in Docker with PostgreSQL
16.16 and pgvector 0.8.7. The BGE-M3 timings are historical. Both dense cases let all 10,000
eligible candidates enter text scoring, using the respective text representation.

| Request | Historical BGE-M3 HTTP p50 / p95 | Local TF-IDF HTTP p50 / p95 | DINO comparisons in TF-IDF | Matching + Listings queries |
|---|---:|---:|---:|---:|
| First page | 98.58 / 102.52 ms | 74.50 / 88.72 ms | 10 | 1 + 2 |
| First page after 100 dismissals | 204.67 / 272.91 ms | 152.34 / 173.91 ms | 110 across two windows | 2 + 3 |
| First page with 100 overlapping candidates | — | 9.83 / 11.03 ms | 10 | 1 + 2 |

`EXPLAIN (ANALYZE, BUFFERS)` showed an Index Only Scan on the inverted
`LexicalPostings_pkey` for the selective term. It yielded 101 postings including the source.
The dense term used a sequential scan and hash join. Both plans applied the existing date,
author and photo compatibility rules. The visual CTE processed 10 rows on the initial query
and 100 on the refill query. Browsing made zero inference calls.

With the current three-batch limit and the same 10,000-candidate fixture, the local TF-IDF
benchmark measured **73.15 / 79.64 ms p50/p95** for page one (one Matching and two Listings
commands). With 100 dismissals the measured fourth continuation was **153.28 / 195.47 ms
p50/p95**, using two Matching and three Listings commands. The three preceding empty
pages each returned a cursor and were excluded from that latency sample.

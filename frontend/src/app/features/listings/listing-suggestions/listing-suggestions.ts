import { DecimalPipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, DOCUMENT, inject, input, OnChanges, OnDestroy, output, signal, SimpleChanges, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { catchError, EMPTY, exhaustMap, filter, finalize, fromEvent, interval, map, merge, Observable, of, startWith, Subscription, switchMap, tap } from 'rxjs';
import { MatchPreview } from '../match-preview/match-preview';
import { SuggestionThumbnail } from './suggestion-thumbnail';
import { SessionService } from '../../../core/auth/session.service';
import { apiError } from '../../../shared/api-error';
import { ListingsApi } from '../data-access/listings-api';
import { MatchRequest } from '../data-access/match-decision.models';
import { SuggestedListing, SuggestionPage } from '../data-access/suggestion.models';

const updateIntervalMs = 15_000;
const automaticSearchAttempts = 9;

@Component({
  selector: 'sl-listing-suggestions',
  imports: [RouterLink, DecimalPipe, SuggestionThumbnail, MatchPreview],
  templateUrl: './listing-suggestions.html',
  styleUrl: './listing-suggestions.scss'
})
export class ListingSuggestions implements OnChanges, OnDestroy {
  readonly listingId = input.required<string>();
  readonly matchActionsDisabled = input(true);
  readonly matchActionError = input('');
  readonly preview = signal<{ item: SuggestedListing; thumbnail: SuggestionThumbnail } | null>(null);
  readonly requestAttempted = signal(false);
  readonly canRequestPreview = computed(() => {
    const item = this.preview()?.item;
    return item !== undefined && !this.unavailableMatches().has(item.listingId) &&
      this.page()?.sourceRevision !== undefined && item.listingRevision !== undefined;
  });
  private readonly dialog = viewChild.required(MatchPreview);
  readonly unavailableMatches = input<ReadonlySet<string>>(new Set());
  readonly matchRequested = output<MatchRequest>();
  readonly page = signal<SuggestionPage | null>(null);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly staleCursor = signal(false);
  readonly hasNewSuggestions = computed(() => this.page() !== null && this.latestVersion() > this.lastSearchVersion());
  readonly canRetry = computed(() => this.error() !== '' || this.page()?.status === 'Failed' ||
    (this.page()?.status === 'Pending' && this.automaticSearchesRemaining() === 0));
  private readonly api = inject(ListingsApi);
  private readonly document = inject(DOCUMENT);
  private readonly session = inject(SessionService);
  private readonly latestVersion = signal(0n);
  private readonly lastSearchVersion = signal(0n);
  private storageKey: string | null = null;
  private savedVersionToCheck: bigint | null = null;
  private readonly automaticSearchesRemaining = signal(0);
  private request?: Subscription;
  private updates?: Subscription;

  search(cursor: string | null = null) {
    if (this.busy()) return;
    this.error.set('');
    this.busy.set(true);
    const listingId = this.listingId();
    // Sample the version before ranking. A newer update remains visible even if it races the search.
    const knownVersion = this.latestVersion();
    const versionAtStart: Observable<bigint | null> = cursor === null
      ? this.readVersion(listingId).pipe(map(version => version !== null && version > knownVersion ? version : knownVersion))
      : of(null);
    this.request = versionAtStart.pipe(
      switchMap(version => this.api.suggestions(listingId, cursor).pipe(map(page => ({ page, version })))),
      finalize(() => this.busy.set(false))
    ).subscribe({
      next: ({ page, version }) => {
        if (page.status !== 'Pending') this.automaticSearchesRemaining.set(0);
        if (version !== null && version >= this.lastSearchVersion() &&
            (page.status === 'Ready' || page.status === 'CaughtUp')) {
          this.saveSearchVersion(version);
        }
        this.staleCursor.set(false);
        this.page.set(cursor !== null && page.status !== 'Unavailable' ? this.appendPage(page) : page);
      },
      error: error => {
        this.automaticSearchesRemaining.set(0);
        if (cursor !== null && error instanceof HttpErrorResponse && error.status === 409) {
          this.staleCursor.set(true);
        }
        if (error instanceof HttpErrorResponse && [401, 403, 404].includes(error.status)) {
          this.page.set(null);
          this.staleCursor.set(false);
        }
        this.error.set(error instanceof HttpErrorResponse && error.status === 429
          ? 'Too many searches. Wait a moment and try again.' : apiError(error));
      }
    });
  }

  openPreview(item: SuggestedListing, thumbnail: SuggestionThumbnail) {
    this.requestAttempted.set(false);
    this.preview.set({ item, thumbnail });
    this.dialog().open();
  }

  requestMatch() {
    const item = this.preview()?.item;
    const lostRevision = this.page()?.sourceRevision;
    if (!item || lostRevision === undefined || item.listingRevision === undefined ||
        !this.canRequestPreview() || this.matchActionsDisabled()) return;

    this.requestAttempted.set(true);
    this.matchRequested.emit({ foundListingId: item.listingId, lostRevision, foundRevision: item.listingRevision });
  }

  ngOnChanges(changes: SimpleChanges) {
    if (!('listingId' in changes)) return;
    this.request?.unsubscribe();
    this.updates?.unsubscribe();
    this.page.set(null);
    this.error.set('');
    this.staleCursor.set(false);
    this.latestVersion.set(0n);
    const listingId = this.listingId();
    const ownerId = this.session.user()?.userId;
    this.storageKey = ownerId ? `smartlost:suggestions-version:${ownerId}:${listingId}` : null;
    this.savedVersionToCheck = this.restoreSearchVersion();
    this.lastSearchVersion.set(this.savedVersionToCheck ?? 0n);
    this.automaticSearchesRemaining.set(automaticSearchAttempts);
    this.updates = merge(
      interval(updateIntervalMs).pipe(map(() => true)),
      fromEvent(this.document, 'visibilitychange').pipe(map(() => false))
    ).pipe(
      startWith(true),
      filter(() => this.document.visibilityState === 'visible' && !this.busy()),
      exhaustMap(intervalTick => {
        if ((intervalTick || this.page() === null) && this.automaticSearchesRemaining() > 0) {
          this.automaticSearchesRemaining.update(remaining => remaining - 1);
          this.search();
          return EMPTY;
        }
        return this.readVersion(listingId);
      })
    ).subscribe();
  }

  ngOnDestroy() {
    this.request?.unsubscribe();
    this.updates?.unsubscribe();
  }

  private appendPage(page: SuggestionPage): SuggestionPage {
    const items = [...(this.page()?.items ?? [])];
    const seen = new Set(items.map(item => item.listingId));
    for (const item of page.items) {
      if (seen.has(item.listingId)) continue;
      items.push(item);
      seen.add(item.listingId);
    }
    return { ...page, items };
  }

  private readVersion(listingId: string) {
    return this.api.suggestionUpdates(listingId).pipe(
      map(({ version }) => BigInt(version)),
      tap(version => {
        // Zero also means the projection is catching up. Wait for a recorded version to detect a reset.
        if (version > 0n && this.savedVersionToCheck !== null) {
          if (version < this.savedVersionToCheck) this.saveSearchVersion(0n);
          this.savedVersionToCheck = null;
        }
        this.latestVersion.update(latest => version > latest ? version : latest);
      }),
      catchError(() => of(null))
    );
  }

  private restoreSearchVersion() {
    if (this.storageKey === null) return null;
    try {
      const saved = this.document.defaultView?.localStorage.getItem(this.storageKey);
      return typeof saved === 'string' && /^\d{1,19}$/.test(saved) ? BigInt(saved) : null;
    } catch {
      return null;
    }
  }

  private saveSearchVersion(version: bigint) {
    this.lastSearchVersion.set(version);
    if (this.storageKey === null) return;
    try {
      const storage = this.document.defaultView?.localStorage;
      if (version === 0n) storage?.removeItem(this.storageKey);
      else storage?.setItem(this.storageKey, version.toString());
    } catch {
      // The panel keeps the last search version when storage is disabled.
    }
  }
}

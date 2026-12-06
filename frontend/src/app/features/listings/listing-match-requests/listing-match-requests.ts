import { Component, computed, DestroyRef, DOCUMENT, inject, input, OnInit, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { catchError, EMPTY, exhaustMap, filter, finalize, Observable, switchMap, tap, timer } from 'rxjs';
import { apiError } from '../../../shared/api-error';
import { ListingMatchDecision, MatchRequest } from '../data-access/match-decision.models';
import { ListingType } from '../data-access/listing.models';
import { ListingsApi } from '../data-access/listings-api';
import { MatchChatDock } from '../match-chat/match-chat-dock';
import { MatchPreview } from '../match-preview/match-preview';
import { ListingPhoto } from '../listing-photo/listing-photo';

@Component({
  selector: 'sl-listing-match-requests',
  imports: [RouterLink, MatchPreview, ListingPhoto],
  templateUrl: './listing-match-requests.html',
  styleUrl: './listing-match-requests.scss'
})
export class ListingMatchRequests implements OnInit {
  readonly listingId = input.required<string>();
  readonly type = input.required<ListingType>();
  readonly decisions = signal<ListingMatchDecision[]>([]);
  readonly unavailableMatches = computed(() => new Set(this.decisions().filter(d => d.state !== 'Invalidated').map(d => d.otherListingId)));
  readonly hasApprovedOrRecovered = computed(() => this.decisions().some(d => d.state === 'Accepted' || d.state === 'Confirmed'));
  readonly statusLabels: Record<ListingMatchDecision['state'], string> = {
    Requested: 'Pending', Accepted: 'Approved', Rejected: 'Rejected', Confirmed: 'Recovered', Invalidated: 'Closed'
  };
  readonly selectedDecisionId = signal<string | null>(null);
  readonly selectedDecision = computed(() => this.decisions().find(row => row.decisionId === this.selectedDecisionId()));
  private readonly preview = viewChild.required(MatchPreview);
  readonly busy = signal(false);
  readonly loaded = signal(false);
  readonly error = signal('');
  private readonly api = inject(ListingsApi);
  private readonly chatDock = inject(MatchChatDock);
  private readonly destroy = inject(DestroyRef);
  private readonly document = inject(DOCUMENT);
  private refreshGeneration = 0;

  ngOnInit() {
    this.refresh();
    this.chatDock.ended.pipe(
      filter(id => this.decisions().some(decision => decision.decisionId === id)),
      takeUntilDestroyed(this.destroy)
    ).subscribe(() => this.refresh());

    timer(5000, 5000).pipe(
      filter(() => !this.busy() && this.document.visibilityState !== 'hidden' &&
        this.decisions().some(decision => decision.state === 'Requested' ||
          (decision.state === 'Accepted' && !this.chatDock.isOpen(decision.decisionId)))),
      exhaustMap(() => {
        const generation = this.refreshGeneration;
        return this.api.matchDecisions(this.listingId()).pipe(
          tap(decisions => {
            if (generation === this.refreshGeneration) this.decisions.set(decisions);
          }),
          catchError(() => EMPTY)
        );
      }),
      takeUntilDestroyed(this.destroy)
    ).subscribe();
  }

  openPreview(id: string) {
    this.selectedDecisionId.set(id);
    this.error.set('');
    this.preview().open();
  }

  openChat(decision: ListingMatchDecision) {
    if (decision.state !== 'Accepted') return;
    this.preview().close();
    this.chatDock.open(decision.decisionId, decision.otherTitle);
  }

  refresh() {
    this.load(this.api.matchDecisions(this.listingId()));
  }

  request(match: MatchRequest) {
    this.change(this.api.requestMatch(this.listingId(), match));
  }

  act(decisionId: string, action: Parameters<ListingsApi['actOnMatch']>[1]) {
    const operation = this.api.actOnMatch(decisionId, action).pipe(tap(() => {
      if (action === 'confirm-recovery' || action === 'cancel-acceptance') this.chatDock.end(decisionId);
    }));
    this.change(operation, action === 'approve' ? decisionId : undefined);
  }

  private change(operation: Observable<unknown>, openChatFor?: string) {
    this.load(operation.pipe(switchMap(() => this.api.matchDecisions(this.listingId()))), openChatFor);
  }

  private load(operation: Observable<ListingMatchDecision[]>, openChatFor?: string) {
    if (this.busy()) return;
    this.refreshGeneration++;
    this.busy.set(true);
    this.error.set('');
    operation.pipe(takeUntilDestroyed(this.destroy), finalize(() => this.busy.set(false))).subscribe({
      next: decisions => {
        this.decisions.set(decisions);
        this.loaded.set(true);
        const approved = decisions.find(decision => decision.decisionId === openChatFor);
        if (approved) this.openChat(approved);
      },
      error: error => this.error.set(apiError(error))
    });
  }
}

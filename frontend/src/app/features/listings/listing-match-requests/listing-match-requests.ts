import { Component, computed, DestroyRef, inject, input, OnInit, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { finalize, Observable, switchMap } from 'rxjs';
import { apiError } from '../../../shared/api-error';
import { ListingMatchDecision, MatchRequest } from '../data-access/match-decision.models';
import { ListingType } from '../data-access/listing.models';
import { ListingsApi } from '../data-access/listings-api';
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
  private readonly destroy = inject(DestroyRef);

  ngOnInit() {
    this.refresh();
  }

  openPreview(id: string) {
    this.selectedDecisionId.set(id);
    this.error.set('');
    this.preview().open();
  }

  refresh() {
    this.load(this.api.matchDecisions(this.listingId()));
  }

  request(match: MatchRequest) {
    this.change(this.api.requestMatch(this.listingId(), match));
  }

  act(decisionId: string, action: Parameters<ListingsApi['actOnMatch']>[1]) {
    this.change(this.api.actOnMatch(decisionId, action));
  }

  private change(operation: Observable<unknown>) {
    this.load(operation.pipe(switchMap(() => this.api.matchDecisions(this.listingId()))));
  }

  private load(operation: Observable<ListingMatchDecision[]>) {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    operation.pipe(takeUntilDestroyed(this.destroy), finalize(() => this.busy.set(false))).subscribe({
      next: decisions => {
        this.decisions.set(decisions);
        this.loaded.set(true);
      },
      error: error => this.error.set(apiError(error))
    });
  }
}

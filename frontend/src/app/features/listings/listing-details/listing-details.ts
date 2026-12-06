import { Component, inject } from '@angular/core';
import { AsyncPipe } from '@angular/common';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { catchError, map, of, startWith, switchMap } from 'rxjs';
import { ListingPhoto } from '../listing-photo/listing-photo';
import { ListingsApi } from '../data-access/listings-api';
import { apiError } from '../../../shared/api-error';

import { SessionService } from '../../../core/auth/session.service';
import { ListingMatchRequests } from '../listing-match-requests/listing-match-requests';
import { ListingSuggestions } from '../listing-suggestions/listing-suggestions';
import { ListingAuthor } from '../listing-author/listing-author';
import { LocationMap } from '../../../shared/location-map/location-map';

@Component({
  imports: [ListingMatchRequests, ListingSuggestions, ListingAuthor, LocationMap, RouterLink, AsyncPipe, ListingPhoto],
  template: `
    <article class="form-page"><a routerLink="/">← Item board</a>
      @if (result | async; as state) {
        @if (state.item; as item) { <p class="tag" [class.found]="item.type === 'Found'">{{ item.type }}</p>
          <h1>{{ item.title }}</h1>
          <sl-listing-author [authorId]="item.authorId" />
          <p>{{ item.location ? item.location + " · " : "" }}{{ item.occurredOn }}</p>
          @if (item.photo) { <sl-listing-photo [listingId]="item.id" [title]="item.title" /> }
          <p>{{ item.description }}</p>
          @if (item.latitude != null && item.longitude != null) {
            <sl-location-map [readOnly]="true" [point]="{latitude: item.latitude, longitude: item.longitude}" label="Reported location" />
          }
          @if (item.colour) { <p>Colour · {{ item.colour }}</p> }
          <div class="chips">@for (category of item.categories; track category.id) { <span>{{ category.name }}</span> }
            @for (trait of item.traits; track $index) { <span>{{ trait }}</span> }</div>
          @if (session.user()?.userId === item.authorId) {
            <sl-listing-match-requests #matches [listingId]="item.id" [type]="item.type" />
            @if (item.type === 'Lost') {
              <sl-listing-suggestions [listingId]="item.id" [matchActionsDisabled]="matches.busy() || !matches.loaded() || matches.hasApprovedOrRecovered()"
                [unavailableMatches]="matches.unavailableMatches()" (matchRequested)="matches.request($event)" />
            }
          }
        } @else { <p role="alert">{{ state.error }}</p> }
      } @else { <p role="status">Loading report…</p> }
    </article>
  `
})
export class ListingDetails {
  private readonly api = inject(ListingsApi);
  readonly session = inject(SessionService);
  readonly result = inject(ActivatedRoute).paramMap.pipe(switchMap(params =>
    this.api.details(params.get('id')!).pipe(map(item => ({ item, error: '' })),
      catchError(error => of({ item: null, error: apiError(error) })), startWith(null))));
}

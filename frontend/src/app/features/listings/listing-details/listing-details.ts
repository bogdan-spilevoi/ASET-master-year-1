import { Component, inject } from '@angular/core';
import { AsyncPipe, DatePipe } from '@angular/common';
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
  imports: [ListingMatchRequests, ListingSuggestions, ListingAuthor, LocationMap, RouterLink, AsyncPipe, DatePipe, ListingPhoto],
  styleUrl: './listing-details.scss',
  template: `
    <article class="report-detail">
      <a class="detail-back" routerLink="/">← Item board</a>
      @if (result | async; as state) {
        @if (state.item; as item) {
          <div class="detail-heading motion-in">
            <span class="tag" [class.found]="item.type === 'Found'">{{ item.type }}</span>
            <h1>{{ item.title }}</h1>
            <div class="detail-byline">
              <sl-listing-author [authorId]="item.authorId" />
              <time [attr.datetime]="item.occurredOn">{{ item.occurredOn | date:'MMM d, y' }}</time>
            </div>
          </div>
          <div class="detail-grid">
            @if (item.photo) {
              <div class="detail-photo surface"><sl-listing-photo [listingId]="item.id" [title]="item.title" /></div>
            }
            <div class="detail-rail">
              <section class="detail-panel surface" aria-labelledby="report-about">
                <h2 id="report-about">About this item</h2>
                <p class="detail-description">{{ item.description }}</p>
                @if (item.location && (item.latitude == null || item.longitude == null)) { <p>{{ item.location }}</p> }
                @if (item.colour) { <p>Colour · {{ item.colour }}</p> }
                <div class="chips">
                  @for (category of item.categories; track category.id) { <span>{{ category.name }}</span> }
                  @for (trait of item.traits; track $index) { <span>{{ trait }}</span> }
                </div>
              </section>
              @if (session.user()?.userId === item.authorId) {
                <sl-listing-match-requests #matches [listingId]="item.id" [type]="item.type" />
                @if (item.type === 'Lost') {
                  <sl-listing-suggestions [listingId]="item.id" [matchActionsDisabled]="matches.busy() || !matches.loaded() || matches.hasApprovedOrRecovered()"
                    [unavailableMatches]="matches.unavailableMatches()" [matchActionError]="matches.error()" (matchRequested)="matches.request($event)" />
                }
              }
            </div>
            @if (item.latitude != null && item.longitude != null) {
              <section class="detail-location detail-panel surface" aria-labelledby="report-location">
                <h2 id="report-location">Reported location</h2>
                @if (item.location) { <p>{{ item.location }}</p> }
                <sl-location-map [readOnly]="true" [point]="{latitude: item.latitude, longitude: item.longitude}" label="Reported location" />
              </section>
            }
          </div>
        } @else { <p class="empty" role="alert">{{ state.error }}</p> }
      } @else { <p class="empty" role="status">Loading report…</p> }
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

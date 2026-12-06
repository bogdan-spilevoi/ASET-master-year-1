import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { BehaviorSubject, catchError, of, switchMap } from 'rxjs';
import { ListingPhoto } from '../listing-photo/listing-photo';
import { ListingsApi } from '../data-access/listings-api';
import { Category, ListingPage, ListingType } from '../data-access/listing.models';
import { apiError } from '../../../shared/api-error';

import { LocationMap, MapPoint } from '../../../shared/location-map/location-map';

@Component({
  imports: [DatePipe, LocationMap, RouterLink, ListingPhoto],
  styleUrl: './listing-feed.scss',
  template: `
    <section class="board" aria-labelledby="board-title">
      <div class="board-hero">
        <div class="board-hero-content">
          <h1 id="board-title">Campus <span>lost &amp; found</span></h1>
          <p>Browse lost and found items reported on campus.</p>
        </div>
      </div>
      <section class="board-results" aria-labelledby="reports-title">
        <div class="board-results-heading">
          <h2 id="reports-title">Item board</h2>
          <span class="count" role="status">
            @if (page(); as data) {
              {{ data.totalCount }} {{ data.totalCount === 1 ? 'report' : 'reports' }}
            } @else if (!error()) { Loading reports… }
          </span>
        </div>
        <div class="tools board-tools">
          <div class="tabs" role="group" aria-label="Filter by report type">
            @for (filter of filters; track filter.value) {
              <button type="button" [class.selected]="filter.value === type" [attr.aria-pressed]="filter.value === type"
                (click)="select(filter.value)">{{ filter.label }}</button>
            }
          </div>
          <div class="board-refinements">
            <label class="category">Category
              <select #category [value]="categoryId()" (change)="filterCategory(category.value)">
                <option value="">All categories</option>
                @for (c of categories(); track c.id) { <option [value]="c.id">{{ c.name }}</option> }
              </select>
            </label>
            <button type="button" [attr.aria-expanded]="showArea()" (click)="showArea.set(!showArea())">
              {{ area ? 'Within ' + area.radiusMeters + ' m' : 'Filter by location' }}
            </button>
          </div>
        </div>
        @if (type || categoryId() || area) {
          <div class="active-filters" role="group" aria-label="Active filters">
            @if (type) {
              <button type="button" class="filter-chip" [attr.aria-label]="'Remove ' + type + ' filter'" (click)="select('')">{{ type }} <span aria-hidden="true">×</span></button>
            }
            @if (activeCategory(); as category) {
              <button type="button" class="filter-chip" [attr.aria-label]="'Remove ' + category + ' filter'" (click)="filterCategory('')">{{ category }} <span aria-hidden="true">×</span></button>
            }
            @if (area) {
              <button type="button" class="filter-chip" aria-label="Remove location filter" (click)="clearArea()">Within {{ area.radiusMeters }} m <span aria-hidden="true">×</span></button>
            }
            <button type="button" class="clear-filters" (click)="clearFilters()">Clear filters</button>
          </div>
        }
        @if (showArea()) {
          <div class="board-area surface motion-in">
            <sl-location-map [(point)]="point" [radius]="radius()" label="Search area" />
            <div class="board-area-actions">
              <label>Search radius
                <select #distance [value]="radius()" (change)="radius.set(+distance.value)">
                  @for (metres of [100, 250, 500, 1000, 2000]; track metres) {
                    <option [value]="metres">{{ metres }} m</option>
                  }
                </select>
              </label>
              <button class="primary" type="button" [disabled]="!point()" (click)="applyArea()">Apply area</button>
              @if (area) { <button type="button" (click)="clearArea()">Clear area</button> }
            </div>
          </div>
        }
        @if (categoryError()) { <p role="alert">{{ categoryError() }}</p> }
        @if (error()) { <p role="alert">{{ error() }} <button type="button" (click)="load(index)">Retry</button></p> }
        @else if (page(); as data) {
          @if (data.items.length) {
            <div class="grid report-grid">
              @for (item of data.items; track item.id) {
                <a class="card report-card motion-in" [style.--report-index]="$index" [routerLink]="['/listings', item.id]">
                  <div class="report-media">
                    @if (item.photo) { <sl-listing-photo [listingId]="item.id" [title]="item.title" [preview]="true" /> }
                    @else { <span class="photo-placeholder">No photo</span> }
                    <span class="tag" [class.found]="item.type === 'Found'">{{ item.type }}</span>
                  </div>
                  <div class="report-card-content">
                    <h3>{{ item.title }}</h3>
                    <div class="report-meta">
                      @if (item.location || item.latitude != null) {
                        <span>{{ item.location || 'Pinned on map' }}</span>
                      }
                      <time [attr.datetime]="item.occurredOn">{{ item.occurredOn | date:'MMM d, y' }}</time>
                    </div>
                  </div>
                </a>
              }
            </div>
          } @else {
            <div class="empty"><h3>No matching reports</h3><p>Try changing a filter or <a routerLink="/listings/new">report an item</a>.</p></div>
          }
          @if (data.totalCount > data.pageSize) {
            <div class="pager">
              <button type="button" [disabled]="index === 0" (click)="load(index - 1)">Previous</button>
              <span>Page {{ index + 1 }}</span>
              <button type="button" [disabled]="(index + 1) * data.pageSize >= data.totalCount" (click)="load(index + 1)">Next</button>
            </div>
          }
        } @else {
          <div class="grid report-grid" aria-hidden="true">
            @for (slot of skeletonSlots; track slot) {
              <div class="card report-placeholder">
                <div class="report-media loading-placeholder"></div>
                <div class="report-card-content">
                  <div class="placeholder-title loading-placeholder"></div>
                  <div class="placeholder-meta loading-placeholder"></div>
                </div>
              </div>
            }
          </div>
        }
      </section>
    </section>
  `
})
export class ListingFeed {
  private readonly api = inject(ListingsApi);
  private readonly requests = new BehaviorSubject<void>(undefined);
  readonly filters = [{ value: '', label: 'All reports' }, { value: 'Lost', label: 'Lost' }, { value: 'Found', label: 'Found' }] as const;
  readonly page = signal<ListingPage | null>(null);
  readonly categories = signal<Category[]>([]);
  readonly error = signal('');
  readonly categoryError = signal('');
  type: ListingType | '' = '';
  readonly categoryId = signal('');
  readonly activeCategory = computed(() => this.categories().find(category => category.id === this.categoryId())?.name);
  readonly skeletonSlots = [0, 1, 2, 3];
  index = 0;
  readonly showArea = signal(false);
  readonly point = signal<MapPoint | null>(null);
  readonly radius = signal(500);
  area: (MapPoint & { radiusMeters: number }) | null = null;

  applyArea() {
    const point = this.point();
    if (!point) return;
    this.area = {...point, radiusMeters: this.radius()};
    this.showArea.set(false);
    this.load(0);
  }

  clearArea() {
    this.resetArea();
    this.load(0);
  }

  clearFilters() {
    this.type = '';
    this.categoryId.set('');
    this.resetArea();
    this.load(0);
  }

  private resetArea() {
    this.area = null;
    this.point.set(null);
    this.showArea.set(false);
  }

  constructor() {
    this.api.categories().subscribe({ next: value => this.categories.set(value), error: e => this.categoryError.set(apiError(e)) });
    this.requests.pipe(switchMap(() => this.api.feed(this.type, this.index, this.categoryId(), this.area)
      .pipe(catchError(e => { this.error.set(apiError(e)); return of(null); }))), takeUntilDestroyed())
      .subscribe(value => this.page.set(value));
  }

  select(type: ListingType | '') {
    if (type === this.type) return;
    this.type = type;
    this.load(0);
  }
  filterCategory(id: string) {
    if (id === this.categoryId()) return;
    this.categoryId.set(id);
    this.load(0);
  }
  load(index: number) {
    this.index = index;
    this.error.set('');
    this.page.set(null);
    this.requests.next();
  }
}

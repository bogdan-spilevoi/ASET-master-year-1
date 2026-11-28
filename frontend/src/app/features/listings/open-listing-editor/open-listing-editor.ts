import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { finalize, forkJoin } from 'rxjs';
import { apiError } from '../../../shared/api-error';
import { LocationMap, MapPoint } from '../../../shared/location-map/location-map';
import { ListingsApi } from '../data-access/listings-api';
import { Category, ListingDetails } from '../data-access/listing.models';
import { ListingPhoto } from '../listing-photo/listing-photo';

@Component({
  imports: [FormsModule, RouterLink, LocationMap, ListingPhoto],
  templateUrl: './open-listing-editor.html'
})
export class OpenListingEditor {
  private readonly api = inject(ListingsApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly router = inject(Router);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id')!;
  readonly listing = signal<ListingDetails | null>(null);
  readonly point = signal<MapPoint | null>(null);
  readonly busy = signal(false);
  readonly stale = signal(false);
  readonly error = signal('');
  categories: Category[] = [];
  categoryIds: string[] = [];
  traits = '';

  constructor() { this.load(); }

  load() {
    this.busy.set(true);
    this.error.set('');
    forkJoin({ listing: this.api.details(this.id), categories: this.api.categories() }).pipe(
      takeUntilDestroyed(this.destroyRef), finalize(() => this.busy.set(false))
    ).subscribe({
      next: ({ listing, categories }) => {
        this.categories = categories;
        this.categoryIds = listing.categories.map(c => c.id);
        this.traits = listing.traits.join('\n');
        this.point.set(listing.latitude != null && listing.longitude != null ? {latitude: listing.latitude, longitude: listing.longitude} : null);
        this.listing.set(listing);
        this.stale.set(false);
      },
      error: e => this.error.set(apiError(e))
    });
  }

  save() {
    const item = this.listing();
    if (!item || this.busy() || this.stale()) return;
    const pin = this.point();
    this.busy.set(true);
    this.error.set('');
    this.api.editOpen(this.id, {
      expectedRevision: item.revision, title: item.title, description: item.description, location: item.location,
      latitude: pin?.latitude ?? null, longitude: pin?.longitude ?? null, occurredOn: item.occurredOn,
      categoryIds: this.categoryIds, colour: item.colour, traits: this.traits.split('\n').map(s => s.trim()).filter(Boolean)
    }).pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.busy.set(false))).subscribe({
      next: () => void this.router.navigate(['/listings', this.id]),
      error: e => {
        this.stale.set(e instanceof HttpErrorResponse && e.status === 409);
        this.error.set(this.stale() ? 'This report changed. Reload the latest version before editing again.' : apiError(e));
      }
    });
  }
}

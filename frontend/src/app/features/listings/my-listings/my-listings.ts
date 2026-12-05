import { HttpErrorResponse } from '@angular/common/http';
import { AsyncPipe } from '@angular/common';
import { ChangeDetectorRef, Component, DestroyRef, ElementRef, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { BehaviorSubject, catchError, finalize, map, of, startWith, switchMap } from 'rxjs';
import { apiError } from '../../../shared/api-error';
import { OwnedListing } from '../data-access/listing.models';
import { ListingsApi } from '../data-access/listings-api';

const filters = {
  All: {},
  Draft: { state: 'Draft' },
  Open: { state: 'Open' },
  Found: { type: 'Found' },
  Closed: { state: 'Closed' },
  Recovered: { closureReason: 'Recovered' }
} as const;
type Filter = keyof typeof filters;

@Component({
  selector: 'sl-my-listings',
  imports: [AsyncPipe, RouterLink],
  templateUrl: './my-listings.html',
  styleUrl: './my-listings.scss'
})
export class MyListings {
  private readonly api = inject(ListingsApi);
  private readonly destroyRef = inject(DestroyRef);
  private readonly changeDetector = inject(ChangeDetectorRef);
  readonly confirmation = viewChild.required<ElementRef<HTMLDialogElement>>('confirmation');
  readonly removal = signal<{ item: OwnedListing; itemsOnPage: number } | null>(null);
  readonly deletingId = signal<string | null>(null);
  readonly deleteError = signal('');
  readonly labels = Object.keys(filters) as Filter[];
  private readonly request = new BehaviorSubject<{ filter: Filter; index: number }>({ filter: 'All', index: 0 });
  readonly results = this.request.pipe(switchMap(({ filter, index }) =>
    this.api.mine(filters[filter], index).pipe(
      map(page => ({ page, error: '' })),
      catchError(e => of({ page: null, error: apiError(e) })),
      startWith({ page: null, error: '' })
    )
  ));

  get selected(): Filter { return this.request.value.filter; }
  selectFilter(value: string) {
    const filter = this.labels.find(label => label === value);
    if (filter) this.show(filter);
  }
  show(filter: Filter, index = 0) { this.request.next({ filter, index }); }
  askToRemove(item: OwnedListing, itemsOnPage: number) {
    if (item.state === 'Closed' || this.deletingId()) return;
    this.deleteError.set('');
    this.removal.set({ item, itemsOnPage });
    this.changeDetector.detectChanges();
    this.confirmation().nativeElement.showModal();
  }

  confirmRemoval() {
    const target = this.removal();
    if (!target || this.deletingId()) return;
    const { item, itemsOnPage } = target;
    const pageAtDelete = this.request.value;
    this.deletingId.set(item.id);
    this.deleteError.set('');
    const removal = item.state === 'Draft' ? this.api.deleteDraft(item.id) : this.api.withdraw(item.id, item.revision);
    removal.pipe(takeUntilDestroyed(this.destroyRef), finalize(() => this.deletingId.set(null))).subscribe({
      next: () => {
        this.confirmation().nativeElement.close();
        if (this.request.value === pageAtDelete && itemsOnPage === 1 && pageAtDelete.index > 0 &&
            (item.state === 'Draft' || pageAtDelete.filter === 'Open')) {
          this.show(pageAtDelete.filter, pageAtDelete.index - 1);
        } else {
          this.retry();
        }
      },
      error: e => {
        this.confirmation().nativeElement.close();
        this.deleteError.set(e instanceof HttpErrorResponse && e.status === 409
          ? 'The report changed. Review the refreshed listing before removing it.' : apiError(e));
        this.retry();
      }
    });
  }

  retry() { this.request.next(this.request.value); }
}

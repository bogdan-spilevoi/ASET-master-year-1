import { Component, inject, input, OnChanges, OnDestroy, signal } from '@angular/core';
import { Subscription } from 'rxjs';
import { ListingsApi } from '../data-access/listings-api';

@Component({
  selector: 'sl-suggestion-thumbnail',
  template: `
    @if (failed()) { <small>Preview unavailable</small> }
    @else if (src(); as src) { <img [src]="src" alt="" (error)="failed.set(true)" /> }
  `,
  styles: `
    :host {
      display: grid; place-items: center; aspect-ratio: 4 / 3; border-radius: 7px;
      overflow: hidden; background: #f2f5f0; text-align: center;
    }
    img { width: 100%; height: 100%; min-height: 0; object-fit: contain; }
  `
})
export class SuggestionThumbnail implements OnChanges, OnDestroy {
  readonly url = input.required<string>();
  readonly src = signal('');
  readonly failed = signal(false);
  private readonly api = inject(ListingsApi);
  private request?: Subscription;

  ngOnChanges() {
    this.clear();
    this.failed.set(false);
    this.request = this.api.suggestionThumbnail(this.url()).subscribe({
      next: blob => this.src.set(URL.createObjectURL(blob)),
      error: () => this.failed.set(true)
    });
  }

  ngOnDestroy() {
    this.clear();
  }

  private clear() {
    this.request?.unsubscribe();
    const src = this.src();
    if (src) URL.revokeObjectURL(src);
    this.src.set('');
  }
}

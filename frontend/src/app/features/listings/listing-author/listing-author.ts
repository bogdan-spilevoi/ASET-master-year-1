import { RouterLink } from '@angular/router';
import { AsyncPipe } from '@angular/common';
import { Component, inject, input } from '@angular/core';
import { toObservable } from '@angular/core/rxjs-interop';
import { catchError, of, startWith, switchMap } from 'rxjs';
import { VerifiedEmailBadge } from '../../../shared/verified-email-badge/verified-email-badge';
import { AuthApi } from '../../auth/data-access/auth-api';

@Component({
  selector: 'sl-listing-author',
  imports: [RouterLink, AsyncPipe, VerifiedEmailBadge],
  template: `
    @if (author | async; as account) {
      @if (account.userName) {
        <p>Posted by <a [routerLink]="['/profile', authorId()]">{{ account.userName }}</a>
          @if (account.emailConfirmed) { <sl-verified-email-badge /> }
        </p>
      } @else { <p>Author unavailable</p> }
    } @else { <p role="status">Loading author…</p> }
  `
})
export class ListingAuthor {
  readonly authorId = input.required<string>();
  private readonly auth = inject(AuthApi);
  readonly author = toObservable(this.authorId).pipe(switchMap(id => this.auth.author(id).pipe(
    startWith(null),
    catchError(() => of({ userName: '', emailConfirmed: null }))
  )));
}

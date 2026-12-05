import { AsyncPipe } from '@angular/common';
import { Component, inject } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { catchError, distinctUntilChanged, map, of, startWith, Subject, switchMap } from 'rxjs';
import { apiError } from '../../../shared/api-error';
import { VerifiedEmailBadge } from '../../../shared/verified-email-badge/verified-email-badge';
import { ListingsApi } from '../../listings/data-access/listings-api';
import { ListingPhoto } from '../../listings/listing-photo/listing-photo';
import { AuthApi } from '../data-access/auth-api';

@Component({
  imports: [AsyncPipe, RouterLink, ListingPhoto, VerifiedEmailBadge],
  templateUrl: './public-profile.html',
  styleUrl: './public-profile.scss'
})
export class PublicProfile {
  private readonly auth = inject(AuthApi);
  private readonly listings = inject(ListingsApi);
  private readonly authorId = inject(ActivatedRoute).paramMap.pipe(map(params => params.get('id')!), distinctUntilChanged());
  readonly pageRequests = new Subject<number>();

  readonly profile = this.authorId.pipe(switchMap(id => this.auth.author(id).pipe(
    map(user => ({ user, reports: this.reportsFor(id), error: '' })),
    catchError(error => of({ user: null, reports: null, error: apiError(error) })),
    startWith(null)
  )));

  private reportsFor(id: string) {
    return this.pageRequests.pipe(startWith(0), switchMap(index => this.listings.byAuthor(id, index).pipe(
      map(page => ({ page, error: '' })),
      catchError(error => of({ page: null, error: apiError(error) })),
      startWith(null)
    )));
  }
}

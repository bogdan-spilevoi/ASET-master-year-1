import { AsyncPipe } from '@angular/common';
import { Component, DOCUMENT, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, filter, fromEvent, map, of, startWith, switchMap } from 'rxjs';
import { SessionService } from '../../../core/auth/session.service';
import { apiError } from '../../../shared/api-error';
import { VerifiedEmailBadge } from '../../../shared/verified-email-badge/verified-email-badge';
import { MyListings } from '../../listings/my-listings/my-listings';
import { AuthApi } from '../data-access/auth-api';

@Component({
  imports: [AsyncPipe, MyListings, VerifiedEmailBadge],
  templateUrl: './profile.html',
  styleUrl: './profile.scss'
})
export class Profile {
  private readonly api = inject(AuthApi);
  private readonly session = inject(SessionService);
  private readonly router = inject(Router);
  readonly pending = signal(false);
  readonly requestingEmail = signal(false);
  readonly verificationHint = signal('');
  readonly verificationError = signal('');
  readonly logoutError = signal('');
  private readonly document = inject(DOCUMENT);
  readonly profile = fromEvent(this.document, 'visibilitychange').pipe(
    filter(() => this.document.visibilityState === 'visible'),
    startWith(null),
    switchMap(() => this.api.profile().pipe(
      map(user => ({ user, error: '' })),
      catchError(error => of({ user: null, error: apiError(error) }))
    ))
  );

  verifyEmail() {
    if (this.requestingEmail()) return;
    this.requestingEmail.set(true);
    this.verificationHint.set('');
    this.verificationError.set('');
    this.api.requestVerificationEmail().subscribe({
      next: () => {
        this.verificationHint.set('Check your inbox for the verification link. You can request another email after one minute.');
        this.requestingEmail.set(false);
      },
      error: error => {
        this.verificationError.set(apiError(error));
        this.requestingEmail.set(false);
      }
    });
  }

  logout() {
    const active = this.session.user();
    if (!active || this.pending()) return;
    const loginId = this.session.loginId;
    this.logoutError.set('');
    this.pending.set(true);
    this.api.logout(active.refreshToken).subscribe({
      next: () => {
        if (this.session.loginId === loginId) {
          this.session.signOut();
          void this.router.navigateByUrl('/', { replaceUrl: true });
        }
        this.pending.set(false);
      },
      error: error => {
        this.logoutError.set(apiError(error));
        this.pending.set(false);
      }
    });
  }
}

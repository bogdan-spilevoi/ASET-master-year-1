import { HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Router } from '@angular/router';
import { Observable, catchError, finalize, map, of, shareReplay, throwError } from 'rxjs';
import { AuthApi } from '../../features/auth/data-access/auth-api';
import { Session, SessionService } from './session.service';

@Injectable({ providedIn: 'root' })
export class TokenRefreshService {
  private readonly session = inject(SessionService);
  private readonly auth = inject(AuthApi);
  private readonly router = inject(Router);
  private restored = false;
  private pending?: { loginId: number; renewal: Observable<void> };

  restore(): Observable<void> {
    if (this.restored || this.session.user()) return of(undefined);
    return this.renew().pipe(catchError(() => of(undefined)));
  }

  ensureSession(rejectedSession?: Session, returnTo = this.router.url): Observable<void> {
    const current = this.session.user();
    if (!current) return throwError(() => new Error('Sign in to continue.'));
    if (this.pending?.loginId === this.session.loginId) return this.pending.renewal;
    if (current !== rejectedSession && this.session.isAccessCurrent()) return of(undefined);
    return this.renew(returnTo);
  }

  private renew(returnTo?: string): Observable<void> {
    const loginId = this.session.loginId;
    if (this.pending?.loginId === loginId) return this.pending.renewal;
    const owner = this.session.user();

    const renewal = this.auth.refresh().pipe(
      map(updated => {
        if (this.session.loginId !== loginId) throw new Error('The session changed during refresh.');
        this.restored = true;
        if (!owner || updated.userId !== owner.userId) {
          this.session.signIn(updated);
          if (owner) throw new Error('The session changed during refresh.');
        } else {
          this.session.rotate(updated);
        }
      }),
      catchError(error => {
        if (error instanceof HttpErrorResponse && error.status === 401 && this.session.loginId === loginId) {
          this.restored = true;
          if (owner) {
            this.session.signOut();
            if (returnTo !== undefined) {
              void this.router.navigate(['/login'], { queryParams: { returnTo }, replaceUrl: true });
            }
          }
        }
        return throwError(() => error);
      }),
      finalize(() => {
        if (this.pending?.loginId === loginId) this.pending = undefined;
      }),
      // Auth rotates a single-use token. Finish the exchange even if the initiating view is destroyed.
      shareReplay({ bufferSize: 1, refCount: false })
    );
    this.pending = { loginId, renewal };
    return renewal;
  }
}

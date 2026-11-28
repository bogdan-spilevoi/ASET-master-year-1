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
  private pending?: { owner: Session; token: Observable<string> };

  accessToken(rejectedToken?: string, returnTo = this.router.url): Observable<string> {
    const owner = this.session.user();
    if (!owner) return throwError(() => new Error('Sign in to continue.'));
    if (this.pending?.owner === owner) return this.pending.token;
    const current = this.session.token();
    if (current && current !== rejectedToken) return of(current);

    const token = this.auth.refresh(owner.refreshToken).pipe(
      map(updated => {
        if (this.session.user() !== owner) throw new Error('The session changed during refresh.');
        this.session.rotate(updated);
        return updated.accessToken;
      }),
      catchError(error => {
        if (error instanceof HttpErrorResponse && error.status === 401 && this.session.user() === owner) {
          this.session.signOut();
          void this.router.navigate(['/login'], { queryParams: { returnTo }, replaceUrl: true });
        }
        return throwError(() => error);
      }),
      finalize(() => {
        if (this.pending?.owner === owner) this.pending = undefined;
      }),
      // Auth rotates a single-use token. Finish the exchange even if the initiating view is destroyed.
      shareReplay({ bufferSize: 1, refCount: false })
    );
    this.pending = { owner, token };
    return token;
  }
}

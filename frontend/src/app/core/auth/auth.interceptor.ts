import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, switchMap, throwError } from 'rxjs';
import { SessionService } from './session.service';
import { TokenRefreshService } from './token-refresh.service';

export const authInterceptor: HttpInterceptorFn = (request, next) => {
  const path = request.url.split('?')[0];
  const protectedRead = path === '/api/auth/me' || path === '/api/listings/mine' ||
    /^\/api\/listings\/drafts(?:\/|$)/.test(path) || /^\/api\/listings\/[^/]+\/suggestions$/.test(path);
  const protectedWrite = (request.method === 'POST' && path === '/api/auth/me/verification-email') ||
    request.method !== 'GET' && /^\/api\/(?:listings|match-decisions)(?:\/|$)/.test(path);
  if (!protectedRead && !protectedWrite) return next(request);

  const session = inject(SessionService);
  if (!session.user()) return next(request);
  const refresh = inject(TokenRefreshService);
  const loginId = session.loginId;
  const send = (token: string) => next(request.clone({ setHeaders: { Authorization: 'Bearer ' + token } }));
  return refresh.accessToken().pipe(switchMap(token => send(token).pipe(
    catchError(error => {
      if (!(error instanceof HttpErrorResponse) || error.status !== 401 || session.loginId !== loginId) {
        return throwError(() => error);
      }
      return refresh.accessToken(token).pipe(switchMap(send));
    })
  )));
};

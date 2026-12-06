import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, switchMap, throwError } from 'rxjs';
import { browserSessionHeaders, SessionService } from './session.service';
import { TokenRefreshService } from './token-refresh.service';

export const authInterceptor: HttpInterceptorFn = (request, next) => {
  const path = request.url.split('?')[0];
  const protectedRead = path === '/api/auth/me' || path === '/api/listings/mine' ||
    /^\/api\/listings\/drafts(?:\/|$)/.test(path) ||
    /^\/api\/listings\/[^/]+\/match-decisions$/.test(path) ||
    /^\/api\/match-decisions\/[^/]+\/messages$/.test(path) ||
    /^\/api\/listings\/[^/]+\/suggestions(?:\/updates|\/[^/]+\/thumbnail)?$/.test(path);
  const protectedWrite = (request.method === 'POST' && path === '/api/auth/me/verification-email') ||
    request.method !== 'GET' && /^\/api\/(?:listings|match-decisions)(?:\/|$)/.test(path);
  if (!protectedRead && !protectedWrite) return next(request);

  const session = inject(SessionService);
  const owner = session.user();
  if (!owner) return next(request.clone({ setHeaders: browserSessionHeaders }));

  const browserRequest = request.clone({ setHeaders: { ...browserSessionHeaders, 'X-SmartLost-User': owner.userId } });
  const refresh = inject(TokenRefreshService);
  const loginId = session.loginId;
  const send = () => session.loginId === loginId
    ? next(browserRequest)
    : throwError(() => new Error('The session changed before sending the request.'));
  return refresh.ensureSession().pipe(switchMap(() => {
    const sentSession = session.user() ?? undefined;
    return send().pipe(catchError(error => {
      if (!(error instanceof HttpErrorResponse) || error.status !== 401 || session.loginId !== loginId) {
        return throwError(() => error);
      }
      return refresh.ensureSession(sentSession).pipe(switchMap(send));
    }));
  }));
};

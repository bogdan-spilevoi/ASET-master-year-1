import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, map, of } from 'rxjs';
import { TokenRefreshService } from './token-refresh.service';
import { SessionService } from './session.service';

export const authGuard: CanActivateFn = (_route, state) => {
  const session = inject(SessionService);
  const refresh = inject(TokenRefreshService);
  const returnTo = state.url.split('?')[0];
  if (!session.user()) {
    const router = inject(Router);
    return refresh.restore().pipe(map(() => session.user() ? true : router.createUrlTree(['/login'], { queryParams: { returnTo } })));
  }
  return refresh.ensureSession(undefined, returnTo).pipe(
    map(() => true),
    // On a temporary outage the protected page can display its request error and offer retry.
    catchError(() => of(!!session.user()))
  );
};

export function signedInDestination(returnTo: string | null): string {
  if (returnTo === '/profile' || returnTo === '/listings/mine') return '/profile';
  if (returnTo && /^\/listings\/drafts\/[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(returnTo)) return returnTo;
  if (returnTo && /^\/listings\/[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\/edit$/i.test(returnTo)) return returnTo;
  return returnTo === '/listings/new' ? returnTo : '/';
}

import { HttpClient, HttpErrorResponse, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router, UrlTree } from '@angular/router';
import { firstValueFrom, isObservable } from 'rxjs';
import { beforeEach, afterEach, describe, expect, it, vi } from 'vitest';
import { Profile } from '../../features/auth/profile/profile';
import { authGuard, signedInDestination } from './auth.guard';
import { authInterceptor } from './auth.interceptor';
import { Session, SessionService } from './session.service';

describe('coordinated session refresh', () => {
  const me = '/api/auth/me';
  const mine = '/api/listings/mine';
  const refreshUrl = '/api/auth/refresh';
  let client: HttpClient;
  let http: HttpTestingController;
  let session: SessionService;
  let router: Router;

  function tokens(version: number, expired = false): Session {
    return {
      userName: 'owner', accessToken: 'access-' + version, refreshToken: 'refresh-' + version,
      expiresAtUtc: new Date(Date.now() + (expired ? -60000 : 60000)).toISOString()
    };
  }

  const guard = () => {
    const state = router.routerState.snapshot;
    const result = TestBed.runInInjectionContext(() => authGuard(state.root, state));
    return isObservable(result) ? firstValueFrom(result) : Promise.resolve(result);
  };

  function finish(path: string, version: number) {
    const request = http.expectOne(path);
    expect(request.request.headers.get('Authorization')).toBe('Bearer access-' + version);
    request.flush({});
  }

  function refresh(version: number) {
    const request = http.expectOne(refreshUrl);
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ refreshToken: 'refresh-' + version });
    expect(request.request.headers.has('Authorization')).toBe(false);
    return request;
  }

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [
      provideRouter([]), provideHttpClient(withInterceptors([authInterceptor])), provideHttpClientTesting()
    ] });
    client = TestBed.inject(HttpClient);
    http = TestBed.inject(HttpTestingController);
    session = TestBed.inject(SessionService);
    router = TestBed.inject(Router);
    vi.spyOn(router, 'navigate').mockResolvedValue(true);
  });

  afterEach(() => http.verify());

  it('requests a verification link with the signed-in identity', () => {
    session.signIn(tokens(1));
    const profile = TestBed.createComponent(Profile).componentInstance;
    profile.verifyEmail();
    profile.verifyEmail();
    const request = http.expectOne('/api/auth/me/verification-email');
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('Authorization')).toBe('Bearer access-1');
    expect(request.request.body).toBeNull();
    request.flush(null);
    expect(profile.verificationHint()).toContain('Check your inbox');
    expect(profile.requestingEmail()).toBe(false);
  });

  it('lets a guard and simultaneous requests share one rotation, then uses the new credentials', async () => {
    session.signIn(tokens(1, true));
    const navigation = guard();
    client.get(me).subscribe();
    client.get(mine).subscribe();
    http.expectNone(me);
    http.expectNone(mine);
    refresh(1).flush(tokens(2));
    expect(await navigation).toBe(true);
    finish(me, 2);
    finish(mine, 2);
    expect(session.user()?.refreshToken).toBe('refresh-2');
    client.get(mine).subscribe();
    finish(mine, 2);
    http.expectNone(refreshUrl);
  });

  it('shares reactive refresh, reuses the new token for a delayed 401 and retries each request only once', () => {
    session.signIn(tokens(1));
    client.get(me).subscribe();
    client.get(mine).subscribe();
    const failure = vi.fn();
    client.put('/api/listings/abc', { title: 'Bag' }).subscribe({ error: failure });
    const delayed = http.expectOne('/api/listings/abc');
    const denied = { status: 401, statusText: 'Unauthorized' };
    http.expectOne(me).flush(null, denied);
    http.expectOne(mine).flush(null, denied);
    refresh(1).flush(tokens(2));
    finish(me, 2);
    finish(mine, 2);
    delayed.flush(null, denied);
    const retry = http.expectOne('/api/listings/abc');
    expect(retry.request.body).toEqual({ title: 'Bag' });
    expect(retry.request.headers.get('Authorization')).toBe('Bearer access-2');
    retry.flush(null, denied);
    expect(failure).toHaveBeenCalledOnce();
    http.expectNone(refreshUrl);
  });

  it('propagates a forbidden response without refreshing', () => {
    session.signIn(tokens(1));
    const failure = vi.fn();
    client.get(mine).subscribe({ error: failure });
    http.expectOne(mine).flush(null, { status: 403, statusText: 'Forbidden' });
    expect(failure).toHaveBeenCalledOnce();
    http.expectNone(refreshUrl);
  });

  it('clears a rejected session and redirects once for all waiting requests', () => {
    session.signIn(tokens(1, true));
    const failure = vi.fn();
    client.get(mine).subscribe({ error: failure });
    client.get(me).subscribe({ error: failure });
    refresh(1).flush(null, { status: 401, statusText: 'Unauthorized' });
    expect(failure).toHaveBeenCalledTimes(2);
    expect(session.user()).toBeNull();
    expect(router.navigate).toHaveBeenCalledExactlyOnceWith(['/login'], { queryParams: { returnTo: '/' }, replaceUrl: true });
  });

  it('preserves the session on a temporary outage and can refresh on the next request', () => {
    session.signIn(tokens(1, true));
    const failure = vi.fn();
    client.get(mine).subscribe({ error: failure });
    refresh(1).flush(null, { status: 503, statusText: 'Offline' });
    expect(failure.mock.calls[0][0]).toBeInstanceOf(HttpErrorResponse);
    expect(session.user()?.refreshToken).toBe('refresh-1');
    expect(router.navigate).not.toHaveBeenCalled();
    client.get(mine).subscribe();
    refresh(1).flush(tokens(2));
    finish(mine, 2);
  });

  it('finishes rotation if the initiating view unsubscribes', () => {
    session.signIn(tokens(1, true));
    const subscription = client.get(me).subscribe();
    const pending = refresh(1);
    subscription.unsubscribe();
    expect(pending.cancelled).toBe(false);
    pending.flush(tokens(2));
    expect(session.user()?.refreshToken).toBe('refresh-2');
    http.expectNone(me);
  });

  it('does not restore a session after logout or overwrite a new login', () => {
    session.signIn(tokens(1, true));
    const failure = vi.fn();
    client.get(mine).subscribe({ error: failure });
    const previous = refresh(1);
    session.signOut();
    session.signIn(tokens(3, true));
    client.get(me).subscribe();
    previous.flush(tokens(2));
    expect(failure).toHaveBeenCalledOnce();
    expect(session.user()?.accessToken).toBe('access-3');
    http.expectNone(mine);
    refresh(3).flush(tokens(4));
    finish(me, 4);
  });

  it('signs out the same login even if the token rotated while logout was in flight', () => {
    session.signIn(tokens(1, true));
    const home = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    const profile = TestBed.createComponent(Profile).componentInstance;
    client.get(me).subscribe();
    profile.logout();
    const logout = http.expectOne('/api/auth/logout');
    expect(logout.request.body).toEqual({ refreshToken: 'refresh-1' });
    refresh(1).flush(tokens(2));
    finish(me, 2);
    logout.flush(null);
    expect(session.user()).toBeNull();
    expect(home).toHaveBeenCalledWith('/', { replaceUrl: true });
  });

  it('never retries an old account request under a new login', () => {
    session.signIn(tokens(1));
    const failure = vi.fn();
    client.get(mine).subscribe({ error: failure });
    session.signIn(tokens(2));
    http.expectOne(mine).flush(null, { status: 401, statusText: 'Unauthorized' });
    expect(failure).toHaveBeenCalledOnce();
    http.expectNone(refreshUrl);
  });

  it('keeps public, authentication and external requests outside refresh', () => {
    session.signIn(tokens(1, true));
    for (const path of ['/api/listings', '/api/listings/abc', '/api/categories', 'https://example.org/api/listings/mine']) {
      client.get(path).subscribe();
      const request = http.expectOne(path);
      expect(request.request.headers.has('Authorization')).toBe(false);
      request.flush({});
    }
    for (const path of ['/api/auth/refresh', '/api/auth/login', '/api/auth/logout']) {
      client.post(path, {}).subscribe();
      const request = http.expectOne(path);
      expect(request.request.headers.has('Authorization')).toBe(false);
      request.flush({});
    }
    http.expectNone(refreshUrl);
  });

  it('redirects anonymous navigation and preserves safe edit destinations', async () => {
    expect(await guard()).toBeInstanceOf(UrlTree);
    const edit = '/listings/11111111-1111-4111-8111-111111111111/edit';
    expect(signedInDestination(edit)).toBe(edit);
    expect(signedInDestination('https://example.org')).toBe('/');
    http.expectNone(refreshUrl);
  });
});

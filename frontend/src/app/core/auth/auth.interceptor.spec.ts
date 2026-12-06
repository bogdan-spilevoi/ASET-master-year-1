import { HttpClient, HttpErrorResponse, HttpRequest, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ApplicationInitStatus } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router, UrlTree } from '@angular/router';
import { firstValueFrom, isObservable } from 'rxjs';
import { beforeEach, afterEach, describe, expect, it, vi } from 'vitest';
import { appConfig } from '../../app.config';
import { AuthApi } from '../../features/auth/data-access/auth-api';
import { Profile } from '../../features/auth/profile/profile';
import { ListingsApi } from '../../features/listings/data-access/listings-api';
import { authGuard, signedInDestination } from './auth.guard';
import { authInterceptor } from './auth.interceptor';
import { Session, SessionService } from './session.service';

const sessionHeader = 'X-SmartLost-Session';
const refreshUrl = '/api/auth/refresh';
const denied = { status: 401, statusText: 'Unauthorized' };

function metadata(version: number, expired = false): Session {
  const now = Date.now();
  return {
    userId: 'owner-id', userName: 'owner', email: 'owner@example.test',
    expiresAtUtc: new Date(now + (expired ? -60_000 : version * 60_000)).toISOString(),
    refreshTokenExpiresAtUtc: new Date(now + 3_600_000).toISOString()
  };
}

function guard(router: Router) {
  const state = router.routerState.snapshot;
  const result = TestBed.runInInjectionContext(() => authGuard(state.root, state));
  return isObservable(result) ? firstValueFrom(result) : Promise.resolve(result);
}

function expectBrowserMode(request: HttpRequest<unknown>, userId?: string) {
  expect(request.headers.get(sessionHeader)).toBe('browser');
  expect(request.headers.get('X-SmartLost-User')).toBe(userId ?? null);
  expect(request.headers.has('Authorization')).toBe(false);
  expect(request.headers.has('Cookie')).toBe(false);
}

function expectRefresh(http: HttpTestingController) {
  const request = http.expectOne(refreshUrl);
  expect(request.request.method).toBe('POST');
  expect(request.request.body).toBeNull();
  expectBrowserMode(request.request);
  return request;
}

describe('startup with browser cookies', () => {
  let http: HttpTestingController;
  let session: SessionService;
  let init: ApplicationInitStatus;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [...appConfig.providers, provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    session = TestBed.inject(SessionService);
    init = TestBed.inject(ApplicationInitStatus);
  });

  afterEach(() => http.verify());

  it('restores a fresh Angular session before protected navigation', async () => {
    const restored = metadata(1);
    expect(session.user()).toBeNull();
    expect(init.done).toBe(false);

    const navigation = guard(TestBed.inject(Router));
    expectRefresh(http).flush(restored);
    await init.donePromise;

    expect(session.user()).toEqual(restored);
    expect(await navigation).toBe(true);
    TestBed.inject(HttpClient).get('/api/auth/me').subscribe();
    const request = http.expectOne('/api/auth/me');
    expectBrowserMode(request.request, restored.userId);
    request.flush({});
    http.expectNone(refreshUrl);
  });

  it('finishes startup as a guest if the refresh cookie is missing or expired', async () => {
    expectRefresh(http).flush(null, denied);
    await init.donePromise;

    expect(session.user()).toBeNull();
    expect(await guard(TestBed.inject(Router))).toBeInstanceOf(UrlTree);
    http.expectNone(refreshUrl);
  });

  it('lets the application start during a temporary Auth outage', async () => {
    expectRefresh(http).flush(null, { status: 503, statusText: 'Offline' });
    await init.donePromise;

    expect(session.user()).toBeNull();
    expect(init.done).toBe(true);
    http.expectNone('/api/auth/logout');
  });
});

describe('browser cookie session', () => {
  const me = '/api/auth/me';
  const mine = '/api/listings/mine';
  let client: HttpClient;
  let http: HttpTestingController;
  let session: SessionService;
  let router: Router;

  function finish(path: string) {
    const request = http.expectOne(path);
    expectBrowserMode(request.request, 'owner-id');
    request.flush({});
  }

  const refresh = () => expectRefresh(http);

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

  it('uses the cookie transport for browser login and registration', () => {
    const api = TestBed.inject(AuthApi);
    const response = metadata(1);
    const signedIn = vi.fn();
    api.login('owner@example.test', 'test-password').subscribe(signedIn);
    const login = http.expectOne('/api/auth/login');
    expect(login.request.method).toBe('POST');
    expectBrowserMode(login.request);
    expect(login.request.body).toEqual({ email: 'owner@example.test', password: 'test-password' });
    login.flush(response);
    expect(signedIn).toHaveBeenCalledWith(response);

    api.register('owner', 'owner@example.test', 'test-password').subscribe(signedIn);
    const register = http.expectOne('/api/auth/register');
    expect(register.request.method).toBe('POST');
    expectBrowserMode(register.request);
    expect(register.request.body).toEqual({ userName: 'owner', email: 'owner@example.test', password: 'test-password' });
    register.flush(response, { status: 201, statusText: 'Created' });
    expect(signedIn).toHaveBeenCalledTimes(2);
  });

  it('uses one browser lock for rotating and clearing cookies', async () => {
    let tail = Promise.resolve();
    const requestLock = vi.fn((_name: string, callback: () => Promise<unknown>) => {
      const request = tail.then(callback);
      tail = request.then(() => undefined, () => undefined);
      return request;
    });
    const navigator = window.navigator;
    const previousLocks = Object.getOwnPropertyDescriptor(navigator, 'locks');
    Object.defineProperty(navigator, 'locks', { configurable: true, value: { request: requestLock } });

    try {
      const api = TestBed.inject(AuthApi);
      const rotation = firstValueFrom(api.refresh());
      const signOut = firstValueFrom(api.logout());
      expect(requestLock).toHaveBeenCalledTimes(2);
      expect(requestLock.mock.calls[0][0]).toBe(requestLock.mock.calls[1][0]);

      const renewal = await vi.waitFor(() => refresh());
      http.expectNone('/api/auth/logout');
      renewal.flush(metadata(1));
      await rotation;

      const logout = await vi.waitFor(() => http.expectOne('/api/auth/logout'));
      expectBrowserMode(logout.request);
      logout.flush(null);
      await signOut;
    } finally {
      if (previousLocks) Object.defineProperty(navigator, 'locks', previousLocks);
      else Reflect.deleteProperty(navigator, 'locks');
    }
  });

  it('requests a verification link with the signed-in identity', () => {
    session.signIn(metadata(1));
    const profile = TestBed.createComponent(Profile).componentInstance;
    profile.verifyEmail();
    profile.verifyEmail();
    const request = http.expectOne('/api/auth/me/verification-email');
    expect(request.request.method).toBe('POST');
    expectBrowserMode(request.request, 'owner-id');
    expect(request.request.body).toBeNull();
    request.flush(null);
    expect(profile.verificationHint()).toContain('Check your inbox');
    expect(profile.requestingEmail()).toBe(false);
  });

  it('authenticates match request reads and retries after refreshing the browser session', () => {
    session.signIn(metadata(1));
    const decisions = vi.fn();
    TestBed.inject(ListingsApi).matchDecisions('owned-report').subscribe(decisions);

    const url = '/api/listings/owned-report/match-decisions';
    const first = http.expectOne({ method: 'GET', url });
    expectBrowserMode(first.request, 'owner-id');
    first.flush(null, denied);

    refresh().flush(metadata(2));
    const retry = http.expectOne({ method: 'GET', url });
    expectBrowserMode(retry.request, 'owner-id');
    retry.flush([]);
    expect(decisions).toHaveBeenCalledExactlyOnceWith([]);
  });

  it('authenticates chat polling and sending as the current browser owner', () => {
    session.signIn(metadata(1));
    const api = TestBed.inject(ListingsApi);
    const url = '/api/match-decisions/approved/messages';
    api.matchMessages('approved', { after: '15' }).subscribe();
    const read = http.expectOne({ method: 'GET', url: url + '?after=15' });
    expectBrowserMode(read.request, 'owner-id');
    read.flush({ items: [], hasEarlier: false });

    api.sendMatchMessage('approved', 'client-id', 'Hello').subscribe();
    const send = http.expectOne({ method: 'POST', url });
    expectBrowserMode(send.request, 'owner-id');
    expect(send.request.body).toEqual({ clientMessageId: 'client-id', text: 'Hello' });
    send.flush(null, { status: 204, statusText: 'No Content' });
  });

  it('lets a guard and simultaneous requests share one rotation, then uses the new credentials', async () => {
    session.signIn(metadata(1, true));
    const navigation = guard(router);
    client.get(me).subscribe();
    client.get(mine).subscribe();
    http.expectNone(me);
    http.expectNone(mine);
    const renewed = metadata(2);
    refresh().flush(renewed);
    expect(await navigation).toBe(true);
    finish(me);
    finish(mine);
    expect(session.user()).toEqual(renewed);
    client.get(mine).subscribe();
    finish(mine);
    http.expectNone(refreshUrl);
  });

  it('shares reactive refresh, reuses the new token for a delayed 401 and retries each request only once', () => {
    session.signIn(metadata(1));
    client.get(me).subscribe();
    client.get(mine).subscribe();
    const failure = vi.fn();
    client.put('/api/listings/abc', { title: 'Bag' }).subscribe({ error: failure });
    const delayed = http.expectOne('/api/listings/abc');
    http.expectOne(me).flush(null, denied);
    http.expectOne(mine).flush(null, denied);
    refresh().flush(metadata(2));
    finish(me);
    finish(mine);
    delayed.flush(null, denied);
    const retry = http.expectOne('/api/listings/abc');
    expect(retry.request.body).toEqual({ title: 'Bag' });
    expectBrowserMode(retry.request, 'owner-id');
    retry.flush(null, denied);
    expect(failure).toHaveBeenCalledOnce();
    http.expectNone(refreshUrl);
  });

  it('propagates a forbidden response without refreshing', () => {
    session.signIn(metadata(1));
    const failure = vi.fn();
    client.get(mine).subscribe({ error: failure });
    http.expectOne(mine).flush(null, { status: 403, statusText: 'Forbidden' });
    expect(failure).toHaveBeenCalledOnce();
    http.expectNone(refreshUrl);
  });

  it('clears a rejected session and redirects once for all waiting requests', () => {
    session.signIn(metadata(1, true));
    const failure = vi.fn();
    client.get(mine).subscribe({ error: failure });
    client.get(me).subscribe({ error: failure });
    refresh().flush(null, denied);
    expect(failure).toHaveBeenCalledTimes(2);
    expect(session.user()).toBeNull();
    expect(router.navigate).toHaveBeenCalledExactlyOnceWith(['/login'], { queryParams: { returnTo: '/' }, replaceUrl: true });
  });

  it('preserves the session on a temporary outage and can refresh on the next request', () => {
    const expired = metadata(1, true);
    session.signIn(expired);
    const failure = vi.fn();
    client.get(mine).subscribe({ error: failure });
    refresh().flush(null, { status: 503, statusText: 'Offline' });
    expect(failure.mock.calls[0][0]).toBeInstanceOf(HttpErrorResponse);
    expect(session.user()).toEqual(expired);
    expect(router.navigate).not.toHaveBeenCalled();
    client.get(mine).subscribe();
    refresh().flush(metadata(2));
    finish(mine);
  });

  it('finishes rotation if the initiating view unsubscribes', () => {
    session.signIn(metadata(1, true));
    const subscription = client.get(me).subscribe();
    const pending = refresh();
    subscription.unsubscribe();
    expect(pending.cancelled).toBe(false);
    const renewed = metadata(2);
    pending.flush(renewed);
    expect(session.user()).toEqual(renewed);
    http.expectNone(me);
  });

  it('does not restore a session after logout or overwrite a new login', () => {
    session.signIn(metadata(1, true));
    const failure = vi.fn();
    client.get(mine).subscribe({ error: failure });
    const previous = refresh();
    session.signOut();
    const current = metadata(3, true);
    session.signIn(current);
    client.get(me).subscribe();
    previous.flush(metadata(2));
    expect(failure).toHaveBeenCalledOnce();
    expect(session.user()).toEqual(current);
    http.expectNone(mine);
    refresh().flush(metadata(4));
    finish(me);
  });

  it('signs out the same login even if the token rotated while logout was in flight', () => {
    session.signIn(metadata(1, true));
    const home = vi.spyOn(router, 'navigateByUrl').mockResolvedValue(true);
    const profile = TestBed.createComponent(Profile).componentInstance;
    client.get(me).subscribe();
    profile.logout();
    const logout = http.expectOne('/api/auth/logout');
    expect(logout.request.body).toBeNull();
    expectBrowserMode(logout.request);
    refresh().flush(metadata(2));
    finish(me);
    logout.flush(null);
    expect(session.user()).toBeNull();
    expect(home).toHaveBeenCalledWith('/', { replaceUrl: true });
  });

  it('never retries an old account request under a new login', () => {
    session.signIn(metadata(1));
    const failure = vi.fn();
    client.get(mine).subscribe({ error: failure });
    session.signIn(metadata(2));
    http.expectOne(mine).flush(null, denied);
    expect(failure).toHaveBeenCalledOnce();
    http.expectNone(refreshUrl);
  });

  it('does not continue the original request when refresh restores an account from another tab', () => {
    session.signIn(metadata(1));
    const failure = vi.fn();
    client.get(mine).subscribe({ error: failure });
    const request = http.expectOne(mine);
    expectBrowserMode(request.request, 'owner-id');
    request.flush(null, denied);

    const differentAccount = { ...metadata(2), userId: 'other-id', userName: 'other', email: 'other@example.test' };
    refresh().flush(differentAccount);

    expect(failure).toHaveBeenCalledOnce();
    http.expectNone(mine);
    expect(session.user()).toEqual(differentAccount);

    client.get(me).subscribe();
    const currentRequest = http.expectOne(me);
    expectBrowserMode(currentRequest.request, differentAccount.userId);
    currentRequest.flush({});
  });

  it('keeps public, authentication and external requests outside refresh', () => {
    session.signIn(metadata(1, true));
    for (const path of ['/api/listings', '/api/listings/abc', '/api/categories', 'https://example.org/api/listings/mine']) {
      client.get(path).subscribe();
      const request = http.expectOne(path);
      expect(request.request.headers.has('Authorization')).toBe(false);
      expect(request.request.headers.has(sessionHeader)).toBe(false);
      request.flush({});
    }
    for (const path of ['/api/auth/refresh', '/api/auth/login', '/api/auth/logout']) {
      client.post(path, {}).subscribe();
      const request = http.expectOne(path);
      expect(request.request.headers.has('Authorization')).toBe(false);
      expect(request.request.headers.has(sessionHeader)).toBe(false);
      request.flush({});
    }
    http.expectNone(refreshUrl);
  });

  it('redirects anonymous navigation and preserves safe edit destinations', async () => {
    const navigation = guard(router);
    refresh().flush(null, denied);
    expect(await navigation).toBeInstanceOf(UrlTree);
    const edit = '/listings/11111111-1111-4111-8111-111111111111/edit';
    expect(signedInDestination(edit)).toBe(edit);
    expect(signedInDestination('https://example.org')).toBe('/');
    http.expectNone(refreshUrl);
  });
});

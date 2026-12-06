import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { BehaviorSubject, of } from 'rxjs';
import { afterEach, expect, it, vi } from 'vitest';
import { authInterceptor } from '../../../core/auth/auth.interceptor';
import { SessionService } from '../../../core/auth/session.service';
import { ListingType } from '../data-access/listing.models';
import { ListingsApi } from '../data-access/listings-api';
import { ListingSuggestions } from '../listing-suggestions/listing-suggestions';
import { ListingDetails } from './listing-details';

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

it('opens suggestions for the Lost owner and appends successive pages before offering new matches', () => {
  vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible');
  const params = new BehaviorSubject(convertToParamMap({ id: 'lost' }));
  TestBed.configureTestingModule({ providers: [
    provideRouter([]), provideHttpClient(withInterceptors([authInterceptor])), provideHttpClientTesting(),
    { provide: ActivatedRoute, useValue: { paramMap: params, snapshot: {} } }
  ] });
  const fixture = TestBed.createComponent(ListingDetails);
  const http = TestBed.inject(HttpTestingController);
  const session = TestBed.inject(SessionService);
  const element: HTMLElement = fixture.nativeElement;
  const endpoint = '/api/listings/lost/suggestions';
  const updates = endpoint + '/updates';
  const thumbnail = endpoint + '/found/thumbnail?photoId=photo&photoRevision=2';
  const unavailable = endpoint + '/other-found/thumbnail?photoId=other&photoRevision=1';
  const revoke = vi.fn();
  vi.stubGlobal('URL', class extends URL {
    static override createObjectURL = () => 'blob:test-preview';
    static override revokeObjectURL = revoke;
  });
  const button = (label: string) => Array.from(element.querySelectorAll('button')).find(b => b.textContent.trim() === label);
  const titles = () => Array.from(element.querySelectorAll('.suggestion-card strong'), item => item.textContent);

  function signIn(id: string) {
    session.signIn({ userId: id, userName: id, email: `${id}@example.com`,
      expiresAtUtc: new Date(Date.now() + 60000).toISOString(), refreshTokenExpiresAtUtc: new Date(Date.now() + 120000).toISOString() });
    fixture.detectChanges();
  }
  function loadReport(id: string, authorId: string, type: ListingType = 'Lost') {
    fixture.detectChanges();
    http.expectOne('/api/listings/' + id).flush({ id, authorId, type, title: 'Report', categories: [], traits: [] });
    fixture.detectChanges();
    http.expectOne('/api/auth/authors/' + authorId).flush({ userName: authorId, emailConfirmed: false });
    if (session.user()?.userId === authorId) http.expectOne('/api/listings/' + id + '/match-decisions').flush([]);
    fixture.detectChanges();
  }
  loadReport('lost', 'alice');
  expect(element.querySelector('sl-listing-suggestions')).toBeNull();
  http.expectNone(req => req.url.startsWith(endpoint));
  signIn('bob');
  expect(element.querySelector('sl-listing-suggestions')).toBeNull();
  http.expectNone(req => req.url.startsWith(endpoint));
  signIn('alice');
  http.expectOne('/api/listings/lost/match-decisions').flush([]);
  expect(element.querySelector('sl-listing-suggestions')).toBeTruthy();
  expect(button('Look for suggestions')).toBeUndefined();
  expect(button('Load more')).toBeUndefined();
  const initial = http.expectOne(updates);
  expect(initial.request.headers.get('X-SmartLost-Session')).toBe('browser');
  expect(initial.request.headers.get('X-SmartLost-User')).toBe('alice');
  initial.flush({ version: '0' });
  const first = http.expectOne(endpoint);
  expect(first.request.method).toBe('GET');
  expect(first.request.headers.get('X-SmartLost-User')).toBe('alice');
  expect(first.request.headers.get('Authorization')).toBeNull();
  expect(first.request.params.has('cursor')).toBe(false);
  first.flush({ status: 'Ready', sourceRevision: 7, items: [
    { listingId: 'found', listingRevision: 9, title: 'Found headphones', matchScore: 0.87, thumbnailUrl: thumbnail }
  ], nextCursor: 'opaque+a:b' });
  fixture.detectChanges();
  const imageRequest = http.expectOne(thumbnail);
  expect(imageRequest.request.headers.get('X-SmartLost-Session')).toBe('browser');
  expect(imageRequest.request.headers.get('X-SmartLost-User')).toBe('alice');
  expect(imageRequest.request.responseType).toBe('blob');
  imageRequest.flush(new Blob(['preview'], { type: 'image/png' }));
  fixture.detectChanges();
  expect(element.querySelector('.suggestion-card img')?.getAttribute('src')).toBe('blob:test-preview');
  expect(titles()).toEqual(['Found headphones']);
  expect(element.querySelector('ul[aria-label="Suggested reports"]')!.compareDocumentPosition(button('Load more')!) &
    Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();

  expect(button('Request match')).toBeUndefined();
  const preview = element.querySelector<HTMLDialogElement>('sl-listing-suggestions .match-preview')!;
  // jsdom does not implement native modal methods. Browser checks cover focus and dismissal.
  preview.showModal = () => { preview.open = true; };
  preview.close = () => { preview.open = false; preview.dispatchEvent(new Event('close')); };
  element.querySelector<HTMLButtonElement>('.suggestion-card')!.click();
  fixture.detectChanges();
  expect(preview.open).toBe(true);
  expect(preview.getAttribute('aria-labelledby')).toBe('match-preview-title');
  expect(preview.querySelector('img')?.getAttribute('src')).toBe('blob:test-preview');
  expect(preview.querySelector('a[href="/listings/found"]')?.textContent).toContain('View full report');
  http.expectNone(thumbnail);

  button('Request match')!.click();
  const matchRequest = http.expectOne('/api/listings/lost/match-decisions');
  expect(matchRequest.request.method).toBe('POST');
  expect(matchRequest.request.body).toEqual({ foundListingId: 'found', lostRevision: 7, foundRevision: 9, choice: 'Request' });
  matchRequest.flush({ decisionId: 'decision', state: 'Requested' });
  http.expectOne('/api/listings/lost/match-decisions').flush([
    { decisionId: 'decision', otherListingId: 'found', otherTitle: 'Found headphones', state: 'Requested' }
  ]);
  fixture.detectChanges();
  expect(button('Request match')).toBeUndefined();
  expect(button('Confirm recovery')).toBeUndefined();
  expect(preview.textContent).toContain('Match requested.');
  preview.querySelector<HTMLButtonElement>('[aria-label="Close match preview"]')!.click();
  fixture.detectChanges();
  expect(preview.open).toBe(false);

  button('Load more')!.click();
  fixture.detectChanges();
  expect(button('Load more')?.disabled).toBe(true);
  http.expectOne(req => req.url === endpoint && req.params.get('cursor') === 'opaque+a:b').flush({
    status: 'Ready', items: [
      { listingId: 'found', title: 'Found headphones', matchScore: 0.87, thumbnailUrl: thumbnail },
      { listingId: 'other-found', title: 'Headset', matchScore: null, thumbnailUrl: unavailable }
    ], nextCursor: 'second-cursor'
  });
  fixture.detectChanges();
  http.expectOne(unavailable).flush(null, { status: 404, statusText: 'Not Found' });
  fixture.detectChanges();
  http.expectNone(thumbnail);
  expect(element.querySelectorAll('.suggestion-card')[1]?.textContent).toContain('Preview unavailable');
  expect(titles()).toEqual(['Found headphones', 'Headset']);

  button('Load more')!.click();
  http.expectOne(req => req.url === endpoint && req.params.get('cursor') === 'second-cursor')
    .flush({ status: 'Ready', items: [], nextCursor: 'last-cursor' });
  fixture.detectChanges();
  expect(titles()).toEqual(['Found headphones', 'Headset']);
  button('Load more')!.click();
  http.expectOne(req => req.url === endpoint && req.params.get('cursor') === 'last-cursor')
    .flush({ status: 'EndOfResults', items: [], nextCursor: null });
  fixture.detectChanges();
  expect(titles()).toEqual(['Found headphones', 'Headset']);
  expect(button('Load more')).toBeUndefined();
  expect(revoke).not.toHaveBeenCalled();

  document.dispatchEvent(new Event('visibilitychange'));
  http.expectOne(updates).flush({ version: '1' });
  fixture.detectChanges();
  expect(element.textContent).toContain('Sugestii noi disponibile');
  expect(titles()).toEqual(['Found headphones', 'Headset']);
  http.expectNone(endpoint);

  document.dispatchEvent(new Event('visibilitychange'));
  const pendingUpdate = http.expectOne(updates);
  button('Show new suggestions')!.click();
  http.expectOne(updates).flush({ version: '1' });
  const racingSearch = http.expectOne(endpoint);
  pendingUpdate.flush({ version: '2' });
  racingSearch.flush({ status: 'CaughtUp', items: [], nextCursor: null });
  fixture.detectChanges();
  expect(element.textContent).toContain('Sugestii noi disponibile');
  expect(revoke).toHaveBeenCalledWith('blob:test-preview');

  button('Show new suggestions')!.click();
  http.expectOne(updates).flush({ version: '2' });
  http.expectOne(endpoint).flush({ status: 'CaughtUp', items: [], nextCursor: null });
  fixture.detectChanges();
  expect(element.textContent).not.toContain('Sugestii noi disponibile');

  params.next(convertToParamMap({ id: 'other' }));
  loadReport('other', 'bob');
  expect(element.textContent).not.toContain('Found headphones');
  expect(element.querySelector('sl-listing-suggestions')).toBeNull();

  params.next(convertToParamMap({ id: 'my-found' }));
  loadReport('my-found', 'alice', 'Found');
  expect(element.querySelector('.tag')?.textContent).toBe('Found');
  expect(element.querySelector('sl-listing-suggestions')).toBeNull();
  document.dispatchEvent(new Event('visibilitychange'));
  http.expectNone(req => req.url.startsWith('/api/listings/my-found/suggestions'));

  params.next(convertToParamMap({ id: 'lost' }));
  loadReport('lost', 'alice');
  http.expectOne(updates).flush({ version: '2' });
  const refresh = http.expectOne(endpoint);
  params.next(convertToParamMap({ id: 'other' }));
  loadReport('other', 'bob');
  expect(refresh.cancelled).toBe(true);
  fixture.detectChanges();
  expect(element.querySelector('sl-listing-suggestions')).toBeNull();
  http.verify();
});

it('retries the initial search on an owned Lost report only while it is visible and pending', async () => {
  vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
  const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');
  TestBed.configureTestingModule({ providers: [
    provideRouter([{ path: 'listings/:id', component: ListingDetails }]),
    provideHttpClient(), provideHttpClientTesting()
  ] });
  TestBed.inject(SessionService).signIn({ userId: 'publisher', userName: 'publisher', email: 'publisher@example.com',
    expiresAtUtc: new Date(Date.now() + 60000).toISOString(), refreshTokenExpiresAtUtc: new Date(Date.now() + 120000).toISOString() });
  const http = TestBed.inject(HttpTestingController);
  const harness = await RouterTestingHarness.create();
  const endpoint = '/api/listings/existing-lost/suggestions';
  const updates = endpoint + '/updates';

  function report(id: string, type: ListingType) {
    harness.detectChanges();
    http.expectOne('/api/listings/' + id).flush({ id, authorId: 'publisher', type, title: 'Report', categories: [], traits: [] });
    harness.detectChanges();
    http.expectOne('/api/auth/authors/publisher').flush({ userName: 'publisher', emailConfirmed: false });
    http.expectOne('/api/listings/' + id + '/match-decisions').flush([]);
  }

  await harness.navigateByUrl('/listings/existing-lost');
  report('existing-lost', 'Lost');
  http.expectNone(request => request.url.startsWith(endpoint));
  visibility.mockReturnValue('visible');
  document.dispatchEvent(new Event('visibilitychange'));
  http.expectOne(updates).flush({ version: '0' });
  http.expectOne(endpoint).flush({ status: 'Pending', items: [], nextCursor: null });

  visibility.mockReturnValue('hidden');
  vi.advanceTimersByTime(15_000);
  http.expectNone(request => request.url.startsWith(endpoint));

  visibility.mockReturnValue('visible');
  vi.advanceTimersByTime(15_000);
  http.expectOne(updates).flush({ version: '0' });
  http.expectOne(endpoint).flush({ status: 'CaughtUp', items: [], nextCursor: null });
  harness.detectChanges();
  expect(harness.routeNativeElement?.textContent).toContain('No new suggestions');

  vi.advanceTimersByTime(15_000);
  http.expectOne(updates).flush({ version: '1' });
  http.expectNone(endpoint);
  harness.detectChanges();
  expect(harness.routeNativeElement?.textContent).toContain('Sugestii noi disponibile');

  await harness.navigateByUrl('/listings/found');
  report('found', 'Found');
  http.expectNone(request => request.url.startsWith('/api/listings/found/suggestions'));
  await harness.navigateByUrl('/listings/existing-lost');
  report('existing-lost', 'Lost');
  http.expectOne(updates).flush({ version: '1' });
  http.expectOne(endpoint).flush({ status: 'CaughtUp', items: [], nextCursor: null });
  http.verify();
});

it('preserves displayed suggestions when a stale continuation needs reloading', () => {
  vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible');
  TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
  const fixture = TestBed.createComponent(ListingSuggestions);
  const http = TestBed.inject(HttpTestingController);
  const element: HTMLElement = fixture.nativeElement;
  const button = (label: string) => Array.from(element.querySelectorAll('button')).find(b => b.textContent.trim() === label);
  const endpoint = '/api/listings/lost/suggestions';
  const updates = endpoint + '/updates';
  const thumbnailUrl = endpoint + '/found/thumbnail?photoId=photo&photoRevision=1';

  fixture.componentRef.setInput('listingId', 'lost');
  fixture.detectChanges();
  http.expectOne(updates).flush({ version: '0' });
  http.expectOne(endpoint).flush({ status: 'Ready', items: [
    { listingId: 'found', title: 'Found bag', matchScore: null, thumbnailUrl }
  ], nextCursor: 'stale-cursor' });
  fixture.detectChanges();
  http.expectOne(thumbnailUrl).flush(null, { status: 404, statusText: 'Not Found' });

  button('Load more')!.click();
  http.expectOne(request => request.url === endpoint && request.params.get('cursor') === 'stale-cursor')
    .flush({ detail: 'Start a fresh search.' }, { status: 409, statusText: 'Conflict' });
  fixture.detectChanges();
  expect(element.querySelector('.suggestion-card strong')?.textContent).toBe('Found bag');
  expect(button('Load more')).toBeUndefined();
  http.expectNone(endpoint);

  button('Reload suggestions')!.click();
  http.expectOne(updates).flush({ version: '0' });
  http.expectOne(endpoint).flush({ status: 'CaughtUp', items: [], nextCursor: null });
  fixture.detectChanges();
  expect(element.querySelector('.suggestion-card')).toBeNull();
  expect(button('Reload suggestions')).toBeUndefined();
  http.verify();
});

it('keeps the viewed version in memory when the browser blocks storage', () => {
  vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible');
  vi.spyOn(document.defaultView!, 'localStorage', 'get').mockImplementation(() => { throw new Error('Storage disabled'); });
  let version = '1';
  TestBed.configureTestingModule({ providers: [provideRouter([]), { provide: ListingsApi, useValue: {
    suggestionUpdates: () => of({ version }),
    suggestions: () => of({ status: 'CaughtUp', items: [], nextCursor: null })
  } }] });
  TestBed.inject(SessionService).signIn({ userId: 'alice', userName: 'alice', email: 'alice@example.com',
    expiresAtUtc: new Date(Date.now() + 60000).toISOString(), refreshTokenExpiresAtUtc: new Date(Date.now() + 120000).toISOString() });
  const fixture = TestBed.createComponent(ListingSuggestions);
  const element: HTMLElement = fixture.nativeElement;
  fixture.componentRef.setInput('listingId', 'lost');
  fixture.detectChanges();
  expect(element.textContent).not.toContain('Sugestii noi disponibile');
  version = '2';
  document.dispatchEvent(new Event('visibilitychange'));
  fixture.detectChanges();
  expect(element.textContent).toContain('Sugestii noi disponibile');
  Array.from(element.querySelectorAll('button')).find(b => b.textContent.trim() === 'Show new suggestions')!.click();
  fixture.detectChanges();
  expect(element.textContent).not.toContain('Sugestii noi disponibile');
});

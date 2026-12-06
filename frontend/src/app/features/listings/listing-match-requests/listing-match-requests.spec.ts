import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component, inject, input } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { SessionService } from '../../../core/auth/session.service';
import { MatchChat } from '../match-chat/match-chat';
import { MatchChatDock } from '../match-chat/match-chat-dock';
import { ListingType } from '../data-access/listing.models';
import { ListingMatchRequests } from './listing-match-requests';

const decisionUrl = '/api/listings/owned/match-decisions';
const chatUrl = '/api/match-decisions/decision/messages';

beforeEach(() => {
  vi.useFakeTimers();
  Object.defineProperties(HTMLDialogElement.prototype, {
    showModal: { configurable: true, value(this: HTMLDialogElement) { this.open = true; } },
    close: {
      configurable: true, value(this: HTMLDialogElement, result = '') {
        this.open = false;
        this.returnValue = result;
        this.dispatchEvent(new Event('close'));
      }
    }
  });
});

afterEach(() => {
  Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal');
  Reflect.deleteProperty(HTMLDialogElement.prototype, 'close');
  vi.useRealTimers();
});

@Component({
  imports: [ListingMatchRequests, MatchChat],
  template: `
    <sl-listing-match-requests listingId="owned" [type]="type()" />
    @for (chat of dock.windows(); track chat) {
      <sl-match-chat [decisionId]="chat.decisionId" [itemTitle]="chat.itemTitle" />
    }
    <p>{{ dock.status() }}</p>
  `
})
class MatchRequestsHost {
  readonly dock = inject(MatchChatDock);
  readonly type = input.required<ListingType>();
}

function setup(type: ListingType) {
  TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
  const session = TestBed.inject(SessionService);
  const owner = { userId: 'owner', userName: 'Owner', email: 'owner@example.test',
    expiresAtUtc: '2099-12-01T10:00:00Z', refreshTokenExpiresAtUtc: '2099-12-02T10:00:00Z' };
  session.signIn(owner);
  const fixture = TestBed.createComponent(MatchRequestsHost);
  fixture.componentRef.setInput('type', type);
  fixture.detectChanges();

  const http = TestBed.inject(HttpTestingController);
  const element: HTMLElement = fixture.nativeElement;
  const decision = { decisionId: 'decision', otherListingId: 'other', otherTitle: 'Keys' };
  const button = (label: string) => Array.from(element.querySelectorAll('button')).find(b => b.textContent.trim() === label);
  const show = (state: string) => {
    http.expectOne({ method: 'GET', url: decisionUrl }).flush([{ ...decision, state }]);
    fixture.detectChanges();
  };
  const preview = element.querySelector<HTMLDialogElement>('dialog')!;
  const open = () => {
    element.querySelector<HTMLButtonElement>('.request-row')!.click();
    fixture.detectChanges();
    expect(preview.open).toBe(true);
    expect(preview.querySelector('img')?.getAttribute('src')).toBe('/api/listings/other/photo');
    expect(preview.querySelector('a[href="/listings/other"]')).toBeTruthy();
  };
  return { fixture, http, button, show, element, open, preview, session, owner };
}

it.each([
  ['Approve match', 'approve', 'Accepted'],
  ['Reject match', 'reject', 'Rejected']
])('lets a finder choose %s without confirming recovery', (label, action, state) => {
  const { http, button, element, show, open, preview } = setup('Found');
  show('Requested');
  expect(button(label)).toBeUndefined();
  open();
  expect(button('Confirm recovery')).toBeUndefined();
  button(label)!.click();
  http.expectOne({ method: 'POST', url: '/api/match-decisions/decision/' + action }).flush({ state });
  show(state);
  if (state === 'Accepted') {
    expect(preview.open).toBe(false);
    expect(element.querySelector<HTMLElement>('.chat')?.hidden).toBe(false);
    vi.advanceTimersByTime(0);
    http.expectOne({ method: 'GET', url: chatUrl }).flush({ items: [], hasEarlier: false });
  } else {
    expect(preview.textContent).toContain('Match rejected.');
    expect(button('Open chat')).toBeUndefined();
  }
  expect(button('Approve match')).toBeUndefined();
  expect(button('Confirm recovery')).toBeUndefined();
  http.verify();
});

it('lets the Lost owner confirm recovery only after approval', () => {
  const { http, button, show, element, open } = setup('Lost');
  show('Requested');
  expect(element.querySelector('.request-badge')?.textContent?.trim()).toBe('Pending');
  expect(button('Approve match')).toBeUndefined();
  expect(button('Confirm recovery')).toBeUndefined();
  button('Refresh match requests')!.click();
  show('Accepted');
  expect(element.querySelector('.request-badge')?.textContent?.trim()).toBe('Approved');
  open();
  button('Confirm recovery')!.click();
  http.expectOne({ method: 'POST', url: '/api/match-decisions/decision/confirm-recovery' }).flush({ recoveryId: 'recovery' });
  show('Confirmed');
  expect(element.querySelector('.request-badge')?.textContent?.trim()).toBe('Recovered');
  expect(element.textContent).toContain('Recovery confirmed.');
  http.verify();
});

it('discovers the approval and closes the chat when recovery is confirmed in another browser', () => {
  const { fixture, http, button, show, element } = setup('Lost');
  show('Requested');
  expect(button('Open chat')).toBeUndefined();

  vi.advanceTimersByTime(5000);
  show('Accepted');
  button('Open chat')!.click();
  fixture.detectChanges();
  vi.advanceTimersByTime(0);
  http.expectOne({ method: 'GET', url: chatUrl }).flush({ items: [
    { id: '18', sentByMe: false, text: 'Meet at the library?', sentAtUtc: '2026-12-06T12:00:00Z' }
  ], hasEarlier: false });
  fixture.detectChanges();
  expect(element.querySelector('[role="log"]')?.textContent).toContain('Meet at the library?');

  vi.advanceTimersByTime(3000);
  http.expectOne({ method: 'GET', url: chatUrl + '?after=18' }).flush({}, { status: 409, statusText: 'Conflict' });
  show('Confirmed');
  expect(element.querySelector('.chat')).toBeNull();
  expect(element.textContent).toContain('The handover chat has closed.');
  expect(button('Open chat')).toBeUndefined();
  vi.advanceTimersByTime(6000);
  http.verify();
});

it('retries a message with the same ID and shows the reply and sent message in order', () => {
  const { fixture, http, button, show, element } = setup('Found');
  show('Accepted');
  button('Open chat')!.click();
  fixture.detectChanges();
  vi.advanceTimersByTime(0);
  http.expectOne(chatUrl).flush({ items: [], hasEarlier: false });
  fixture.detectChanges();
  const textarea = element.querySelector('textarea')!;
  textarea.value = 'Meet at 2 pm';
  textarea.dispatchEvent(new Event('input'));
  fixture.detectChanges();
  const send = () => {
    element.querySelector('form')!.dispatchEvent(new SubmitEvent('submit', { cancelable: true }));
    return http.expectOne({ method: 'POST', url: chatUrl });
  };
  const first = send();
  expect(first.request.body.text).toBe('Meet at 2 pm');
  first.flush({}, { status: 503, statusText: 'Unavailable' });
  fixture.detectChanges();
  expect(textarea.value).toBe('Meet at 2 pm');
  expect(element.querySelector('.chat-composer [role="alert"]')).toBeTruthy();

  const retry = send();
  expect(retry.request.body.clientMessageId).toBe(first.request.body.clientMessageId);
  retry.flush(null, { status: 204, statusText: 'No Content' });
  http.expectOne({ method: 'GET', url: chatUrl }).flush({ items: [
    { id: '24', sentByMe: true, text: 'Meet at 2 pm', sentAtUtc: '2026-12-06T12:00:00Z' },
    { id: '25', sentByMe: false, text: 'See you there!', sentAtUtc: '2026-12-06T12:01:00Z' }
  ], hasEarlier: false });
  fixture.detectChanges();
  expect(textarea.value).toBe('');
  expect(Array.from(element.querySelectorAll('.chat-message p'), node => node.textContent)).toEqual([
    'Meet at 2 pm', 'See you there!'
  ]);
  expect(element.querySelector('.chat-message.mine p')?.textContent).toBe('Meet at 2 pm');
  http.verify();
});

it('preserves the draft when minimized, counts new replies and clears the panel on a new login', () => {
  const { fixture, http, button, show, element, session, owner } = setup('Found');
  show('Accepted');
  button('Open chat')!.click();
  fixture.detectChanges();
  vi.advanceTimersByTime(0);
  http.expectOne(chatUrl).flush({ items: [], hasEarlier: false });
  fixture.detectChanges();

  const textarea = element.querySelector('textarea')!;
  textarea.value = 'Meet at the library';
  textarea.dispatchEvent(new Event('input'));
  element.querySelector<HTMLButtonElement>('[aria-label="Minimize handover chat"]')!.click();
  fixture.detectChanges();
  expect(element.querySelector<HTMLElement>('.chat')?.hidden).toBe(true);

  vi.advanceTimersByTime(3000);
  http.expectOne(chatUrl).flush({ items: [
    { id: '18', sentByMe: false, text: 'Does 2 pm work?', sentAtUtc: '2026-12-06T12:00:00Z' }
  ], hasEarlier: false });
  fixture.detectChanges();
  expect(element.querySelector('.chat-chip')?.textContent).toContain('1 new');

  session.rotate({ ...owner, expiresAtUtc: '2099-12-01T10:05:00Z' });
  fixture.detectChanges();
  element.querySelector<HTMLButtonElement>('.chat-restore')!.click();
  fixture.detectChanges();
  expect(element.querySelector<HTMLElement>('.chat')?.hidden).toBe(false);
  expect(textarea.value).toBe('Meet at the library');
  expect(element.querySelector('.chat-chip')).toBeNull();

  session.signOut();
  session.signIn(owner);
  fixture.detectChanges();
  expect(element.querySelector('.chat')).toBeNull();
  http.verify();
});

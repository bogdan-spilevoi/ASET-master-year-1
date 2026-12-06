import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { expect, it } from 'vitest';
import { ListingType } from '../data-access/listing.models';
import { ListingMatchRequests } from './listing-match-requests';

function setup(type: ListingType) {
  TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
  const fixture = TestBed.createComponent(ListingMatchRequests);
  fixture.componentRef.setInput('listingId', 'owned');
  fixture.componentRef.setInput('type', type);
  fixture.detectChanges();

  const http = TestBed.inject(HttpTestingController);
  const element: HTMLElement = fixture.nativeElement;
  const decision = { decisionId: 'decision', otherListingId: 'other', otherTitle: 'Keys' };
  const button = (label: string) => Array.from(element.querySelectorAll('button')).find(b => b.textContent.trim() === label);
  const show = (state: string) => {
    http.expectOne({ method: 'GET', url: '/api/listings/owned/match-decisions' }).flush([{ ...decision, state }]);
    fixture.detectChanges();
  };
  const preview = element.querySelector<HTMLDialogElement>('dialog')!;
  preview.showModal = () => { preview.open = true; };
  const open = () => {
    element.querySelector<HTMLButtonElement>('.request-row')!.click();
    fixture.detectChanges();
    expect(preview.open).toBe(true);
    expect(preview.querySelector('img')?.getAttribute('src')).toBe('/api/listings/other/photo');
    expect(preview.querySelector('a[href="/listings/other"]')).toBeTruthy();
  };
  return { http, button, show, element, open, preview };
}

it.each([
  ['Approve match', 'approve', 'Accepted'],
  ['Reject match', 'reject', 'Rejected']
])('lets a finder choose %s without confirming recovery', (label, action, state) => {
  const { http, button, show, open, preview } = setup('Found');
  show('Requested');
  expect(button(label)).toBeUndefined();
  open();
  expect(button('Confirm recovery')).toBeUndefined();
  button(label)!.click();
  http.expectOne({ method: 'POST', url: '/api/match-decisions/decision/' + action }).flush({ state });
  show(state);
  expect(preview.textContent).toContain(state === 'Accepted' ? 'Match approved.' : 'Match rejected.');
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

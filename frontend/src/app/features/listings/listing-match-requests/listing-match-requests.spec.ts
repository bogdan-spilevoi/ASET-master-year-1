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
  return { http, button, show, element };
}

it.each([
  ['Approve match', 'approve', 'Accepted'],
  ['Reject match', 'reject', 'Rejected']
])('lets a finder choose %s without confirming recovery', (label, action, state) => {
  const { http, button, show } = setup('Found');
  show('Requested');
  expect(button('Confirm recovery')).toBeUndefined();
  button(label)!.click();
  http.expectOne({ method: 'POST', url: '/api/match-decisions/decision/' + action }).flush({ state });
  show(state);
  expect(button('Approve match')).toBeUndefined();
  expect(button('Confirm recovery')).toBeUndefined();
  http.verify();
});

it('lets the Lost owner confirm recovery only after approval', () => {
  const { http, button, show, element } = setup('Lost');
  show('Requested');
  expect(button('Approve match')).toBeUndefined();
  expect(button('Confirm recovery')).toBeUndefined();
  button('Refresh match requests')!.click();
  show('Accepted');
  button('Confirm recovery')!.click();
  http.expectOne({ method: 'POST', url: '/api/match-decisions/decision/confirm-recovery' }).flush({ recoveryId: 'recovery' });
  show('Confirmed');
  expect(element.textContent).toContain('Recovery confirmed.');
  http.verify();
});

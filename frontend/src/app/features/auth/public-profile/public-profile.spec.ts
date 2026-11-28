import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import { expect, it } from 'vitest';
import { PublicProfile } from './public-profile';

it('pages public reports by author and resets when the author changes', () => {
  const params = new BehaviorSubject(convertToParamMap({ id: 'alice' }));
  TestBed.configureTestingModule({ providers: [
    provideRouter([]), provideHttpClient(), provideHttpClientTesting(),
    { provide: ActivatedRoute, useValue: { paramMap: params, snapshot: {} } }
  ] });
  const fixture = TestBed.createComponent(PublicProfile);
  const http = TestBed.inject(HttpTestingController);
  const element: HTMLElement = fixture.nativeElement;
  function page(authorId: string, index: number) {
    return http.expectOne(req => req.url === '/api/listings' &&
      req.params.get('authorId') === authorId && req.params.get('pageIndex') === String(index));
  }
  fixture.detectChanges();
  http.expectOne('/api/auth/authors/alice').flush({ userName: 'Alice', emailConfirmed: true });
  fixture.detectChanges();
  page('alice', 0).flush({ items: [], totalCount: 13, currentPage: 0, pageSize: 12 });
  fixture.detectChanges();
  expect(element.textContent).toContain('Email verified');
  element.querySelectorAll('button')[1].click();
  page('alice', 1).flush({ items: [], totalCount: 13, currentPage: 1, pageSize: 12 });
  fixture.detectChanges();
  expect(element.textContent).toContain('Page 2');

  params.next(convertToParamMap({ id: 'bob' }));
  fixture.detectChanges();
  http.expectOne('/api/auth/authors/bob').flush({ userName: 'Bob', emailConfirmed: false });
  fixture.detectChanges();
  page('bob', 0).flush({ items: [], totalCount: 0, currentPage: 0, pageSize: 12 });
  fixture.detectChanges();
  expect(element.textContent).toContain('Bob');
  expect(element.textContent).toContain('No open reports');
  expect(element.textContent).not.toContain('Email verified');
  expect(element.textContent).not.toContain('Verify email');
  http.verify({ ignoreCancelled: true });
});

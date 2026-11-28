import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { ListingAuthor } from './listing-author';

describe('public report author', () => {
  it('shows the current author and marks only a confirmed email', () => {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
    const fixture = TestBed.createComponent(ListingAuthor);
    const http = TestBed.inject(HttpTestingController);
    const element: HTMLElement = fixture.nativeElement;

    function load(id: string) {
      fixture.componentRef.setInput('authorId', id);
      TestBed.tick();
      return http.expectOne('/api/auth/authors/' + id);
    }

    load('first').flush({ userName: 'Alice', emailConfirmed: false });
    fixture.detectChanges();
    expect(element.textContent).toContain('Alice');
    expect(element.querySelector('a')?.getAttribute('href')).toBe('/profile/first');
    expect(element.textContent).not.toContain('Email verified');

    load('second').flush({ userName: 'Bob', emailConfirmed: true });
    fixture.detectChanges();
    expect(element.textContent).toContain('Bob');
    expect(element.textContent).toContain('Email verified');

    load('missing').flush({}, { status: 404, statusText: 'Not Found' });
    fixture.detectChanges();
    expect(element.textContent).toContain('Author unavailable');
    expect(element.textContent).not.toContain('Bob');
    http.verify();
  });
});

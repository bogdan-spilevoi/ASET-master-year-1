import { HttpClient } from '@angular/common/http';
import { DOCUMENT, Injectable, inject } from '@angular/core';
import { Observable, defer, firstValueFrom } from 'rxjs';
import { browserSessionHeaders, Session } from '../../../core/auth/session.service';

@Injectable({ providedIn: 'root' })
export class AuthApi {
  private readonly http = inject(HttpClient);
  private readonly document = inject(DOCUMENT);

  author(id: string) {
    return this.http.get<{ userName: string; emailConfirmed: boolean }>('/api/auth/authors/' + encodeURIComponent(id));
  }

  requestVerificationEmail() {
    return this.http.post<void>('/api/auth/me/verification-email', null);
  }

  profile() {
    return this.http.get<{ userName: string; email: string; emailConfirmed: boolean }>('/api/auth/me');
  }

  refresh() {
    return this.postSession<Session>('refresh', null);
  }

  logout() {
    return this.postSession<void>('logout', null);
  }

  login(email: string, password: string) {
    return this.postSession<Session>('login', { email, password });
  }

  register(userName: string, email: string, password: string) {
    return this.postSession<Session>('register', { userName, email, password });
  }

  private postSession<T>(operation: 'login' | 'register' | 'refresh' | 'logout', body: object | null): Observable<T> {
    const request = this.http.post<T>('/api/auth/' + operation, body, { headers: browserSessionHeaders });
    return defer(() => {
      const locks = this.document.defaultView?.navigator.locks;
      // Cookie writes share an origin lock because refresh rotates a single-use token.
      return locks ? locks.request('smartlost-session', () => firstValueFrom(request)) : request;
    });
  }
}

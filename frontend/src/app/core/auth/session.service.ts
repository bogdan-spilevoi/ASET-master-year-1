import { Injectable, signal } from '@angular/core';

export interface Session {
  userId: string;
  userName: string;
  email: string;
  expiresAtUtc: string;
  refreshTokenExpiresAtUtc: string;
}

export const browserSessionHeaders = { 'X-SmartLost-Session': 'browser' };

@Injectable({ providedIn: 'root' })
export class SessionService {
  private readonly current = signal<Session | null>(null);
  readonly user = this.current.asReadonly();

  // Identifies the local login across token rotations, including a second login as the same user.
  private generation = 0;
  get loginId() { return this.generation; }

  signIn(session: Session) {
    this.generation++;
    this.rotate(session);
  }

  rotate({ userId, userName, email, expiresAtUtc, refreshTokenExpiresAtUtc }: Session) {
    this.current.set({ userId, userName, email, expiresAtUtc, refreshTokenExpiresAtUtc });
  }

  isAccessCurrent(): boolean {
    const session = this.current();
    return session !== null && Date.parse(session.expiresAtUtc) > Date.now();
  }

  signOut() {
    this.generation++;
    this.current.set(null);
  }
}

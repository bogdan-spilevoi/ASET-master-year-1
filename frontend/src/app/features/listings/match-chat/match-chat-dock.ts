import { computed, inject, Injectable, linkedSignal } from '@angular/core';
import { Subject } from 'rxjs';
import { SessionService } from '../../../core/auth/session.service';

interface OpenMatchChat {
  decisionId: string;
  itemTitle: string;
}

@Injectable({ providedIn: 'root' })
export class MatchChatDock {
  private readonly session = inject(SessionService);
  private readonly login = computed(() => {
    const owner = this.session.user();
    return owner ? this.session.loginId + ':' + owner.userId : null;
  });
  private readonly window = linkedSignal({ source: this.login, computation: (): OpenMatchChat | null => null });
  private readonly collapsed = linkedSignal({ source: this.window, computation: () => false });
  private readonly notice = linkedSignal({ source: this.login, computation: () => '' });
  private readonly closed = new Subject<string>();

  readonly windows = computed(() => {
    const window = this.window();
    return window ? [window] : [];
  });
  readonly minimized = this.collapsed.asReadonly();
  readonly status = this.notice.asReadonly();
  readonly ended = this.closed.asObservable();

  open(decisionId: string, itemTitle: string) {
    if (this.login() === null) return;
    if (this.window()?.decisionId !== decisionId) {
      this.window.set({ decisionId, itemTitle });
    }
    this.restore();
    this.clearStatus();
  }

  isOpen(decisionId: string) {
    return this.window()?.decisionId === decisionId;
  }

  minimize() { this.collapsed.set(true); }
  restore() { this.collapsed.set(false); }
  clearStatus() { this.notice.set(''); }

  close(decisionId: string) {
    if (this.isOpen(decisionId)) this.window.set(null);
  }

  end(decisionId: string) {
    if (!this.isOpen(decisionId)) return;
    this.close(decisionId);
    this.notice.set('The handover chat has closed.');
    this.closed.next(decisionId);
  }
}

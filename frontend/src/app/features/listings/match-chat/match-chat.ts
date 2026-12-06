import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { afterNextRender, Component, DestroyRef, DOCUMENT, effect, ElementRef, inject, Injector, input, OnInit, signal, untracked, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { catchError, EMPTY, exhaustMap, filter, finalize, merge, Subject, tap, timer } from 'rxjs';
import { apiError } from '../../../shared/api-error';
import { ListingsApi } from '../data-access/listings-api';
import { MatchChatMessage } from '../data-access/match-chat.models';
import { MatchChatDock } from './match-chat-dock';

@Component({
  selector: 'sl-match-chat',
  imports: [DatePipe],
  templateUrl: './match-chat.html',
  styleUrl: './match-chat.scss'
})
export class MatchChat implements OnInit {
  readonly decisionId = input.required<string>();
  readonly itemTitle = input.required<string>();
  private readonly dock = inject(MatchChatDock);
  readonly minimized = this.dock.minimized;
  readonly unread = signal(0);
  readonly messages = signal<MatchChatMessage[]>([]);
  readonly loaded = signal(false);
  readonly hasEarlier = signal(false);
  readonly loadingEarlier = signal(false);
  readonly sending = signal(false);
  readonly draft = signal('');
  readonly readError = signal('');
  readonly sendError = signal('');
  readonly maxLength = 1000;

  private readonly restoreButton = viewChild<ElementRef<HTMLButtonElement>>('restoreButton');
  private readonly composer = viewChild.required<ElementRef<HTMLTextAreaElement>>('message');
  private readonly thread = viewChild.required<ElementRef<HTMLElement>>('thread');
  private readonly api = inject(ListingsApi);
  private readonly destroy = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly document = inject(DOCUMENT);
  private readonly refresh = new Subject<void>();
  private retry: { text: string; id: string } | undefined;
  private opener: HTMLElement | null = null;

  constructor() {
    effect(() => {
      if (this.minimized()) return;
      untracked(() => {
        if (this.unread() === 0) return;
        this.unread.set(0);
        this.scrollToLatest();
      });
    });
  }

  ngOnInit() {
    const opener = this.document.activeElement;
    if (opener instanceof HTMLElement && opener !== this.document.body) this.opener = opener;
    merge(timer(0, 3000), this.refresh).pipe(
      filter(() => this.document.visibilityState !== 'hidden'),
      exhaustMap(() => {
        const after = this.messages().at(-1)?.id;
        return this.api.matchMessages(this.decisionId(), after ? { after } : {}).pipe(
          tap(page => {
            const firstLoad = !this.loaded();
            this.loaded.set(true);
            this.readError.set('');
            if (!after) this.hasEarlier.set(page.hasEarlier);
            if (!page.items.length) return;

            const thread = this.thread().nativeElement;
            const nearBottom = thread.scrollHeight - thread.scrollTop - thread.clientHeight < 48;
            this.messages.update(messages => [...messages, ...page.items]);
            if (this.minimized()) {
              if (!firstLoad) this.unread.update(count => count + page.items.filter(message => !message.sentByMe).length);
            } else if (nearBottom || page.items.some(message => message.sentByMe)) {
              this.scrollToLatest();
            }
          }),
          catchError(error => {
            this.handleError(error, this.readError);
            return EMPTY;
          })
        );
      }),
      takeUntilDestroyed(this.destroy)
    ).subscribe();
  }

  minimize() {
    this.dock.minimize();
    afterNextRender(() => this.restoreButton()?.nativeElement.focus(), { injector: this.injector });
  }

  restore() {
    this.dock.restore();
    afterNextRender(() => this.composer().nativeElement.focus(), { injector: this.injector });
  }

  close() {
    this.dock.close(this.decisionId());
    const target = this.opener?.isConnected ? this.opener : this.document.getElementById('main-content');
    target?.focus({ preventScroll: true });
  }

  loadEarlier() {
    const before = this.messages()[0]?.id;
    if (!before || this.loadingEarlier()) return;
    this.loadingEarlier.set(true);
    this.api.matchMessages(this.decisionId(), { before }).pipe(
      takeUntilDestroyed(this.destroy),
      finalize(() => this.loadingEarlier.set(false))
    ).subscribe({
      next: page => {
        const thread = this.thread().nativeElement;
        const previousHeight = thread.scrollHeight;
        const previousTop = thread.scrollTop;
        this.readError.set('');
        this.hasEarlier.set(page.hasEarlier);
        this.messages.update(messages => [...page.items, ...messages]);
        afterNextRender(() => {
          thread.scrollTop = previousTop + thread.scrollHeight - previousHeight;
        }, { injector: this.injector });
      },
      error: error => this.handleError(error, this.readError)
    });
  }

  sendFromKeyboard(event: KeyboardEvent) {
    if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) this.send(event);
  }

  send(event: Event) {
    event.preventDefault();
    const text = this.draft().trim();
    if (!text || text.length > this.maxLength || this.sending()) return;

    const id = this.retry?.text === text ? this.retry.id : crypto.randomUUID();
    this.retry = { text, id };
    this.sendError.set('');
    this.sending.set(true);
    this.api.sendMatchMessage(this.decisionId(), id, text).pipe(
      takeUntilDestroyed(this.destroy),
      finalize(() => this.sending.set(false))
    ).subscribe({
      next: () => {
        if (this.draft().trim() === text) this.draft.set('');
        this.retry = undefined;
        this.refresh.next();
      },
      error: error => this.handleError(error, this.sendError)
    });
  }

  private scrollToLatest() {
    const thread = this.thread().nativeElement;
    afterNextRender(() => { thread.scrollTop = thread.scrollHeight; }, { injector: this.injector });
  }

  private handleError(error: unknown, target: typeof this.readError) {
    if (error instanceof HttpErrorResponse && (error.status === 404 || error.status === 409)) {
      this.dock.end(this.decisionId());
    } else {
      target.set(apiError(error));
    }
  }
}

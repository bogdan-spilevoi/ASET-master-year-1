import { Component, inject } from '@angular/core';
import { RouterLink, RouterOutlet } from '@angular/router';
import { SessionService } from './core/auth/session.service';
import { MatchChat } from './features/listings/match-chat/match-chat';
import { MatchChatDock } from './features/listings/match-chat/match-chat-dock';

@Component({
  selector: 'sl-app', imports: [RouterLink, RouterOutlet, MatchChat],
  template: `
    <a class="skip-link" href="#main-content">Skip to content</a>
    <header class="site-header">
      <nav aria-label="Main navigation">
        <a class="brand" routerLink="/"><img src="mark.svg" width="36" height="36" alt="">SmartLost</a>
        <div class="nav-actions">
          <a class="nav-board" routerLink="/">Item board</a>
          @if (session.user()) {
            <a class="nav-account" routerLink="/profile">Profile</a>
          } @else {
            <a class="nav-account" routerLink="/login">Sign in</a>
          }
          <a class="button primary" routerLink="/listings/new"><span aria-hidden="true">+</span> Report an item</a>
        </div>
      </nav>
    </header>
    <main id="main-content" tabindex="-1"><router-outlet /></main>
    @for (chat of chatDock.windows(); track chat) {
      <sl-match-chat [decisionId]="chat.decisionId" [itemTitle]="chat.itemTitle" />
    }
    @if (chatDock.status(); as status) {
      <div class="chat-notice">
        <span role="status">{{ status }}</span>
        <button type="button" aria-label="Dismiss chat notification" (click)="chatDock.clearStatus()">×</button>
      </div>
    }
  `,
  styles: `
    .chat-notice {
      position: fixed;
      right: max(12px, env(safe-area-inset-right));
      bottom: max(12px, env(safe-area-inset-bottom));
      z-index: 20;
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 8px 10px 8px 16px;
      background: var(--surface);
      border: 1px solid var(--line);
      border-radius: var(--radius-control);
      box-shadow: var(--shadow-card);
      max-width: calc(100vw - 24px);
    }
    .chat-notice button { min-height: 36px; }
  `
})
export class App {
  readonly session = inject(SessionService);
  readonly chatDock = inject(MatchChatDock);
}

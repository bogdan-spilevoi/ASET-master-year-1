import { Component, inject } from '@angular/core';
import { RouterLink, RouterOutlet } from '@angular/router';
import { SessionService } from './core/auth/session.service';

@Component({
  selector: 'sl-app', imports: [RouterLink, RouterOutlet],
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
  `
})
export class App {
  readonly session = inject(SessionService);
}

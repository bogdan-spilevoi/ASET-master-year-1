import { Component } from '@angular/core';

@Component({
  selector: 'sl-verified-email-badge',
  template: `
    <svg aria-hidden="true" width="17" height="17" viewBox="0 0 24 24" fill="none"
      stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round">
      <path d="m12 2 3 2.1 3.6.3 1 3.5 2.2 2.9-1.4 3.3-.1 3.6-3.3 1.6-2.5 2.6-3.5-1-3.5.3-2-3-3-2 .5-3.6L2 9.2l2.8-2.3 1.7-3.2 3.6.1Z"/>
      <path d="m8 12 2.7 2.7 5.3-5.5"/>
    </svg><span>Email verified</span>
  `,
  styles: [`:host { display: inline-flex; align-items: center; gap: .3rem; vertical-align: middle;
    margin-inline-start: .45rem; padding: .1rem .45rem; border-radius: .4rem;
    color: #125842; background: #e3f4ea; font-size: .78rem; font-weight: 600;
    letter-spacing: normal; line-height: 1.4; white-space: nowrap; }`]
})
export class VerifiedEmailBadge {}

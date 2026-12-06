import { Component, ElementRef, input, output, viewChild } from '@angular/core';

@Component({
  selector: 'sl-match-preview',
  template: `
    <dialog #dialog class="match-preview" closedby="any" [attr.aria-labelledby]="titleId()" (close)="dismissed.emit()">
      <button type="button" class="preview-close" aria-label="Close match preview" (click)="dialog.close()">×</button>
      <div class="preview-layout">
        <div class="preview-media"><ng-content select="[preview-photo]" /></div>
        <div class="preview-content">
          <h3 [id]="titleId()">{{ title() }}</h3>
          <ng-content />
          <div class="preview-actions"><ng-content select="[preview-actions]" /></div>
        </div>
      </div>
    </dialog>
  `,
  styleUrl: './match-preview.scss'
})
export class MatchPreview {
  readonly title = input('');
  readonly titleId = input.required<string>();
  readonly dismissed = output();
  private readonly dialog = viewChild.required<ElementRef<HTMLDialogElement>>('dialog');

  close() {
    const dialog = this.dialog().nativeElement;
    if (dialog.open) dialog.close();
  }

  open() {
    const dialog = this.dialog().nativeElement;
    if (!dialog.open) dialog.showModal();
  }
}

import { HttpErrorResponse } from '@angular/common/http';

export function apiError(error: unknown): string {
  if (!(error instanceof HttpErrorResponse)) return 'The request could not be completed.';
  if (error.status === 0) return 'Could not connect. Check your connection and try again.';
  if (typeof error.error === 'string' && error.error.length < 250) return error.error;
  const detail: unknown = error.error?.detail;
  const title: unknown = error.error?.title;
  if (typeof detail === 'string' && detail) return detail;
  if (typeof title === 'string' && title) return title;
  return 'The request failed (HTTP ' + error.status + ').';
}

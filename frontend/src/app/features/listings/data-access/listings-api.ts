import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { AnalysisKind, DraftAnalysis } from './draft-analysis.models';
import { MatchChatPage } from './match-chat.models';
import { ListingMatchDecision, MatchRequest } from './match-decision.models';
import { SuggestionPage } from './suggestion.models';
import { Category, DraftDetails, ListingDetails, ListingPage, ListingType, OwnedListing } from './listing.models';

@Injectable({ providedIn: 'root' })
export class ListingsApi {
  private readonly http = inject(HttpClient);

  feed(type: ListingType | '', pageIndex: number, categoryId: string, area: { latitude: number; longitude: number; radiusMeters: number } | null = null) {
    return this.http.get<ListingPage>('/api/listings', {
      params: { ...area, pageIndex, pageSize: 12, ...(type && { type }), ...(categoryId && { categoryId }) }
    });
  }

  byAuthor(authorId: string, pageIndex: number) {
    return this.http.get<ListingPage>('/api/listings', { params: { authorId, pageIndex, pageSize: 12 } });
  }

  mine(filters: { state?: OwnedListing['state']; type?: ListingType; closureReason?: 'Recovered' | 'Withdrawn' }, pageIndex: number) {
    return this.http.get<ListingPage<OwnedListing>>('/api/listings/mine', {
      params: { ...filters, pageIndex, pageSize: 12 }
    });
  }

  categories() {
    return this.http.get<Category[]>('/api/categories');
  }

  details(id: string) {
    return this.http.get<ListingDetails>('/api/listings/' + encodeURIComponent(id));
  }

  suggestions(id: string, cursor: string | null) {
    return this.http.get<SuggestionPage>('/api/listings/' + encodeURIComponent(id) + '/suggestions', {
      params: cursor === null ? {} : { cursor }
    });
  }

  matchDecisions(listingId: string) {
    return this.http.get<ListingMatchDecision[]>('/api/listings/' + encodeURIComponent(listingId) + '/match-decisions', { timeout: 8000 });
  }

  requestMatch(listingId: string, match: MatchRequest) {
    return this.http.post<{ decisionId: string }>('/api/listings/' + encodeURIComponent(listingId) + '/match-decisions',
      { ...match, choice: 'Request' });
  }

  actOnMatch(decisionId: string, action: 'approve' | 'reject' | 'cancel-acceptance' | 'confirm-recovery') {
    return this.http.post<unknown>('/api/match-decisions/' + encodeURIComponent(decisionId) + '/' + action, null);
  }

  matchMessages(decisionId: string, params: { before?: string; after?: string } = {}) {
    return this.http.get<MatchChatPage>(this.matchMessagesUrl(decisionId), { params, timeout: 8000 });
  }

  sendMatchMessage(decisionId: string, clientMessageId: string, text: string) {
    return this.http.post<void>(this.matchMessagesUrl(decisionId), { clientMessageId, text }, { timeout: 8000 });
  }

  private matchMessagesUrl(decisionId: string) {
    return '/api/match-decisions/' + encodeURIComponent(decisionId) + '/messages';
  }

  suggestionUpdates(id: string) {
    return this.http.get<{ version: string }>('/api/listings/' + encodeURIComponent(id) + '/suggestions/updates', {
      timeout: 5000
    });
  }

  suggestionThumbnail(url: string) {
    return this.http.get(url, { responseType: 'blob' });
  }

  draft(id: string) {
    return this.http.get<DraftDetails>('/api/listings/drafts/' + encodeURIComponent(id));
  }

  draftPhoto(id: string) {
    return this.http.get('/api/listings/drafts/' + encodeURIComponent(id) + '/photo', { responseType: 'blob' });
  }

  editOpen(id: string, fields: Pick<ListingDetails, 'title' | 'description' | 'location' | 'latitude' | 'longitude' | 'colour' | 'traits' | 'occurredOn'> & { categoryIds: string[]; expectedRevision: number }) {
    return this.http.put<void>('/api/listings/' + encodeURIComponent(id), fields);
  }

  withdraw(id: string, expectedRevision: number) {
    return this.http.post<void>('/api/listings/' + encodeURIComponent(id) + '/withdraw', { expectedRevision });
  }

  deleteDraft(id: string) {
    return this.http.delete<void>('/api/listings/drafts/' + encodeURIComponent(id));
  }

  requestAnalysis(id: string, kind: AnalysisKind) {
    return this.http.post<unknown>('/api/listings/drafts/' + encodeURIComponent(id) + '/' + kind, null, { timeout: 15_000 });
  }

  analysis(id: string) {
    return this.http.get<DraftAnalysis>('/api/listings/drafts/' + encodeURIComponent(id) + '/analysis', { timeout: 15_000 });
  }

  updateDraft(id: string, expectedRevision: number, fields: { title: string; description: string; location: string; latitude?: number; longitude?: number; occurredOn: string | null; categoryName?: string; broadClass?: string; traits: string[] }) {
    return this.http.patch<{ revision: number }>('/api/listings/drafts/' + encodeURIComponent(id), { expectedRevision, ...fields });
  }

  publish(id: string, expectedRevision: number) {
    return this.http.post<void>('/api/listings/drafts/' + encodeURIComponent(id) + '/publish', { expectedRevision });
  }

  createDraft(type: ListingType, photo: File) {
    const form = new FormData();
    form.set('type', type);
    form.set('photo', photo);
    return this.http.post<{ listingId: string; revision: number }>('/api/listings/drafts', form);
  }
}

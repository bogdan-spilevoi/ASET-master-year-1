export interface ListingMatchDecision {
  decisionId: string;
  otherListingId: string;
  otherTitle: string;
  state: 'Requested' | 'Accepted' | 'Rejected' | 'Confirmed' | 'Invalidated';
}

export interface MatchRequest {
  foundListingId: string;
  lostRevision: number;
  foundRevision: number;
}

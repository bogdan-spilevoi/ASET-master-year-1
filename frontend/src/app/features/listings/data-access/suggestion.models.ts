export interface SuggestedListing {
  listingId: string;
  title: string;
  listingRevision?: number;
  thumbnailUrl: string;
  matchScore: number | null;
}

export interface SuggestionPage {
  status: 'Ready' | 'Pending' | 'Unavailable' | 'CaughtUp' | 'EndOfResults' | 'Failed';
  sourceRevision?: number;
  items: SuggestedListing[];
  nextCursor: string | null;
}

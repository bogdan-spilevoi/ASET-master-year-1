export interface SuggestedListing {
  listingId: string;
  title: string;
  thumbnailUrl: string;
  matchScore: number | null;
}

export interface SuggestionPage {
  status: 'Ready' | 'Pending' | 'Unavailable' | 'CaughtUp' | 'EndOfResults' | 'Failed';
  items: SuggestedListing[];
  nextCursor: string | null;
}

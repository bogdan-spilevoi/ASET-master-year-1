export interface MatchChatMessage {
  id: string;
  sentByMe: boolean;
  text: string;
  sentAtUtc: string;
}

export interface MatchChatPage {
  items: MatchChatMessage[];
  hasEarlier: boolean;
}

namespace SmartLost.MatchingService.IntegrationTests;

internal sealed record DatabaseCommandSample(bool Matching, double Milliseconds, string Kind, string Sql);

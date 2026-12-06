using Microsoft.EntityFrameworkCore;
using SmartLost.BuildingBlocks.Core.Exceptions;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Domain.Enums;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Infrastructure.Persistence;

public sealed class MatchChatStore(ListingsDbContext db) : IMatchChatStore
{
    public async Task RequireOpenAsync(Guid decisionId, Guid memberId, bool forWrite, CancellationToken token)
    {
        if (forWrite && db.Database.IsNpgsql())
        {
            // Recovery and invalidation update this same decision row. Keep the lock through message commit.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT decision."Id" FROM "MatchDecisions" decision
                JOIN "Listings" lost ON lost."Id" = decision."LostListingId"
                JOIN "Listings" found ON found."Id" = decision."FoundListingId"
                WHERE decision."Id" = {decisionId} AND (lost."AuthorId" = {memberId} OR found."AuthorId" = {memberId})
                FOR UPDATE OF decision
                """, token);
        }

        bool? open = await MemberDecisions(decisionId, memberId)
            .Select(d => (bool?)(d.State == MatchDecisionState.Accepted && d.DecidedBy == d.FoundListing.AuthorId))
            .SingleOrDefaultAsync(token);
        if (!open.HasValue)
        {
            throw new DomainException(ListingErrors.DecisionNotFound);
        }
        if (!open.Value)
        {
            throw new DomainException(ListingErrors.MatchChatClosed);
        }
    }

    public Task<List<MatchChatMessage>> ReadAsync(Guid decisionId, Guid memberId, long? before, long? after, int limit, CancellationToken token)
    {
        // Recheck the decision within the message query if it closed between the access check and this read.
        IQueryable<MatchChatMessage> messages = db.MatchChatMessages.AsNoTracking().Where(message => message.DecisionId == decisionId &&
            MemberDecisions(decisionId, memberId).Any(d => d.State == MatchDecisionState.Accepted && d.DecidedBy == d.FoundListing.AuthorId));
        if (after is long newerThan)
        {
            return messages.Where(message => message.Id > newerThan).OrderBy(message => message.Id).Take(limit).ToListAsync(token);
        }
        if (before is long olderThan)
        {
            messages = messages.Where(message => message.Id < olderThan);
        }

        return messages.OrderByDescending(message => message.Id).Take(limit).ToListAsync(token);
    }

    public Task<bool> HasMessageAsync(Guid decisionId, Guid senderId, Guid clientMessageId, CancellationToken token)
    {
        return db.MatchChatMessages.AnyAsync(message => message.DecisionId == decisionId && message.SenderId == senderId &&
            message.ClientMessageId == clientMessageId, token);
    }

    public void Add(MatchChatMessage message)
    {
        db.MatchChatMessages.Add(message);
    }

    private IQueryable<MatchDecision> MemberDecisions(Guid id, Guid memberId)
    {
        return db.MatchDecisions.AsNoTracking().Where(decision => decision.Id == id &&
            (decision.LostListing.AuthorId == memberId || decision.FoundListing.AuthorId == memberId));
    }
}

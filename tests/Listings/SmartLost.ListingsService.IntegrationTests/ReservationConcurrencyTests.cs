using Microsoft.EntityFrameworkCore;
using SmartLost.BuildingBlocks.Application.Transactions;
using SmartLost.BuildingBlocks.Core.Exceptions;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Domain.Enums;
using SmartLost.ListingsService.Domain.Errors;
using SmartLost.ListingsService.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using Xunit;

namespace SmartLost.ListingsService.IntegrationTests;

public sealed class ReservationConcurrencyTests
{
    [Fact]
    public async Task ConcurrentApprovalsCannotReserveTheSameFoundListing()
    {
        await using PostgreSqlContainer database = new PostgreSqlBuilder("postgres:16-alpine").Build();
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(2));
        CancellationToken token = timeout.Token;
        await database.StartAsync(token);
        DbContextOptions<ListingsDbContext> options = new DbContextOptionsBuilder<ListingsDbContext>()
            .UseNpgsql(database.GetConnectionString()).Options;
        await using ListingsDbContext seed = new(options);
        await seed.Database.MigrateAsync(token);
        var category = Category.Create("Wallet");
        Listing firstLost = Open(ListingType.Lost, category);
        Listing secondLost = Open(ListingType.Lost, category);
        Listing found = Open(ListingType.Found, category);
        var firstRequest = MatchDecision.CreateSuggested(firstLost, found);
        firstRequest.Request(firstLost.AuthorId, DateTime.UtcNow);
        var secondRequest = MatchDecision.CreateSuggested(secondLost, found);
        secondRequest.Request(secondLost.AuthorId, DateTime.UtcNow);
        seed.AddRange(firstRequest, secondRequest);
        await seed.SaveChangesAsync(token);

        await using ListingsDbContext firstContext = new(options);
        await using ListingsDbContext secondContext = new(options);
        ListingsUnitOfWork first = new(firstContext);
        ListingsUnitOfWork second = new(secondContext);
        await using ITransaction firstTransaction = await first.BeginTransactionAsync(token);
        await using ITransaction secondTransaction = await second.BeginTransactionAsync(token);
        await StageAcceptance(firstContext, firstRequest.Id, found.AuthorId, token);
        await StageAcceptance(secondContext, secondRequest.Id, found.AuthorId, token);
        await first.SaveChangesAsync(token);
        await firstTransaction.CommitAsync(token);
        int committedMessages = await seed.OutboxMessages.CountAsync(token);

        DomainException conflict = await Assert.ThrowsAsync<DomainException>(() => second.SaveChangesAsync(token));
        Assert.Equal(ListingErrors.RevisionConflict, conflict.Error);
        await secondTransaction.RollbackAsync(token);
        MatchDecision decision = await seed.MatchDecisions.AsNoTracking().SingleAsync(row => row.State == MatchDecisionState.Accepted, token);
        Assert.Equal(firstLost.Id, decision.LostListingId);
        Assert.Equal(MatchDecisionState.Accepted, decision.State);
        Assert.Equal(committedMessages, await seed.OutboxMessages.CountAsync(token));
    }

    [Fact]
    public async Task ChatSendWaitingOnARecoveryCannotWriteAfterItCommits()
    {
        await using PostgreSqlContainer database = new PostgreSqlBuilder("postgres:16-alpine").Build();
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(2));
        CancellationToken token = timeout.Token;
        await database.StartAsync(token);
        DbContextOptions<ListingsDbContext> options = new DbContextOptionsBuilder<ListingsDbContext>()
            .UseNpgsql(database.GetConnectionString()).Options;
        await using ListingsDbContext seed = new(options);
        await seed.Database.MigrateAsync(token);

        var category = Category.Create("Wallet");
        Listing lost = Open(ListingType.Lost, category);
        Listing found = Open(ListingType.Found, category);
        var decision = MatchDecision.CreateSuggested(lost, found);
        DateTime now = DateTime.UtcNow;
        decision.Request(lost.AuthorId, now);
        decision.Respond(found.AuthorId, now, true);
        seed.Add(decision);
        await seed.SaveChangesAsync(token);

        await using ListingsDbContext sendContext = new(options);
        ListingsUnitOfWork sendWork = new(sendContext);
        MatchChatStore chat = new(sendContext);
        await using (ITransaction sendFirst = await sendWork.BeginTransactionAsync(token))
        {
            await chat.RequireOpenAsync(decision.Id, found.AuthorId, forWrite: true, token);
            chat.Add(new MatchChatMessage(decision.Id, found.AuthorId, Guid.NewGuid(), "Meet at the library?", now));
            await sendWork.SaveChangesAsync(token);
            await sendFirst.CommitAsync(token);
        }
        Assert.Single(await chat.ReadAsync(decision.Id, lost.AuthorId, null, null, 30, token));

        await using ListingsDbContext recoveryContext = new(options);
        ListingsUnitOfWork recoveryWork = new(recoveryContext);
        await using ITransaction recovering = await recoveryWork.BeginTransactionAsync(token);
        MatchDecision tracked = await new ListingLifecycleStore(recoveryContext).GetOwnedDecisionAsync(decision.Id, lost.AuthorId, token);
        Recovery.Confirm(tracked, lost.AuthorId, DateTime.UtcNow);
        await recoveryWork.SaveChangesAsync(token);

        await using ITransaction sending = await sendWork.BeginTransactionAsync(token);
        Task check = chat.RequireOpenAsync(decision.Id, found.AuthorId, forWrite: true, token);
        await Assert.ThrowsAsync<TimeoutException>(() => check.WaitAsync(TimeSpan.FromMilliseconds(250), token));
        await recovering.CommitAsync(token);
        DomainException closed = await Assert.ThrowsAsync<DomainException>(() => check);
        Assert.Equal(ListingErrors.MatchChatClosed, closed.Error);
        await sending.RollbackAsync(token);
        Assert.Empty(await chat.ReadAsync(decision.Id, lost.AuthorId, null, null, 30, token));
        Assert.Equal(1, await seed.MatchChatMessages.CountAsync(token));
    }

    private static async Task StageAcceptance(ListingsDbContext db, Guid decisionId, Guid finderId, CancellationToken token)
    {
        ListingLifecycleStore store = new(db);
        MatchDecision decision = await store.GetFinderDecisionAsync(decisionId, finderId, token);
        decision.Respond(finderId, DateTime.UtcNow, true);
    }

    private static Listing Open(ListingType type, Category category)
    {
        var owner = Guid.NewGuid();
        var listing = Listing.CreateDraft(owner, type);
        listing.UpdateDetails(owner, listing.Revision, "Wallet", "Leather", "Library", new DateOnly(2025, 1, 1), DateTime.UtcNow);
        listing.AddCategory(owner, listing.Revision, category);
        listing.Publish(owner, listing.Revision, DateTime.UtcNow);
        return listing;
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartLost.ListingsService.Domain.Entities;

namespace SmartLost.ListingsService.Infrastructure.Persistence.Configurations;

public sealed class MatchChatMessageConfiguration : IEntityTypeConfiguration<MatchChatMessage>
{
    public void Configure(EntityTypeBuilder<MatchChatMessage> builder)
    {
        builder.ToTable("MatchChatMessages");
        builder.HasKey(message => message.Id);
        builder.Property(message => message.Text).HasMaxLength(MatchChatMessage.MaximumLength);
        builder.Property(message => message.SentAtUtc).HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        builder.HasOne<MatchDecision>().WithMany().HasForeignKey(message => message.DecisionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(message => new { message.DecisionId, message.Id });
        builder.HasIndex(message => new { message.DecisionId, message.SenderId, message.ClientMessageId }).IsUnique();
    }
}

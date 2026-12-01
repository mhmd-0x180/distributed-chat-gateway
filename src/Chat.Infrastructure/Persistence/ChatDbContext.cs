using Chat.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Chat.Infrastructure.Persistence;

public sealed class ChatDbContext : DbContext
{
    public ChatDbContext(DbContextOptions<ChatDbContext> options) : base(options)
    {
    }

    public DbSet<UserEntity> Users => Set<UserEntity>();
    public DbSet<ConversationEntity> Conversations => Set<ConversationEntity>();
    public DbSet<MemberEntity> Members => Set<MemberEntity>();
    public DbSet<MessageEntity> Messages => Set<MessageEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserEntity>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(u => u.Id);
            entity.Property(u => u.Id).HasColumnName("id");
            entity.Property(u => u.Name).HasColumnName("name").IsRequired();
            entity.Property(u => u.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.HasIndex(u => u.Name).IsUnique().HasDatabaseName("ix_users_name");
        });

        modelBuilder.Entity<ConversationEntity>(entity =>
        {
            entity.ToTable("conversations");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Id).HasColumnName("id");
            entity.Property(c => c.Type).HasColumnName("type").IsRequired();
            entity.Property(c => c.Name).HasColumnName("name");
            entity.Property(c => c.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<MemberEntity>(entity =>
        {
            entity.ToTable("members");
            entity.HasKey(m => new { m.ConversationId, m.UserId });
            entity.Property(m => m.ConversationId).HasColumnName("conversation_id");
            entity.Property(m => m.UserId).HasColumnName("user_id");
            entity.Property(m => m.Role).HasColumnName("role").IsRequired();

            // Supports fast lookup of a user's channels on WebSocket connect.
            entity.HasIndex(m => m.UserId).HasDatabaseName("ix_members_user_id");

            entity.HasOne<ConversationEntity>()
                .WithMany()
                .HasForeignKey(m => m.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne<UserEntity>()
                .WithMany()
                .HasForeignKey(m => m.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MessageEntity>(entity =>
        {
            entity.ToTable("messages");
            entity.HasKey(m => new { m.ConversationId, m.Seq });
            entity.Property(m => m.ConversationId).HasColumnName("conversation_id");
            entity.Property(m => m.Seq).HasColumnName("seq");
            entity.Property(m => m.Id).HasColumnName("id").IsRequired();
            entity.Property(m => m.SenderId).HasColumnName("sender_id").IsRequired();
            entity.Property(m => m.ClientMsgId).HasColumnName("client_msg_id").IsRequired();
            entity.Property(m => m.Body).HasColumnName("body").IsRequired();
            entity.Property(m => m.CreatedAt).HasColumnName("created_at").IsRequired();

            // Final DB-level idempotency safety net paired with Redis dedupe.
            entity.HasIndex(m => new { m.ConversationId, m.SenderId, m.ClientMsgId })
                .IsUnique()
                .HasDatabaseName("ux_messages_dedupe");
        });
    }
}

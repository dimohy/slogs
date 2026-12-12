using Microsoft.EntityFrameworkCore;

namespace Slogs.Data;

public sealed class ForumDbContext(DbContextOptions<ForumDbContext> options) : DbContext(options)
{
    public DbSet<ForumTopicRecord> Topics => Set<ForumTopicRecord>();
    public DbSet<ForumReplyRecord> Replies => Set<ForumReplyRecord>();
    public DbSet<ForumReportRecord> Reports => Set<ForumReportRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ForumTopicRecord>(entity =>
        {
            entity.ToTable("ForumTopics");
            entity.HasMany(x => x.Replies).WithOne().HasForeignKey(x => x.TopicId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.Board, x.LastActivity });
            entity.HasIndex(x => x.RelatedPostId);
            entity.HasMany(x => x.Translations).WithOne().HasForeignKey(x => x.TranslationOfId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<ForumReplyRecord>(entity =>
        {
            entity.ToTable("ForumReplies");
            entity.HasIndex(x => new { x.TopicId, x.CreatedAt });
        });
        modelBuilder.Entity<ForumReportRecord>(entity =>
        {
            entity.ToTable("ForumReports");
            entity.HasIndex(x => new { x.TopicId, x.Reporter }).IsUnique();
        });
    }

    public static async Task InitializeAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ForumDbContext>>();
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "ForumTopics" (
                "Id" uuid PRIMARY KEY,
                "Board" varchar(24) NOT NULL CHECK ("Board" IN ('showcase', 'vibe-coding', 'ai-practice', 'ai-news', 'announcements')),
                "Title" varchar(160) NOT NULL,
                "Body" text NOT NULL,
                "Author" varchar(80) NOT NULL,
                "CreatedAt" timestamptz NOT NULL,
                "LastActivity" timestamptz NOT NULL,
                "Closed" boolean NOT NULL DEFAULT false,
                "Hidden" boolean NOT NULL DEFAULT false,
                "Pinned" boolean NOT NULL DEFAULT false,
                "AcceptedReplyId" uuid NULL,
                "RelatedPostId" uuid NULL REFERENCES "Posts" ("Id") ON DELETE SET NULL
            );
            ALTER TABLE "ForumTopics" ADD COLUMN IF NOT EXISTS "TranslationOfId" uuid NULL REFERENCES "ForumTopics" ("Id");
            ALTER TABLE "ForumTopics" ADD COLUMN IF NOT EXISTS "Language" text NULL;
            ALTER TABLE "ForumTopics" ADD COLUMN IF NOT EXISTS "ViewCount" bigint NOT NULL DEFAULT 0;
            CREATE UNIQUE INDEX IF NOT EXISTS "UX_ForumTopics_Translation_Language" ON "ForumTopics" ("TranslationOfId", "Language") WHERE "TranslationOfId" IS NOT NULL;
            CREATE INDEX IF NOT EXISTS "IX_ForumTopics_Board_LastActivity" ON "ForumTopics" ("Board", "LastActivity" DESC);
            CREATE INDEX IF NOT EXISTS "IX_ForumTopics_LastActivity" ON "ForumTopics" ("LastActivity" DESC);
            CREATE INDEX IF NOT EXISTS "IX_ForumTopics_RelatedPostId" ON "ForumTopics" ("RelatedPostId");
            CREATE INDEX IF NOT EXISTS "IX_ForumTopics_Author" ON "ForumTopics" ("Author");

            CREATE TABLE IF NOT EXISTS "ForumReplies" (
                "Id" uuid PRIMARY KEY,
                "TopicId" uuid NOT NULL REFERENCES "ForumTopics" ("Id") ON DELETE CASCADE,
                "ParentId" uuid NULL REFERENCES "ForumReplies" ("Id") ON DELETE SET NULL,
                "Author" varchar(80) NOT NULL,
                "Body" text NOT NULL,
                "CreatedAt" timestamptz NOT NULL
            );
            ALTER TABLE "ForumReplies" ADD COLUMN IF NOT EXISTS "IsFollowUp" boolean NOT NULL DEFAULT false;
            ALTER TABLE "ForumReplies" ADD COLUMN IF NOT EXISTS "IsMarkdown" boolean NOT NULL DEFAULT false;
            ALTER TABLE "ForumReplies" ADD COLUMN IF NOT EXISTS "EditionsJson" text NULL;
            CREATE INDEX IF NOT EXISTS "IX_ForumReplies_TopicId_CreatedAt" ON "ForumReplies" ("TopicId", "CreatedAt");
            CREATE INDEX IF NOT EXISTS "IX_ForumReplies_ParentId" ON "ForumReplies" ("ParentId");

            CREATE TABLE IF NOT EXISTS "ForumReports" (
                "Id" uuid PRIMARY KEY,
                "TopicId" uuid NOT NULL REFERENCES "ForumTopics" ("Id") ON DELETE CASCADE,
                "Reporter" varchar(80) NOT NULL,
                "Reason" varchar(500) NOT NULL,
                "CreatedAt" timestamptz NOT NULL,
                "ResolvedAt" timestamptz NULL,
                CONSTRAINT "UX_ForumReports_Topic_Reporter" UNIQUE ("TopicId", "Reporter")
            );
            """);
    }
}

public sealed class ForumTopicRecord
{
    public Guid Id { get; set; }
    public Guid? TranslationOfId { get; set; }
    public string? Language { get; set; }
    public List<ForumTopicRecord> Translations { get; set; } = [];
    public string Board { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Author { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime LastActivity { get; set; }
    public long ViewCount { get; set; }
    public bool Closed { get; set; }
    public bool Hidden { get; set; }
    public bool Pinned { get; set; }
    public Guid? AcceptedReplyId { get; set; }
    public Guid? RelatedPostId { get; set; }
    public List<ForumReplyRecord> Replies { get; set; } = [];
}

public sealed class ForumReplyRecord
{
    public string? EditionsJson { get; set; }
    public Guid Id { get; set; }
    public Guid TopicId { get; set; }
    public Guid? ParentId { get; set; }
    public string Author { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public bool IsFollowUp { get; set; }
    public bool IsMarkdown { get; set; }
}

public sealed class ForumReportRecord
{
    public Guid Id { get; set; }
    public Guid TopicId { get; set; }
    public string Reporter { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
}

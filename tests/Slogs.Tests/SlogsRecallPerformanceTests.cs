using System.Data.Common;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Slogs.Data;
using Xunit;
using Xunit.Abstractions;

namespace Slogs.Tests;

public sealed class SlogsRecallPerformanceTests(ITestOutputHelper output)
{
    private static readonly DateTime Updated = new(2026, 10, 27, 0, 0, 0, DateTimeKind.Utc);
    private static Guid EntryId(int index) => Guid.Parse($"11111111-1111-1111-1111-{index:D12}");

    private static string Plan(int count, bool foreign = false) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1, retrievalStatus = "read-confirmed", claimsNoPriorFeedback = false,
        requiredEntryIds = Enumerable.Range(0, Math.Min(count, 10)).Select(EntryId).ToArray(),
        facts = Enumerable.Range(0, count).Select(i => new { id = $"fact-{i}", entryId = EntryId(i % 10),
            entryVersion = Updated.ToString("O"), readVerified = true, scope = "exact-current-input",
            statement = foreign ? "old historical approval" : "Current correction", preferredFirstTargets = new[] { "inspect" } }).ToArray(),
        nextAction = new { kind = "inspect", target = "inspect", usesFactIds = Enumerable.Range(0, count).Select(i => $"fact-{i}").ToArray(),
            asksToReconfirmFactIds = Array.Empty<string>(), contraryEvidenceReference = (string?)null,
            overridesUserWithAutomaticNegative = false, expandsBeyondUserScope = false }
    });

    [Fact]
    public async Task Measure_same_seeded_workload_without_timing_pass_thresholds()
    {
        await using var fixture = await Fixture.CreateAsync();
        foreach (var count in new[] { 1, 5, 10, 30 })
        {
            var plan = Plan(count);
            var elapsed = new List<double>();
            var commandCounts = new List<int>();
            var writes = new List<int>();
            var sourceQueries = new List<int>();
            var attachmentQueries = new List<int>();
            for (var run = 0; run < 12; run++)
            {
                fixture.Commands.Clear();
                var watch = Stopwatch.StartNew();
                var result = await fixture.Tools.ValidateRecallApplicationCoreAsync("alice", plan);
                watch.Stop();
                Assert.True(JsonDocument.Parse(result).RootElement.GetProperty("passed").GetBoolean());
                if (run < 2) continue;
                elapsed.Add(watch.Elapsed.TotalMilliseconds);
                commandCounts.Add(fixture.Commands.Sql.Count);
                writes.Add(fixture.Commands.Sql.Count(IsWrite));
                sourceQueries.Add(fixture.Commands.Sql.Count(sql => sql.Contains("LlmWikiEntrySources", StringComparison.Ordinal)));
                attachmentQueries.Add(fixture.Commands.Sql.Count(sql => sql.Contains("LlmWikiAttachments", StringComparison.Ordinal)));
            }
            output.WriteLine("PERF_RECORD=" + JsonSerializer.Serialize(new { facts = count, uniqueEntries = Math.Min(count, 10),
                inputSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(plan))),
                samples = elapsed.Count, milliseconds = elapsed, medianMs = (elapsed.Order().ElementAt(4) + elapsed.Order().ElementAt(5)) / 2,
                commands = commandCounts, writes, sourceQueries, attachmentQueries,
                observedAtUtc = DateTimeOffset.UtcNow, scope = "SQLite in-memory real service core; no network or MCP audit" }));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(30)]
    public async Task Verification_reads_current_owned_content_once_without_access_or_history_side_effects(int count)
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Commands.Clear();
        var result = await fixture.Tools.ValidateRecallApplicationCoreAsync("alice", Plan(count));
        Assert.True(JsonDocument.Parse(result).RootElement.GetProperty("passed").GetBoolean());
        Assert.Single(fixture.Commands.Sql);
        Assert.DoesNotContain("AccessCount", fixture.Commands.Sql[0], StringComparison.Ordinal);
        Assert.DoesNotContain("Summary", fixture.Commands.Sql[0], StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Commands.Sql, IsWrite);
        Assert.DoesNotContain(fixture.Commands.Sql, sql => sql.Contains("LlmWikiEntrySources", StringComparison.Ordinal) || sql.Contains("LlmWikiAttachments", StringComparison.Ordinal));
        await using var db = await fixture.Factory.CreateDbContextAsync();
        Assert.All(await db.LlmWikiEntries.AsNoTracking().ToListAsync(), entry => { Assert.Equal(0, entry.AccessCount); Assert.Null(entry.LastAccessedAt); });
    }

    [Fact]
    public async Task History_and_other_owner_cannot_supply_current_approval()
    {
        await using var fixture = await Fixture.CreateAsync();
        Assert.Contains("RECALL_STATEMENT_NOT_FOUND", await fixture.Tools.ValidateRecallApplicationCoreAsync("alice", Plan(10, true)));
        Assert.Contains("RECALL_ENTRY_NOT_FOUND", await fixture.Tools.ValidateRecallApplicationCoreAsync("bob", Plan(10)));
    }

    [Fact]
    public async Task Invalid_declared_plan_does_not_query_database()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Commands.Clear();
        Assert.Contains("RECALL_REPORT_INVALID", await fixture.Tools.ValidateRecallApplicationCoreAsync("alice", "{}"));
        Assert.Empty(fixture.Commands.Sql);
    }

    private static bool IsWrite(string sql) => sql.Contains("UPDATE ", StringComparison.OrdinalIgnoreCase)
        || sql.Contains("INSERT ", StringComparison.OrdinalIgnoreCase) || sql.Contains("DELETE ", StringComparison.OrdinalIgnoreCase);

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public List<string> Sql { get; } = [];
        public void Clear() => Sql.Clear();
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        { Sql.Add(command.CommandText); return ValueTask.FromResult(result); }
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        { Sql.Add(command.CommandText); return ValueTask.FromResult(result); }
    }

    private sealed class Fixture(SqliteConnection connection, Factory factory, CommandCounter commands) : IAsyncDisposable
    {
        public Factory Factory => factory;
        public CommandCounter Commands => commands;
        public LlmWikiMcpTools Tools { get; } = new(new HttpContextAccessor(), new(factory, null!), null!);
        public static async Task<Fixture> CreateAsync()
        {
            var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();
            var commands = new CommandCounter();
            var factory = new Factory(new DbContextOptionsBuilder<SlogsDbContext>().UseSqlite(connection).AddInterceptors(commands).Options);
            await using var db = await factory.CreateDbContextAsync();
            await db.Database.EnsureCreatedAsync();
            db.Users.AddRange(new UserRecord { UserName = "alice", DisplayName = "Alice", Password = "unused" },
                new UserRecord { UserName = "bob", DisplayName = "Bob", Password = "unused" });
            for (var i = 0; i < 10; i++)
            {
                var entry = new LlmWikiEntryRecord { Id = EntryId(i), OwnerUserName = "alice", Slug = $"correction-{i}",
                    Title = "Correction", SourcePrompt = "Current correction", Content = new string('x', 4000), UpdatedAt = Updated };
                for (var j = 0; j < 5; j++) entry.Sources.Add(new() { OwnerUserName = "alice", EntryId = entry.Id,
                    Prompt = "old historical approval", Content = new string('y', 1000), Action = "merge" });
                db.LlmWikiEntries.Add(entry);
                db.LlmWikiAttachments.Add(new() { Id = Guid.NewGuid(), EntryId = entry.Id, FileName = "format.txt", ContentType = "text/plain",
                    Content = new byte[100], SizeBytes = 100, Sha256 = new string('a', 64) });
            }
            await db.SaveChangesAsync();
            commands.Clear();
            return new(connection, factory, commands);
        }
        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }

    private sealed class Factory(DbContextOptions<SlogsDbContext> options) : IDbContextFactory<SlogsDbContext>
    {
        public SlogsDbContext CreateDbContext() => new(options);
        public Task<SlogsDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}

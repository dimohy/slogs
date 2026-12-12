using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class LlmWikiTemplateTests
{
    private static LlmWikiTemplateDefinition Definition => new("Monthly budget", "Sheet structure and SUM formula", "Month and input amounts", "Inspected Budget sheet A1:B4, formula B4 and number style", true, true);
    private static LlmWikiAttachmentUploadRequest Upload(byte[]? bytes = null, string name = "budget.xlsx")
        => new(name, Convert.ToBase64String(bytes ?? Workbook()), "Copy original; replace inputs; preserve formulas", Definition);

    private static byte[] Workbook(bool macro = false)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        {
            foreach (var (path, text) in new[] {
                ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>"),
                ("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheets/></workbook>"),
                ("xl/worksheets/sheet1.xml", "<worksheet><sheetData><row r=\"4\"><c r=\"B4\" s=\"1\"><f>SUM(B2:B3)</f></c></row></sheetData></worksheet>"),
                ("xl/styles.xml", "<styleSheet><numFmts><numFmt numFmtId=\"164\" formatCode=\"#,##0\"/></numFmts></styleSheet>") })
            { using var writer = new StreamWriter(zip.CreateEntry(path).Open()); writer.Write(text); }
            if (macro) { using var writer = new StreamWriter(zip.CreateEntry("xl/vbaProject.bin").Open()); writer.Write("macro"); }
        }
        return bytes.ToArray();
    }

    [Fact]
    public async Task Original_formula_and_style_bytes_roundtrip_across_bounded_chunks()
    {
        await using var f = await Fixture.CreateAsync();
        var bytes = Workbook();
        var file = Assert.IsType<LlmWikiAttachmentResponse>(await f.Service.AddAttachmentAsync("alice", f.EntryId, Upload(bytes)));
        using var result = new MemoryStream();
        int offset = 0;
        while (true)
        {
            var chunk = (await f.Service.ReadAttachmentAsync("alice", f.EntryId, file.Id, offset, 31))!;
            result.Write(Convert.FromBase64String(chunk.ContentBase64));
            Assert.InRange(chunk.NextOffset - chunk.Offset, 0, 31);
            if (chunk.Complete) break;
            Assert.True(chunk.NextOffset > offset);
            offset = chunk.NextOffset;
        }
        Assert.Equal(bytes, result.ToArray());
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), file.Sha256);
        Assert.Equal(Definition, file.Template);
        Assert.Single((await f.Service.ListAttachmentsAsync("alice", f.EntryId))!);
        var entry = (await f.Service.GetEntryAsync("alice", f.EntryId.ToString()))!;
        Assert.Single(entry.Attachments);
        Assert.Contains("llm_wiki_read_attachment", LlmWikiService.FormatEntryMarkdown(entry));
        Assert.Empty((await f.Service.GetPublicEntryAsync("alice", f.EntryId.ToString()))!.Attachments);
    }

    [Fact]
    public async Task Cross_owner_and_wrong_entry_reads_writes_deletes_are_hidden()
    {
        await using var f = await Fixture.CreateAsync();
        var file = (await f.Service.AddAttachmentAsync("alice", f.EntryId, Upload()))!;
        Assert.Null(await f.Service.ListAttachmentsAsync("bob", f.EntryId));
        Assert.Null(await f.Service.AddAttachmentAsync("bob", f.EntryId, Upload()));
        Assert.Null(await f.Service.ReadAttachmentAsync("bob", f.EntryId, file.Id));
        Assert.Null(await f.Service.GetAttachmentAsync("alice", Guid.NewGuid(), file.Id));
        Assert.False(await f.Service.DeleteAttachmentAsync("bob", f.EntryId, file.Id));
        Assert.True(await f.Service.DeleteAttachmentAsync("alice", f.EntryId, file.Id));
        Assert.False(await f.Service.DeleteAttachmentAsync("alice", f.EntryId, file.Id));
    }

    [Theory]
    [InlineData("purpose")][InlineData("preserve")][InlineData("replace")][InlineData("evidence")]
    [InlineData("review")][InlineData("rights")][InlineData("null")]
    public async Task Arbitrary_file_upload_without_complete_template_review_is_rejected(string missing)
    {
        await using var f = await Fixture.CreateAsync();
        var definition = missing switch {
            "purpose" => Definition with { Purpose = "" }, "preserve" => Definition with { Preserve = "" },
            "replace" => Definition with { Replace = "" }, "evidence" => Definition with { InspectionEvidence = "" },
            "review" => Definition with { ReusableTemplateConfirmed = false }, "rights" => Definition with { SanitizedAndAuthorized = false }, _ => null };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.AddAttachmentAsync("alice", f.EntryId, Upload() with { Template = definition! }));
        Assert.StartsWith("WIKI_TEMPLATE_REVIEW_REQUIRED", ex.Message);
        Assert.Empty((await f.Service.ListAttachmentsAsync("alice", f.EntryId))!);
    }

    [Theory]
    [InlineData("renamed.xlsx", "arbitrary data")][InlineData("file.exe", "MZ executable")]
    [InlineData("../file.txt", "text")][InlineData("file.html", "<script>bad</script>")]
    public async Task Unsupported_or_mismatched_content_and_paths_fail(string name, string content)
    {
        await using var f = await Fixture.CreateAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.AddAttachmentAsync("alice", f.EntryId, Upload(Encoding.UTF8.GetBytes(content), name)));
    }

    [Fact]
    public async Task Macro_empty_oversize_and_invalid_encoding_are_rejected_before_storage()
    {
        await using var f = await Fixture.CreateAsync();
        foreach (var request in new[] { Upload(Workbook(true)), Upload([]), Upload() with { ContentBase64 = "invalid!" },
            Upload() with { ContentBase64 = new string('A', ((LlmWikiAttachmentLimits.MaxFileBytes + 2) / 3) * 4 + 1) },
            Upload() with { UsageInstructions = "" } })
            await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.AddAttachmentAsync("alice", f.EntryId, request));
        Assert.Empty((await f.Service.ListAttachmentsAsync("alice", f.EntryId))!);
    }

    [Fact]
    public async Task File_count_quota_and_byte_range_are_enforced()
    {
        await using var f = await Fixture.CreateAsync();
        var file = (await f.Service.AddAttachmentAsync("alice", f.EntryId, Upload()))!;
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ReadAttachmentAsync("alice", f.EntryId, file.Id, -1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ReadAttachmentAsync("alice", f.EntryId, file.Id, 0, 65537));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ReadAttachmentAsync("alice", f.EntryId, file.Id, file.SizeBytes + 1));
        await using (var db = await f.Factory.CreateDbContextAsync())
        {
            var record = await db.LlmWikiAttachments.SingleAsync();
            record.SizeBytes = (int)LlmWikiAttachmentLimits.MaxOwnerBytes;
            await db.SaveChangesAsync();
        }
        var quota = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.AddAttachmentAsync("alice", f.EntryId, Upload()));
        Assert.StartsWith("WIKI_FILE_QUOTA_EXCEEDED", quota.Message);
        await using (var db = await f.Factory.CreateDbContextAsync())
        {
            var record = await db.LlmWikiAttachments.SingleAsync(); record.SizeBytes = file.SizeBytes;
            for (int i = 1; i < LlmWikiAttachmentLimits.MaxFilesPerEntry; i++)
                db.LlmWikiAttachments.Add(new() { Id = Guid.NewGuid(), EntryId = f.EntryId, FileName = "file.txt", Content = [65], SizeBytes = 1 });
            await db.SaveChangesAsync();
        }
        var count = await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.AddAttachmentAsync("alice", f.EntryId, Upload()));
        Assert.StartsWith("WIKI_FILE_COUNT_LIMIT", count.Message);
    }

    [Fact]
    public async Task Cookie_authenticated_API_preserves_bytes_and_denies_anonymous_and_other_owner()
    {
        await using var f = await Fixture.CreateAsync();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(f.Service);
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.MapPost("/test/login/{owner}", async (HttpContext context, string owner) => {
            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, owner), new Claim(ClaimTypes.Name, owner)], CookieAuthenticationDefaults.AuthenticationScheme)));
            return Results.Ok();
        });
        app.MapGroup("/api").MapLlmWikiAttachments();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var alice = new HttpClient(new HttpClientHandler { CookieContainer = new(), AllowAutoRedirect = false }) { BaseAddress = new(address) };
        using var bob = new HttpClient(new HttpClientHandler { CookieContainer = new(), AllowAutoRedirect = false }) { BaseAddress = new(address) };
        using var anon = new HttpClient { BaseAddress = new(address) };
        await alice.PostAsync("/test/login/alice", null); await bob.PostAsync("/test/login/bob", null);
        var path = $"/api/llm-wiki/entries/{f.EntryId}/attachments";
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.PostAsJsonAsync(path, Upload())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.PostAsJsonAsync(path, Upload() with { Template = Definition with { ReusableTemplateConfirmed = false } })).StatusCode);
        var originalUpload = Upload();
        var created = await alice.PostAsJsonAsync(path, originalUpload);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var file = (await created.Content.ReadFromJsonAsync<LlmWikiAttachmentResponse>())!;
        var typedClient = new SlogsApiClient(alice);
        Assert.NotNull(await typedClient.AddLlmWikiAttachmentAsync("alice", f.EntryId, Upload()));
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => typedClient.AddLlmWikiAttachmentAsync("alice", f.EntryId, Upload() with { Template = Definition with { ReusableTemplateConfirmed = false } }));
        Assert.StartsWith("WIKI_TEMPLATE_REVIEW_REQUIRED", rejected.Message);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync(path + "/" + file.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(path + "/" + file.Id)).StatusCode);
        var downloaded = await alice.GetAsync(path + "/" + file.Id);
        Assert.Equal(Convert.FromBase64String(originalUpload.ContentBase64), await downloaded.Content.ReadAsByteArrayAsync());
        Assert.True(downloaded.Headers.CacheControl!.NoStore);
        Assert.Equal("attachment", downloaded.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("nosniff", downloaded.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await bob.DeleteAsync(path + "/" + file.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync(path + "/" + file.Id)).StatusCode);
        await app.StopAsync();
    }

    [Fact]
    public void Policy_preserves_template_only_review_retrieval_and_privacy_rules_in_both_languages()
    {
        Assert.Contains(SlogsTemplatePolicy.KoreanMarkdown, SlogsPolicyDocuments.Read("templates", "ko"));
        Assert.Contains(SlogsTemplatePolicy.EnglishMarkdown, SlogsPolicyDocuments.Read("templates", "en"));
        foreach (var text in new[] { SlogsTemplatePolicy.KoreanMarkdown, SlogsTemplatePolicy.EnglishMarkdown })
        {
            Assert.Contains("WT-TPL-001", text); Assert.Contains("llm_wiki_read_attachment", text);
            Assert.Contains("SHA-256", text); Assert.Contains("llm_wiki_upload_template", text);
        }
    }

    [Fact]
    public async Task Template_panel_renders_actual_metadata_and_review_fields_without_executing_content()
    {
        await using var f = await Fixture.CreateAsync();
        await f.Service.AddAttachmentAsync("alice", f.EntryId, Upload() with { Template = Definition with { Purpose = "<script>alert(1)</script>" } });
        var entry = (await f.Service.GetEntryAsync("alice", f.EntryId.ToString()))!;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new SlogsApiClient(new HttpClient()));
        services.AddSingleton<IJSRuntime>(new NoJsRuntime());
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () => {
            var result = await renderer.RenderComponentAsync<Slogs.Components.LlmWikiTemplates>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { ["Entry"] = entry, ["UserName"] = "alice" }));
            return result.ToHtmlString();
        });
        Assert.Contains("data-wiki-templates", html);
        Assert.Contains("budget.xlsx", html);
        Assert.Contains("/attachments/" + entry.Attachments.Single().Id, html);
        Assert.DoesNotContain("<script>alert", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("type=\"checkbox\"", html);
        Assert.Contains("disabled", html);
        Assert.Contains("SHA-256", html);
    }

    [Fact]
    public async Task Mcp_templates_require_personal_authentication_and_expose_bounded_original_data()
    {
        await using var f = await Fixture.CreateAsync();
        var context = new DefaultHttpContext();
        var tools = new LlmWikiMcpTools(new HttpContextAccessor { HttpContext = context }, f.Service, null!);
        await Assert.ThrowsAsync<InvalidOperationException>(() => tools.ListAttachmentsAsync(f.EntryId));
        context.User = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "alice")], "test"));
        var t = Definition;
        var json = await tools.UploadTemplateAsync(f.EntryId, "budget.xlsx", Upload().ContentBase64, "Copy then replace inputs", t.Purpose, t.Preserve, t.Replace, t.InspectionEvidence, true, true);
        var file = System.Text.Json.JsonSerializer.Deserialize<LlmWikiAttachmentResponse>(json, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var chunk = await tools.ReadAttachmentAsync(f.EntryId, file.Id, 0, 31);
        Assert.Contains("nextOffset", chunk);
        Assert.Contains(file.Sha256, chunk);
        context.User = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "bob")], "test"));
        Assert.Contains("not found", await tools.ReadAttachmentAsync(f.EntryId, file.Id));
        context.User = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "alice"), new Claim(OrganizationClaimTypes.ActorKind, OrganizationActorKinds.Service)], "test"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => tools.ListAttachmentsAsync(f.EntryId));
    }

    [Fact]
    public void PostgreSQL_compiled_model_covers_all_declared_DbSets_and_template_columns()
    {
        using var db = new SlogsDbContext(new DbContextOptionsBuilder<SlogsDbContext>()
            .UseNpgsql("Host=127.0.0.1;Database=model_metadata_only;Username=metadata_only").Options);
        Assert.IsType<Slogs.Data.CompiledModels.SlogsDbContextModel>(db.Model);
        var declaredTypes = typeof(SlogsDbContext).GetProperties()
            .Where(x => x.PropertyType.IsGenericType && x.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>))
            .Select(x => x.PropertyType.GetGenericArguments()[0]);
        foreach (var type in declaredTypes) Assert.NotNull(db.Model.FindEntityType(type));
        var attachment = db.Model.FindEntityType(typeof(LlmWikiAttachmentRecord))!;
        foreach (var name in new[] { "Content", "SizeBytes", "Sha256", "UsageInstructions", "Purpose", "Preserve", "Replace", "InspectionEvidence" })
            Assert.NotNull(attachment.FindProperty(name));
        var parent = Assert.Single(attachment.GetForeignKeys());
        Assert.Equal(typeof(LlmWikiEntryRecord), parent.PrincipalEntityType.ClrType);
        Assert.Equal(DeleteBehavior.Cascade, parent.DeleteBehavior);
    }

    private sealed class NoJsRuntime : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }

    private sealed class Fixture(SqliteConnection connection, IDbContextFactory<SlogsDbContext> factory) : IAsyncDisposable
    {
        public IDbContextFactory<SlogsDbContext> Factory => factory;
        public LlmWikiService Service { get; } = new(factory, null!);
        public Guid EntryId { get; } = Guid.NewGuid();
        public static async Task<Fixture> CreateAsync()
        {
            var connection = new SqliteConnection("DataSource=:memory:"); await connection.OpenAsync();
            var factory = new FactoryImpl(new DbContextOptionsBuilder<SlogsDbContext>().UseSqlite(connection).Options);
            var fixture = new Fixture(connection, factory);
            await using var db = await factory.CreateDbContextAsync(); await db.Database.EnsureCreatedAsync();
            db.Users.AddRange(new UserRecord { UserName = "alice", DisplayName = "Alice", Password = "pw" }, new UserRecord { UserName = "bob", DisplayName = "Bob", Password = "pw" });
            db.LlmWikiEntries.Add(new() { Id = fixture.EntryId, OwnerUserName = "alice", Slug = "budget-template", Title = "Budget template", SourcePrompt = "Monthly budget", Content = "Reuse original format", TagsJson = "[]", IsPublic = true });
            await db.SaveChangesAsync(); return fixture;
        }
        public async ValueTask DisposeAsync() => await connection.DisposeAsync();
    }
    private sealed class FactoryImpl(DbContextOptions<SlogsDbContext> options) : IDbContextFactory<SlogsDbContext>
    {
        public SlogsDbContext CreateDbContext() => new(options);
        public Task<SlogsDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(CreateDbContext());
    }
}

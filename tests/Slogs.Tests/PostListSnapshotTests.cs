using System.Text.Json;
using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class PostListSnapshotTests
{
    [Fact]
    public void Hydration_preserves_card_state_without_article_or_comment_bodies()
    {
        var post = new BlogPost { Title = "긴 글", Slug = "long", Author = "alice", Summary = "요약",
            Body = "![대표 이미지](/uploads/card.png)\n" + new string('가', 100_000),
            Language = "ja", AvailableLanguages = ["ja", "ko"], CanonicalSlug = "long-original",
            DisplayLabels = new() { ["dotnet"] = ".NET" }, EditableTranslations = new() { ["ko"] = "편집용 원문" },
            Tags = ["dotnet"], Series = ["blazor"], ViewCount = 42, ReadTimeMinutes = 5 };
        post.LikedBy.Add("alice");
        post.BookmarkedBy.Add("alice");
        post.Comments.Add(new() { Author = "bob", Content = new string('나', 20_000) });
        var snapshot = PostListSnapshot.Create(post);
        Assert.Equal(post.Id, snapshot.Id);
        Assert.Equal(post.Title, snapshot.Title);
        Assert.Equal(post.Summary, snapshot.Summary);
        Assert.Equal(post.Language, snapshot.Language);
        Assert.Equal(post.AvailableLanguages, snapshot.AvailableLanguages);
        Assert.NotSame(post.AvailableLanguages, snapshot.AvailableLanguages);
        Assert.Equal(post.CanonicalSlug, snapshot.CanonicalSlug);
        Assert.Equal(".NET", snapshot.DisplayLabels["dotnet"]);
        Assert.NotSame(post.DisplayLabels, snapshot.DisplayLabels);
        Assert.Null(snapshot.EditableTranslations);
        Assert.Equal(post.Tags, snapshot.Tags);
        Assert.Equal(post.Series, snapshot.Series);
        Assert.Equal(post.ViewCount, snapshot.ViewCount);
        Assert.Equal(post.LikeCount, snapshot.LikeCount);
        Assert.Equal(post.CommentCount, snapshot.CommentCount);
        Assert.True(snapshot.IsLikedBy("alice"));
        Assert.True(snapshot.IsBookmarkedBy("alice"));
        Assert.Equal("/uploads/card.png", snapshot.ThumbnailUrl);
        Assert.Empty(snapshot.Body);
        Assert.Empty(snapshot.Comments.Single().Content);
        Assert.True(post.Body.Length > 100_000);
        Assert.Equal(20_000, post.Comments.Single().Content.Length);
        Assert.NotSame(post.LikedBy, snapshot.LikedBy);
        var state = new HomePageState { TotalCount = 19, Posts = Enumerable.Range(0, 6).Select(_ => PostListSnapshot.Create(post)).ToList() };
        // Six huge articles stay a small list payload; the full articles remain in the source.
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(state, SlogsJsonSerializerContext.Default.HomePageState).Length < 8_192);
        Assert.Same(state, PageSnapshot.ForPrerender(state, SlogsJsonSerializerContext.Default.HomePageState));
        state.Posts[0].Summary = new string('界', 12_289);
        Assert.Null(PageSnapshot.ForPrerender(state, SlogsJsonSerializerContext.Default.HomePageState));
        Assert.Equal(19, state.TotalCount);
        Assert.Equal(6, state.Posts.Count);
    }
}

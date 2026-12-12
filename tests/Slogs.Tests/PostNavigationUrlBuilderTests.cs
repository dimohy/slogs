using Slogs.Components.Helpers;
using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class PostNavigationUrlBuilderTests
{
    [Fact]
    public void MenuContextPreservesSelectedLanguage()
    {
        var path = PostLanguages.Link("/edit/translated-post", PostLanguages.Korean);
        Assert.Equal("/edit/translated-post?lang=ko&nav=personal",
            PostNavigationUrlBuilder.AddMenuContext(path, PostNavigationUrlBuilder.PersonalMenuContext));
    }

    [Fact]
    public void BuildPostUrlAddsGlobalMenuContext()
    {
        var post = new BlogPost { Author = "dimohy", Slug = "hello world" };

        var url = PostNavigationUrlBuilder.BuildPostUrl(post, PostNavigationUrlBuilder.GlobalMenuContext);

        Assert.Equal("/@dimohy/hello%20world?nav=global", url);
    }

    [Fact]
    public void PublicListUsesCanonicalLinksForAnonymousReaders()
    {
        var post = new BlogPost { Author = "dimohy", Slug = "hello" };
        var context = PostNavigationUrlBuilder.PublicListMenuContext(null);

        Assert.Equal("/@dimohy/hello", PostNavigationUrlBuilder.BuildPostUrl(post, context));
        Assert.Equal("/@dimohy/hello#comments", PostNavigationUrlBuilder.BuildCommentsUrl(post, context));
    }

    [Fact]
    public void BuildCommentsUrlPlacesFragmentAfterMenuContext()
    {
        var post = new BlogPost { Author = "dimohy", Slug = "hello" };

        var url = PostNavigationUrlBuilder.BuildCommentsUrl(post, PostNavigationUrlBuilder.PersonalMenuContext);

        Assert.Equal("/@dimohy/hello?nav=personal#comments", url);
    }

    [Fact]
    public void BuildPostUrlAddsPersonalMenuContextToDraftEditUrl()
    {
        var post = new BlogPost { Author = "dimohy", Slug = "draft", IsDraft = true };

        var url = PostNavigationUrlBuilder.BuildPostUrl(post, PostNavigationUrlBuilder.PersonalMenuContext);

        Assert.Equal("/edit/draft?nav=personal", url);
    }
}

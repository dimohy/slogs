using System.Reflection;
using Microsoft.AspNetCore.Components;
using Slogs.Components.Pages;
using Slogs.Data;
using Xunit;

namespace Slogs.Tests;

public sealed class SlogsLearningGuideTests
{
    [Fact]
    public void PublicGuideRoutesMatchCatalogAndHaveFourDistinctEditions()
    {
        var routes = typeof(LearningGuide).GetCustomAttributes<RouteAttribute>().Select(route => route.Template).Order();
        Assert.Equal(SlogsLearningGuide.All.Select(guide => guide.Path).Order(), routes);
        Assert.Null(SlogsLearningGuide.Find("/start/not-a-guide"));

        foreach (var guide in SlogsLearningGuide.All)
        {
            Assert.Same(guide, SlogsLearningGuide.Find(guide.Path.ToUpperInvariant() + "/"));

            var editions = SeoMetadata.PublicEditionEntries(new(guide.Path), PostLanguages.Supported).ToArray();
            var paths = PostLanguages.Supported.Select(language => PostLanguages.Link(guide.Path, language)).Append(guide.Path).ToArray();
            Assert.Equal(paths, editions.Select(edition => edition.Path));
            Assert.All(editions, edition => Assert.Equal(paths, edition.Alternates!.Select(link => link.Path)));

            var titles = PostLanguages.Supported.Select(language => new UiText(language)[guide.Title]);
            var descriptions = PostLanguages.Supported.Select(language => new UiText(language)[guide.Description]);
            Assert.Equal(PostLanguages.Supported.Count, titles.Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(PostLanguages.Supported.Count, descriptions.Distinct(StringComparer.Ordinal).Count());
        }
    }
}

using EasyChat.Services;
using Xunit;

namespace EasyChat.Tests;

public sealed class UrlParserTests
{
    [Fact]
    public void ParseSegments_DetectsHttpHttpsAndWwwLinksAndTrimsPunctuation()
    {
        var segments = UrlParser.ParseSegments("Check https://github.com/nshid/EasyChat, www.example.org/docs! Also http://w3.org.");

        var links = segments.Where(s => s.IsLink).ToList();
        Assert.Equal(3, links.Count);
        Assert.Equal("https://github.com/nshid/EasyChat", links[0].LinkUri?.AbsoluteUri);
        Assert.Equal("https://www.example.org/docs", links[1].LinkUri?.AbsoluteUri);
        Assert.Equal("http://w3.org/", links[2].LinkUri?.AbsoluteUri);
        Assert.Equal("Check https://github.com/nshid/EasyChat, www.example.org/docs! Also http://w3.org.", string.Concat(segments.Select(s => s.Text)));
    }

    [Theory]
    [InlineData("file:///C:/Windows/System32/cmd.exe")]
    [InlineData("javascript:alert(1)")]
    [InlineData("mailto:user@example.com")]
    [InlineData("not-a-url")]
    public void TryCreateSafeHttpUri_RejectsNonHttpSchemes(string input)
    {
        Assert.False(UrlParser.TryCreateSafeHttpUri(input, out var uri));
        Assert.Null(uri);
    }
}

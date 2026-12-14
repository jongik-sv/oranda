using Oranda.App.Features.Update;

namespace Oranda.App.Tests.Features.Update;

/// <summary>피드 주소 해석: 실행 OS 와 무관하게 글자만 보고 종류를 가른다.</summary>
public class UpdateFeedParserTests
{
    [Theory]
    [InlineData("https://updates.example.com/oranda", UpdateFeedKind.Web, "https://updates.example.com/oranda")]
    [InlineData("  http://intranet/oranda/  ", UpdateFeedKind.Web, "http://intranet/oranda/")]
    [InlineData(@"\\fileserver\releases\oranda", UpdateFeedKind.Folder, @"\\fileserver\releases\oranda")]
    [InlineData(@"D:\releases\oranda", UpdateFeedKind.Folder, @"D:\releases\oranda")]
    [InlineData("D:/releases/oranda", UpdateFeedKind.Folder, "D:/releases/oranda")]
    [InlineData("/Users/me/feed", UpdateFeedKind.Folder, "/Users/me/feed")]
    [InlineData("https://github.com/acme/oranda", UpdateFeedKind.GitHub, "https://github.com/acme/oranda")]
    [InlineData("https://github.com/acme/oranda/", UpdateFeedKind.GitHub, "https://github.com/acme/oranda")]
    [InlineData("https://github.com/acme/oranda.git", UpdateFeedKind.GitHub, "https://github.com/acme/oranda")]
    [InlineData("https://github.com/acme/oranda/releases/latest/download", UpdateFeedKind.Web, "https://github.com/acme/oranda/releases/latest/download")]
    [InlineData("https://github.com/acme/oranda/releases/latest/download/", UpdateFeedKind.Web, "https://github.com/acme/oranda/releases/latest/download/")]
    [InlineData("https://github.com/acme/oranda/releases/download/v0.1.3", UpdateFeedKind.Web, "https://github.com/acme/oranda/releases/download/v0.1.3")]
    [InlineData("https://github.com/acme/oranda/releases/download/v0.1.3/", UpdateFeedKind.Web, "https://github.com/acme/oranda/releases/download/v0.1.3/")]
    public void Valid_values_are_classified(string value, UpdateFeedKind kind, string location)
    {
        var result = UpdateFeedParser.Parse(value);

        Assert.True(result.IsValid);
        Assert.Equal(kind, result.Feed!.Kind);
        Assert.Equal(location, result.Feed.Location);
    }

    [Theory]
    [InlineData(null, UpdateFeedError.Empty)]
    [InlineData("   ", UpdateFeedError.Empty)]
    [InlineData("ftp://example.com/feed", UpdateFeedError.UnsupportedScheme)]
    [InlineData("file:///tmp/feed", UpdateFeedError.UnsupportedScheme)]
    [InlineData("https://", UpdateFeedError.InvalidUrl)]
    [InlineData("https://github.com/acme", UpdateFeedError.InvalidGitHub)]
    [InlineData("https://github.com/acme/oranda/releases", UpdateFeedError.InvalidGitHub)]
    [InlineData("https://github.com/acme/oranda/releases/latest", UpdateFeedError.InvalidGitHub)]
    [InlineData("https://github.com/acme/oranda/releases/download", UpdateFeedError.InvalidGitHub)]
    [InlineData("https://github.com/acme/oranda/releases/download/v1/extra", UpdateFeedError.InvalidGitHub)]
    [InlineData("https://github.com/acme/oranda/tree/main", UpdateFeedError.InvalidGitHub)]
    [InlineData("releases/oranda", UpdateFeedError.RelativePath)]
    [InlineData("oranda", UpdateFeedError.RelativePath)]
    public void Invalid_values_report_the_reason(string? value, UpdateFeedError error)
    {
        var result = UpdateFeedParser.Parse(value);

        Assert.False(result.IsValid);
        Assert.Equal(error, result.Error);
        Assert.StartsWith("Update.feed.error.", UpdateFeedParser.ErrorKey(error), StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_hint_example_is_the_release_address_and_is_accepted()
    {
        var example = Oranda.App.Shell.Settings.SettingsViewModel.FeedExample("https://github.com/acme/oranda");

        Assert.Equal("https://github.com/acme/oranda/releases/latest/download", example);
        Assert.Equal(UpdateFeedKind.Web, UpdateFeedParser.Parse(example).Feed!.Kind);
        Assert.Contains("releases/latest/download", Oranda.App.Shell.Settings.SettingsViewModel.FeedExample(null), StringComparison.Ordinal);
    }

    [Fact]
    public void Plain_http_is_flagged_but_https_is_not()
    {
        Assert.True(UpdateFeedParser.Parse("http://intranet/feed").Feed!.IsPlainHttp);
        Assert.False(UpdateFeedParser.Parse("https://intranet/feed").Feed!.IsPlainHttp);
        Assert.False(UpdateFeedParser.Parse(@"\\server\share").Feed!.IsPlainHttp);
    }

    [Fact]
    public void Every_error_has_a_message_in_both_languages()
    {
        var ko = Oranda.App.Features.Localization.StringCatalog.Load("ko");
        var en = Oranda.App.Features.Localization.StringCatalog.Load("en");
        foreach (var error in Enum.GetValues<UpdateFeedError>().Where(e => e != UpdateFeedError.None))
        {
            var key = UpdateFeedParser.ErrorKey(error);
            Assert.True(ko.ContainsKey(key) && en.ContainsKey(key), key);
        }
    }

    // ---- 다른 버전 설치: 그 버전의 릴리스 주소 ----

    [Theory]
    [InlineData("https://github.com/acme/oranda", "0.1.38", "https://github.com/acme/oranda/releases/download/v0.1.38/")]
    [InlineData("https://github.com/acme/oranda", " v0.1.20 ", "https://github.com/acme/oranda/releases/download/v0.1.20/")]
    [InlineData("https://github.com/acme/oranda/releases/latest/download", "0.1.38", "https://github.com/acme/oranda/releases/download/v0.1.38/")]
    [InlineData("https://github.com/acme/oranda/releases/download/v0.1.39/", "0.1.38", "https://github.com/acme/oranda/releases/download/v0.1.38/")]
    public void Version_feed_points_at_that_release(string feed, string version, string expected)
    {
        var result = UpdateFeedParser.VersionFeed(UpdateFeedParser.Parse(feed).Feed!, version);

        Assert.NotNull(result);
        Assert.Equal(UpdateFeedKind.Web, result.Kind);
        Assert.Equal(expected, result.Location);
    }

    [Theory]
    [InlineData("https://updates.example.com/oranda")]
    [InlineData(@"\\fileserver\releases\oranda")]
    [InlineData("/Users/me/feed")]
    public void Version_feed_is_not_possible_for_a_plain_server_or_folder(string feed) =>
        Assert.Null(UpdateFeedParser.VersionFeed(UpdateFeedParser.Parse(feed).Feed!, "0.1.38"));

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0.1.38/../x")]
    public void Version_feed_rejects_text_that_is_not_a_version(string version) =>
        Assert.Null(UpdateFeedParser.VersionFeed(UpdateFeedParser.Parse("https://github.com/acme/oranda").Feed!, version));

    [Theory]
    [InlineData("0.1.38", "0.1.38")]
    [InlineData(" v0.1.38 ", "0.1.38")]
    [InlineData("V0.1.38", "0.1.38")]
    [InlineData("0.1", null)]
    [InlineData("0.1.38-beta", null)]
    [InlineData("x", null)]
    public void Version_text_is_normalized(string text, string? expected) =>
        Assert.Equal(expected, UpdateFeedParser.NormalizeVersion(text));
}

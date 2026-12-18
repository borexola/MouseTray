using System;
using System.IO;
using Xunit;

namespace MouseTray.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "mousetray-update-" + Guid.NewGuid().ToString("N") + ".txt");

    public void Dispose() => File.Delete(_file);

    [Theory]
    [InlineData("v0.2.0", "0.1.0", true)]
    [InlineData("0.1.1", "0.1.0", true)]
    [InlineData("0.10.0", "0.9.9", true)]   // numbers, not text
    [InlineData("1.0", "0.9.9", true)]
    [InlineData("v0.1.0", "0.1.0", false)]
    [InlineData("0.1.0", "0.1.0+3f2a9c1", false)] // a build's own suffix does not count
    [InlineData("0.0.9", "0.1.0", false)]
    [InlineData("nightly", "0.1.0", false)]
    [InlineData("", "0.1.0", false)]
    public void A_release_is_newer_only_by_its_numbers(string release, string running, bool newer) =>
        Assert.Equal(newer, Updates.IsNewer(release, running));

    [Fact]
    public void The_answer_from_github_gives_the_version_and_the_page()
    {
        const string Json = """{"tag_name":"v0.2.0","html_url":"https://github.com/borexola/MouseTray/releases/tag/v0.2.0","draft":false,"prerelease":false,"assets":[]}""";
        Assert.Equal(new UpdateInfo("0.2.0", "https://github.com/borexola/MouseTray/releases/tag/v0.2.0"), Updates.FromJson(Json, "0.1.0"));
        Assert.Null(Updates.FromJson(Json, "0.2.0"));
        Assert.Null(Updates.FromJson(Json, "0.3.0"));
    }

    [Theory]
    [InlineData("""{"tag_name":"v9.0.0","html_url":"https://github.com/borexola/MouseTray/releases/tag/v9.0.0","prerelease":true}""")]
    [InlineData("""{"tag_name":"v9.0.0","html_url":"https://github.com/borexola/MouseTray/releases/tag/v9.0.0","draft":true}""")]
    [InlineData("""{"message":"Not Found"}""")]
    [InlineData("""[1,2,3]""")]
    [InlineData("not json at all")]
    public void Drafts_previews_and_bad_answers_give_nothing(string json) => Assert.Null(Updates.FromJson(json, "0.1.0"));

    [Fact]
    public void An_address_that_is_not_this_projects_is_replaced()
    {
        var info = Updates.FromJson("""{"tag_name":"v9.0.0","html_url":"https://example.com/get-it"}""", "0.1.0");
        Assert.Equal(Updates.ReleasesPage, info!.Url);
    }

    [Fact]
    public void What_a_check_found_is_kept_until_the_program_is_that_new_and_announced_once()
    {
        Assert.Null(Updates.Known("0.1.0", _file)); // no file yet
        var found = new UpdateInfo("0.2.0", "https://github.com/borexola/MouseTray/releases/tag/v0.2.0");
        Updates.Save(found, _file);
        Assert.Equal(found, Updates.Known("0.1.0", _file));
        Assert.Null(Updates.Known("0.2.0", _file)); // after updating, nothing to say

        Assert.True(Updates.TakeNotice(found, _file));
        Assert.False(Updates.TakeNotice(found, _file));
        Updates.Save(found, _file); // the next day's check finds the same release
        Assert.False(Updates.TakeNotice(found, _file));
        Assert.True(Updates.TakeNotice(found with { Version = "0.3.0" }, _file));

        Updates.Save(null, _file);
        Assert.Null(Updates.Known("0.1.0", _file));
    }
}

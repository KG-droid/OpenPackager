using System.Net;
using OpenPackager.Core.Services;
using Xunit;

namespace OpenPackager.Tests;

public sealed class UpdateCheckTests
{
    private const string Page = $"https://github.com/{UpdateCheck.Repository}/releases/tag/";

    private sealed class GitHub(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Asked { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request;
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task Finds_the_latest_release()
    {
        var token = TestContext.Current.CancellationToken;
        var server = new GitHub(HttpStatusCode.OK, $$"""{"tag_name":"v1.10.0","html_url":"{{Page}}v1.10.0","prerelease":false}""");
        var found = await UpdateCheck.FindLatestAsync(server, token);
        Assert.Equal(new Version(1, 10, 0), found!.Version);
        Assert.True(found.Version > new Version(1, 9, 0));
        Assert.Equal("OpenPackager", server.Asked!.Headers.UserAgent.ToString());
        Assert.Null(await UpdateCheck.FindLatestAsync(new GitHub(HttpStatusCode.NotFound, "{}"), token));
        foreach (var bad in new[] { new GitHub(HttpStatusCode.Forbidden, "{}"), new GitHub(HttpStatusCode.OK, "<html>"), new GitHub(HttpStatusCode.OK, "[]"), new GitHub(HttpStatusCode.OK, "{}") })
            await Assert.ThrowsAsync<HttpRequestException>(() => UpdateCheck.FindLatestAsync(bad, token));
    }

    [Theory]
    [InlineData("1.2", Page + "1.2", "1.2.0")]
    [InlineData("V1.2.3", Page + "V1.2.3", "1.2.3")]
    [InlineData("v2.0.0-beta", Page + "x", null)]
    [InlineData("v2.0.0", "https://example.com/v2.0.0", null)]
    [InlineData(null, null, null)]
    public void Only_accepts_versions_with_a_page_of_ours(string? tag, string? url, string? version) => Assert.Equal(version, UpdateCheck.Read(tag, url)?.Version.ToString());
}

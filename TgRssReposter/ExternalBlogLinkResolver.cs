using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TgRssReposter;

/// <summary>
/// devblogs.microsoft.com re-publishes posts from external blogs (VS Code, GitHub, ...) under
/// /external-blogs/ (formerly /vscode-blog/), but the links it puts into RSS don't lead to the post:
/// they return 404 or redirect to the devblogs home page. This class replaces such links with the
/// original ones: first from the "Read the full article" link in the item's content, then from the
/// VS Code feed (matching posts by title), then from the release notes URL pattern.
/// </summary>
public static partial class ExternalBlogLinkResolver
{
    private const string DevBlogsHost = "devblogs.microsoft.com";
    private const string VsCodeFeedUrl = "https://code.visualstudio.com/feed.xml";
    private static readonly string[] BrokenPathPrefixes = ["/external-blogs/", "/vscode-blog/"];
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";
    private static readonly HttpClient HttpClient = new();
    private static Dictionary<string, string>? _vsCodeLinksByTitle;

    public static async Task<Post> Resolve(Post post, string? content)
    {
        if (!IsMirrorLink(post.Link))
        {
            return post;
        }

        var contentLink = FindExternalLink(content);
        if (contentLink != null)
        {
            return post.WithLink(contentLink);
        }

        var links = await LoadVsCodeLinks();
        if (links.TryGetValue(Normalize(post.Title), out var link))
        {
            return post.WithLink(link);
        }

        // Release notes have a predictable URL even if the post is not in the VS Code feed (yet or anymore).
        var match = ReleaseTitleRegex().Match(post.Title);
        if (match.Success)
        {
            return post.WithLink(
                $"https://code.visualstudio.com/updates/v{match.Groups[1].Value}_{match.Groups[2].Value}");
        }

        Console.WriteLine($"can't resolve external blog link for '{post.Title}', keeping '{post.Link}'");
        return post;
    }

    public static bool IsMirrorLink(string link)
    {
        return Uri.TryCreate(link, UriKind.Absolute, out var uri) &&
               uri.Host.Equals(DevBlogsHost, StringComparison.OrdinalIgnoreCase) &&
               BrokenPathPrefixes.Any(prefix =>
                   uri.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The content of such items is a short summary plus a "Read the full article" link to the original post.
    /// Takes that link, or the last http(s) link that leads outside devblogs.
    /// </summary>
    private static string? FindExternalLink(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        string? fallback = null;
        foreach (Match match in AnchorRegex().Matches(content))
        {
            var href = WebUtility.HtmlDecode(match.Groups["href"].Value).Trim();
            if (!Uri.TryCreate(href, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
                uri.Host.Equals(DevBlogsHost, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = WebUtility.HtmlDecode(TagRegex().Replace(match.Groups["text"].Value, ""));
            if (text.Contains("Read the full article", StringComparison.OrdinalIgnoreCase))
            {
                return uri.AbsoluteUri;
            }

            fallback = uri.AbsoluteUri;
        }

        return fallback;
    }

    private static async Task<Dictionary<string, string>> LoadVsCodeLinks()
    {
        if (_vsCodeLinksByTitle != null)
        {
            return _vsCodeLinksByTitle;
        }

        _vsCodeLinksByTitle = new Dictionary<string, string>();
        try
        {
            await using var stream = await HttpClient.GetStreamAsync(VsCodeFeedUrl);
            var doc = await XDocument.LoadAsync(stream, LoadOptions.None, CancellationToken.None);
            foreach (var entry in doc.Descendants(Atom + "entry"))
            {
                var title = entry.Element(Atom + "title")?.Value;
                var href = entry.Elements(Atom + "link")
                    .FirstOrDefault(l => (string?)l.Attribute("rel") is null or "alternate")
                    ?.Attribute("href")?.Value;
                if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(href))
                {
                    _vsCodeLinksByTitle.TryAdd(Normalize(title), href);
                }
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"can't load VS Code feed: {e.Message}");
        }

        return _vsCodeLinksByTitle;
    }

    private static string Normalize(string title)
    {
        var normalized = title.Replace('’', '\'').Replace('‘', '\'')
            .Replace('“', '"').Replace('”', '"');
        return WhitespaceRegex().Replace(normalized, " ").Trim().ToLowerInvariant();
    }

    [GeneratedRegex(@"^\s*Visual Studio Code (\d+)\.(\d+)\b")]
    private static partial Regex ReleaseTitleRegex();

    [GeneratedRegex("""<a\s[^>]*?href\s*=\s*["'](?<href>[^"']+)["'][^>]*>(?<text>.*?)</a>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AnchorRegex();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}

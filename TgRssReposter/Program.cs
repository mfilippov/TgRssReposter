using System.Globalization;
using System.Xml;

namespace TgRssReposter;

public static class Program
{
    private static readonly string FeedUrl = Environment.GetEnvironmentVariable("FEED_URL") ?? "";
    private static readonly string StorageFile = Environment.GetEnvironmentVariable("STORAGE_FILE") ?? "";
    private static readonly string ApiToken = Environment.GetEnvironmentVariable("API_TOKEN") ?? "";
    private static readonly string ChannelId = Environment.GetEnvironmentVariable("CHANNEL_ID") ?? "";
    private static readonly string? RHash = Environment.GetEnvironmentVariable("RHASH");

    public static async Task Main()
    {
        if (string.IsNullOrEmpty(FeedUrl))
        {
            throw new Exception("please set 'FEED_URL' environment variable");
        }

        if (string.IsNullOrEmpty(StorageFile))
        {
            throw new Exception("please set 'STORAGE_FILE' environment variable");
        }

        if (string.IsNullOrEmpty(ApiToken))
        {
            throw new Exception("please set 'API_TOKEN' environment variable");
        }

        if (string.IsNullOrEmpty(ChannelId))
        {
            throw new Exception("please set 'CHANNEL_ID' environment variable");
        }

        var telegram = new Telegram(ApiToken, ChannelId, RHash);
        var storage = new Storage(StorageFile);
        await storage.Load();
        var postsFromFeed = new List<(Post Post, string? Content)>();
        using var reader =
            XmlReader.Create(FeedUrl, new XmlReaderSettings { Async = true });
        while (await reader.ReadAsync())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.Name != "item")
            {
                continue;
            }
            string? title = null;
            string? link = null;
            DateTime? pubDate = null;
            string? content = null;
            // Read the whole item: content:encoded usually comes after title, link and pubDate.
            while (await reader.ReadAsync() &&
                   !(reader.NodeType == XmlNodeType.EndElement && reader.Name == "item"))
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    switch (reader.Name)
                    {
                        case "title":
                            await reader.ReadAsync();
                            if (reader.NodeType != XmlNodeType.Text)
                            {
                                throw new Exception(
                                    $"unexpected node type: '{reader.NodeType}' after 'title' element");
                            }

                            title = reader.Value;
                            break;
                        case "link":
                            await reader.ReadAsync();
                            if (reader.NodeType != XmlNodeType.Text)
                            {
                                throw new Exception(
                                    $"unexpected node type: '{reader.NodeType}' after 'link' element");
                            }

                            link = reader.Value;
                            break;
                        case "pubDate":
                            await reader.ReadAsync();
                            if (reader.NodeType != XmlNodeType.Text)
                            {
                                throw new Exception(
                                    $"unexpected node type: '{reader.NodeType}' after 'pubDate' element");
                            }

                            pubDate = DateTime.Parse(reader.Value, CultureInfo.InvariantCulture);
                            break;
                        case "content:encoded":
                            await reader.ReadAsync();
                            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                            {
                                content = reader.Value;
                            }

                            break;
                    }
                }
            }

            if (title == null)
            {
                throw new Exception("'title' can't be null");
            }

            if (link == null)
            {
                throw new Exception("'link' can't be null");
            }

            if (!pubDate.HasValue)
            {
                throw new Exception("'pubDate' can't be null");
            }

            postsFromFeed.Add((new Post(title, link, pubDate.Value), content));
        }

        foreach (var (post, content) in postsFromFeed.Where(item => !storage.IsPublished(item.Post))
                     .OrderBy(item => item.Post.PubDate))
        {
            // devblogs mirrors the same external post several times (e.g. under /vscode-blog/ and /external-blogs/).
            if (ExternalBlogLinkResolver.IsMirrorLink(post.Link) &&
                storage.HasPost(published => published.Title == post.Title &&
                                             published.PubDate == post.PubDate &&
                                             ExternalBlogLinkResolver.IsMirrorLink(published.Link)))
            {
                Console.WriteLine($"skipping duplicate of an already published post: '{post.Title}' ({post.Link})");
                await storage.RegisterPublishedPost(post);
                continue;
            }

            // Storage keeps the post exactly as it came from the feed, so link fixes don't cause reposts.
            await telegram.PublishPost(await ExternalBlogLinkResolver.Resolve(post, content));
            await storage.RegisterPublishedPost(post);
        }

        Console.WriteLine("OK");
    }
}
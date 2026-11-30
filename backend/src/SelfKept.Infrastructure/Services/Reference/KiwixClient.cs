using System.Net;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Options;

namespace SelfKept.Infrastructure.Services.Reference;

/// <summary>One search result: the article's title and its name in the book (decoded, underscores for spaces).</summary>
public sealed record KiwixHit(string Title, string Article);

/// <summary>An article page: its name after any redirect, its title, and its HTML.</summary>
public sealed record KiwixArticle(string Article, string Title, string Html);

/// <summary>
/// The only code that talks to kiwix-serve. It reaches Kiwix:BaseUrl and nothing else: redirects
/// are followed by hand and only inside the same book. Tests use a fake.
/// </summary>
public interface IKiwixClient
{
  /// <summary>Full-text search of the book. An empty list when nothing matches.</summary>
  Task<IReadOnlyList<KiwixHit>> SearchAsync(string pattern, int count, CancellationToken ct);

  /// <summary>One article by name, or null when the book has no such article.</summary>
  Task<KiwixArticle?> GetArticleAsync(string article, CancellationToken ct);
}

public sealed class KiwixClient : IKiwixClient
{
  public const string HttpClientName = "kiwix";

  /// <summary>The lead of an article is near the top; the rest of a long page is not read.</summary>
  public const int MaxPageChars = 400_000;

  private const int MaxRedirects = 3;

  private readonly IHttpClientFactory _http;
  private readonly IOptionsMonitor<KiwixOptions> _options;

  public KiwixClient(IHttpClientFactory http, IOptionsMonitor<KiwixOptions> options)
  {
    _http = http;
    _options = options;
  }

  private (Uri Root, string Book) Target()
  {
    var o = _options.CurrentValue;
    return (new Uri(o.BaseUrl.Trim().TrimEnd('/') + "/"), o.Book.Trim());
  }

  public async Task<IReadOnlyList<KiwixHit>> SearchAsync(string pattern, int count, CancellationToken ct)
  {
    var (root, book) = Target();
    var uri = new Uri(root, $"search?books.name={Uri.EscapeDataString(book)}&pattern={Uri.EscapeDataString(pattern)}&format=xml&pageLength={Math.Clamp(count, 1, 25)}");
    using var response = await _http.CreateClient(HttpClientName).GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
    if (response.StatusCode == HttpStatusCode.NotFound) return [];
    response.EnsureSuccessStatusCode();
    return ParseSearch(await ReadCappedAsync(response, ct), book);
  }

  public async Task<KiwixArticle?> GetArticleAsync(string article, CancellationToken ct)
  {
    var (root, book) = Target();
    var prefix = new Uri(root, $"content/{Uri.EscapeDataString(book)}/");
    var uri = new Uri(prefix, EscapeArticle(article));
    var client = _http.CreateClient(HttpClientName);
    for (var hop = 0; hop <= MaxRedirects; hop++)
    {
      using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
      var status = (int)response.StatusCode;
      if (status is >= 300 and < 400)
      {
        var location = response.Headers.Location;
        if (location == null) return null;
        var next = location.IsAbsoluteUri ? location : new Uri(uri, location);
        // Only inside the same book on the same server: no other host is ever contacted.
        if (!next.AbsoluteUri.StartsWith(prefix.AbsoluteUri, StringComparison.Ordinal)) return null;
        uri = next;
        continue;
      }
      if (response.StatusCode == HttpStatusCode.NotFound) return null;
      response.EnsureSuccessStatusCode();
      var html = await ReadCappedAsync(response, ct);
      var name = Uri.UnescapeDataString(uri.AbsoluteUri[prefix.AbsoluteUri.Length..]);
      return new KiwixArticle(name, WikiMedLead.Title(html) ?? name.Replace('_', ' '), html);
    }
    return null;
  }

  /// <summary>An article name as it goes in a /content/ path: spaces as underscores, every other unsafe character escaped.</summary>
  public static string EscapeArticle(string article) => Uri.EscapeDataString(article.Trim().Replace(' ', '_'));

  /// <summary>
  /// Search results from kiwix-serve's RSS: each item's title and the article named by its link
  /// (/content/{book}/{article}). Items from another book are skipped.
  /// </summary>
  public static IReadOnlyList<KiwixHit> ParseSearch(string xml, string book)
  {
    XDocument doc;
    try
    {
      doc = XDocument.Parse(xml);
    }
    catch (System.Xml.XmlException)
    {
      return [];
    }
    var marker = "/content/" + book + "/";
    var hits = new List<KiwixHit>();
    foreach (var item in doc.Descendants("item"))
    {
      var title = (item.Element("title")?.Value ?? string.Empty).Trim();
      var link = (item.Element("link")?.Value ?? string.Empty).Trim();
      var at = link.IndexOf(marker, StringComparison.Ordinal);
      if (title.Length == 0 || at < 0) continue;
      var article = Uri.UnescapeDataString(link[(at + marker.Length)..]);
      if (article.Length > 0) hits.Add(new KiwixHit(title, article));
    }
    return hits;
  }

  private static async Task<string> ReadCappedAsync(HttpResponseMessage response, CancellationToken ct)
  {
    await using var stream = await response.Content.ReadAsStreamAsync(ct);
    using var reader = new StreamReader(stream, Encoding.UTF8);
    var buffer = new char[MaxPageChars];
    var read = 0;
    while (read < buffer.Length)
    {
      var n = await reader.ReadAsync(buffer.AsMemory(read), ct);
      if (n == 0) break;
      read += n;
    }
    return new string(buffer, 0, read);
  }
}

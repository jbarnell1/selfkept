namespace SelfKept.Infrastructure.Services.Reference;

/// <summary>
/// The Kiwix: section (docs/wikimed-design.md). Off by default: nothing is called until the owner
/// points the app at a kiwix-serve they run and names the WikiMed book in it.
/// </summary>
public sealed class KiwixOptions
{
  public const string SectionName = "Kiwix";

  /// <summary>Where the server reaches kiwix-serve, for example http://kiwix:8080. Empty means off.</summary>
  public string BaseUrl { get; set; } = string.Empty;

  /// <summary>
  /// The book's content id: the ZIM file name without .zim, for example mdwiki_en_all_maxi_2025-11.
  /// It is the last part of the book's /content/ address, not the catalog name.
  /// </summary>
  public string Book { get; set; } = string.Empty;

  /// <summary>
  /// The same kiwix-serve as the phones reach it, for example https://box.tailnet.ts.net:10112.
  /// Links point there. Empty shows the article title without a link.
  /// </summary>
  public string PublicUrl { get; set; } = string.Empty;

  /// <summary>The longest one lookup may take, all its requests together. A chat reply waits on it.</summary>
  public int TimeoutSeconds { get; set; } = 4;

  public bool IsUsable =>
    Uri.TryCreate(BaseUrl.Trim(), UriKind.Absolute, out var uri)
    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
    && IsSafeBook(Book);

  /// <summary>A content id is letters, digits, dots, dashes and underscores; anything else is refused.</summary>
  public static bool IsSafeBook(string? book) =>
    !string.IsNullOrWhiteSpace(book) && book.Trim().All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

  /// <summary>The public address of an article, or null without a usable Kiwix:PublicUrl.</summary>
  public string? PublicLink(string article)
  {
    if (!Uri.TryCreate(PublicUrl.Trim(), UriKind.Absolute, out var root)) return null;
    if (root.Scheme != Uri.UriSchemeHttp && root.Scheme != Uri.UriSchemeHttps) return null;
    return root.AbsoluteUri.TrimEnd('/') + "/content/" + Uri.EscapeDataString(Book.Trim()) + "/" + KiwixClient.EscapeArticle(article);
  }
}

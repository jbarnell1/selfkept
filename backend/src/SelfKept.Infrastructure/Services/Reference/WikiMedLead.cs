using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace SelfKept.Infrastructure.Services.Reference;

/// <summary>
/// The lead of a WikiMed article as plain text: the paragraphs before the first heading, without
/// citation marks, styles or tables, cut at a sentence end. Pure.
/// </summary>
public static partial class WikiMedLead
{
  public const int DefaultMaxChars = 600;

  public static string? Title(string html)
  {
    var match = TitleTag().Match(html);
    if (!match.Success) return null;
    var title = Clean(match.Groups[1].Value);
    return title.Length == 0 ? null : title;
  }

  public static string Excerpt(string html, int maxChars = DefaultMaxChars)
  {
    var lead = html;
    var start = lead.IndexOf("data-mw-section-id=\"0\"", StringComparison.Ordinal);
    if (start >= 0) lead = lead[start..];
    var end = SectionAfterLead().Match(lead);
    if (end.Success) lead = lead[..end.Index];
    lead = Unwanted().Replace(lead, " ");

    var text = new StringBuilder();
    foreach (Match p in Paragraph().Matches(lead))
    {
      var line = Clean(p.Groups[1].Value);
      if (line.Length < 20) continue;
      if (text.Length > 0) text.Append(' ');
      text.Append(line);
      if (text.Length >= maxChars) break;
    }
    return Cut(text.ToString(), maxChars);
  }

  /// <summary>At most maxChars, ending at the last sentence end inside the limit, else at a word.</summary>
  public static string Cut(string text, int maxChars)
  {
    if (text.Length <= maxChars) return text;
    var head = text[..maxChars];
    var stop = head.LastIndexOf(". ", StringComparison.Ordinal);
    if (stop >= maxChars / 3) return head[..(stop + 1)];
    var space = head.LastIndexOf(' ');
    return (space > 0 ? head[..space] : head).TrimEnd(',', ';', ':') + "...";
  }

  private static string Clean(string fragment)
  {
    var text = WebUtility.HtmlDecode(Tag().Replace(fragment, string.Empty));
    text = Citation().Replace(text, string.Empty);
    // The guard rewrites dashes from the model; text the model reads has none to copy.
    text = text.Replace((char)0x2014, ',').Replace((char)0x2013, '-');
    return Spaces().Replace(text, " ").Replace(" ,", ",").Replace(" .", ".").Trim();
  }

  [GeneratedRegex(@"<title>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
  private static partial Regex TitleTag();

  [GeneratedRegex(@"<section\b[^>]*data-mw-section-id=""[1-9]|<h2\b", RegexOptions.IgnoreCase)]
  private static partial Regex SectionAfterLead();

  [GeneratedRegex(@"<(style|script|sup|table|figure)\b.*?</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
  private static partial Regex Unwanted();

  [GeneratedRegex(@"<p\b[^>]*>(.*?)</p>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
  private static partial Regex Paragraph();

  [GeneratedRegex(@"<[^>]+>")]
  private static partial Regex Tag();

  [GeneratedRegex(@"\[(?:\d+|note \d+|citation needed)\]", RegexOptions.IgnoreCase)]
  private static partial Regex Citation();

  [GeneratedRegex(@"\s+")]
  private static partial Regex Spaces();
}

using SelfKept.Core.DTOs;

namespace SelfKept.Core.Interfaces;

/// <summary>A WikiMed article chosen for a chat question: its title, its name in the book, and the lead text the model may read.</summary>
public sealed record WikiMedMatch(string Title, string Article, string Excerpt);

/// <summary>
/// WikiMed, the offline medical encyclopedia, served by kiwix-serve on the owner's network
/// (docs/wikimed-design.md). Code chooses the article; the model never searches. Off unless
/// Kiwix:BaseUrl and Kiwix:Book are set. Every lookup returns null when it is off, when nothing
/// fits, or when the library cannot be reached, so a reply or a card never fails because of it.
/// </summary>
public interface IWikiMed
{
  bool Enabled { get; }

  /// <summary>The article a health question is about, with a short lead excerpt, or null.</summary>
  Task<WikiMedMatch?> ForQuestionAsync(string question, CancellationToken ct = default);

  /// <summary>
  /// A known article by name, for a follow-up on the last reply's topic. With more, the excerpt is
  /// the longer lead. Null when it is off, the article is gone or the library cannot be reached.
  /// </summary>
  Task<WikiMedMatch?> ForArticleAsync(string article, bool more = false, CancellationToken ct = default);

  /// <summary>The "Learn more" article for an insight's kind and metrics, or null.</summary>
  Task<ReferenceDto?> ForInsightAsync(string kind, IReadOnlyList<string> metrics, CancellationToken ct = default);

  /// <summary>The link a person opens for an article: the title, and the address under Kiwix:PublicUrl or null.</summary>
  ReferenceDto Link(string title, string article);
}

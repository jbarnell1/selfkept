using Microsoft.Extensions.Options;
using SelfKept.Core.DTOs;
using SelfKept.Core.Interfaces;
using SelfKept.Infrastructure.Services.Reference;

namespace SelfKept.UnitTests.Reference;

/// <summary>kiwix-serve without the network: a set of articles by name and search results by pattern.</summary>
public sealed class FakeKiwixClient : IKiwixClient
{
  public Dictionary<string, KiwixArticle> Articles { get; } = new(StringComparer.Ordinal);
  public Dictionary<string, List<KiwixHit>> Searches { get; } = new(StringComparer.OrdinalIgnoreCase);
  public List<string> Requests { get; } = [];
  public Exception? Failure { get; set; }

  /// <summary>An article whose page has a lead paragraph, the way kiwix-serve sends one.</summary>
  public FakeKiwixClient With(string article, string title, string lead)
  {
    Articles[article] = new KiwixArticle(article, title, Page(title, lead));
    return this;
  }

  public static string Page(string title, string lead) =>
    $"<html><head><title>{title}</title></head><body><section data-mw-section-id=\"0\"><p>{lead}<sup>[1]</sup></p></section>" +
    "<section data-mw-section-id=\"1\"><h2>Signs</h2><p>Later text the excerpt must not reach, with 400 mg in it.</p></section></body></html>";

  public Task<IReadOnlyList<KiwixHit>> SearchAsync(string pattern, int count, CancellationToken ct)
  {
    Requests.Add("search:" + pattern);
    if (Failure != null) throw Failure;
    return Task.FromResult<IReadOnlyList<KiwixHit>>(Searches.TryGetValue(pattern, out var hits) ? hits.Take(count).ToList() : []);
  }

  public Task<KiwixArticle?> GetArticleAsync(string article, CancellationToken ct)
  {
    Requests.Add("article:" + article);
    if (Failure != null) throw Failure;
    return Task.FromResult(Articles.TryGetValue(article, out var found) ? found : null);
  }
}

/// <summary>WikiMed not set up, the default for a self-hoster.</summary>
public sealed class OffWikiMed : IWikiMed
{
  public bool Enabled => false;
  public Task<WikiMedMatch?> ForQuestionAsync(string question, CancellationToken ct = default) => Task.FromResult<WikiMedMatch?>(null);
  public Task<WikiMedMatch?> ForArticleAsync(string article, bool more = false, CancellationToken ct = default) => Task.FromResult<WikiMedMatch?>(null);
  public Task<ReferenceDto?> ForInsightAsync(string kind, IReadOnlyList<string> metrics, CancellationToken ct = default) => Task.FromResult<ReferenceDto?>(null);
  public ReferenceDto Link(string title, string article) => new(WikiMedLibrary.SourceName, title, null);
}

public sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
{
  public T CurrentValue { get; set; } = value;
  public T Get(string? name) => CurrentValue;
  public IDisposable? OnChange(Action<T, string?> listener) => null;
}

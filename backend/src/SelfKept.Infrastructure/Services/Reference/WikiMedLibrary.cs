using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SelfKept.Core.DTOs;
using SelfKept.Core.Interfaces;

namespace SelfKept.Infrastructure.Services.Reference;

/// <summary>
/// WikiMed through kiwix-serve (docs/wikimed-design.md). Code picks the article: for a chat
/// question, the longest run of its words that is an article title, then a search whose top
/// results must have their title in the question; for an insight, the reviewed topic map.
/// Answers are cached for a few hours, misses too. When kiwix-serve fails, it is left alone for
/// a minute, so a reply never waits on a library that is down. Question text is never logged.
/// </summary>
public sealed class WikiMedLibrary : IWikiMed
{
  public const string SourceName = "WikiMed";
  public const int SearchCount = 5;
  public const int MaxCacheEntries = 2000;
  public static readonly TimeSpan CacheFor = TimeSpan.FromHours(6);
  public static readonly TimeSpan PauseAfterFailure = TimeSpan.FromMinutes(1);

  private sealed record Found(string Title, string Article, string Excerpt, string More);

  private readonly IKiwixClient _client;
  private readonly IOptionsMonitor<KiwixOptions> _options;
  private readonly TimeProvider _clock;
  private readonly ILogger<WikiMedLibrary> _logger;
  private readonly ConcurrentDictionary<string, (Found? Value, DateTimeOffset Until)> _articles = new(StringComparer.OrdinalIgnoreCase);
  private readonly ConcurrentDictionary<string, (Found? Value, DateTimeOffset Until)> _searches = new(StringComparer.OrdinalIgnoreCase);
  private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;

  public WikiMedLibrary(IKiwixClient client, IOptionsMonitor<KiwixOptions> options, TimeProvider clock, ILogger<WikiMedLibrary> logger)
  {
    _client = client;
    _options = options;
    _clock = clock;
    _logger = logger;
  }

  public bool Enabled => _options.CurrentValue.IsUsable;

  public async Task<WikiMedMatch?> ForQuestionAsync(string question, CancellationToken ct = default)
  {
    if (!Enabled || !WikiMedQuestion.IsCandidate(question)) return null;
    var found = await WithDeadlineAsync(async token =>
    {
      foreach (var title in WikiMedQuestion.Candidates(question))
      {
        // A page with no lead text (a list or a disambiguation page) is no answer.
        var article = await ArticleAsync(title, token);
        if (article is { Excerpt.Length: > 0 }) return article;
      }
      var pattern = WikiMedQuestion.SearchPattern(question);
      return pattern.Length == 0 ? null : await SearchAsync(pattern, hit => WikiMedQuestion.TitleInText(hit.Title, question), token);
    }, ct);
    return found == null || found.Excerpt.Length == 0 ? null : new WikiMedMatch(found.Title, found.Article, found.Excerpt);
  }

  public async Task<WikiMedMatch?> ForArticleAsync(string article, bool more = false, CancellationToken ct = default)
  {
    if (!Enabled || string.IsNullOrWhiteSpace(article)) return null;
    var found = await WithDeadlineAsync(token => ArticleAsync(article, token), ct);
    if (found == null || found.Excerpt.Length == 0) return null;
    return new WikiMedMatch(found.Title, found.Article, more && found.More.Length > 0 ? found.More : found.Excerpt);
  }

  public async Task<ReferenceDto?> ForInsightAsync(string kind, IReadOnlyList<string> metrics, CancellationToken ct = default)
  {
    if (!Enabled) return null;
    var (title, searchFor) = WikiMedTopics.For(kind, metrics);
    if (title == null && searchFor == null) return null;
    var found = await WithDeadlineAsync(async token =>
    {
      var article = title == null ? null : await ArticleAsync(title, token);
      if (article == null && searchFor != null)
      {
        article = await SearchAsync(searchFor, hit => WikiMedQuestion.TitleInText(hit.Title, searchFor), token);
      }
      return article;
    }, ct);
    return found == null ? null : Link(found.Title, found.Article);
  }

  public ReferenceDto Link(string title, string article) =>
    new(SourceName, title, _options.CurrentValue.PublicLink(article));

  private async Task<Found?> WithDeadlineAsync(Func<CancellationToken, Task<Found?>> lookup, CancellationToken ct)
  {
    if (_clock.GetUtcNow() < _pausedUntil) return null;
    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
    deadline.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.CurrentValue.TimeoutSeconds, 1, 30)));
    try
    {
      return await lookup(deadline.Token);
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
      throw;
    }
    catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
    {
      _pausedUntil = _clock.GetUtcNow() + PauseAfterFailure;
      _logger.LogWarning("WikiMed lookup failed, pausing for a minute: {Error}", ex is OperationCanceledException ? "timeout" : ex.GetType().Name);
      return null;
    }
  }

  private async Task<Found?> ArticleAsync(string title, CancellationToken ct)
  {
    var key = title.Trim().Replace(' ', '_');
    if (TryCached(_articles, key, out var cached)) return cached;
    var page = await _client.GetArticleAsync(key, ct);
    var found = page == null ? null : new Found(page.Title, page.Article, WikiMedLead.Excerpt(page.Html), WikiMedLead.Excerpt(page.Html, WikiMedLead.MoreMaxChars, leadOnly: false));
    Remember(_articles, key, found);
    return found;
  }

  private async Task<Found?> SearchAsync(string pattern, Func<KiwixHit, bool> accept, CancellationToken ct)
  {
    if (TryCached(_searches, pattern, out var cached)) return cached;
    Found? found = null;
    foreach (var hit in (await _client.SearchAsync(pattern, SearchCount, ct)).Where(accept))
    {
      found = await ArticleAsync(hit.Article, ct);
      if (found != null) break;
    }
    Remember(_searches, pattern, found);
    return found;
  }

  private bool TryCached(ConcurrentDictionary<string, (Found? Value, DateTimeOffset Until)> cache, string key, out Found? value)
  {
    if (cache.TryGetValue(key, out var entry) && entry.Until > _clock.GetUtcNow())
    {
      value = entry.Value;
      return true;
    }
    value = null;
    return false;
  }

  private void Remember(ConcurrentDictionary<string, (Found? Value, DateTimeOffset Until)> cache, string key, Found? value)
  {
    if (cache.Count >= MaxCacheEntries) cache.Clear();
    cache[key] = (value, _clock.GetUtcNow() + CacheFor);
  }
}

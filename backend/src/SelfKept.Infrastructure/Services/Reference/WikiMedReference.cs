using System.Text.Json;
using SelfKept.Core.DTOs;
using SelfKept.Core.Interfaces;

namespace SelfKept.Infrastructure.Services.Reference;

/// <summary>
/// The WikiMed article on a stored reply: its title and name in the book, as encrypted JSON in the
/// message meta. The address is not stored; it is built from Kiwix:PublicUrl when the message is read.
/// </summary>
public static class WikiMedReference
{
  public sealed record Stored(string Title, string Article);

  private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

  public static string Encode(WikiMedMatch match, IEncryptionService encryption) =>
    encryption.Encrypt(JsonSerializer.Serialize(new Stored(match.Title, match.Article), Json));

  /// <summary>Null when there is nothing stored or it cannot be read.</summary>
  public static Stored? Decode(string? cipher, IEncryptionService encryption)
  {
    if (string.IsNullOrEmpty(cipher)) return null;
    var json = encryption.TryDecrypt(cipher);
    if (string.IsNullOrEmpty(json)) return null;
    try
    {
      var stored = JsonSerializer.Deserialize<Stored>(json, Json);
      return stored is { Title.Length: > 0, Article.Length: > 0 } ? stored : null;
    }
    catch (JsonException)
    {
      return null;
    }
  }

  /// <summary>Each insight with its "Learn more" article, in the same order. Unchanged when WikiMed is off.</summary>
  public static async Task<IReadOnlyList<InsightDto>> WithLearnMoreAsync(this IWikiMed wikimed, IReadOnlyList<InsightDto> insights, CancellationToken ct)
  {
    if (!wikimed.Enabled || insights.Count == 0) return insights;
    var result = new List<InsightDto>(insights.Count);
    foreach (var insight in insights)
    {
      result.Add(insight with { LearnMore = await wikimed.ForInsightAsync(insight.Kind, insight.Metrics, ct) });
    }
    return result;
  }
}

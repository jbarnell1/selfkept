using System.Text.Json;
using SelfKept.Core.DTOs;

namespace SelfKept.Infrastructure.Services.Assistant;

/// <summary>
/// The meta JSON on a message: what it saved (ids, kinds and tags only), whether that was undone,
/// the check-in topic it answered, why a reply was replaced, on a cloud answer the id of its
/// lookup, on a message sent with a photo the photo's kind (never its description, which is
/// in the encrypted content), and on a reply to a health question the WikiMed article it was
/// given, encrypted like the content because a title says what was asked. Never free text.
/// </summary>
public sealed record AssistantMeta(
  IReadOnlyList<CaptureRefDto>? Captures = null,
  bool? Undone = null,
  string? Topic = null,
  string? Reason = null,
  Guid? LookupId = null,
  string? Photo = null,
  string? ReferenceCipher = null)
{
  public const string Journal = "journal";
  public const string Memory = "memory";
  public const string Mood = "mood";

  /// <summary>The reason on a reply that code wrote for a red flag (urgent care or crisis lines).</summary>
  public const string RedFlagReason = "red flag";

  private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
  {
    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
  };

  public string ToJson() => JsonSerializer.Serialize(this, Json);

  public static AssistantMeta From(string? json)
  {
    if (string.IsNullOrWhiteSpace(json)) return new AssistantMeta();
    try
    {
      return JsonSerializer.Deserialize<AssistantMeta>(json, Json) ?? new AssistantMeta();
    }
    catch (JsonException)
    {
      return new AssistantMeta();
    }
  }
}

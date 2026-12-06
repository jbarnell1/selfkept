using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using SelfKept.Core.DTOs;
using SelfKept.Core.Entities;
using SelfKept.Core.Exceptions;
using SelfKept.Core.Interfaces;
using SelfKept.Infrastructure.Services.Assistant.Lookup;
using SelfKept.Infrastructure.Services.Collect;
using SelfKept.Infrastructure.Services.Reference;

namespace SelfKept.Infrastructure.Services.Assistant;

/// <summary>
/// The in-app chat (docs/assistant-design.md). A message is saved, what it states is captured to
/// the day log at once (with Undo), a red-flag symptom is answered by code, and otherwise the
/// local model answers over the state brief. The reply streams sentence by sentence through the
/// guard; a reply that fails at the end is replaced. With the model off or unreachable the reply
/// is a template built from the brief, and the captures still happen. The done event carries the
/// cloud lookup offer when the person has the lookup on (docs/lookup-design.md). A health
/// question that is not a red flag is looked up in WikiMed by code when the owner set it up: the
/// model reads a short excerpt as background and the reply carries the article as a link
/// (docs/wikimed-design.md).
/// </summary>
public sealed class AssistantService : IAssistantService
{
  public const int ListLimit = 50;
  public const int HistoryTurns = 12;
  public const int MaxMessageLength = 2000;
  public const int MaxTitleLength = 80;
  public const int MaxPhotoDescriptionLength = 300;

  /// <summary>What a message sent with a photo and no words stands as.</summary>
  public const string PhotoQuestion = "What is in this photo?";

  /// <summary>The line before a photo's description in the stored message.</summary>
  public const string PhotoLinePrefix = "Photo: ";

  /// <summary>Added to the system prompt when the person's latest message came with a photo.</summary>
  public const string PhotoSystemLine =
    "The person's latest message came with a photo. You cannot see the photo: the line starting with \"Photo:\" is what it shows, as the home model described it. " +
    "Answer from that line and the brief, and do not claim to see anything more. " +
    "Repeat a number from the photo exactly as it is written there, with its unit. Do not convert it to another unit and do not do sums with it.";

  private const int AutoTitleLength = 60;

  private static readonly ChatOptions ReplyOptions = new(Temperature: 0.4, MaxTokens: 400);

  private readonly IAssistantRepository _repository;
  private readonly IPersonRepository _persons;
  private readonly IStateBriefBuilder _briefs;
  private readonly IJournalCapture _capture;
  private readonly CaptureSaver _saver;
  private readonly IJournalService _journal;
  private readonly IAiMemoryService _memory;
  private readonly ICheckinService _checkins;
  private readonly IReplyGuard _guard;
  private readonly IChatModel _model;
  private readonly IAiCallRepository _calls;
  private readonly ModelRewording _rewording;
  private readonly IEncryptionService _encryption;
  private readonly IAuditService _audit;
  private readonly ILookupService _lookup;
  private readonly ILookupRepository _lookups;
  private readonly IWikiMed _wikimed;
  private readonly TimeProvider _clock;
  private readonly ILogger<AssistantService> _logger;

  public AssistantService(
    IAssistantRepository repository,
    IPersonRepository persons,
    IStateBriefBuilder briefs,
    IJournalCapture capture,
    CaptureSaver saver,
    IJournalService journal,
    IAiMemoryService memory,
    ICheckinService checkins,
    IReplyGuard guard,
    IChatModel model,
    IAiCallRepository calls,
    ModelRewording rewording,
    IEncryptionService encryption,
    IAuditService audit,
    ILookupService lookup,
    ILookupRepository lookups,
    IWikiMed wikimed,
    TimeProvider clock,
    ILogger<AssistantService> logger)
  {
    _repository = repository;
    _persons = persons;
    _briefs = briefs;
    _capture = capture;
    _saver = saver;
    _journal = journal;
    _memory = memory;
    _checkins = checkins;
    _guard = guard;
    _model = model;
    _calls = calls;
    _rewording = rewording;
    _encryption = encryption;
    _audit = audit;
    _lookup = lookup;
    _lookups = lookups;
    _wikimed = wikimed;
    _clock = clock;
    _logger = logger;
  }

  public async Task<AssistantStatusDto> StatusAsync(CancellationToken ct = default)
  {
    if (!_model.Enabled) return new AssistantStatusDto(false, null, false);
    return new AssistantStatusDto(true, _model.ModelName, await _model.PingAsync(ct), _model.VisionEnabled);
  }

  public async Task<IReadOnlyList<ConversationSummaryDto>> ListAsync(Guid personId, CancellationToken ct = default) =>
    (await _repository.ListOwnConversationsAsync(personId, ListLimit, ct)).Select(Summary).ToList();

  public async Task<ConversationSummaryDto> CreateAsync(Actor actor, CreateConversationRequest request, CancellationToken ct = default)
  {
    var title = string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim();
    if (title is { Length: > MaxTitleLength }) throw new DomainValidationException($"A title is at most {MaxTitleLength} characters.");
    var now = _clock.GetUtcNow().UtcDateTime;
    var conversation = new AssistantConversation
    {
      Id = Guid.CreateVersion7(),
      PersonId = actor.PersonId,
      Kind = ConversationKinds.Chat,
      TitleCipher = title == null ? null : _encryption.Encrypt(title),
      CreatedAt = now,
      UpdatedAt = now,
    };
    await _repository.AddOwnConversationAsync(conversation, ct);
    await _audit.RecordAsync(new AuditEvent(AssistantAuditActions.ConversationCreated, actor.UserId, actor.HouseholdId,
      "assistant_conversation", conversation.Id.ToString(), IpAddress: actor.Info.IpAddress), ct);
    return Summary(conversation);
  }

  public async Task<ConversationDto?> GetAsync(Guid personId, Guid conversationId, CancellationToken ct = default)
  {
    var conversation = await _repository.GetOwnConversationAsync(personId, conversationId, ct);
    if (conversation == null) return null;
    var messages = await _repository.ListOwnMessagesAsync(personId, conversationId, 500, ct);
    // Cloud answers show their sources and a link to what was sent, while the lookup is kept.
    var lookupIds = messages.Where(m => m.Origin == MessageOrigins.Cloud)
      .Select(m => AssistantMeta.From(m.Meta).LookupId)
      .OfType<Guid>()
      .ToHashSet();
    var lookups = (await _lookups.ListOwnByIdsAsync(personId, lookupIds, ct)).ToDictionary(l => l.Id);
    var summary = Summary(conversation);
    return new ConversationDto(summary.Id, summary.Kind, summary.Title, summary.Day, summary.CreatedAt, summary.UpdatedAt,
      messages.Select(m => ToDto(m, _encryption, LookupOf(m, lookups), _wikimed)).ToList());
  }

  public async Task<bool> DeleteAsync(Actor actor, Guid conversationId, CancellationToken ct = default)
  {
    var conversation = await _repository.GetOwnConversationAsync(actor.PersonId, conversationId, ct);
    if (conversation == null) return false;
    await _repository.RemoveOwnConversationAsync(conversation, ct);
    await _audit.RecordAsync(new AuditEvent(AssistantAuditActions.ConversationDeleted, actor.UserId, actor.HouseholdId,
      "assistant_conversation", conversationId.ToString(), new { kind = conversation.Kind }, actor.Info.IpAddress), ct);
    return true;
  }

  public async Task<AssistantTurn?> BeginTurnAsync(Actor actor, Guid conversationId, string? text, MessagePhotoDto? photo = null, CancellationToken ct = default)
  {
    var typed = (text ?? string.Empty).Trim();
    var (photoKind, description) = CheckPhoto(photo);
    if (typed.Length == 0 && photoKind == null) throw new DomainValidationException("Say something first.");
    if (typed.Length > MaxMessageLength) throw new DomainValidationException($"A message is at most {MaxMessageLength} characters.");
    // The person's words; with a photo and no words, the question it stands for.
    var words = typed.Length > 0 ? typed : PhotoQuestion;
    var message = description == null ? words : words + "\n" + PhotoLinePrefix + description;

    var conversation = await _repository.GetOwnConversationAsync(actor.PersonId, conversationId, ct);
    if (conversation == null) return null;
    if (conversation.Kind == ConversationKinds.Checkin) throw new DomainValidationException("The evening check-in is answered through /api/assistant/checkin.");
    var person = await _persons.GetByIdAsync(actor.PersonId, ct)
      ?? throw new DomainValidationException("No person profile for this account.");
    var zone = DayBoundaries.Resolve(person.TimeZone);
    var now = _clock.GetUtcNow().UtcDateTime;

    // History first, so the message being answered is not in it twice.
    var history = await _repository.ListOwnMessagesAsync(actor.PersonId, conversationId, HistoryTurns, ct);

    var userMessage = new AssistantMessage
    {
      Id = Guid.CreateVersion7(),
      ConversationId = conversationId,
      PersonId = actor.PersonId,
      Role = MessageRoles.User,
      ContentCipher = _encryption.Encrypt(message),
      Origin = MessageOrigins.Code,
      CreatedAt = now,
    };
    await _repository.AddOwnMessageAsync(userMessage, ct);

    // Capture runs on what the person typed, never on a photo's description.
    var found = typed.Length > 0 ? _capture.Extract(typed, now, zone) : CaptureResult.Empty;
    var (entries, remembered) = await _saver.SaveAsync(actor, found, JournalSources.Assistant, userMessage.Id, ct);
    if (entries.Count > 0 || remembered.Count > 0 || photoKind != null)
    {
      userMessage.Meta = new AssistantMeta(
        entries.Count > 0 || remembered.Count > 0 ? CaptureSaver.Refs(entries, remembered) : null,
        Photo: photoKind).ToJson();
      await _repository.UpdateOwnMessageAsync(userMessage, ct);
    }

    conversation.UpdatedAt = now;
    if (conversation.TitleCipher == null)
    {
      conversation.TitleCipher = _encryption.Encrypt(AutoTitle(words));
    }
    await _repository.UpdateOwnConversationAsync(conversation, ct);

    var capture = new CaptureEventDto(conversationId, userMessage.Id, entries, remembered);
    var saved = entries.Count > 0 || remembered.Count > 0;

    var redFlag = _guard.RedFlagReply(words);
    if (redFlag != null)
    {
      await _audit.RecordAsync(new AuditEvent(AssistantAuditActions.RedFlagAnswered, actor.UserId, actor.HouseholdId,
        "assistant_message", userMessage.Id.ToString(), IpAddress: actor.Info.IpAddress), ct);
      return new AssistantTurn(actor, conversationId, userMessage.Id, capture, redFlag, [], GuardContext.Empty, redFlag, redFlag, words);
    }

    var today = DayBoundaries.LocalDay(now, zone);
    var brief = await _briefs.BuildAsync(person, today, ct);
    // The description counts as the person's own words, so a number in it may be repeated.
    var guard = GuardNumbers.Context(brief.Text, message);
    // A question about a photo falls back to what the photo shows, not to the day's record.
    var refused = description == null ? AssistantTemplates.Refused(brief.Facts, saved) : AssistantTemplates.PhotoRefused(description, saved);
    var unavailable = description == null ? AssistantTemplates.Unavailable(brief.Facts, saved) : AssistantTemplates.PhotoUnavailable(description, saved);

    var system = new StringBuilder(AssistantTemplates.SystemPrompt).Append("\n\nBrief:\n").Append(brief.Text);
    if (saved)
    {
      system.Append("\n\nSaved to the day log from the person's latest message: ")
        .Append(string.Join("; ", entries.Select(e => e.Kind + (e.Tags.Count > 0 ? " (" + string.Join(", ", e.Tags.Select(JournalTags.DisplayName)) + ")" : string.Empty))))
        .Append(remembered.Count > 0 ? (entries.Count > 0 ? "; " : string.Empty) + "a fact to remember" : string.Empty)
        .Append('.');
    }
    if (photoKind != null) system.Append("\n\n").Append(PhotoSystemLine);
    // Code looks the question up; the model only reads the excerpt. Typed words only, never a photo's description.
    // A short follow-up ("yes please", "tell me more") stays on the article of the reply before it.
    var more = false;
    WikiMedMatch? reference = null;
    if (typed.Length > 0 && WikiMedQuestion.IsFollowUp(typed)
      && history.LastOrDefault(m => m.Role == MessageRoles.Assistant) is { } previous
      && WikiMedReference.Decode(AssistantMeta.From(previous.Meta).ReferenceCipher, _encryption) is { } earlier)
    {
      reference = await _wikimed.ForArticleAsync(earlier.Article, more: true, ct);
      more = reference != null;
    }
    reference ??= typed.Length > 0 ? await _wikimed.ForQuestionAsync(typed, ct) : null;
    if (reference != null) system.Append("\n\n").Append(AssistantTemplates.WikiMedSystemLine(reference.Title, reference.Excerpt, more));
    // Last, so a long brief does not bury it. Photo and WikiMed replies carry their own shape.
    else if (photoKind == null) system.Append("\n\n").Append(AssistantTemplates.ReplyShape);
    var turns = new List<ChatTurn> { new(ChatTurn.System, system.ToString()) };
    foreach (var past in history)
    {
      var content = _encryption.TryDecrypt(past.ContentCipher);
      if (string.IsNullOrEmpty(content)) continue;
      // The citation is code's, not the model's: the model never sees an address to copy.
      if (past.Role == MessageRoles.Assistant) content = AssistantTemplates.WithoutCitation(content);
      turns.Add(new ChatTurn(past.Role == MessageRoles.Assistant ? ChatTurn.Assistant : ChatTurn.User, content));
    }
    // "Yes please" alone gives a small model nothing to answer; the stored message stays as typed.
    turns.Add(new ChatTurn(ChatTurn.User, more ? $"Tell me more about {reference!.Title}." : message));

    return new AssistantTurn(actor, conversationId, userMessage.Id, capture, null, turns, guard, refused, unavailable, words, reference);
  }

  /// <summary>The photo part of a message, checked: its kind and its trimmed description, or nulls when there is none.</summary>
  private static (string? Kind, string? Description) CheckPhoto(MessagePhotoDto? photo)
  {
    if (photo == null) return (null, null);
    if (!PhotoKinds.IsKnown(photo.Kind)) throw new DomainValidationException(PhotoKinds.KindMessage);
    var description = System.Text.RegularExpressions.Regex.Replace(photo.Description ?? string.Empty, @"\s+", " ").Trim();
    if (description.Length == 0) throw new DomainValidationException("A photo needs its description.");
    if (description.Length > MaxPhotoDescriptionLength) throw new DomainValidationException($"A photo description is at most {MaxPhotoDescriptionLength} characters.");
    return (photo.Kind, description);
  }

  public async IAsyncEnumerable<AssistantStreamEvent> ReplyAsync(AssistantTurn turn, [EnumeratorCancellation] CancellationToken ct = default)
  {
    if (turn.FixedReply != null)
    {
      yield return Delta(turn.FixedReply);
      yield return await FinishAsync(turn, turn.FixedReply, MessageOrigins.Guard, AssistantMeta.RedFlagReason, ct);
      yield break;
    }
    // The source goes under every reply that was given an article, worded by code after the guard,
    // so a client that does not draw the reference link still shows the title and the address.
    var citation = turn.Reference == null ? string.Empty : AssistantTemplates.Citation(_wikimed.Link(turn.Reference.Title, turn.Reference.Article));
    if (!_model.Enabled)
    {
      yield return Delta(turn.Unavailable + citation);
      yield return await FinishAsync(turn, turn.Unavailable + citation, MessageOrigins.Template, "model off", ct);
      yield break;
    }

    var call = _rewording.NewCall(turn.Actor.PersonId, AssistantAiPurposes.Chat, string.Join("\n", turn.ModelTurns.Select(t => t.Role + ": " + t.Content)));
    var watch = Stopwatch.StartNew();
    var buffer = new SentenceBuffer();
    var shown = new StringBuilder();
    string? refusal = null;
    Exception? failure = null;

    var stream = _model.StreamAsync(turn.ModelTurns, ReplyOptions, ct).GetAsyncEnumerator(ct);
    try
    {
      while (refusal == null && failure == null)
      {
        string piece;
        try
        {
          if (!await stream.MoveNextAsync()) break;
          piece = stream.Current;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
          throw;
        }
        catch (Exception ex)
        {
          failure = ex;
          break;
        }

        foreach (var sentence in buffer.Push(piece))
        {
          var verdict = _guard.CheckSentence(sentence, turn.Guard);
          if (!verdict.Ok)
          {
            refusal = verdict.Reason;
            break;
          }
          if (verdict.Text.Length == 0) continue;
          var text = (shown.Length > 0 ? " " : string.Empty) + verdict.Text;
          shown.Append(text);
          yield return Delta(text);
        }
      }
    }
    finally
    {
      await stream.DisposeAsync();
    }

    if (refusal == null && failure == null)
    {
      var rest = buffer.Flush();
      if (rest.Length > 0)
      {
        var verdict = _guard.CheckSentence(rest, turn.Guard);
        if (verdict.Ok && verdict.Text.Length > 0)
        {
          var text = (shown.Length > 0 ? " " : string.Empty) + verdict.Text;
          shown.Append(text);
          yield return Delta(text);
        }
        else if (!verdict.Ok)
        {
          refusal = verdict.Reason;
        }
      }
    }

    var final = shown.ToString();
    if (refusal == null && failure == null)
    {
      var whole = _guard.CheckReply(final, turn.Guard);
      if (!whole.Ok) refusal = whole.Reason;
    }

    call.LatencyMs = (int)Math.Min(int.MaxValue, watch.ElapsedMilliseconds);
    call.Ok = refusal == null && failure == null;
    call.Error = failure != null ? ModelRewording.Describe(failure) : refusal != null ? "rejected: " + refusal : null;
    await _calls.RecordAsync(call, CancellationToken.None);
    if (failure != null) _logger.LogWarning("Assistant reply failed: {Error}", call.Error);

    if (refusal == null && failure == null)
    {
      if (citation.Length > 0) yield return Delta(citation);
      yield return await FinishAsync(turn, final + citation, MessageOrigins.Model, null, ct);
      yield break;
    }

    // The model could not be reached part way, or the guard refused: the template takes over.
    var (replacement, origin, reason) = failure != null
      ? (turn.Unavailable + citation, MessageOrigins.Template, "unreachable")
      : (turn.Fallback + citation, MessageOrigins.Guard, "guard");
    yield return shown.Length > 0
      ? new AssistantStreamEvent(AssistantStreamEvent.Replace, new ReplaceEventDto(replacement, reason))
      : Delta(replacement);
    yield return await FinishAsync(turn, replacement, origin, reason == "guard" ? "guard: " + refusal : reason, ct);
  }

  public async Task<UndoResultDto?> UndoCapturesAsync(Actor actor, Guid messageId, CancellationToken ct = default)
  {
    var message = await _repository.GetOwnMessageAsync(actor.PersonId, messageId, ct);
    if (message == null || message.Role != MessageRoles.User) return null;
    var meta = AssistantMeta.From(message.Meta);
    var entries = await _journal.DeleteByMessageAsync(actor, messageId, ct);
    var memories = 0;
    var checkins = 0;
    if (meta.Undone != true)
    {
      foreach (var capture in meta.Captures ?? [])
      {
        if (capture.Type == AssistantMeta.Memory && await _memory.DeleteAsync(actor.PersonId, capture.Id, ct)) memories++;
        if (capture.Type == AssistantMeta.Mood && await _checkins.DeleteAsync(actor.PersonId, capture.Id, ct)) checkins++;
      }
    }
    message.Meta = (meta with { Undone = true }).ToJson();
    await _repository.UpdateOwnMessageAsync(message, ct);
    await _audit.RecordAsync(new AuditEvent(AssistantAuditActions.CapturesUndone, actor.UserId, actor.HouseholdId,
      "assistant_message", messageId.ToString(), new { entries, memories, checkins }, actor.Info.IpAddress), ct);
    return new UndoResultDto(messageId, entries, memories, checkins);
  }

  private async Task<AssistantStreamEvent> FinishAsync(AssistantTurn turn, string text, string origin, string? reason, CancellationToken ct)
  {
    var now = _clock.GetUtcNow().UtcDateTime;
    var reply = new AssistantMessage
    {
      Id = Guid.CreateVersion7(),
      ConversationId = turn.ConversationId,
      PersonId = turn.Actor.PersonId,
      Role = MessageRoles.Assistant,
      ContentCipher = _encryption.Encrypt(text),
      Origin = origin,
      Meta = new AssistantMeta(Reason: reason, ReferenceCipher: turn.Reference == null ? null : WikiMedReference.Encode(turn.Reference, _encryption)).ToJson(),
      CreatedAt = now,
    };
    await _repository.AddOwnMessageAsync(reply, ct);
    var conversation = await _repository.GetOwnConversationAsync(turn.Actor.PersonId, turn.ConversationId, ct);
    if (conversation != null)
    {
      conversation.UpdatedAt = now;
      await _repository.UpdateOwnConversationAsync(conversation, ct);
    }
    var redFlag = reason == AssistantMeta.RedFlagReason;
    var offer = await _lookup.OfferAsync(turn.Actor.PersonId, turn.UserText, origin, redFlag, ct);
    var link = turn.Reference == null ? null : _wikimed.Link(turn.Reference.Title, turn.Reference.Article);
    return new AssistantStreamEvent(AssistantStreamEvent.Done, new DoneEventDto(turn.ConversationId, reply.Id, turn.UserMessageId, origin, text, redFlag, offer, link));
  }

  /// <summary>"Evening check-in, Nov 10": month first, as every other date in the app.</summary>
  public static string CheckinTitle(DateOnly day) =>
    "Evening check-in, " + day.ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture);

  /// <summary>
  /// A conversation's title from its first message: the first sentence when it fits, else cut at
  /// the last whole word within the limit, without trailing punctuation or spaces.
  /// </summary>
  public static string AutoTitle(string message)
  {
    var text = System.Text.RegularExpressions.Regex.Replace(message.Trim(), @"\s+", " ");
    // A sentence ends at a stop followed by a space; a short opener ("Hi.") is not a title.
    var end = System.Text.RegularExpressions.Regex.Match(text, @"[.!?](?:\s|$)");
    string title;
    if (end.Success && end.Index >= MinSentenceTitle && end.Index <= AutoTitleLength) title = text[..end.Index];
    else if (text.Length <= AutoTitleLength) title = text;
    else
    {
      var cut = text[..(AutoTitleLength + 1)];
      var space = cut.LastIndexOf(' ');
      title = space > 0 ? cut[..space] : text[..AutoTitleLength];
    }
    title = title.TrimEnd(TitleTrim);
    // A message that is only punctuation keeps its own characters.
    return title.Length > 0 ? title : text[..Math.Min(text.Length, AutoTitleLength)];
  }

  private const int MinSentenceTitle = 12;
  private static readonly char[] TitleTrim = [' ', '.', ',', ';', ':', '!', '?', '-'];

  private static AssistantStreamEvent Delta(string text) => new(AssistantStreamEvent.Delta, new DeltaEventDto(text));

  private ConversationSummaryDto Summary(AssistantConversation c) => new(
    c.Id,
    c.Kind,
    (c.TitleCipher == null ? null : _encryption.TryDecrypt(c.TitleCipher))
      ?? (c.Kind == ConversationKinds.Checkin && c.Day is { } day ? CheckinTitle(day) : "New conversation"),
    c.Day,
    c.CreatedAt,
    c.UpdatedAt);

  private static AssistantLookup? LookupOf(AssistantMessage m, IReadOnlyDictionary<Guid, AssistantLookup> lookups) =>
    m.Origin == MessageOrigins.Cloud && AssistantMeta.From(m.Meta).LookupId is { } id && lookups.TryGetValue(id, out var lookup) ? lookup : null;

  /// <summary>
  /// A stored message as the API shows it. A cloud answer whose lookup is still kept carries the
  /// lookup's sources and id; once the lookup is deleted it has neither. A reply given a WikiMed
  /// article carries it, linked with today's Kiwix:PublicUrl (no link without one or without wikimed).
  /// </summary>
  public static AssistantMessageDto ToDto(AssistantMessage m, IEncryptionService encryption, AssistantLookup? lookup = null, IWikiMed? wikimed = null)
  {
    var meta = AssistantMeta.From(m.Meta);
    var cloud = m.Origin == MessageOrigins.Cloud && lookup != null;
    return new AssistantMessageDto(
      m.Id,
      m.Role,
      encryption.TryDecrypt(m.ContentCipher) ?? string.Empty,
      m.Origin,
      m.CreatedAt,
      meta.Captures ?? [],
      meta.Undone == true,
      meta.Reason == AssistantMeta.RedFlagReason,
      cloud ? LookupSources.Decode(lookup!.SourcesCipher, encryption) : [],
      cloud ? lookup!.Id : null,
      WikiMedReference.Decode(meta.ReferenceCipher, encryption) is { } r
        ? wikimed?.Link(r.Title, r.Article) ?? new ReferenceDto(WikiMedLibrary.SourceName, r.Title, null)
        : null);
  }
}

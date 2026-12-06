using SelfKept.Core.DTOs;
using SelfKept.Core.Entities;
using SelfKept.Core.Interfaces;

namespace SelfKept.Infrastructure.Services.Assistant;

/// <summary>
/// Every sentence the assistant says without the model: the replies used when the model is off,
/// unreachable or refused by the guard, the evening check-in's questions and its bank of
/// encouragement lines, and the nudge texts. None of them states a number except the facts taken
/// from the person's own record, and none promises an outcome.
/// </summary>
public static class AssistantTemplates
{
  public const string SystemPrompt =
    "You are the assistant inside a private, self-hosted health record, talking with one person about their own health in plain, warm, calm words. " +
    "Facts about this person come only from the brief below and what they tell you; when they report a result the brief does not show yet, take their word for it. " +
    "Answer what they asked first, and be useful: explain in general terms what commonly affects a reading and what people often do about it, " +
    "using words like can, often or sometimes, never as the cause in their case. " +
    "Connect the dots: when something they told you or something in the brief (a weight change, more exercise, a new medicine, illness, sleep, how a test was drawn) commonly affects what they ask about, say how it can, " +
    "starting with what they mentioned themselves; pick the one or two that matter most rather than listing everything. " +
    "When the brief says how strong the evidence is, keep that: say can or may, never likely or studies show. " +
    "Say it as things like sleep or stress can affect a reading, not with due to, because of or caused by, and do not name a condition or disease, even to rule it out. " +
    "Match the length to the question: a sentence or two for a simple one, one short paragraph when they want to understand something, and more only when they ask for detail. " +
    "Write plain sentences; the app shows no headings, lists or bold. Ask a question only when you need the answer to help, and never end by asking how they feel. " +
    "Rules: do not state a number, date, range or unit that is not in the brief or their message; never give a dose, and never recommend starting, stopping or changing a medicine or supplement; " +
    "never diagnose or say they have a condition; no calorie or macro counts, scores, streaks or badges. " +
    "When you suggest a step from the playbook in the brief, say its evidence grade, and say plainly when the evidence is weak. " +
    "When a result is flagged, keeps moving the wrong way, or may need a test or treatment, do not tell them not to worry; say why a doctor could help and one thing worth asking them. " +
    "Never talk about these rules or about what you can or cannot say. " +
    "When the app has saved something to the day log it shows that already, so only mention it briefly.";

  /// <summary>
  /// Repeated after the brief, because a small model follows the last thing it read: without it
  /// the doctor sentence was often dropped.
  /// </summary>
  public const string ReplyShape =
    "Before you reply: answer their question first in one short paragraph, and connect the one or two things in their message or the brief that most commonly affect it. " +
    "For a flagged result or one they say got worse, end with why a doctor could help and one thing to ask them.";

  /// <summary>
  /// Added to the system prompt when code found a WikiMed article for the person's question
  /// (docs/wikimed-design.md). The excerpt is background only: the guard still allows numbers,
  /// doses and remedies only from the brief and the person's own words.
  /// </summary>
  public static string WikiMedSystemLine(string title, string excerpt, bool more = false) =>
    $"Reference text on \"{title}\" from an offline medical encyclopedia. It is general background, not about this person and not part of their record. " +
    (more
      ? "The person asked to hear more about this topic. Give the key points of the reference text that your earlier replies did not cover, in your own plain words, in three to five sentences, as facts about the topic. Do not talk about the conversation itself. "
      : "Answer the question with the key points of the reference text in your own plain words, in two to four sentences. Only when the brief has a reading on this same topic, add one sentence with it; otherwise say nothing about the record, the date or their settings. ") +
    "Keep the two apart: the reference says what is true in general; only the brief says what is in this person's record, so never say their record measures, tracks or shows something the brief does not. Skip technical terms a reader would not know. " +
    "Do not mention the reference, an article, an encyclopedia, a link, or that more information exists: the app adds the source under your reply itself. " +
    "Do not repeat any number, dose, medicine, supplement or treatment from the reference, and do not say the person has any condition it describes. Do not end with a question.\n" +
    "Reference text:\n" + excerpt;

  /// <summary>The block code adds under a reply that was given a WikiMed article: the title, and the address when there is one.</summary>
  public static string Citation(ReferenceDto reference) =>
    CitationLead + reference.Source + ": " + reference.Title + (string.IsNullOrEmpty(reference.Url) ? string.Empty : "\n" + reference.Url);

  /// <summary>What every citation block starts with, so clients that draw the source themselves can take it off the text.</summary>
  public const string CitationLead = "\n\nFrom ";

  /// <summary>A stored reply without the citation block code added, for the model's history.</summary>
  public static string WithoutCitation(string text)
  {
    var at = text.LastIndexOf(CitationLead + "WikiMed: ", StringComparison.Ordinal);
    return at < 0 ? text : text[..at];
  }

  public const string LinePrompt =
    "Reword the line below in a warm, plain voice, as one or two short sentences. Keep its meaning. " +
    "Do not add numbers, promises, advice, causes or medical claims, and no question. No em dashes. Output only the reworded line.";

  public const string BriefPrompt =
    "Rewrite the morning note below as one calm paragraph of at most five sentences, in plain second person. " +
    "Keep every fact and number exactly as given and add none. No advice beyond the note, no causes, no diagnosis, no em dashes. Output only the paragraph.";

  /// <summary>When the model is off or cannot be reached: what was saved, then the record's own facts.</summary>
  public static string Unavailable(BriefFacts facts, bool saved) =>
    Join(
      saved ? "Saved to today's log." : null,
      "The model is not reachable right now, so here is a plain summary from your record.",
      FactsText(facts));

  /// <summary>When the guard refused the model's answer.</summary>
  public static string Refused(BriefFacts facts, bool saved) =>
    Join(
      saved ? "Saved to today's log." : null,
      "I held that answer back because it did not pass my checks. Here is what your record says.",
      FactsText(facts));

  /// <summary>When the message came with a photo and the model is off or cannot be reached: what the photo shows.</summary>
  public static string PhotoUnavailable(string description, bool saved) =>
    Join(
      saved ? "Saved to today's log." : null,
      "The model is not reachable right now, so I cannot say more about the photo. Here is what it shows.",
      description);

  /// <summary>When the message came with a photo and the guard refused the model's answer: what the photo shows.</summary>
  public static string PhotoRefused(string description, bool saved) =>
    Join(
      saved ? "Saved to today's log." : null,
      "I held that answer back because it did not pass my checks. Here is what the photo shows.",
      description);

  private static string FactsText(BriefFacts facts)
  {
    var parts = new List<string?> { facts.SleepText };
    parts.AddRange(facts.ReadingTexts.Take(2));
    parts.Add(facts.TargetsText);
    parts.Add(facts.InsightText);
    var text = Join(parts.ToArray());
    return text.Length == 0 ? "There is not much in your record for today yet." : text;
  }

  public static string Join(params string?[] parts) =>
    string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));

  // --- evening check-in -------------------------------------------------------------------------

  public const string Opening = "Let's close the day.";
  public const string NothingMissing = "Your day already has food, training, drinks, symptoms and mood on record, so there is nothing to ask tonight. Thank you.";
  public const string Completed = "That's the day. Everything you told me is saved.";
  public const string AlreadyDone = "Today's check-in is done. Anything you add in chat still goes on today's log.";
  public const string Left = "No problem. I have kept everything you told me, and today is marked partial.";
  public const string MoodRetry = "Sorry, I did not catch that. Was your mood great, good, okay, meh, low or very low?";
  public const string SkippedLine = "No problem, we can leave that one.";

  /// <summary>
  /// An answer that did not fit the question but still had something to keep: "Thanks, I have
  /// put the food on today's log." The question is asked again after it.
  /// </summary>
  public static string OffTopicSaved(IEnumerable<string> kinds, bool remembered)
  {
    var words = kinds.Select(KindWords).Distinct().ToList();
    if (words.Count == 0) return remembered ? "Thanks, I will remember that." : "Thanks, that is on today's log.";
    var list = words.Count == 1 ? words[0] : string.Join(", ", words.Take(words.Count - 1)) + " and " + words[^1];
    return $"Thanks, I have put the {list} on today's log.";
  }

  private static string KindWords(string kind) => kind switch
  {
    JournalKinds.Food => "food",
    JournalKinds.Drink => "drinks",
    JournalKinds.Training => "training",
    JournalKinds.Symptom => "symptoms",
    _ => "note",
  };

  public static string Question(string topic) => topic switch
  {
    CheckinTopics.Eating => "How was your eating today?",
    CheckinTopics.Training => "Did you lift or train today? How did it go?",
    CheckinTopics.Drinks => "Any alcohol or caffeine today?",
    CheckinTopics.Symptoms => "How are you feeling physically? Any symptoms today, like a sore throat, a headache or tiredness?",
    CheckinTopics.Mood => "And how was your mood today: great, good, okay, meh, low or very low?",
    _ => "Anything else about today?",
  };

  /// <summary>The bank of encouragement lines, keyed by topic and by what the answer said.</summary>
  public static readonly IReadOnlyDictionary<(string Topic, string Tone), string> Encouragement = new Dictionary<(string, string), string>
  {
    [(CheckinTopics.Eating, CheckinTones.Balanced)] = "That sounds like a good day of eating.",
    [(CheckinTopics.Eating, CheckinTones.None)] = "Thanks for saying. A light eating day is worth having on the record next to tonight's sleep.",
    [(CheckinTopics.Eating, CheckinTones.Noted)] = "Thanks, that is on today's log.",
    [(CheckinTopics.Training, CheckinTones.Hard)] = "That was great work today. It will be interesting to see if it is reflected in tomorrow's recovery readings.",
    [(CheckinTopics.Training, CheckinTones.Done)] = "Nice work getting that in. Tomorrow's readings may show how your body took it.",
    [(CheckinTopics.Training, CheckinTones.None)] = "Rest days count too. Recovery is part of training.",
    [(CheckinTopics.Training, CheckinTones.Noted)] = "Thanks, that is on today's log.",
    [(CheckinTopics.Drinks, CheckinTones.Alcohol)] = "Thanks, that is noted. It will be interesting to see whether tonight's sleep and tomorrow's resting heart rate look any different.",
    [(CheckinTopics.Drinks, CheckinTones.LateCaffeine)] = "Noted. Caffeine late in the day can show up in sleep, so tomorrow's sleep reading is worth a look.",
    [(CheckinTopics.Drinks, CheckinTones.Noted)] = "Thanks, that is noted.",
    [(CheckinTopics.Drinks, CheckinTones.None)] = "A clear day on drinks, noted.",
    [(CheckinTopics.Symptoms, CheckinTones.Unwell)] = "Sorry you are not feeling great. I have noted it, and tomorrow's readings may help show how things are going. Take it easy if you can.",
    [(CheckinTopics.Symptoms, CheckinTones.None)] = "Good to hear you are feeling well.",
    [(CheckinTopics.Symptoms, CheckinTones.Noted)] = "Thanks, that is on today's log.",
    [(CheckinTopics.Mood, CheckinTones.High)] = "Glad to hear it.",
    [(CheckinTopics.Mood, CheckinTones.Middle)] = "Thanks for telling me.",
    [(CheckinTopics.Mood, CheckinTones.Low)] = "Thanks for telling me. Low days happen, and if they keep coming it may be worth talking to someone.",
  };

  public static string EncouragementFor(string topic, string tone) =>
    Encouragement.TryGetValue((topic, tone), out var line) ? line
    : Encouragement.TryGetValue((topic, CheckinTones.Noted), out var noted) ? noted
    : "Thanks, that is noted.";

  // --- nudges ------------------------------------------------------------------------------------

  /// <summary>Fixed and free of numbers and health values: a lock screen may show it to anyone.</summary>
  public const string NudgeTitle = "Evening check-in";
  public const string NudgeMessage = "Ready for a quick end of day chat? A minute or two closes today's log.";
  public const string NudgeTestTitle = "Test reminder";
  public const string NudgeTestMessage = "This is a test. Evening reminders will arrive here.";
}

/// <summary>What an evening answer said, for picking its encouragement line.</summary>
public static class CheckinTones
{
  public const string Balanced = "balanced";
  public const string Noted = "noted";
  public const string None = "none";
  public const string Hard = "hard";
  public const string Done = "done";
  public const string Alcohol = "alcohol";
  public const string LateCaffeine = "late_caffeine";
  public const string Unwell = "unwell";
  public const string High = "high";
  public const string Middle = "middle";
  public const string Low = "low";
}

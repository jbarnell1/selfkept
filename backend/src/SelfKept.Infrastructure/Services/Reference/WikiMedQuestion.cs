using System.Globalization;
using System.Text.RegularExpressions;
using SelfKept.Infrastructure.Services.Assistant.Lookup;

namespace SelfKept.Infrastructure.Services.Reference;

/// <summary>
/// Whether a chat message is a health question WikiMed may answer, and which article titles it
/// could name. Deterministic and small. A question about the person's own record ("How did I
/// sleep last night?", "Why is my HRV low this week?") is answered from the brief alone. For the
/// rest, the topic is a run of the question's own words that is the title of an article: the
/// longest run is tried first, so "resting heart rate" wins over "heart". Pure.
/// </summary>
public static partial class WikiMedQuestion
{
  public const int MaxCandidates = 10;
  public const int MaxRunWords = 4;

  /// <summary>Short forms people type for a topic, to the article title they mean.</summary>
  public static readonly IReadOnlyDictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
  {
    ["hrv"] = "Heart rate variability",
    ["rhr"] = "Heart rate",
    ["resting heart rate"] = "Heart rate",
    ["ldl"] = "Low-density lipoprotein",
    ["hdl"] = "High-density lipoprotein",
    ["apob"] = "Apolipoprotein B",
    ["crp"] = "C-reactive protein",
    ["hs-crp"] = "C-reactive protein",
    ["tsh"] = "Thyroid-stimulating hormone",
    ["shbg"] = "Sex hormone-binding globulin",
    ["hba1c"] = "Glycated hemoglobin",
    ["a1c"] = "Glycated hemoglobin",
    ["egfr"] = "Glomerular filtration rate",
    ["spo2"] = "Pulse oximetry",
    ["blood oxygen"] = "Pulse oximetry",
    ["vo2 max"] = "VO2 max",
    ["bmi"] = "Body mass index",
    ["cold"] = "Common cold",
    ["a cold"] = "Common cold",
    ["flu"] = "Influenza",
    ["blood sugar"] = "Blood sugar level",
  };

  private static readonly HashSet<string> Stopwords = new(StringComparer.OrdinalIgnoreCase)
  {
    "a", "an", "the", "and", "or", "but", "of", "to", "in", "on", "at", "for", "with", "from", "by", "about", "as", "into", "than", "then",
    "what", "whats", "what's", "why", "how", "hows", "how's", "when", "where", "who", "whom", "which", "whose",
    "is", "are", "am", "was", "were", "be", "been", "being", "do", "does", "did", "doing", "done", "can", "could", "should", "would",
    "will", "may", "might", "must", "shall", "has", "have", "had", "having", "get", "gets", "got", "getting",
    "i", "me", "my", "mine", "myself", "you", "your", "it", "its", "it's", "we", "our", "they", "their", "them", "he", "she", "his", "her",
    "this", "that", "these", "those", "there", "here", "im", "i'm", "ive", "i've", "id", "i'd", "dont", "don't", "doesnt", "doesn't",
    "not", "no", "yes", "so", "too", "very", "really", "just", "also", "any", "some", "all", "much", "many", "more", "most", "less",
    "mean", "means", "meaning", "cause", "causes", "caused", "affect", "affects", "help", "helps", "make", "makes", "keep", "keeps",
    "take", "takes", "taking", "feel", "feels", "feeling", "know", "tell", "explain", "wonder", "wondering", "think", "say", "says",
    "good", "bad", "normal", "high", "low", "better", "worse", "best", "safe", "ok", "okay", "usual", "level", "levels", "range",
    "thing", "things", "way", "ways", "lot", "kind", "sort", "something", "anything", "everything", "people", "someone", "anyone",
    "today", "tonight", "yesterday", "tomorrow", "night", "morning", "evening", "week", "day", "days", "time", "lately", "recently",
    "please", "thanks", "hi", "hey", "if", "after", "before", "while", "during", "because", "again", "still", "even", "ever", "often",
    "need", "want", "like", "use", "used", "using", "work", "works", "go", "going",
  };

  /// <summary>
  /// A question is about the person's own record when it says I or my together with a time
  /// ("last night", "this week", "lately"), or opens with "how did I", "how was my" and the like.
  /// </summary>
  public static bool IsAboutOwnRecord(string text) =>
    OwnOpener().IsMatch(text) || (Self().IsMatch(text) && RecordTime().IsMatch(text));

  /// <summary>A question WikiMed may answer: it reads as a question and is not about the person's own record.</summary>
  public static bool IsCandidate(string? text) =>
    !string.IsNullOrWhiteSpace(text) && QuestionHeuristic.IsQuestion(text) && !IsAboutOwnRecord(text);

  /// <summary>
  /// A short reply that asks to go on with the last topic rather than start a new one: "yes",
  /// "yes please", "sure", "tell me more", "go on", "more about that".
  /// </summary>
  public static bool IsFollowUp(string? text) =>
    !string.IsNullOrWhiteSpace(text) && FollowUp().IsMatch(text.Trim());

  /// <summary>
  /// Article titles to try, best first: aliases found in the text, then each run of content
  /// words, longest first, with a plural also tried as its singular.
  /// </summary>
  public static IReadOnlyList<string> Candidates(string text)
  {
    var lowered = text.ToLowerInvariant();
    var words = Word().Matches(lowered).Select(m => m.Value.Replace('’', '\'')).ToList();
    var found = new List<string>();
    void Add(string title)
    {
      if (title.Length < 3) return;
      if (!found.Contains(title, StringComparer.OrdinalIgnoreCase)) found.Add(title);
    }

    foreach (var (alias, title) in Aliases.OrderByDescending(a => a.Key.Length))
    {
      if (Regex.IsMatch(lowered, @"(?<![\p{L}\p{N}])" + Regex.Escape(alias) + @"(?![\p{L}\p{N}])")) Add(title);
    }

    // Runs of consecutive content words.
    var runs = new List<List<string>>();
    var current = new List<string>();
    foreach (var word in words)
    {
      if (Stopwords.Contains(word) || word.All(char.IsDigit))
      {
        if (current.Count > 0) runs.Add(current);
        current = [];
      }
      else current.Add(word);
    }
    if (current.Count > 0) runs.Add(current);

    var grams = new List<(int Length, int Order, string Phrase)>();
    var order = 0;
    foreach (var run in runs)
    {
      for (var length = Math.Min(MaxRunWords, run.Count); length >= 1; length--)
      {
        for (var i = 0; i + length <= run.Count; i++)
        {
          grams.Add((length, order++, string.Join(' ', run.Skip(i).Take(length))));
        }
      }
    }
    foreach (var (_, _, phrase) in grams.OrderByDescending(g => g.Length).ThenBy(g => g.Order))
    {
      if (Aliases.TryGetValue(phrase, out var aliased)) Add(aliased);
      Add(TitleCase(phrase));
      var singular = Singular(phrase);
      if (singular != phrase) Add(TitleCase(singular));
    }
    return found.Take(MaxCandidates).ToList();
  }

  /// <summary>The words of a question that a full-text search should use.</summary>
  public static string SearchPattern(string text) =>
    string.Join(' ', Word().Matches(text.ToLowerInvariant()).Select(m => m.Value).Where(w => !Stopwords.Contains(w) && !w.All(char.IsDigit)).Take(6));

  /// <summary>Whether an article title appears in the question as whole words, ignoring case and any "(qualifier)".</summary>
  public static bool TitleInText(string title, string text)
  {
    var bare = Qualifier().Replace(title, string.Empty).Trim();
    if (bare.Length < 3) return false;
    return Regex.IsMatch(text, @"(?<![\p{L}\p{N}])" + Regex.Escape(bare) + @"(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
  }

  private static string TitleCase(string phrase) =>
    phrase.Length == 0 ? phrase : char.ToUpper(phrase[0], CultureInfo.InvariantCulture) + phrase[1..];

  private static string Singular(string phrase)
  {
    var space = phrase.LastIndexOf(' ');
    var last = space < 0 ? phrase : phrase[(space + 1)..];
    if (last.Length <= 4 || !last.EndsWith('s') || last.EndsWith("ss", StringComparison.Ordinal) || last.EndsWith("us", StringComparison.Ordinal) || last.EndsWith("is", StringComparison.Ordinal)) return phrase;
    var single = last.EndsWith("ies", StringComparison.Ordinal) ? last[..^3] + "y" : last[..^1];
    return (space < 0 ? string.Empty : phrase[..(space + 1)]) + single;
  }

  [GeneratedRegex(@"^(?:(?:oh\s+)?(?:yes|yeah|yep|yup|sure|ok|okay|please|go\s+on|go\s+ahead|continue|keep\s+going|more|tell\s+me\s+more|more\s+(?:about|on)\s+(?:that|it|this)|what\s+else|and)(?:[\s,]+(?:please|thanks|thank\s+you|tell\s+me\s+more|go\s+on|more))*)[\s.!?]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
  private static partial Regex FollowUp();

  [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}'’-]*")]
  private static partial Regex Word();

  [GeneratedRegex(@"\s*\([^)]*\)")]
  private static partial Regex Qualifier();

  [GeneratedRegex(@"^\s*(?:how|what|why)\s+(?:did|was|were|am|have|has)\s+(?:i|my)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
  private static partial Regex OwnOpener();

  [GeneratedRegex(@"\b(?:i|my|me|i'm|im|i've|ive)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
  private static partial Regex Self();

  [GeneratedRegex(@"\b(?:today|tonight|yesterday|last\s+night|this\s+(?:morning|afternoon|evening|week|month)|last\s+(?:week|month)|lately|recently|so\s+far|these\s+days)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
  private static partial Regex RecordTime();
}

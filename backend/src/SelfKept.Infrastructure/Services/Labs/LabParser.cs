using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SelfKept.Core.DTOs;
using SelfKept.Core.Entities;
using SelfKept.Core.Interfaces;
using SelfKept.Infrastructure.Services.Collect;

namespace SelfKept.Infrastructure.Services.Labs;

/// <summary>
/// Turns OCR or pasted lines into marker candidates (docs/labs-design.md, "Parsing"). Pure: the
/// alias table and the catalogue go in, nothing is stored.
///
/// 1. Normalise each line (collapse spaces, unify decimal separators, strip thousands separators).
/// 2. Match a marker by alias: case-insensitive, punctuation-blind token matching, a prefix match
///    preferred over one later in the line, the longest alias preferred over a shorter one.
/// 3. The value is the first number after the alias; the next token is the unit when the
///    catalogue or a convertible unit accepts it; a flag token (L, H, Low, High, arrows) is kept.
/// 4. Confidence 1.0 with alias, value and unit; 0.7 without a unit. A name on a line of its own
///    starts a card: the value is looked for in the few lines below it, past a description, up to
///    the next card. That gives 0.8 with an accepted unit and 0.4 without one.
/// 5. Ratios are derived by the report service from the confirmed components, not here.
/// </summary>
public sealed class LabParser
{
  public const double ConfidenceFull = 1.0;
  public const double ConfidenceNoUnit = 0.7;
  public const double ConfidenceCard = 0.8;
  public const double ConfidenceNextLine = 0.4;

  /// <summary>How many lines below a name its value may sit: a description, plus whatever floats over the screen.</summary>
  public const int CardLines = 6;

  private static readonly Regex Spaces = new(@"[ \t ]+", RegexOptions.Compiled);
  private static readonly Regex Thousands = new(@"(?<=\d),(?=\d{3}(?!\d))", RegexOptions.Compiled);
  private static readonly Regex DecimalComma = new(@"(?<=\d),(?=\d)", RegexOptions.Compiled);
  private static readonly Regex Word = new(@"[A-Za-z0-9]+", RegexOptions.Compiled);
  // A number not glued to a letter before it (T3), not a hyphenated label after it (25-OH) and not a clock time (1:08).
  private static readonly Regex Number = new(@"(?<![A-Za-z0-9.]|\d:)(?<prefix>[<>]\s?)?(?<num>[-+]?\d+(?:\.\d+)?)(?![0-9.]|-[A-Za-z]|:\d)", RegexOptions.Compiled);
  private static readonly Regex Token = new(@"\S+", RegexOptions.Compiled);
  // OCR reads a leading zero as the letter O ("O.973"), a leading "<" as K ("K0.5 mg/L") and the
  // capital I of IU as a small L ("ulU/mL").
  private static readonly Regex LetterZero = new(@"(?<![A-Za-z0-9])[Oo](?=\.\d)", RegexOptions.Compiled);
  private static readonly Regex LetterLessThan = new(@"^[Kk](?=\d+(?:\.\d+)?\s?[A-Za-z]+/)", RegexOptions.Compiled);
  // The change since last time, printed beside the value: "1%" in "1% 5.12 g/dL".
  private static readonly Regex Change = new(@"(?<![A-Za-z0-9.\-])\d+(?:\.\d+)?\s?%", RegexOptions.Compiled);
  private static readonly Regex ChangeThenPercent = new(@"^\D*\d+\s?%\s+(?=\d+\.\d+\s?%)", RegexOptions.Compiled);
  private static readonly Regex BareNumberLine = new(@"^[<>]?\s?\d+(?:\.\d+)?(?:\s\S{1,7})?$", RegexOptions.Compiled);
  private static readonly Regex RatioLine = new(@"^\W*\d+(?:\.\d+)?\s?(?:pct|ratio)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
  private static readonly Regex UnitLike = new(@"\d\s?[A-Za-z]+/[A-Za-z0-9]", RegexOptions.Compiled);
  private static readonly Regex Qualifier = new(@"\([^)]*\)|,.*$|\d{1,2}:\d{2}", RegexOptions.Compiled);
  // What a results screen prints above a name: the verdict, or the link to read more.
  private static readonly Regex CardTop = new(@"^\W*(?:optimal|average|normal|borderline|high|low|in range|out of range|learn\b.*)\W*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
  private static readonly Regex UnitOnlyLine = new(@"^[A-Za-zµμ%][A-Za-zµμ0-9%/.²]*$", RegexOptions.Compiled);

  private static readonly Dictionary<string, string> FlagWords = new(StringComparer.OrdinalIgnoreCase)
  {
    ["h"] = LabFlags.High, ["hi"] = LabFlags.High, ["high"] = LabFlags.High, ["↑"] = LabFlags.High, ["above"] = LabFlags.High, ["(h)"] = LabFlags.High, ["*h"] = LabFlags.High, ["h*"] = LabFlags.High,
    ["l"] = LabFlags.Low, ["lo"] = LabFlags.Low, ["low"] = LabFlags.Low, ["↓"] = LabFlags.Low, ["below"] = LabFlags.Low, ["(l)"] = LabFlags.Low, ["*l"] = LabFlags.Low, ["l*"] = LabFlags.Low,
    ["n"] = LabFlags.Normal, ["normal"] = LabFlags.Normal, ["ok"] = LabFlags.Normal, ["optimal"] = LabFlags.Normal, ["(n)"] = LabFlags.Normal,
  };

  /// <summary>Words that may stand beside a marker's name without making the line a description.</summary>
  private static readonly HashSet<string> NameWords = new(StringComparer.Ordinal)
  {
    "serum", "plasma", "blood", "level", "levels", "result", "results", "value", "ratio", "calculated", "calc", "direct",
  };

  private readonly IMetricCatalogue _catalogue;
  private readonly List<AliasEntry> _aliases;

  public LabParser(IMetricCatalogue catalogue, IEnumerable<LabMarkerAlias> aliases)
  {
    _catalogue = catalogue;
    _aliases = aliases
      .Where(a => catalogue.Find(a.MetricKey) != null)
      .Select(a => new AliasEntry(a.MetricKey, a.Alias, Tokens(a.Alias)))
      .Where(a => a.Tokens.Length > 0)
      .ToList();
  }

  public ParseResultDto Parse(string? text) =>
    Parse((text ?? string.Empty).Replace("\r\n", "\n").Split('\n'));

  public ParseResultDto Parse(IReadOnlyList<string> rawLines)
  {
    var lines = rawLines.Select(Normalise).ToArray();
    var consumed = new bool[lines.Length];
    var candidates = new List<LabCandidateDto>();
    var seenKeys = new HashSet<string>(StringComparer.Ordinal);

    for (var i = 0; i < lines.Length; i++)
    {
      if (consumed[i] || lines[i].Length == 0) continue;
      var match = MatchAlias(lines[i]);
      if (match == null) continue;
      var metric = _catalogue.Find(match.Value.Entry.MetricKey)!;
      if (seenKeys.Contains(metric.Key)) continue;

      var remainder = lines[i][match.Value.End..];
      var read = ReadValue(metric, WithoutChange(metric, remainder));
      if (read != null)
      {
        consumed[i] = true;
        seenKeys.Add(metric.Key);
        var sameLineUnit = read.Unit ?? ImpliedUnit(metric);
        candidates.Add(new LabCandidateDto(metric.Key, metric.DisplayName, read.Value, sameLineUnit, read.Flag, lines[i],
          sameLineUnit == null ? ConfidenceNoUnit : ConfidenceFull, i));
        continue;
      }

      // A name with no value beside it. "Cholesterol Mass" under "LDL Cholesterol" is a description
      // that only contains a name, so the line must be the name itself.
      if (!IsName(lines[i], match.Value)) continue;
      var card = ReadCard(metric, lines, consumed, i);
      if (card == null) continue;
      for (var j = i; j <= card.LastLine; j++) consumed[j] = true;
      seenKeys.Add(metric.Key);
      candidates.Add(new LabCandidateDto(metric.Key, metric.DisplayName, card.Read.Value, card.Read.Unit, card.Read.Flag, card.RawText, card.Confidence, i));
    }

    var unmatched = new List<string>();
    for (var i = 0; i < lines.Length; i++)
    {
      if (!consumed[i] && lines[i].Length > 0) unmatched.Add(lines[i]);
    }
    return new ParseResultDto(candidates, unmatched);
  }

  /// <summary>Step 1: one line, trimmed, single spaces, "1,234" to "1234", "4,2" to "4.2", micro sign to u.</summary>
  public static string Normalise(string line)
  {
    var s = line.Replace('µ', 'u').Replace('μ', 'u').Replace('\t', ' ');
    s = Spaces.Replace(s, " ").Trim();
    s = Thousands.Replace(s, string.Empty);
    s = DecimalComma.Replace(s, ".");
    s = LetterZero.Replace(s, "0");
    s = LetterLessThan.Replace(s, "<");
    s = s.Replace("lU/", "IU/");
    return s;
  }

  /// <summary>
  /// The value of a card: the first line below the name that carries a unit the marker accepts,
  /// else a plain number on the very next line, else a number with a unit that could not be read.
  /// Looks no further than the next card.
  /// </summary>
  private CardRead? ReadCard(Metric metric, string[] lines, bool[] consumed, int name)
  {
    var below = CardBelow(lines, consumed, name);
    foreach (var j in below)
    {
      var text = WithoutChange(metric, lines[j]);
      var read = ReadValue(metric, text);
      if (read == null) continue;
      if (read.Unit != null) return new CardRead(read, j, ConfidenceCard, lines[name] + " | " + lines[j]);
      if (metric.Unit == "ratio" && RatioLine.IsMatch(text)) return new CardRead(read with { Unit = metric.Unit }, j, ConfidenceCard, lines[name] + " | " + lines[j]);
    }

    if (below.Count == 0) return null;
    var first = WithoutChange(metric, lines[below[0]]);
    if (BareNumberLine.IsMatch(first) && ReadValue(metric, first) is { } bare)
    {
      var raw = lines[name] + " | " + lines[below[0]];
      // The unit may be on a line of its own after the value.
      if (ImpliedUnit(metric) == null && below.Count > 1 && UnitOnlyLine.IsMatch(lines[below[1]]) && UnitConversion.Accepts(metric, lines[below[1]]))
      {
        return new CardRead(bare with { Unit = lines[below[1]] }, below[1], ConfidenceNextLine, raw + " | " + lines[below[1]]);
      }
      return new CardRead(bare with { Unit = ImpliedUnit(metric) }, below[0], ConfidenceNextLine, raw);
    }
    foreach (var j in below)
    {
      var text = WithoutChange(metric, lines[j]);
      if (UnitLike.IsMatch(text) && ReadValue(metric, text) is { } read) return new CardRead(read, j, ConfidenceNextLine, lines[name] + " | " + lines[j]);
    }
    return null;
  }

  /// <summary>The lines that can hold the value of the name on line <paramref name="name"/>.</summary>
  private List<int> CardBelow(string[] lines, bool[] consumed, int name)
  {
    // When this screen prints a verdict above each name, the next verdict is the next card, even
    // when that card's own name is not one we know.
    var hasTop = false;
    for (int j = name - 1, seen = 0; j >= 0 && seen < 3; j--)
    {
      if (lines[j].Length == 0) continue;
      seen++;
      if (CardTop.IsMatch(lines[j])) { hasTop = true; break; }
      if (lines[j].Any(char.IsDigit)) break;
    }

    var below = new List<int>();
    for (var j = name + 1; j < lines.Length && below.Count < CardLines; j++)
    {
      if (lines[j].Length == 0) continue;
      if (consumed[j] || (hasTop && CardTop.IsMatch(lines[j]))) break;
      if (MatchAlias(lines[j]) is { } next && (IsName(lines[j], next) || ReadValue(_catalogue.Find(next.Entry.MetricKey)!, lines[j][next.End..]) != null)) break;
      below.Add(j);
    }
    return below;
  }

  /// <summary>True when the line is the marker's name and nothing else that matters.</summary>
  private static bool IsName(string line, (AliasEntry Entry, int End) match)
  {
    if (Tokens(line).SequenceEqual(match.Entry.Tokens)) return true;
    var left = Tokens(Qualifier.Replace(line, " ")).ToList();
    foreach (var token in match.Entry.Tokens) left.Remove(token);
    return left.All(NameWords.Contains);
  }

  /// <summary>The line without the change since last time, so "1% 5.12 g/dL" reads as 5.12.</summary>
  private static string WithoutChange(Metric metric, string line) =>
    (metric.Unit == "%" ? ChangeThenPercent : Change).Replace(line, " ").Trim();

  /// <summary>Lowercase words, with the one spelling of triglycerides the alias table does not carry.</summary>
  private static string[] Tokens(string text) =>
    Word.Matches(text).Select(m => m.Value.ToLowerInvariant()).Select(w => w == "tgl" ? "tg" : w).ToArray();

  private (AliasEntry Entry, int End)? MatchAlias(string line)
  {
    var words = Word.Matches(line);
    if (words.Count == 0) return null;
    var tokens = Tokens(line);

    (AliasEntry Entry, int Start, int End)? best = null;
    foreach (var alias in _aliases)
    {
      for (var start = 0; start + alias.Tokens.Length <= tokens.Length; start++)
      {
        if (!Matches(tokens, start, alias.Tokens)) continue;
        var end = words[start + alias.Tokens.Length - 1].Index + words[start + alias.Tokens.Length - 1].Length;
        if (best == null || start < best.Value.Start || (start == best.Value.Start && alias.Tokens.Length > best.Value.Entry.Tokens.Length)
            || (start == best.Value.Start && alias.Tokens.Length == best.Value.Entry.Tokens.Length && alias.Alias.Length > best.Value.Entry.Alias.Length))
        {
          best = (alias, start, end);
        }
        break;
      }
    }
    return best == null ? null : (best.Value.Entry, best.Value.End);
  }

  private static bool Matches(string[] tokens, int start, string[] alias)
  {
    for (var i = 0; i < alias.Length; i++)
    {
      if (!string.Equals(tokens[start + i], alias[i], StringComparison.Ordinal)) return false;
    }
    return true;
  }

  private static ReadResult? ReadValue(Metric metric, string text)
  {
    var number = Number.Match(text);
    if (!number.Success) return null;
    if (!double.TryParse(number.Groups["num"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value)) return null;

    string? unit = null;
    string? flag = null;
    var tail = text[(number.Index + number.Length)..];
    var tokens = Token.Matches(tail).Select(m => m.Value).Take(4).ToList();
    foreach (var token in tokens)
    {
      var clean = token.Trim('(', ')', ',', ';', ':');
      if (flag == null && FlagWords.TryGetValue(token, out var f)) { flag = f; continue; }
      if (flag == null && FlagWords.TryGetValue(clean, out var f2)) { flag = f2; continue; }
      if (unit == null && clean.Length > 0 && UnitConversion.Accepts(metric, clean)) { unit = clean; continue; }
      // Anything else (a reference range, a note) ends the scan once we have a unit.
      if (unit != null && flag != null) break;
    }
    // A flag glyph may sit between the alias and the value: "ApoB H 128 mg/dL".
    if (flag == null)
    {
      var before = text[..number.Index].Trim();
      var lastBefore = Token.Matches(before).Select(m => m.Value).LastOrDefault();
      if (lastBefore != null && FlagWords.TryGetValue(lastBefore, out var f3)) flag = f3;
    }
    return new ReadResult(value, unit, flag);
  }

  /// <summary>A ratio has no printed unit; the catalogue's "ratio" is implied.</summary>
  private static string? ImpliedUnit(Metric metric) => metric.Unit == "ratio" ? metric.Unit : null;

  private sealed record AliasEntry(string MetricKey, string Alias, string[] Tokens);

  private sealed record ReadResult(double Value, string? Unit, string? Flag);

  private sealed record CardRead(ReadResult Read, int LastLine, double Confidence, string RawText);
}

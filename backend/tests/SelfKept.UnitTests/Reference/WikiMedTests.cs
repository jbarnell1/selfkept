using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using SelfKept.Core.Entities;
using SelfKept.Infrastructure.Services.Reference;
using Xunit;

namespace SelfKept.UnitTests.Reference;

/// <summary>Which questions WikiMed answers and which article titles a question names.</summary>
public class WikiMedQuestionTests
{
  [Theory]
  [InlineData("What is heart rate variability?")]
  [InlineData("Why does caffeine keep me awake")]
  [InlineData("Is it ok to run with a cold?")]
  [InlineData("What does ferritin measure?")]
  public void IsCandidate_HealthQuestions_AreCandidates(string message)
  {
    WikiMedQuestion.IsCandidate(message).Should().BeTrue();
  }

  [Theory]
  [InlineData("How did I sleep last night?")]
  [InlineData("Why is my HRV low this week?")]
  [InlineData("What was my resting heart rate yesterday?")]
  [InlineData("Had oats and berries for breakfast.")]
  [InlineData("")]
  public void IsCandidate_RecordQuestionsAndStatements_AreNot(string message)
  {
    WikiMedQuestion.IsCandidate(message).Should().BeFalse();
  }

  [Fact]
  public void Candidates_LongestRunOfWords_ComesFirst()
  {
    WikiMedQuestion.Candidates("What is heart rate variability?").Should().StartWith("Heart rate variability");
  }

  [Fact]
  public void Candidates_Alias_IsTriedBeforeTheWords()
  {
    WikiMedQuestion.Candidates("Is a high HRV good?")[0].Should().Be("Heart rate variability");
    WikiMedQuestion.Candidates("Should I train with a cold?")[0].Should().Be("Common cold");
  }

  [Fact]
  public void Candidates_Plural_AlsoTriesTheSingular()
  {
    WikiMedQuestion.Candidates("What causes migraines?").Should().ContainInOrder("Migraines", "Migraine");
  }

  [Fact]
  public void Candidates_StopwordsAndNumbers_AreSkipped()
  {
    var candidates = WikiMedQuestion.Candidates("Why does caffeine keep me awake after 3 coffees?");
    candidates[0].Should().Be("Caffeine");
    candidates.Should().NotContain(c => c.StartsWith("Why", StringComparison.Ordinal) || c.Contains('3'));
  }

  [Fact]
  public void TitleInText_WholeWordsIgnoringQualifier_Matches()
  {
    WikiMedQuestion.TitleInText("Ferritin (protein)", "what does ferritin tell me").Should().BeTrue();
    WikiMedQuestion.TitleInText("Iron", "what about ironing").Should().BeFalse();
  }
}

/// <summary>The lead of an article as plain text.</summary>
public class WikiMedLeadTests
{
  [Fact]
  public void Excerpt_LeadParagraphs_WithoutCitationsOrLaterSections()
  {
    var html = FakeKiwixClient.Page("Ferritin", "Ferritin is a protein inside cells that stores iron and releases it in a controlled way.");

    var excerpt = WikiMedLead.Excerpt(html);

    excerpt.Should().Be("Ferritin is a protein inside cells that stores iron and releases it in a controlled way.");
    WikiMedLead.Title(html).Should().Be("Ferritin");
  }

  [Fact]
  public void Excerpt_StylesTablesAndShortParagraphs_AreDropped()
  {
    var html = "<section data-mw-section-id=\"0\"><style>.x{color:red}</style><p class=\"mw-empty-elt\"></p>" +
      "<table class=\"infobox\"><tr><td><p>Infobox text that is long enough to count here</p></td></tr></table>" +
      "<p>Sleep is a <a href=\"Rest\">state</a> of reduced mental and physical activity &amp; rest.</p></section>";

    WikiMedLead.Excerpt(html).Should().Be("Sleep is a state of reduced mental and physical activity & rest.");
  }

  [Fact]
  public void Cut_LongText_EndsAtASentence()
  {
    var text = string.Join(' ', Enumerable.Repeat("This sentence is about forty characters.", 30));

    var cut = WikiMedLead.Cut(text, 200);

    cut.Length.Should().BeLessThanOrEqualTo(200);
    cut.Should().EndWith(".");
  }
}

/// <summary>kiwix-serve's search RSS and how the client follows redirects.</summary>
public class KiwixClientTests
{
  private const string Book = "mdwiki_en_all_maxi_2025-11";

  [Fact]
  public void ParseSearch_Items_GiveTitleAndArticle()
  {
    var xml = $"""
      <rss><channel><title>Search: creatinine</title>
        <link>/search?pattern=creatinine</link>
        <item><title>Urea-to-creatinine ratio</title><link>/content/{Book}/Urea-to-creatinine_ratio</link>
          <description>The <b>creatinine</b> ratio</description><book><title>MDWiki</title></book></item>
        <item><title>Breakfast, lunch, and dinner sign</title><link>/content/{Book}/Breakfast%2C_lunch%2C_and_dinner_sign</link></item>
        <item><title>Elsewhere</title><link>/content/other_book/Elsewhere</link></item>
      </channel></rss>
      """;

    var hits = KiwixClient.ParseSearch(xml, Book);

    hits.Should().Equal(new KiwixHit("Urea-to-creatinine ratio", "Urea-to-creatinine_ratio"), new KiwixHit("Breakfast, lunch, and dinner sign", "Breakfast,_lunch,_and_dinner_sign"));
  }

  [Fact]
  public void ParseSearch_NotXml_IsEmpty()
  {
    KiwixClient.ParseSearch("<html>oops", Book).Should().BeEmpty();
  }

  private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
  {
    public List<Uri> Seen { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      Seen.Add(request.RequestUri!);
      return Task.FromResult(respond(request));
    }
  }

  private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
  {
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
  }

  private static KiwixClient Client(Handler handler) =>
    new(new Factory(handler), new StaticOptionsMonitor<KiwixOptions>(new KiwixOptions { BaseUrl = "http://kiwix:8080", Book = Book }));

  [Fact]
  public async Task GetArticle_RedirectInsideTheBook_IsFollowed()
  {
    var handler = new Handler(r => r.RequestUri!.AbsolutePath.EndsWith("/LDL_cholesterol", StringComparison.Ordinal)
      ? new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri($"/content/{Book}/Low-density_lipoprotein", UriKind.Relative) } }
      : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(FakeKiwixClient.Page("Low-density lipoprotein", "LDL is one of the lipoprotein particles that carry fat molecules.")) });

    var article = await Client(handler).GetArticleAsync("LDL cholesterol", CancellationToken.None);

    article.Should().NotBeNull();
    article!.Article.Should().Be("Low-density_lipoprotein");
    article.Title.Should().Be("Low-density lipoprotein");
    handler.Seen.Should().OnlyContain(u => u.Host == "kiwix");
  }

  [Fact]
  public async Task GetArticle_RedirectToAnotherHost_IsNotFollowed()
  {
    var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://elsewhere.example.com/x") } });

    var article = await Client(handler).GetArticleAsync("Sleep", CancellationToken.None);

    article.Should().BeNull();
    handler.Seen.Should().ContainSingle();
  }

  [Fact]
  public async Task GetArticle_Missing_IsNull()
  {
    var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

    (await Client(handler).GetArticleAsync("Creatinine", CancellationToken.None)).Should().BeNull();
  }
}

/// <summary>WikiMed as the assistant and the cards use it, over a fake kiwix-serve.</summary>
public class WikiMedLibraryTests
{
  private readonly FakeKiwixClient _kiwix = new();
  private readonly TestClock _clock = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
  private readonly KiwixOptions _options = new() { BaseUrl = "http://kiwix:8080", Book = "mdwiki_en_all_maxi_2025-11", PublicUrl = "https://box.example.ts.net:10112" };

  private WikiMedLibrary Library() => new(_kiwix, new StaticOptionsMonitor<KiwixOptions>(_options), _clock, NullLogger<WikiMedLibrary>.Instance);

  [Fact]
  public async Task ForQuestion_TitleInTheQuestion_GivesTheArticleAndItsLead()
  {
    _kiwix.With("Heart_rate_variability", "Heart rate variability", "Heart rate variability is the variation in the time between heartbeats.");

    var match = await Library().ForQuestionAsync("What is heart rate variability?");

    match.Should().NotBeNull();
    match!.Title.Should().Be("Heart rate variability");
    match.Article.Should().Be("Heart_rate_variability");
    match.Excerpt.Should().Be("Heart rate variability is the variation in the time between heartbeats.");
  }

  [Fact]
  public async Task ForQuestion_NoTitle_FallsBackToASearchWhoseTitleIsInTheQuestion()
  {
    // The article's name differs from its title, so only the search can find it.
    _kiwix.Articles["Insomnia_x"] = new KiwixArticle("Insomnia", "Insomnia", FakeKiwixClient.Page("Insomnia", "Insomnia is a sleep disorder where people have trouble sleeping."));
    _kiwix.Searches["insomnia treated"] = [new("Melatonin", "Melatonin"), new("Insomnia", "Insomnia_x")];

    var match = await Library().ForQuestionAsync("How is insomnia treated?");

    match!.Title.Should().Be("Insomnia");
    _kiwix.Requests.Should().NotContain("article:Melatonin");
  }

  [Fact]
  public async Task ForQuestion_AboutOwnRecord_CallsNothing()
  {
    var match = await Library().ForQuestionAsync("How did I sleep last night?");

    match.Should().BeNull();
    _kiwix.Requests.Should().BeEmpty();
  }

  [Fact]
  public async Task ForQuestion_Off_CallsNothing()
  {
    _options.BaseUrl = string.Empty;

    (await Library().ForQuestionAsync("What is ferritin?")).Should().BeNull();
    _kiwix.Requests.Should().BeEmpty();
  }

  [Fact]
  public async Task ForQuestion_LibraryDown_IsNullAndPausesForAMinute()
  {
    _kiwix.Failure = new HttpRequestException("connection refused");
    var library = Library();

    (await library.ForQuestionAsync("What is ferritin?")).Should().BeNull();
    var calls = _kiwix.Requests.Count;
    (await library.ForQuestionAsync("What is ferritin?")).Should().BeNull();
    _kiwix.Requests.Count.Should().Be(calls);

    _kiwix.Failure = null;
    _kiwix.With("Ferritin", "Ferritin", "Ferritin is a protein inside cells that stores iron.");
    _clock.Advance(TimeSpan.FromMinutes(2));
    (await library.ForQuestionAsync("What is ferritin?"))!.Title.Should().Be("Ferritin");
  }

  [Fact]
  public async Task ForQuestion_SecondTime_IsCached()
  {
    _kiwix.With("Ferritin", "Ferritin", "Ferritin is a protein inside cells that stores iron.");
    var library = Library();
    await library.ForQuestionAsync("What is ferritin?");
    var calls = _kiwix.Requests.Count;

    await library.ForQuestionAsync("what is ferritin");

    _kiwix.Requests.Count.Should().Be(calls);
  }

  [Fact]
  public async Task ForInsight_MappedKind_LinksThePublicAddress()
  {
    _kiwix.With("Sleep_deprivation", "Sleep deprivation", "Sleep deprivation is a condition of not having enough sleep.");

    var link = await Library().ForInsightAsync(InsightKinds.SleepDebt, []);

    link.Should().Be(new SelfKept.Core.DTOs.ReferenceDto("WikiMed", "Sleep deprivation", "https://box.example.ts.net:10112/content/mdwiki_en_all_maxi_2025-11/Sleep_deprivation"));
  }

  [Fact]
  public async Task ForInsight_LabArticleMissingFromTheBook_SearchesTheMarkerName()
  {
    _kiwix.Articles["Triglycerides"] = new KiwixArticle("Triglycerides", "Triglycerides", FakeKiwixClient.Page("Triglycerides", "Triglycerides are a kind of fat found in the blood."));
    _kiwix.Searches["Triglycerides"] = [new("Triglycerides", "Triglycerides")];

    var link = await Library().ForInsightAsync(InsightKinds.LabOutOfRange, ["lab.triglycerides", "lab.ldl"]);

    link!.Title.Should().Be("Triglycerides");
  }

  [Fact]
  public void Markers_EveryCatalogueLabMarker_HasAnArticle()
  {
    var labs = SelfKept.Infrastructure.Data.MetricSeed.All.Where(m => m.Key.StartsWith("lab.", StringComparison.Ordinal)).Select(m => m.Key);

    labs.Should().OnlyContain(k => WikiMedTopics.Markers.ContainsKey(k));
  }

  [Fact]
  public async Task ForInsight_MoodAndGoalCards_HaveNoLink()
  {
    (await Library().ForInsightAsync(InsightKinds.MoodLowRun, [])).Should().BeNull();
    (await Library().ForInsightAsync(InsightKinds.GoalReached, [])).Should().BeNull();
    _kiwix.Requests.Should().BeEmpty();
  }

  [Fact]
  public void Link_NoPublicUrl_HasTitleOnly()
  {
    _options.PublicUrl = string.Empty;

    Library().Link("Ferritin", "Ferritin").Should().Be(new SelfKept.Core.DTOs.ReferenceDto("WikiMed", "Ferritin", null));
  }

  [Theory]
  [InlineData("mdwiki_en_all_maxi_2025-11", true)]
  [InlineData("../etc", false)]
  [InlineData("a b", false)]
  [InlineData("", false)]
  public void IsSafeBook_OnlyContentIds(string book, bool safe)
  {
    KiwixOptions.IsSafeBook(book).Should().Be(safe);
  }
}

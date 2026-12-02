using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using SelfKept.Core.DTOs;
using SelfKept.Infrastructure.Services.Assistant;
using SelfKept.Infrastructure.Services.Reference;
using Xunit;

namespace SelfKept.UnitTests.Reference;

/// <summary>Follow-ups on the last article, the citation code adds under a reply, and the prompt it gives the model.</summary>
public class WikiMedFollowUpTests
{
  [Theory]
  [InlineData("yes please")]
  [InlineData("Yes please!")]
  [InlineData("sure")]
  [InlineData("ok, tell me more")]
  [InlineData("Tell me more.")]
  [InlineData("go on")]
  [InlineData("more about that")]
  [InlineData("yeah thanks")]
  public void IsFollowUp_ShortAsksForMore_AreFollowUps(string text)
  {
    WikiMedQuestion.IsFollowUp(text).Should().BeTrue();
  }

  [Theory]
  [InlineData("yes I slept badly")]
  [InlineData("what is ferritin?")]
  [InlineData("Had oats for breakfast.")]
  [InlineData("")]
  public void IsFollowUp_AnythingElse_IsNot(string text)
  {
    WikiMedQuestion.IsFollowUp(text).Should().BeFalse();
  }

  [Fact]
  public void Citation_WithAddress_IsTitleThenAddress()
  {
    var citation = AssistantTemplates.Citation(new ReferenceDto("WikiMed", "Ferritin", "https://box.example.ts.net:10112/content/b/Ferritin"));

    citation.Should().Be("\n\nFrom WikiMed: Ferritin\nhttps://box.example.ts.net:10112/content/b/Ferritin");
    AssistantTemplates.WithoutCitation("Ferritin stores iron." + citation).Should().Be("Ferritin stores iron.");
  }

  [Fact]
  public void Citation_WithoutAddress_IsTitleOnly()
  {
    AssistantTemplates.Citation(new ReferenceDto("WikiMed", "Ferritin", null)).Should().Be("\n\nFrom WikiMed: Ferritin");
  }

  [Fact]
  public void WithoutCitation_PlainReply_IsUnchanged()
  {
    AssistantTemplates.WithoutCitation("You slept well.").Should().Be("You slept well.");
  }

  [Fact]
  public void SystemLine_AsksForTheKeyPoints_AndNeverToMentionTheSource()
  {
    var line = AssistantTemplates.WikiMedSystemLine("Ferritin", "Ferritin stores iron.");

    line.Should().Contain("key points").And.Contain("Do not mention the reference").And.EndWith("Ferritin stores iron.");
    line.Should().NotContain("shows a link under your reply");
    AssistantTemplates.WikiMedSystemLine("Ferritin", "x", more: true).Should().Contain("asked to hear more");
  }

  [Fact]
  public void Excerpt_Body_StartsAfterTheLead()
  {
    var html = FakeKiwixClient.Page("Ferritin", "Ferritin is a protein inside cells that stores iron for later use.");

    WikiMedLead.Excerpt(html, 600, leadOnly: false).Should().StartWith("Later text the excerpt must not reach");
    WikiMedLead.Excerpt("<section data-mw-section-id=\"0\"><p>Only a lead paragraph that is long enough here.</p></section>", 600, leadOnly: false).Should().BeEmpty();
  }

  [Fact]
  public async Task ForArticle_More_GivesTheBody_ElseTheLead()
  {
    var kiwix = new FakeKiwixClient().With("Ferritin", "Ferritin", "Ferritin is a protein inside cells that stores iron for later use.");
    var library = new WikiMedLibrary(kiwix, new StaticOptionsMonitor<KiwixOptions>(new KiwixOptions { BaseUrl = "http://kiwix:8080", Book = "b" }),
      new TestClock(DateTimeOffset.UnixEpoch), NullLogger<WikiMedLibrary>.Instance);

    (await library.ForArticleAsync("Ferritin", more: true))!.Excerpt.Should().StartWith("Later text");
    (await library.ForArticleAsync("Ferritin"))!.Excerpt.Should().StartWith("Ferritin is a protein");
    (await library.ForArticleAsync("Gone")).Should().BeNull();
  }
}

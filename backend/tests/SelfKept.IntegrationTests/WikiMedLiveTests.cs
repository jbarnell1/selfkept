using System.Net;
using System.Text.Json;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace SelfKept.IntegrationTests;

/// <summary>Skips unless a model server and a kiwix-serve with WikiMed are named in the environment.</summary>
public sealed class RequiresWikiMedFactAttribute : FactAttribute
{
  public const string AiUrl = "SELFKEPT_TEST_AI_URL";
  public const string AiModel = "SELFKEPT_TEST_AI_MODEL";
  public const string KiwixUrl = "SELFKEPT_TEST_KIWIX_URL";
  public const string KiwixBook = "SELFKEPT_TEST_KIWIX_BOOK";

  public RequiresWikiMedFactAttribute()
  {
    if (new[] { AiUrl, AiModel, KiwixUrl, KiwixBook }.Any(v => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(v))))
    {
      Skip = $"{AiUrl}, {AiModel}, {KiwixUrl} and {KiwixBook} are not set; point them at a model server and a kiwix-serve with WikiMed to run this test.";
    }
  }

  public static string Get(string name) => Environment.GetEnvironmentVariable(name)!;
}

/// <summary>
/// The chat against a real model and a real WikiMed (opt-in): a health question and a "yes please"
/// after it both carry the article, and neither reply only says that background exists.
/// </summary>
public class WikiMedLiveTests(ITestOutputHelper output)
{
  [RequiresWikiMedFact]
  public async Task Question_ThenYesPlease_BothCarryTheArticleAndUseIt()
  {
    using var root = new ApiFactory();
    var app = root.WithWebHostBuilder(b =>
    {
      b.UseSetting("Ai:Enabled", "true");
      b.UseSetting("Ai:BaseUrl", RequiresWikiMedFactAttribute.Get(RequiresWikiMedFactAttribute.AiUrl));
      b.UseSetting("Ai:Model", RequiresWikiMedFactAttribute.Get(RequiresWikiMedFactAttribute.AiModel));
      b.UseSetting("Ai:ReasoningEffort", "none");
      b.UseSetting("Ai:InteractiveHeader", "X-GPU-Priority: interactive");
      b.UseSetting("Ai:TimeoutSeconds", "60");
      b.UseSetting("Kiwix:BaseUrl", RequiresWikiMedFactAttribute.Get(RequiresWikiMedFactAttribute.KiwixUrl));
      b.UseSetting("Kiwix:Book", RequiresWikiMedFactAttribute.Get(RequiresWikiMedFactAttribute.KiwixBook));
      b.UseSetting("Kiwix:PublicUrl", RequiresWikiMedFactAttribute.Get(RequiresWikiMedFactAttribute.KiwixUrl));
      b.UseSetting("Kiwix:TimeoutSeconds", "15");
    });
    var client = app.CreateClient();
    var register = await client.PostJsonAsync("/api/auth/register", new { email = $"ada-{Guid.NewGuid():N}@example.com", password = "correct horse battery staple", displayName = "Ada" });
    client.UseBearer((await register.ReadJsonAsync()).GetProperty("accessToken").GetString()!);
    var conversation = (await (await client.PostJsonAsync("/api/assistant/conversations", new { })).ReadJsonAsync()).GetProperty("id").GetGuid();

    foreach (var text in new[] { "what is hrv?", "yes please" })
    {
      var response = await client.PostJsonAsync($"/api/assistant/conversations/{conversation}/messages", new { text });
      response.StatusCode.Should().Be(HttpStatusCode.OK);
      var body = await response.Content.ReadAsStringAsync();
      var last = body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)[^1];
      var done = JsonDocument.Parse(last.Split('\n').Single(l => l.StartsWith("data: ", StringComparison.Ordinal))["data: ".Length..]).RootElement;
      output.WriteLine($"> {text}\n{done.GetProperty("origin").GetString()}: {done.GetProperty("text").GetString()}\nreference: {done.GetProperty("reference")}\n");

      done.GetProperty("reference").GetProperty("title").GetString().Should().Be("Heart rate variability");
      var reply = done.GetProperty("text").GetString()!;
      reply.Should().Contain("From WikiMed: Heart rate variability");
      reply.Should().NotContainEquivalentOf("information available");
      reply.Should().NotContainEquivalentOf("many articles");
    }
  }
}

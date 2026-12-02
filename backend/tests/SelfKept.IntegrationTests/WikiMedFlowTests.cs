using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SelfKept.Core.Interfaces;
using SelfKept.Infrastructure.Services.Reference;
using Xunit;

namespace SelfKept.IntegrationTests;

/// <summary>
/// WikiMed in the chat over HTTP, with a fake kiwix-serve and a fake local model: code finds the
/// article, the model reads its lead, the reply carries the link, and a red flag never looks
/// anything up. Off, nothing is called.
/// </summary>
public class WikiMedFlowTests
{
  private const string Book = "mdwiki_en_all_maxi_2025-11";
  private const string Lead = "Heart rate variability is the variation in the time between heartbeats.";

  private sealed class Kiwix : IKiwixClient
  {
    public List<string> Requests { get; } = [];

    public Task<IReadOnlyList<KiwixHit>> SearchAsync(string pattern, int count, CancellationToken ct)
    {
      Requests.Add(pattern);
      return Task.FromResult<IReadOnlyList<KiwixHit>>([]);
    }

    public Task<KiwixArticle?> GetArticleAsync(string article, CancellationToken ct)
    {
      Requests.Add(article);
      return Task.FromResult(article == "Heart_rate_variability"
        ? new KiwixArticle(article, "Heart rate variability", $"<title>Heart rate variability</title><section data-mw-section-id=\"0\"><p>{Lead}</p></section>")
        : null);
    }
  }

  private sealed class Model : IChatModel
  {
    public bool Enabled => true;
    public string ModelName => "fake-local";
    public string? System { get; private set; }
    public IReadOnlyList<ChatTurn> Turns { get; private set; } = [];

    public Task<ChatCompletion> CompleteAsync(string system, string user, ChatOptions options, CancellationToken ct = default) =>
      Task.FromResult(new ChatCompletion("Fine.", 1, 1));

    public Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatTurn> turns, ChatOptions options, CancellationToken ct = default) =>
      CompleteAsync(string.Empty, string.Empty, options, ct);

    public async IAsyncEnumerable<string> StreamAsync(IReadOnlyList<ChatTurn> turns, ChatOptions options, [EnumeratorCancellation] CancellationToken ct = default)
    {
      System = turns[0].Content;
      Turns = turns;
      await Task.Yield();
      yield return "It is how much the gap between beats changes.";
    }

    public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
  }

  private static (ApiFactory Root, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> App, Kiwix Kiwix, Model Model) Create(bool on)
  {
    var kiwix = new Kiwix();
    var model = new Model();
    var root = new ApiFactory();
    var app = root.WithWebHostBuilder(b =>
    {
      if (on)
      {
        b.UseSetting("Kiwix:BaseUrl", "http://kiwix:8080");
        b.UseSetting("Kiwix:Book", Book);
        b.UseSetting("Kiwix:PublicUrl", "https://box.example.ts.net:10112");
      }
      b.ConfigureTestServices(s =>
      {
        s.RemoveAll<IChatModel>();
        s.AddSingleton<IChatModel>(model);
        s.RemoveAll<IKiwixClient>();
        s.AddSingleton<IKiwixClient>(kiwix);
      });
    });
    return (root, app, kiwix, model);
  }

  private static async Task<HttpClient> SignedInAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> app)
  {
    var client = app.CreateClient();
    var response = await client.PostJsonAsync("/api/auth/register", new { email = $"ada-{Guid.NewGuid():N}@example.com", password = "correct horse battery staple", displayName = "Ada" });
    response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    client.UseBearer((await response.ReadJsonAsync()).GetProperty("accessToken").GetString()!);
    return client;
  }

  private static async Task<(Guid Conversation, JsonElement Done)> AskAsync(HttpClient client, string text, Guid? existing = null)
  {
    var conversation = existing ?? (await (await client.PostJsonAsync("/api/assistant/conversations", new { })).ReadJsonAsync()).GetProperty("id").GetGuid();
    var response = await client.PostJsonAsync($"/api/assistant/conversations/{conversation}/messages", new { text });
    response.StatusCode.Should().Be(HttpStatusCode.OK);
    var body = await response.Content.ReadAsStringAsync();
    var last = body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)[^1];
    var data = last.Split('\n').Single(l => l.StartsWith("data: ", StringComparison.Ordinal))["data: ".Length..];
    return (conversation, JsonDocument.Parse(data).RootElement.Clone());
  }

  [Fact]
  public async Task HealthQuestion_ModelReadsTheLead_AndTheReplyLinksTheArticle()
  {
    var (root, app, kiwix, model) = Create(on: true);
    using var host = root;
    var ada = await SignedInAsync(app);

    var (conversation, done) = await AskAsync(ada, "What is heart rate variability?");

    done.GetProperty("origin").GetString().Should().Be("model");
    var reference = done.GetProperty("reference");
    reference.GetProperty("source").GetString().Should().Be("WikiMed");
    reference.GetProperty("title").GetString().Should().Be("Heart rate variability");
    reference.GetProperty("url").GetString().Should().Be($"https://box.example.ts.net:10112/content/{Book}/Heart_rate_variability");
    model.System.Should().Contain("Reference text on \"Heart rate variability\"").And.Contain(Lead).And.NotContain("app shows a link");
    done.GetProperty("text").GetString().Should().Be($"It is how much the gap between beats changes.\n\nFrom WikiMed: Heart rate variability\nhttps://box.example.ts.net:10112/content/{Book}/Heart_rate_variability");
    kiwix.Requests.Should().Contain("Heart_rate_variability");

    var thread = await (await ada.GetAsync($"/api/assistant/conversations/{conversation}")).ReadJsonAsync();
    var messages = thread.GetProperty("messages");
    messages[1].GetProperty("reference").GetProperty("title").GetString().Should().Be("Heart rate variability");
    messages[0].GetProperty("reference").ValueKind.Should().Be(JsonValueKind.Null);
  }

  [Fact]
  public async Task YesPlease_AfterAnArticle_KeepsItAndAsksForMore()
  {
    var (root, app, kiwix, model) = Create(on: true);
    using var host = root;
    var ada = await SignedInAsync(app);
    var (conversation, _) = await AskAsync(ada, "What is heart rate variability?");

    var (_, done) = await AskAsync(ada, "yes please", conversation);

    done.GetProperty("reference").GetProperty("title").GetString().Should().Be("Heart rate variability");
    done.GetProperty("text").GetString().Should().EndWith("Heart_rate_variability");
    model.System.Should().Contain("asked to hear more");
    model.Turns[^1].Content.Should().Be("Tell me more about Heart rate variability.");
    // The earlier reply goes back to the model without the citation code added.
    model.Turns.Where(t => t.Role == ChatTurn.Assistant).Should().OnlyContain(t => !t.Content.Contains("From WikiMed") && !t.Content.Contains("https://"));
    var thread = await (await ada.GetAsync($"/api/assistant/conversations/{conversation}")).ReadJsonAsync();
    thread.GetProperty("messages")[2].GetProperty("content").GetString().Should().Be("yes please");
  }

  [Fact]
  public async Task YesPlease_WithNoArticleBefore_LooksNothingUp()
  {
    var (root, app, kiwix, _) = Create(on: true);
    using var host = root;
    var ada = await SignedInAsync(app);
    var (conversation, _) = await AskAsync(ada, "Had oats for breakfast.");

    var (_, done) = await AskAsync(ada, "yes please", conversation);

    done.GetProperty("reference").ValueKind.Should().Be(JsonValueKind.Null);
    kiwix.Requests.Should().BeEmpty();
  }

  [Fact]
  public async Task RedFlag_LooksNothingUp()
  {
    var (root, app, kiwix, _) = Create(on: true);
    using var host = root;
    var ada = await SignedInAsync(app);

    var (_, done) = await AskAsync(ada, "Is crushing chest pain a heart attack?");

    done.GetProperty("redFlag").GetBoolean().Should().BeTrue();
    done.GetProperty("reference").ValueKind.Should().Be(JsonValueKind.Null);
    kiwix.Requests.Should().BeEmpty();
  }

  [Fact]
  public async Task Off_CallsNothing()
  {
    var (root, app, kiwix, model) = Create(on: false);
    using var host = root;
    var ada = await SignedInAsync(app);

    var (_, done) = await AskAsync(ada, "What is heart rate variability?");

    done.GetProperty("reference").ValueKind.Should().Be(JsonValueKind.Null);
    kiwix.Requests.Should().BeEmpty();
    model.System.Should().NotContain("WikiMed");
  }
}

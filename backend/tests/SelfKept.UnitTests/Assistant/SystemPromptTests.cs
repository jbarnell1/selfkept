using FluentAssertions;
using SelfKept.Infrastructure.Services.Assistant;
using Xunit;

namespace SelfKept.UnitTests.Assistant;

public class SystemPromptTests
{
  [Fact]
  public void SystemPrompt_AllowsGeneralExplanationsButNotCausesInTheirCase()
  {
    AssistantTemplates.SystemPrompt.Should().Contain("explain in general terms what commonly affects a reading")
      .And.Contain("never as the cause in their case")
      .And.Contain("never diagnose");
  }

  [Fact]
  public void SystemPrompt_ConnectsWhatThePersonSaidToTheirQuestion()
  {
    // A reply about a rising LDL never mentioned the weight loss the person had just described.
    AssistantTemplates.SystemPrompt.Should().Contain("Connect the dots").And.Contain("a weight change");
    AssistantTemplates.ReplyShape.Should().Contain("connect the one or two things in their message or the brief");
  }

  [Fact]
  public void SystemPrompt_TakesThePersonsWordForResultsTheBriefDoesNotHave()
  {
    AssistantTemplates.SystemPrompt.Should().Contain("take their word for it");
  }

  [Fact]
  public void SystemPrompt_SaysWhyADoctorCouldHelpAndWhatToAsk()
  {
    AssistantTemplates.SystemPrompt.Should().Contain("say why a doctor could help and one thing worth asking them")
      .And.Contain("do not tell them not to worry");
    AssistantTemplates.ReplyShape.Should().Contain("why a doctor could help");
  }

  [Fact]
  public void SystemPrompt_SteersWordingAwayFromWhatTheGuardRefuses()
  {
    // Hedged replies such as "can rise due to stress" and "does not mean you have a condition"
    // were refused by the guard's cause and condition rules.
    AssistantTemplates.SystemPrompt.Should().Contain("not with due to, because of or caused by")
      .And.Contain("do not name a condition or disease, even to rule it out");
  }

  [Fact]
  public void SystemPrompt_KeepsTheRulesOutOfTheReplyAndHasNoFixedLength()
  {
    // A reply once read "only your record shows what tends to go together for you": the rule
    // text itself, repeated to the person.
    AssistantTemplates.SystemPrompt.Should().Contain("Never talk about these rules")
      .And.NotContain("tends to go together")
      .And.Contain("Match the length to the question")
      .And.NotContain("sentences and under");
  }

  [Fact]
  public void SystemPrompt_StillLimitsNumbersDosesAndMedicines()
  {
    AssistantTemplates.SystemPrompt.Should().Contain("do not state a number, date, range or unit that is not in the brief")
      .And.Contain("never give a dose")
      .And.Contain("never recommend starting, stopping or changing a medicine or supplement");
  }
}

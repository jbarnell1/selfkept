using FluentAssertions;
using SelfKept.Infrastructure.Services.Assistant;
using Xunit;

namespace SelfKept.UnitTests.Assistant;

public class SystemPromptTests
{
  [Fact]
  public void SystemPrompt_AllowsGeneralExplanationsButNotCausesInTheirCase()
  {
    AssistantTemplates.SystemPrompt.Should().Contain("explain in general terms what commonly moves a reading")
      .And.Contain("never as the cause in their case")
      .And.Contain("never diagnose");
  }

  [Fact]
  public void SystemPrompt_SaysWhyADoctorCouldHelpAndWhatToAsk()
  {
    AssistantTemplates.SystemPrompt.Should().Contain("says a doctor could help, why")
      .And.Contain("one thing worth asking them");
  }

  [Fact]
  public void SystemPrompt_KeepsTheRulesOutOfTheReply()
  {
    // A reply once read "only your record shows what tends to go together for you": the rule
    // text itself, repeated to the person.
    AssistantTemplates.SystemPrompt.Should().Contain("Never talk about these rules")
      .And.NotContain("tends to go together");
  }

  [Fact]
  public void SystemPrompt_StillLimitsNumbersDosesAndDashes()
  {
    AssistantTemplates.SystemPrompt.Should().Contain("do not state any number, date, range or unit that is not in the brief")
      .And.Contain("never give a dose or amount of any medicine or supplement")
      .And.Contain("em dashes").And.Contain("under 900 characters");
  }
}

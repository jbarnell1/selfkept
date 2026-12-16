using SelfKept.Core.Entities;
using FluentAssertions;
using SelfKept.Infrastructure.Data;
using SelfKept.Infrastructure.Services.Labs;
using SelfKept.UnitTests.Collect;
using Xunit;

namespace SelfKept.UnitTests.Labs;

/// <summary>The five parsing steps of docs/labs-design.md over text in the shape of the Rythm results screen.</summary>
public class LabParserTests
{
  private static readonly LabParser Parser = new(new SeedCatalogue(), LabSeed.Aliases);

  [Fact]
  public void Parse_WiderCatalogueLines_MatchEachNewMarker_WithItsUnit()
  {
    const string text = """
      ALT (SGPT) 31 U/L
      AST (SGOT) 27 U/L
      Platelet count 250 10^9/L
      WBC 6.1 10^9/L
      RBC 4.9 10^12/L
      MCV 88 fL
      Hemoglobin A1c 5.4 %
      Glucose, fasting 5.2 mmol/L
      Cystatin C 0.82 mg/L
      Transferrin saturation 31 %
      Serum iron 96 ug/dL
      Total iron binding capacity 310 ug/dL
      """;

    var result = Parser.Parse(text);

    result.Candidates.Select(c => c.MetricKey).Should().BeEquivalentTo(LabMetricKeys.CrossReferenceAdditions);
    var byKey = result.Candidates.ToDictionary(c => c.MetricKey);
    byKey[LabMetricKeys.FastingGlucose].Unit.Should().Be("mmol/L");
    byKey[LabMetricKeys.Iron].Value.Should().Be(96);
    byKey[LabMetricKeys.Tibc].Value.Should().Be(310);
    byKey[LabMetricKeys.TransferrinSaturation].Value.Should().Be(31);
  }

  [Fact]
  public void Parse_FullRythmPanel_MatchesAllThirtyMarkers_WithUnitsAndFlags()
  {
    var result = Parser.Parse(RythmText.FullPanel);

    result.Candidates.Should().HaveCount(30);
    result.Candidates.Select(c => c.MetricKey).Should().OnlyHaveUniqueItems();
    result.Candidates.Select(c => c.MetricKey).Should().BeEquivalentTo(
      MetricSeed.All.Where(m => m.IsLab && !LabMetricKeys.CrossReferenceAdditions.Contains(m.Key)).Select(m => m.Key),
      "the Rythm panel carries the 30 original markers; the wider catalogue is not on it");
    result.Candidates.Should().OnlyContain(c => c.Confidence == LabParser.ConfidenceFull, "every line carries a unit (ratios imply theirs)");

    var byKey = result.Candidates.ToDictionary(c => c.MetricKey);
    byKey["lab.apob"].Value.Should().Be(128);
    byKey["lab.apob"].Unit.Should().Be("mg/dL");
    byKey["lab.apob"].Flag.Should().Be("high");
    byKey["lab.apob"].Line.Should().Be(15);
    byKey["lab.vitamin_d"].Flag.Should().Be("low");
    byKey["lab.hdl"].Flag.Should().BeNull();
    byKey["lab.progesterone"].Value.Should().Be(0.2, "a '<' bound keeps the number");
    byKey["lab.shbg"].Value.Should().Be(42.5);
    byKey["lab.hscrp"].Unit.Should().Be("mg/L");
    byKey["lab.hematocrit"].Unit.Should().Be("%");
    byKey["lab.egfr"].Unit.Should().Be("mL/min/1.73m2");
    byKey["lab.ldl_apob_ratio"].Value.Should().Be(1.02);
    byKey["lab.ldl_apob_ratio"].Unit.Should().Be("ratio");
    byKey["lab.tc_hdl_ratio"].Value.Should().Be(4.4);
    byKey["lab.tg_hdl_ratio"].Value.Should().Be(3.4);
    byKey["lab.total_testosterone"].Value.Should().Be(540);
    byKey["lab.free_testosterone"].Value.Should().Be(98);
    byKey["lab.total_cholesterol"].Value.Should().Be(212);
    byKey["lab.remnant_cholesterol"].Value.Should().Be(33);
    byKey["lab.free_t3"].Value.Should().Be(3.1);
    byKey["lab.free_t4"].Value.Should().Be(1.2);
    byKey["lab.apob"].DisplayName.Should().Be("ApoB");

    result.UnmatchedLines.Should().BeEquivalentTo(new[] { "Rythm Health", "Monthly panel", "Collected 20 Oct 2026", "Hormones", "Thyroid", "Heart", "Nutrients", "Blood", "Kidney", "Liver" });
  }

  [Fact]
  public void Parse_ValueOnTheNextLine_IsRead_AndAUnitLineAfterThat()
  {
    var text = "ApoB\n92 mg/dL\nLDL cholesterol\n101\nmg/dL\nHDL cholesterol\n\n55 mg/dL";

    var result = Parser.Parse(text);

    result.Candidates.Should().HaveCount(3);
    var apob = result.Candidates.Single(c => c.MetricKey == "lab.apob");
    apob.Value.Should().Be(92);
    apob.Unit.Should().Be("mg/dL");
    apob.Confidence.Should().Be(LabParser.ConfidenceCard);
    apob.Line.Should().Be(0);
    apob.RawText.Should().Be("ApoB | 92 mg/dL");
    var ldl = result.Candidates.Single(c => c.MetricKey == "lab.ldl");
    ldl.Value.Should().Be(101);
    ldl.Unit.Should().Be("mg/dL", "a unit-only line after the value is picked up");
    ldl.Confidence.Should().Be(LabParser.ConfidenceNextLine);
    result.Candidates.Single(c => c.MetricKey == "lab.hdl").Value.Should().Be(55, "blank lines are skipped");
    result.UnmatchedLines.Should().BeEmpty();
  }

  [Fact]
  public void Parse_ThousandsSeparatorsAndDecimalCommas_AreNormalised()
  {
    var text = "Ferritin 1,250 ng/mL H\nTSH 2,1 mIU/L\nTotal testosterone   1,005 ng/dL  H\nSteps today 12,345";

    var result = Parser.Parse(text);

    result.Candidates.Single(c => c.MetricKey == "lab.ferritin").Value.Should().Be(1250);
    result.Candidates.Single(c => c.MetricKey == "lab.ferritin").Flag.Should().Be("high");
    result.Candidates.Single(c => c.MetricKey == "lab.tsh").Value.Should().Be(2.1);
    result.Candidates.Single(c => c.MetricKey == "lab.total_testosterone").Value.Should().Be(1005);
    result.Candidates.Single(c => c.MetricKey == "lab.total_testosterone").RawText.Should().Be("Total testosterone 1005 ng/dL H", "spaces collapse and separators go");
    result.UnmatchedLines.Should().Equal("Steps today 12345");
  }

  [Fact]
  public void Parse_MmolCholesterolPanel_KeepsTheConvertibleUnit_ForTheReportToConvert()
  {
    var text = "Total cholesterol 5.2 mmol/L\nLDL cholesterol 3.1 mmol/L H\nHDL cholesterol 1.4 mmol/L\nTriglycerides 1.7 mmol/L";

    var result = Parser.Parse(text);

    result.Candidates.Should().HaveCount(4);
    result.Candidates.Should().OnlyContain(c => c.Unit == "mmol/L" && c.Confidence == LabParser.ConfidenceFull);
    result.Candidates.Single(c => c.MetricKey == "lab.ldl").Value.Should().Be(3.1);
    result.Candidates.Single(c => c.MetricKey == "lab.ldl").Flag.Should().Be("high");
  }

  [Fact]
  public void Parse_UnitThatIsNotAcceptedForTheMarker_LeavesUnitNull_AndLowersConfidence()
  {
    var result = Parser.Parse("TSH 2.1 mmol/L\nApoB 128");

    result.Candidates.Single(c => c.MetricKey == "lab.tsh").Unit.Should().BeNull();
    result.Candidates.Single(c => c.MetricKey == "lab.tsh").Confidence.Should().Be(LabParser.ConfidenceNoUnit);
    result.Candidates.Single(c => c.MetricKey == "lab.apob").Confidence.Should().Be(LabParser.ConfidenceNoUnit);
  }

  [Theory]
  [InlineData("Apolipoprotein B 92 mg/dL", "lab.apob", 92)]
  [InlineData("APO B: 92 mg/dL", "lab.apob", 92)]
  [InlineData("Cholesterol, LDL 112 mg/dL", "lab.ldl", 112)]
  [InlineData("Cholesterol, Total 180 mg/dL", "lab.total_cholesterol", 180)]
  [InlineData("Cholesterol 180 mg/dL", "lab.total_cholesterol", 180)]
  [InlineData("Testosterone 540 ng/dL", "lab.total_testosterone", 540)]
  [InlineData("Testosterone, Free 98 pg/mL", "lab.free_testosterone", 98)]
  [InlineData("25-OH Vitamin D 42 ng/mL", "lab.vitamin_d", 42)]
  [InlineData("Vitamin D (25-OH) 42 ng/mL", "lab.vitamin_d", 42)]
  [InlineData("25-Hydroxyvitamin D 42 ng/mL", "lab.vitamin_d", 42)]
  [InlineData("High sensitivity CRP 1.3 mg/L", "lab.hscrp", 1.3)]
  [InlineData("C-reactive protein, high sensitivity 1.3 mg/L", "lab.hscrp", 1.3)]
  [InlineData("hsCRP 1.3 mg/L", "lab.hscrp", 1.3)]
  [InlineData("Estimated GFR >90 mL/min/1.73m2", "lab.egfr", 90)]
  [InlineData("Thyroid stimulating hormone 2.1 uIU/mL", "lab.tsh", 2.1)]
  [InlineData("FT3 3.1 pg/mL", "lab.free_t3", 3.1)]
  [InlineData("T4, Free 1.2 ng/dL", "lab.free_t4", 1.2)]
  [InlineData("Hct 44 %", "lab.hematocrit", 44)]
  [InlineData("Hgb 15.1 g/dL", "lab.hemoglobin", 15.1)]
  [InlineData("Gamma GT 44 IU/L", "lab.ggt", 44)]
  [InlineData("Alkaline phosphatase 70 U/L", "lab.alp", 70)]
  [InlineData("Sex hormone binding globulin 42.5 nmol/L", "lab.shbg", 42.5)]
  [InlineData("Your ApoB came back at 92 mg/dL", "lab.apob", 92)]
  [InlineData("ApoB H 128 mg/dL", "lab.apob", 128)]
  public void Parse_Synonym_MapsToTheCatalogueKey(string line, string expectedKey, double expectedValue)
  {
    var result = Parser.Parse(line);

    result.Candidates.Should().ContainSingle();
    result.Candidates[0].MetricKey.Should().Be(expectedKey);
    result.Candidates[0].Value.Should().Be(expectedValue);
  }

  [Fact]
  public void Parse_FlagBeforeTheValue_IsKept()
  {
    Parser.Parse("ApoB H 128 mg/dL").Candidates[0].Flag.Should().Be("high");
  }

  [Fact]
  public void Parse_SameMarkerTwice_KeepsTheFirst_AndLeavesTheSecondUnmatched()
  {
    var result = Parser.Parse("ApoB 92 mg/dL\nApoB 95 mg/dL");

    result.Candidates.Should().ContainSingle().Which.Value.Should().Be(92);
    result.UnmatchedLines.Should().Equal("ApoB 95 mg/dL");
  }

  [Fact]
  public void Parse_EmptyOrNoiseOnly_ReturnsNoCandidates()
  {
    Parser.Parse(string.Empty).Candidates.Should().BeEmpty();
    Parser.Parse("   \n\n").Candidates.Should().BeEmpty();
    var noise = Parser.Parse("Dear patient,\nYour results are below.\nALP");
    noise.Candidates.Should().BeEmpty("ALP alone, with no number anywhere after it, is not a value");
    noise.UnmatchedLines.Should().HaveCount(3);
  }

  // The layout of the Rythm results screen as the phone's text reader returns it, misreadings
  // included. The values are made up.
  private const string CardsOne = """
    1:08
    Biomarkers
    JB
    Share
    < Dec 4, 2026
    56%
    28%
    Optimal
    Hormone Balance
    AVERAGE
    Learn more >
    Total Testosterone
    Vitality Indicator
    520 ng/dL 31%
    • AVERAGE
    Learn more >
    Free Testosterone
    Active Testosterone
    88.15 pg/mL 36%
    • OPTIMAL
    Learn mnore >
    Albumin
    Fluid Balance
    1% 4.41 g/dL
    AVERAGE
    Learn more >
    TGL/ HDL
    Metabolic Health
    1.92 pct A 1%
    Al Coach Personalize
    Support
    """;

  private const string CardsTwo = """
    OUT OF RANGE
    Learn nmore >
    Total Cholesterol
    rt Health
    JB
    Share
    201 mg/dL 6%
    • OUT OF RANGE
    Learn more >
    LDL Cholesterol
    Cholesterol Mass
    122.5 mg/dL A6%
    AVERAGE
    Learn more >
    HDL Cholesterol
    Cholesterol Clearer
    58.2 mg/dL A8%
    AVERAGE
    Learn more >
    Total Cholesterol/HDL
    Heart Health
    3.45 pct 0%
    • OPTIMAL
    Learn more >
    LDL/ ApoB Ratio
    LDL-C Particle Size
    1.3 pct 0%
    • OPTIMAL
    Learn more >
    hs-CRP
    Inflammation Indicator
    K0.4 mg/L v44%
    AVERAGE
    Learn more >
    TSH
    77
    JB oid Requlator
    2.35 ulU/mL A70%
    AVERAGE
    Learn more >
    Creatinine
    Kidney Health
    O.882 mg/dL A 6%
    OPTIMAL
    Learn more >
    eGFR
    Kidney Filtration
    101.2 mL/min/1.73m2 V79%
    """;

  [Fact]
  public void Parse_ResultCards_ReadTheValueBelowTheDescription()
  {
    var result = Parser.Parse(CardsOne);

    result.Candidates.ToDictionary(c => c.MetricKey, c => c.Value).Should().BeEquivalentTo(new Dictionary<string, double>
    {
      ["lab.total_testosterone"] = 520,
      ["lab.free_testosterone"] = 88.15,
      ["lab.albumin"] = 4.41,
      ["lab.tg_hdl_ratio"] = 1.92,
    });
    result.Candidates.Should().OnlyContain(c => c.Confidence == LabParser.ConfidenceCard);
    result.Candidates.Single(c => c.MetricKey == "lab.albumin").RawText.Should().Be("Albumin | 1% 4.41 g/dL");
  }

  [Fact]
  public void Parse_ResultCards_ADescriptionNamingAnotherMarker_DoesNotTakeTheValue()
  {
    var result = Parser.Parse(CardsTwo);

    result.Candidates.ToDictionary(c => c.MetricKey, c => c.Value).Should().BeEquivalentTo(new Dictionary<string, double>
    {
      ["lab.total_cholesterol"] = 201,
      ["lab.ldl"] = 122.5,
      ["lab.hdl"] = 58.2,
      ["lab.tc_hdl_ratio"] = 3.45,
      ["lab.ldl_apob_ratio"] = 1.3,
      ["lab.hscrp"] = 0.4,
      ["lab.tsh"] = 2.35,
      ["lab.creatinine"] = 0.882,
      ["lab.egfr"] = 101.2,
    });
  }

  [Theory]
  [InlineData("Cholesterol Mass\n122.5 mg/dL A6%")]
  [InlineData("Active Testosterone\n88.15 pg/mL 36%")]
  [InlineData("LDL-C Particle Size\n1.3 pct 0%")]
  public void Parse_CardCutOffAboveItsDescription_ReadsNothing(string text)
  {
    Parser.Parse(text).Candidates.Should().BeEmpty("the name scrolled off the screen, and the description is not the marker");
  }

  [Fact]
  public void Parse_CardWithoutAValue_DoesNotTakeTheNextCardsValue()
  {
    const string text = "AVERAGE\nLearn more >\nApoB\nNumber of Particles\nAVERAGE\nLearn more >\nLp(a)\n31 mg/dL";

    Parser.Parse(text).Candidates.Should().BeEmpty("the number belongs to a marker the catalogue does not know");
    Parser.Parse("ApoB\nNumber of Particles\nLDL cholesterol\n101 mg/dL").Candidates.Should().ContainSingle()
      .Which.MetricKey.Should().Be("lab.ldl");
  }

  [Fact]
  public void Parse_PercentMarkerOnACard_IsNotTakenForItsChange()
  {
    Parser.Parse("Hematocrit\nRed Cell Share\n44.1 % 2%").Candidates.Single().Value.Should().Be(44.1);
    Parser.Parse("Hematocrit\nRed Cell Share\n2% 44.1 %").Candidates.Single().Value.Should().Be(44.1);
  }

  [Fact]
  public void Parse_ClockOverAName_IsNotAValue()
  {
    Parser.Parse("Albumin 1:08\nFluid Balance\n4.41 g/dL").Candidates.Single().Value.Should().Be(4.41);
  }

  [Fact]
  public void Parse_CardWithAnUnreadableUnit_KeepsTheValue_WithLowConfidence()
  {
    var candidate = Parser.Parse("Albumin\nFluid Balance\n1% 4.41 g/d").Candidates.Single();

    candidate.Value.Should().Be(4.41);
    candidate.Unit.Should().BeNull();
    candidate.Confidence.Should().Be(LabParser.ConfidenceNextLine);
  }
}

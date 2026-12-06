using SelfKept.Core.Entities;

namespace SelfKept.Infrastructure.Services.Reference;

/// <summary>
/// The reviewed map from an insight to its WikiMed article (docs/wikimed-design.md). Titles were
/// checked against mdwiki_en_all_maxi_2025-11; a title another edition lacks falls back to a
/// title-matched search, and with no match the card has no link. Mood cards get none on purpose:
/// an article on a mood disorder beside a low-mood card reads as a diagnosis.
/// </summary>
public static class WikiMedTopics
{
  /// <summary>Kinds whose topic is the lead lab marker (the first metric) rather than the rule.</summary>
  public static readonly IReadOnlySet<string> LabKinds = new HashSet<string>(StringComparer.Ordinal)
  {
    InsightKinds.LabOutOfRange,
    InsightKinds.LabTrend,
    InsightKinds.RetestDue,
    InsightKinds.ExpectedSwing,
    InsightKinds.DrawConditionsDiffer,
  };

  public static readonly IReadOnlyDictionary<string, string> Kinds = new Dictionary<string, string>(StringComparer.Ordinal)
  {
    [InsightKinds.SleepDebt] = "Sleep deprivation",
    [InsightKinds.ShortSleepDiet] = "Sleep deprivation",
    [InsightKinds.SleepGoodWeek] = "Sleep",
    [InsightKinds.HrvLowRun] = "Heart rate variability",
    [InsightKinds.HrvRecovered] = "Heart rate variability",
    [InsightKinds.RhrElevated] = "Heart rate",
    [InsightKinds.IllnessPattern] = "Common cold",
    [InsightKinds.EarlySigns] = "Common cold",
    [InsightKinds.ColdStarting] = "Common cold",
    [InsightKinds.Spo2Low] = "Pulse oximetry",
    [InsightKinds.LossRateFast] = "Weight loss",
    [InsightKinds.WaistHeight] = "Waist-to-height ratio",
    [InsightKinds.TrainingSpike] = "Overtraining",
    [InsightKinds.RecoveryStrain] = "Overtraining",
    [InsightKinds.ApoBLdlDisagree] = "Apolipoprotein B",
    [InsightKinds.CalculatedLdlUnreliable] = "Low-density lipoprotein",
    [InsightKinds.FerritinInflammation] = "Ferritin",
    [InsightKinds.HighFerritinContext] = "Ferritin",
    [InsightKinds.ThyroidCholesterol] = "Thyroid-stimulating hormone",
    [InsightKinds.WeightLossCholesterol] = "Low-density lipoprotein",
    [InsightKinds.FreeTestosteroneShbg] = "Sex hormone-binding globulin",
    [InsightKinds.CreatinineMuscle] = "Glomerular filtration rate",
    [InsightKinds.HematocritTestosterone] = "Hematocrit",
  };

  /// <summary>Lab markers to their article. A marker missing here is searched by its display name.</summary>
  public static readonly IReadOnlyDictionary<string, string> Markers = new Dictionary<string, string>(StringComparer.Ordinal)
  {
    ["lab.total_testosterone"] = "Testosterone",
    ["lab.free_testosterone"] = "Testosterone",
    ["lab.estradiol"] = "Estradiol",
    ["lab.progesterone"] = "Progesterone",
    ["lab.shbg"] = "Sex hormone-binding globulin",
    ["lab.cortisol"] = "Cortisol",
    ["lab.tsh"] = "Thyroid-stimulating hormone",
    ["lab.free_t3"] = "Triiodothyronine",
    ["lab.free_t4"] = "Thyroid hormones",
    ["lab.triglycerides"] = "Lipid profile",
    ["lab.tg_hdl_ratio"] = "Lipid profile",
    ["lab.ggt"] = "Liver function tests",
    ["lab.alp"] = "Liver function tests",
    ["lab.ast"] = "Transaminase",
    ["lab.mcv"] = "Red blood cell indices",
    ["lab.apob"] = "Apolipoprotein B",
    ["lab.ldl"] = "Low-density lipoprotein",
    ["lab.ldl_apob_ratio"] = "Apolipoprotein B",
    ["lab.hdl"] = "High-density lipoprotein",
    ["lab.hscrp"] = "C-reactive protein",
    ["lab.total_cholesterol"] = "Cholesterol",
    ["lab.tc_hdl_ratio"] = "Cholesterol",
    ["lab.remnant_cholesterol"] = "Remnant cholesterol",
    ["lab.vitamin_d"] = "Vitamin D",
    ["lab.ferritin"] = "Ferritin",
    ["lab.fructosamine"] = "Fructosamine",
    ["lab.albumin"] = "Human serum albumin",
    ["lab.uric_acid"] = "Uric acid",
    ["lab.hematocrit"] = "Hematocrit",
    ["lab.hemoglobin"] = "Hemoglobin",
    ["lab.creatinine"] = "Glomerular filtration rate",
    ["lab.egfr"] = "Glomerular filtration rate",
    ["lab.cystatin_c"] = "Cystatin C",
    ["lab.alt"] = "Alanine transaminase",
    ["lab.platelets"] = "Platelet",
    ["lab.wbc"] = "White blood cell",
    ["lab.rbc"] = "Red blood cell",
    ["lab.hba1c"] = "Glycated hemoglobin",
    ["lab.glucose_fasting"] = "Blood sugar level",
    ["lab.transferrin_saturation"] = "Transferrin saturation",
    ["lab.iron"] = "Human iron metabolism",
    ["lab.tibc"] = "Total iron-binding capacity",
  };

  /// <summary>
  /// The article to try for an insight, and whether a miss may fall back to a search for the
  /// marker's name. Null when the insight has no topic.
  /// </summary>
  public static (string? Article, string? SearchFor) For(string kind, IReadOnlyList<string> metrics)
  {
    if (LabKinds.Contains(kind))
    {
      var lead = metrics.FirstOrDefault();
      if (lead == null) return (null, null);
      var name = Interpret.MetricNames.For(lead);
      return (Markers.TryGetValue(lead, out var article) ? article : null, name == lead ? null : name);
    }
    return (Kinds.TryGetValue(kind, out var mapped) ? mapped : null, null);
  }
}

# Insights design (Package 3, Interpret)

Rules decide what is notable. The local model only writes the sentence. If the model is down, a templated sentence ships instead, so the Today screen never depends on inference.

## Baselines

A nightly job (job-locked hosted service, 03:30 in the person's time zone, and on demand after a large backfill) computes per person and metric from `daily_summary`:

| Field | Definition |
| --- | --- |
| `median7`, `median28` | median of the last 7 and 28 daily values |
| `p10_28`, `p25_28`, `p75_28`, `p90_28` | percentiles over the last 28 days |
| `slope28` | least-squares slope per day over 28 days, in metric units |
| `n7`, `n28` | how many days had data |
| `sd28` | standard deviation over 28 days |

Baselines are stored in `baseline (person_id, metric_key, computed_for date, ...)` with one row per day so history is replayable. A metric needs `n28 >= 14` before any rule may fire on it; before that the Today sentence says the app is still learning the person's normal.

Metrics with baselines in v0.1: `sleep_stage` (as nightly minutes asleep, per sleep day: 18:00 local the evening before to 18:00 local on the day), `hrv_sdnn_ms` or `hrv_rmssd_ms` (whichever the person has), `resting_hr_bpm`, `respiratory_rate_bpm`, `spo2_pct`, `wrist_temp_delta_c`, `steps`, `active_energy_kcal`, `exercise_min`, `weight_kg`, `checkin_mood`, `oura_readiness`, `oura_sleep_score`.

## Rule set

Each rule yields zero or one candidate per person per day with `kind`, `severity` (`notice`, `watch`, `clinician`), `metrics`, `evidence` (the numbers it used) and `templated` (the fallback sentence). Candidates are ranked by severity then by how far outside the band, and at most two cards are shown on Today.

| Kind | Fires when | Severity | Templated fallback |
| --- | --- | --- | --- |
| `hrv_low_run` | HRV below `p10_28` for 3 consecutive nights | watch | "HRV has sat below your usual range for three nights. That often follows poor sleep, a hard training block or the start of an illness." |
| `hrv_recovered` | HRV back above `p25_28` after an `hrv_low_run` | notice | "HRV is back inside your normal range." |
| `rhr_elevated` | resting HR above `p90_28` by 5 bpm or more for 2 nights | watch | "Resting heart rate is up on your normal. Worth an easier day." |
| `illness_pattern` | `rhr_elevated` and wrist temperature above `p90_28` on the same night, or respiratory rate above `p90_28` too | watch | "Heart rate, temperature and breathing are all up tonight. This pattern often goes with coming down with something." |
| `sleep_debt` | nightly minutes asleep below `p25_28` on 3 of the last 4 nights | watch | "Three short nights in four. Sleep debt shows up in HRV and mood within days." |
| `sleep_good_week` | 7-day median asleep above 28-day median by 20 min or more | notice | "A better week of sleep than your usual." |
| `activity_dip` | 7-day median steps below half of `median28` with `n7 >= 5` | notice | "A quieter week than your norm. Nothing wrong with that; just noting it." |
| `training_spike` | 7-day exercise minutes above 1.5 times `median28` | notice | "Training load is well above your usual this week. Recovery markers will tell if it is too much." |
| `weight_trend` | `slope28` of weight implies more than 1 kg change over 28 days with `n28 >= 10` | notice | "Weight has moved by about {delta} kg over the month." |
| `mood_low_run` | check-in mood at 1 or 2 on 3 of the last 5 days | watch | "Three low days this week. If sleep has been short too, that is the usual link; if not, it may be worth talking to someone." |
| `mood_sleep_link` | `mood_low_run` and `sleep_debt` both active | watch | "Low mood and short sleep have lined up this week." |
| `spo2_low` | nightly SpO2 average below 93 percent on 2 nights | clinician | "Overnight oxygen has dipped on two nights. Worth raising with a clinician, especially with snoring or daytime tiredness." |
| `lab_out_of_range` | a lab value outside the population range for the person's sex (Package 4) | watch or clinician by marker | "{marker} came back {above or below} the usual range." |
| `lab_trend` | a lab marker moved 15 percent or more across two panels in the direction of worse (Package 4) | watch | "{marker} has moved {percent} since last month." |
| `learning` | fewer than 14 days of any baseline metric | notice | "Still learning your normal. A couple more weeks of data and the comparisons start." |

Rules never use the word diagnosis. Clinician-tier cards always name what to bring: the metric history and the dates.

## Insight cards

`insight (id, person_id, day, kind, severity, metrics text[], evidence jsonb, templated text, generated text nullable, model text nullable, shown_at, dismissed_at, reaction)` with `reaction` in `helpful`, `knew`, `wrong`. A card is created once per `(person, kind, day)` and re-ranked, not duplicated, when its rule keeps firing. A run for a day is the whole answer for that day: a card of that day whose rule no longer fires on a rerun (the nightly job, `recompute`, or the run after a lab save, a draw-conditions edit or a lab delete) is removed, so a pattern that is no longer established or a lab comparison that is no longer the newest pair leaves Today and the brief. A dismissed card is never removed and stays dismissed when its rule fires again, and a run never touches another day's cards, which stay as that day's history. Reactions feed ranking: a kind the person marked `wrong` twice in 30 days is demoted to the Insights archive and off Today.

## The Today sentence

Composed on request (cached per person per hour) from: last night's sleep, the HRV and resting HR position versus baseline, any active cards, and the most recent check-in. The sentence is one or two lines in the calm voice. Templated version first; if a model is configured, the model is asked to rewrite the templated facts into one paragraph without adding any number that is not in the input.

The readiness row under it shows where last night sat in each band. A metric whose range is ready but has no reading for last night (a watch left off or flat, a phone that has not sent yet) carries a gap with the last day it did have one in the past 14 days, so the row says "no reading since Sat" rather than "no range yet". Missing nights are never filled in: baselines use the days that exist, and a rule that needs consecutive nights only fires on nights that are present.

## Model adapter

`IChatModel.CompleteAsync(system, user, options)` with one implementation, `OpenAiCompatibleChatModel`, pointed at `Ai:BaseUrl` (default `http://host.docker.internal:11434/v1` for Ollama), `Ai:Model` (pinned, no default), `Ai:TimeoutSeconds` (default 20), `Ai:Enabled` (default false until a model is configured). `Ai:ReasoningEffort` is sent as `reasoning_effort` when set (`none` for a thinking model), `Ai:HeadroomTokens` (default 600) is added to every `max_tokens`, and `Ai:InteractiveHeader` is one header sent with calls a person is waiting on. Prompt and completion are logged to `ai_call (person_id, purpose, prompt_hash, tokens, latency_ms, ok)` without the text, so the audit shows that a call happened and how long it took. The system prompt forbids new numbers, advice beyond the input, and diagnostic language, and the output is validated: every number in the output must appear in the input, otherwise the templated sentence is used.

## Notification

One optional morning push, the Today sentence, at a time the person picks. Nothing else in v0.1.

## Trends screen

One metric at a time. The 28-day band is `p25_28` to `p75_28` drawn behind the line, `median28` as a hairline, and points outside `p10_28` to `p90_28` marked. Tap a point for that day's summary. Metrics offered are those with `n28 >= 7`. Cycle phase appears as a quiet band when `menstrual_flow` data exists.

## API

Package 3 adds these endpoints. Every one needs a bearer token. `personId` defaults to the caller; another household member's data needs a share grant: the `insights` category for Today and the insights archive, the metric's own category for trends. A missing grant is a 404, never a 403, so nothing leaks. Times are ISO 8601 UTC, days are `YYYY-MM-DD` in the person's time zone, JSON is camelCase.

```
InsightDto = {
  id, day, kind, severity: "notice" | "watch" | "clinician",
  metrics: string[], evidence: object (the numbers the rule used, plus bandDistance),
  text (generated ?? templated), generated: bool,
  shownAt?, dismissedAt?, reaction?: "helpful" | "knew" | "wrong",
  learnMore: { source: "WikiMed", title, url | null } | null   // docs/wikimed-design.md
}
band = "below" | "inside" | "above"   (against p25_28 to p75_28 of the latest baseline; null until n28 >= 14)
```

| Method | Path | Shape |
| --- | --- | --- |
| GET | `/api/today?personId?` | `{ day, sentence, generated: bool, sleepMinutes?, readiness: { hrv: band|null, restingHr: band|null, sleep: band|null, gaps: { hrv, restingHr, sleep: { lastDay: date|null }|null } }, cards: InsightDto[] (max 2), lastCheckin: CheckinDto|null, learning: bool }` |
| GET | `/api/insights?personId?&from?&to?&includeDismissed?` | `InsightDto[]` newest first; default the last 30 days, at most 366; dismissed cards hidden unless `includeDismissed=true` |
| POST | `/api/insights/{id}/reaction` | body `{ reaction }`; own cards only; returns the `InsightDto`; 400 on an unknown reaction |
| POST | `/api/insights/{id}/dismiss` | own cards only; returns the `InsightDto` with `dismissedAt` set; idempotent |
| POST | `/api/insights/recompute` | body `{ personId?, day? }` (defaults: the caller, yesterday in their zone); the caller may always run themselves, an admin may run a member of their household; returns `{ personId, day, baselines, insights, kinds[] }`; 5 calls a minute per user |
| GET | `/api/trends?personId?` | `[{ metric, displayName, unit, latestDay?, latestValue?, band: band|null, baselineDays, recent: [{ day, value }], range: { median28, p25, p75, p10, p90 } | null }]` for metrics with `n28 >= 7` in the latest baseline, filtered to the categories the viewer may see. `recent` is the last 28 days for the row's small line |
| GET | `/api/trends/{metric}?personId?&days=28|90` | `{ metric, unit, points: [{ day, value, min?, max? }], band: { median28, p25, p75, p10, p90 } | null, baselineDays: n28 }`; the band is the latest baseline and is null below 7 days |

Notes:

- `sleep_stage` trends carry minutes asleep with unit `min` (the daily summary is minutes, not a stage code).
- Today cards are the two best stored cards for the most recent interpreted day, ranked by severity then `bandDistance`, skipping dismissed cards, the `learning` kind and any kind the person marked `wrong` twice in 30 days. Reading your own Today sets `shownAt` on the cards it shows.
- `lastCheckin` follows the `checkins` grant: a viewer with only `insights` gets `null` there, and still gets the sentence.
- The sentence is cached per person for 60 minutes in `today_cache` and dropped by a check-in, an ingest batch that accepted samples, or a recompute. `generated` is true only when a configured model's rewording passed validation; otherwise the templated sentence is returned.
- The nightly job runs from 03:30 in each person's time zone and interprets yesterday once; `recompute` does the same on demand for any day up to today.
- Audit actions: `insight.reaction`, `insight.dismiss`, `interpret.recompute`. Model calls go to `ai_call`, never to the audit log.
- `GET /api/system/version` lists `insights.rules` and, when `Ai:Enabled` is true with a base URL and model set, `insights.model`.

## Body and goals rules

`docs/body-design.md`, "Rules", adds five kinds that read goals, targets and the typed body
measurements: `loss_rate_fast`, `goal_reached`, `goal_off_course`, `target_week` and
`waist_height`, all severity `notice`. When each fires, its wording and its evidence are given
there, along with the change to `weight_trend` (quiet while an active goal is measured by
`weight_kg`).

## Context, patterns and the rules that read them

`docs/context-design.md` adds context (stored events and context derived from the record) to the
rule context, and nine kinds: `yesterday_last_night`, `target_slipping`, `early_signs`,
`cold_starting`, `short_sleep_diet`, `recovery_strain`, `strength_on_track`, `mood_deficit` and
`personal_pattern`. Under a context that explains them, `hrv_low_run`, `rhr_elevated`,
`illness_pattern`, `sleep_debt`, `activity_dip` and `weight_trend` add a line saying so and step
down one severity; `spo2_low` adds the line and keeps its tier. With no context active they behave
as described above.

## Lab review and cross-reference rules

Added with the lab review package. Each reads the lab context (the two latest panels with their draw conditions and the substances active at each draw, the reference rows for the person's sex and age, and the active trials) and fires without the 28-day baseline gate. The thresholds, their sources and the rules left out are in `docs/cross-reference.md`, "Rules".

| Kind | Fires when | Severity |
| --- | --- | --- |
| `trial_ready` | a panel collected after an active trial's start has just come in, or the trial's read date arrived (blood trials once a panel after the start exists) | notice |
| `retest_due` | an active blood trial reached its read date with no panel since it started | notice |
| `draw_conditions_differ` | the current and previous panel differ on fasting, time of day, hard training, illness, biotin or creatine | notice |
| `apob_ldl_disagree` | ApoB and LDL sit on different sides of their lines, or moved in opposite directions by 15 percent or more each | notice |
| `calculated_ldl_unreliable` | triglycerides 400 mg/dL or more with an LDL on the panel | notice |
| `ferritin_inflammation` | ferritin under 70 ng/mL with hs-CRP above its usual range | notice |
| `high_ferritin_context` | ferritin above 300 ng/mL (men) or 200 (women), shown with triglycerides, HDL, hs-CRP and transferrin saturation | clinician |
| `thyroid_cholesterol` | TSH above range with LDL or total cholesterol above range or higher than last time | clinician |
| `weight_loss_cholesterol` | LDL or total cholesterol higher than last time while weight came down 2 kg or more between the draws | notice |
| `free_testosterone_shbg` | SHBG outside its usual range with a total testosterone on the panel | notice |
| `creatinine_muscle` | creatine on the list at the draw with creatinine above range or eGFR below it | notice |
| `hematocrit_testosterone` | testosterone on the list at the draw and haematocrit above its usual range | clinician |
| `expected_swing` | a marker moved 15 percent or more but within its reference change value; `lab_trend` holds its card for that marker | notice |
| `lab_review_ready` | a current panel with one before it; says how many markers got each verdict | notice |

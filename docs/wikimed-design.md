# WikiMed (offline medical encyclopedia)

WikiMed is the medical part of Wikipedia, packed as one file for [Kiwix](https://kiwix.org)
(`mdwiki_en_all_maxi_*.zim`). When the owner runs `kiwix-serve` with it on their own network and
tells SelfKept where it is, the app uses it in two places:

- **The assistant chat ("active").** A health question gets a short passage from the matching
  article as background for the local model, and the reply shows the article as a link:
  "From WikiMed: Heart rate variability".
- **Insight cards and the morning brief ("passive").** A card on a topic WikiMed covers gets a
  "Learn more" link to that article. So does the insight line of the morning brief.

It is off unless the owner sets it up. Nothing leaves the owner's network: the server talks to
the `kiwix-serve` at `Kiwix:BaseUrl` and to no other host, and a phone opens the link on the
owner's own `kiwix-serve` too.

## Code chooses, the model reads

The assistant's rules hold (`docs/assistant-design.md`): the local model never calls tools and
never searches. Code picks the article and the passage; the model only reads it.

For a chat message, `WikiMedQuestion` and `WikiMedLibrary` decide:

1. A red flag is answered by code first, as always. Nothing is looked up for it.
2. The message must read as a question (`QuestionHeuristic`, the same test as the lookup offer).
3. A question about the person's own record is answered from the brief alone: one that says I or
   my together with a time ("last night", "this week", "lately"), or opens with "how did I",
   "how was my" and the like.
4. The topic is the longest run of the question's own words that is an article title. Stopwords,
   question words and numbers split the runs, a short form maps to its article (HRV, LDL, ApoB,
   TSH, HbA1c, SpO2, "a cold"), and a plural is also tried as its singular. So "What is heart rate
   variability?" opens `Heart_rate_variability`, and "Is it ok to run with a cold?" opens
   `Common_cold`.
5. With no title, the book is searched with the question's content words, and only a result
   whose title appears in the question is taken. A page with no lead text is no answer.
6. The passage is the article's lead: the paragraphs before the first heading, without citation
   marks, tables or styles, cut at a sentence end within 600 characters.

Only what the person typed is looked up, never a photo's description.

### Follow-ups

A short reply that asks to go on ("yes please", "sure", "tell me more", "go on", "more about
that"; `WikiMedQuestion.IsFollowUp`) right after a reply that had an article keeps that article.
The model then reads the article's body after the lead (up to 1400 characters, the next part of the
article rather than the same lead again), and the person's turn reaches the model as "Tell me more
about {title}." because a bare "yes please" gives a small model nothing to answer. The stored
message stays as typed. A follow-up after a reply without an article looks nothing up.

## What the model is told

The system prompt gains one block (`AssistantTemplates.WikiMedSystemLine`): the article title and
its text, marked as general background that is not about this person or their record. The model
is told to answer with the key points of that text in its own plain words (two to four sentences,
or three to five for a follow-up), to add a line from the brief only when the brief has a reading
on the same topic, and never to say the record measures or shows something the brief does not. It
must not mention the reference, an article, a link or that more information exists: the first
version said the app shows a link, and the model then wrote "a link is included below" instead of
using the text. No number, dose, medicine, supplement or treatment from it may be repeated, nor
any condition it describes said to be the person's.

The guard does not change. "The allowed text" is still the brief plus the person's message, so a
number, a dose unit or a remedy name that appears only in the passage fails the guard and the
template replaces the reply.

## The citation under the reply

After the guard, code adds the source to the reply's text:

```
...the model's reply.

From WikiMed: Heart rate variability
https://box.tailnet.ts.net:10112/content/mdwiki_en_all_maxi_2025-11/Heart_rate_variability
```

It goes on every reply that had an article: the model's, the guard's template and the
model-unavailable template. It is part of the streamed text (a last `delta`), the `done` text and
the stored message, so an app too old to draw the `reference` still shows the title and the
address. The app draws the `reference` as a link and hides that block (`ChatItem.replyText`).
Earlier replies go back to the model without it, so the model never sees an address to copy.

## Insights and the brief

`WikiMedTopics` is a reviewed map from insight kind to article, checked against
`mdwiki_en_all_maxi_2025-11`:

| Kinds | Article |
| --- | --- |
| `sleep_debt`, `short_sleep_diet` | Sleep deprivation |
| `sleep_good_week` | Sleep |
| `hrv_low_run`, `hrv_recovered` | Heart rate variability |
| `rhr_elevated` | Heart rate |
| `illness_pattern`, `early_signs`, `cold_starting` | Common cold |
| `spo2_low` | Pulse oximetry |
| `loss_rate_fast` | Weight loss |
| `waist_height` | Waist-to-height ratio |
| `training_spike`, `recovery_strain` | Overtraining |
| `apob_ldl_disagree` | Apolipoprotein B |
| `calculated_ldl_unreliable` | Low-density lipoprotein |
| `ferritin_inflammation`, `high_ferritin_context` | Ferritin |
| `thyroid_cholesterol` | Thyroid-stimulating hormone |
| `weight_loss_cholesterol` | Low-density lipoprotein |
| `free_testosterone_shbg` | Sex hormone-binding globulin |
| `creatinine_muscle` | Glomerular filtration rate |
| `hematocrit_testosterone` | Hematocrit |

The lab kinds (`lab_out_of_range`, `lab_trend`, `retest_due`, `expected_swing`,
`draw_conditions_differ`) take their topic from the lead marker: a map of marker to article
(`lab.ferritin` to Ferritin, `lab.hba1c` to Glycated hemoglobin, `lab.ggt` to Liver function tests, and so on; every marker in the catalogue has one), and for a marker not
in the map a search for its display name whose result title must match it.

Every article is opened before it is linked, so a title another edition lacks falls back to the
search, and with no match the card has no link. Mood cards get none on purpose: an article on a
mood disorder beside a low-mood card reads as a diagnosis. Goal, target, pattern and trial cards
have no medical topic.

A card's text is not changed and no passage is sent to the model for passive outputs. The link is
added when cards are read (`GET /api/today`, `GET /api/insights`, a reaction or dismissal), and on
the insight item of `GET /api/assistant/brief`. The brief's cached text and its facts hash are
untouched by it. MCP tools and exports carry no link.

## Speed and failure

`WikiMedLibrary` is a singleton. Article lookups and searches are cached for six hours, misses
too, at most 2000 entries. One lookup has `Kiwix:TimeoutSeconds` (default 4) for all its requests
together. When `kiwix-serve` fails or is too slow, the library is left alone for a minute, and the
reply or card goes on without a link. Question text is never logged.

## What is stored

On a reply that was given an article, the message meta holds `referenceCipher`: the title and the
article name as JSON, encrypted like the message content, because a title says what was asked.
The address is not stored. It is built from `Kiwix:PublicUrl` each time the message is read, so a
changed address applies to old replies, and without one the title shows without a link. Nothing
is stored for cards: their link is chosen again each time.

## Settings

| Setting | `.env` | Default | Meaning |
| --- | --- | --- | --- |
| `Kiwix:BaseUrl` | `SELFKEPT_KIWIX_URL` | empty (off) | Where the server reaches `kiwix-serve`, for example `http://kiwix:8080` |
| `Kiwix:Book` | `SELFKEPT_KIWIX_BOOK` | empty (off) | The book's content id: the ZIM file name without `.zim`, for example `mdwiki_en_all_maxi_2025-11`. It is the last part of the book's `/content/` address, not the catalog name |
| `Kiwix:PublicUrl` | `SELFKEPT_KIWIX_PUBLIC_URL` | empty | The same `kiwix-serve` as phones reach it, for example `https://box.tailnet.ts.net:10112`. Empty shows titles without links |
| `Kiwix:TimeoutSeconds` | `SELFKEPT_KIWIX_TIMEOUT_SECONDS` | 4 | The longest one lookup may take |

Both `BaseUrl` and `Book` must be set, and the book id may only hold letters, digits, dots,
dashes and underscores. The HTTP client (`kiwix`) follows no redirects by itself: `KiwixClient`
follows at most three, and only inside the same book on the same server.

## API changes

- `ReferenceDto = { source: "WikiMed", title: string, url: string | null }`.
- Chat `done` event and stored assistant messages: `reference: ReferenceDto | null`.
- `InsightDto`: `learnMore: ReferenceDto | null`.
- Morning brief items: `learnMore: ReferenceDto | null`, set on the `insight` item only.

## Code

- `backend/src/SelfKept.Infrastructure/Services/Reference/`: `KiwixClient` (the one HTTP client,
  `IKiwixClient`), `KiwixOptions`, `WikiMedLibrary` (`IWikiMed`), `WikiMedQuestion`,
  `WikiMedTopics`, `WikiMedLead`, `WikiMedReference`.
- Tests use `FakeKiwixClient` and `OffWikiMed`; none touches the network.

## Left out on purpose

- The model searching WikiMed itself, or asking for more of an article.
- A passage from WikiMed in the passive outputs' wording. The card and brief text stay the
  rules' own.
- Wikipedia and other Kiwix books. WikiMed is reviewed medical content; general Wikipedia is not.

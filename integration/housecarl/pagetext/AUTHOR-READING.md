# Recording an AI reading

Author reading is an optional skill, never an evaluation completion gate. The
evaluation can complete without `patch.author-advice`. Name every target or
requested neighbour page not saved or not read as unassessed; distinguish missing
archives, unknown availability and available pages without a reading. Partial
readings may retain verified claims without crediting the unread pages.

Read all of `pages.json`, including each requested neighbour's whole text and
requirements. Keep whose page each passage belongs to: "this mod" refers to that
page's mod. Record the model's reading separately from the saved author page.

Run `python integration/housecarl/authorreading.py --pages pages.json --claims
claims.json --facts profile-facts.json --out new-verified-folder`. Omit `--facts`
when no profile was supplied; claims then remain unresolved. Omit `--claims` to
record an explicit unassessed report. This command neither reads a provider nor
starts houseCARL. An evaluation's import must regenerate preparation from the raw
archives before accepting the reading; caller-edited prepared text is not an
authority.

The claims document has `schemaVersion: 1`, `targetPageId`, a nonempty `model`,
`readings` and `claims` arrays. When facts are supplied, `profileSha256` binds their
exact bytes. Each reading has `pageId`, `textSha256` and `state: "read"`. A missing
page or reading stays explicit; it never means the author had no advice.

Each claim has:

- A unique `id`, `pageId`, matching `textSha256`, `kind` and `interpretation`.
  Kinds are `order`, `clash`, `requirement`, `patch`, `asset-priority`, `loot-group`
  and `note`. Preserve a stronger instruction in `qualifier` when needed.
- One or more `quotes`, each with `passageId`, absolute `start` and `end` Unicode
  code-point offsets, and the exact `quote`. Cite multiple passages separately.
- `mentions`, each with a unique `id`, `asWritten` text present in a quote,
  `confidence` (`high`, `medium`, `low`), and `reference`. A reference names exactly
  one `plugin` filename, integer `nexusId`, `pageMod: true`, or `unresolved` with a nonempty reason.
  Use `unresolved` when the page gives a name but no confirmed identity; never guess a filename or id. These identities are
  the model's proposed interpretation; code only confirms the named profile facts.
- Optional `condition` with the author's condition `text` and structured `check`.
  Check kinds: `plugin-active` (plugin), `nexus-active` (nexusId), `installed-file`
  (nexusId/fileId), `unknown`, or `all`/`any` with nested `checks`. Leaf checks can
  use boolean `value`, default true. Undecidable installer options stay unknown.
- An `order` claim lists its mention ids in load-order sequence. A `clash` needs
  a `symptom` and mentions of the other mod or plugin. Other claims remain in the
  report without creating an ordering rule.

The verifier rejects a changed quote, wrong page/passage/span/hash, stale archive,
or changed profile inputs. It labels every accepted claim **AI reading of the
author's page**. It does not assess whether an interpretation is correct.
Resolution is `resolved`, `not-in-this-profile`, or `cannot-be-resolved`. An
ambiguous Nexus mapping never selects one plugin on the model's behalf.

Only quote-verified, resolved order claims with true conditions enter
`rules-ID.json`, using the existing advisory OrderRules format. That checker
measures relative precedence only; qualifiers such as "immediately" remain in
`report-ID.json` without a claim of having checked them. Applicable clashes retain
their symptom separately and do not imply that changing load order fixes them.
The report retains all claims, conditions, quotes, resolution reasons and page
availability, including unknown and inapplicable readings.

For an evaluation row planned as `author-reading`, use `evalcontrol import --run AI
--file reading-import.json`. Its schema-1 descriptor names `planId`, `checkId`,
`armId`, `pages` and `claims` paths, and their exact `pagesSha256` and
`claimsSha256`. Relative paths are relative to the descriptor. The module resolves
`python` from its process PATH and records the executable's absolute path and hash;
the descriptor cannot select it. The verifier script is this module's owned script.

The interpreter comes from the operator's PATH; its recorded path and hash identify
what ran, without pinning an interpreter. Import uses `-E -s` to ignore Python
environment variables and the user site folder. This check catches a wrong reading;
it is not a defence against the person who controls the machine and runs the tools.

The import checks prerequisites, the baseline arm's ordered plugin identities and
hashes, and the target plus every neighbouring mod page the frozen configuration
names. It regenerates preparation from each archive or its named catalogue origin
using the plan's instance, profile and game folders. The reading's facts hash must
match this regenerated export. Every planned page is accounted for, including
pages omitted from the supplied preparation. Only available pages marked read
count as assessed; unavailable or unread pages remain unassessed. Zero claims
does not assert an absence of advice on unread pages. Evidence is copied beside
the run and hashed in a catalogue receipt, including full raw archives, claims,
regenerated text/facts, verified report/rules and child logs. Refused imports keep
their diagnostics as uncredited evidence and never credit the reading. Neither a
missing reading nor a refused reading prevents evaluation completion. Once prepared
page identities are bound, a refused attempt also keeps its reported page availability
and one-line reason; the evaluation displays these as not credited.

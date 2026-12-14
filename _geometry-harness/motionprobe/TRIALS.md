# Motion search and repeat-run measurements

Use the Release build from the checkout under test. Machine holds and the shared
coordination board apply to these commands. The examples assume the shell is at
the repository root, `$p` names the built motionprobe executable, `$data` is a
loose Data directory, and `$out` is an existing scratch directory. Each output
file or session subdirectory must be new.

## What is compared

* `sampled` builds SkyWright's usual clip region once per moving placement,
  including all keys and stored controller poses. It visits the neighbors in
  manifest order, using the same model-space region for each. Its budget is per
  clip and mandatory keys can exceed the budget.
* `adaptive` uses the existing MemberMotion decision loop for clips too. It tests
  an interval's left pose, clears the interval if the certified displacement
  cannot reach this neighbor, and splits remaining intervals by largest bound.
* `screened` uses the same adaptive loop. When the bound reaches the partner
  and the boxes overlap, it checks for actual surface separation and rules
  out containment in both directions before skipping a costly measurement.
  Separation at that instant leaves the interval open. For matched budgets
  the scorer requires all adaptive answers, witness values and evaluation
  counts to agree on every repeat, including on unlabelled cases.
* `bisection` adapts Lemma 1 in Schwarzer, Saha and Latombe,
  [Adaptive Dynamic Collision Checking for Single and Multiple Articulated
  Robots in Complex Environments](https://ai.stanford.edu/~latombe/papers/adaptive-bisection/final.pdf).
  SkyWright's predicate answers a clearance threshold question. For total
  travel L it tests both endpoints against L/2. Strict clearance at both ends
  excludes a crossing anywhere between them. Failure to clear triggers further
  subdivision or a real posed witness. A missing second test cannot clear the
  interval. This equal split is sufficient and may miss pruning opportunities
  the paper's sum of distances could exploit.

For the endpoint method, split at every key and require continuous NIF tracks.
Linear translation and single shortest rotation arcs have bounded length on
a key span. A scalar cubic has at most three monotone pieces, each bounded
by its range. For a child whose points start within radius r and travel at
most D, use r + D for the parent's rotation and scale terms. Each endpoint
receives the normal rounding allowance. The ordinary displacement bound alone
does not bound total travel. Havok clips, stepped keys, duplicate times, and
other mechanisms keep their existing tests. Check the recorded endpoint
intervals and fallbacks before attributing a speedup to the published test.

The adaptive methods spend a posed-evaluation budget per neighbor.
They can return `cannot_tell` when it runs out. Delta is not a stopping
condition in that loop. Compare elapsed times and decisions, since the same
numeric budget means different work in different searches.

## Make and run a plan

```powershell
$tools = "_geometry-harness/motionprobe"
python -B "$tools/trial_plan.py" --controls $data --review $review --surface $surface --surface $finerSurface --out "$out/plan.json"
& $p --loose-root $data --archive $archive validate "$out/plan.json" --out "$out/inputs.jsonl"
python -B "$tools/run_trials.py" --probe $p --loose-root $data --archive $archive --plan "$out/plan.json" --out "$out/session"
python -B "$tools/motion_tune.py" "$out/session/grid.jsonl" --out "$out/rescore.json"
```

Repeat `--archive` for every needed BSA in priority order. Loose files win.
For the direct `compare` and `validate` verbs the standard motionprobe
instance/profile/game/order resolver is also available. The plan generator
accepts either or both of the following sources.

* `--controls` uses real door meshes with generated solid boxes. The interior
  targets have a verified crossing at a particular pose and strict clearance
  at both ends of that clip. The outside targets lie beyond the grown
  per-sample bounds. These controls exercise the geometry predicates. Their
  labels share SkyWright's decoder and are not independent game observations.
* `--review` reads archived contactprobe geometry A as the mover, B as the
  static neighbor. Supply matching `--surface` reports for that same order,
  asset view and state. Only explicit witness and never decisions are scored.
  Conflicting decisions fail plan creation. Unlabelled pairs remain in timing
  and are listed separately. Historical geometry can be wrong too.

For new evidence, each subject has an id, a family, a train or holdout split,
a relative mesh path, an optional SHA-256, placement context, pose and targets.
Pose contains pos and rot objects with x, y and z components plus a uniform
scale. Each target has an id and either a mesh and pose, or a generated control.
Provide an expected value (`witness` or `never`) and an evidence reference
for labelled mesh targets. An in-game visibility study needs actual reviewed
frames with a known camera, state and time. A geometric witness by itself
does not certify visibility. Two moving members, alpha visibility, and swept
volume are outside these one-mover render trials.

The default grid tries seven displacement tolerances and five budgets for
each adaptive method. It warms all candidates, shuffles their order with a
fixed seed, then measures three repeats. The trial clock includes posing,
placement, partner preparation and contact, excluding shared asset loading,
model decoding and fixture construction. The total for a split is the sum of
its per-placement medians. Allocation counts are for the calling thread.
The log retains individual measurements, decisions, witness times, widths,
fallback counts and any refusals. Process time including archive indexing
is in `processes.jsonl`.

The scorer requires both positive and negative labels. A wrong answer, a
refusal, an unresolved answer or inconsistent repeats on a labelled case
disqualify a setting. The fastest passing training setting is frozen before
checking held-out families. A held-out failure yields no selection. The
candidate must also be at least as fast as the sampled 0.5 / 4096 baseline
on each split. Omitting the baseline produces no selection. The speed check
is a point estimate and small differences may be noise. The
coarsest observed passing setting for each method is reported separately.
There is no assumption of monotonic accuracy between grid points. No program
defaults are rewritten. A small passing corpus only supports further trials.

## Cache checks

The session script runs the baseline and training choice again with a fresh
cache, then starts another process against that same cache. It checks the full
answer payloads, including witness measurements, and the count of warm hits.
The harness uses a separate operation key from production contact review.

```powershell
python -B "$tools/run_trials.py" --probe $p --loose-root $data --archive $meshes --archive $animations --mesh $relativeMesh --out "$out/reach"
```

Repeat `--mesh` for additional assets. Reach uses the graph census rules
at the origin and compares whole regions across uncached, cold and warm
processes. Its internal time includes the model read and auxiliary resolution
after loading the NIF. Both sessions use fresh process launches for cache
checks. Neither measures a whole mod scan.

### Motion cache defaults

Disk reuse is on by default for `overlapprobe --motion swept`, `overlapprobe --reach`,
`contactprobe --surface FILE --motion swept` and `motionprobe reach`. These
settings leave the scan scope and search method unchanged. Direct `motionprobe
compare` measures uncached search cost unless given an explicit cache folder
for a replay. The session script explicitly disables reuse for the initial
measurement and gives cold and warm replays their own shared folder.

* Pass `--no-motion-cache` to skip motion cache reads and writes for one run.
* Set `SKYWRIGHT_MOTION_CACHE=off` to disable automatic use across processes.
  Unset it or use `on` to restore automatic use.
* Use `SKYWRIGHT_MOTION_CACHE_DIR` to set a trusted local parent folder. The
  default is `%LOCALAPPDATA%\SkyWright`. An explicit `--motion-cache DIR`
  overrides the environment settings and cannot be combined with the opt-out.

The disposable `motion-v2` subfolder has 16 buckets with up to 32 MiB of
entry data and 512 entries apiece (512 MiB and 8,192 entries overall).
Writers prune the oldest files in a full bucket. Old experimental `motion-v1`
folders are left alone. An unavailable cache falls back to computation.

Sweep boxes include placement. Swept discovery proxies and blend bounds can
cross placements. Physics, supports, particles and measured corrections are
recomputed. Contact reuse covers completed one-mover answers without alpha
visibility. Both assets, relevant settings, placement and supplemental files
including missing lookups affect reuse. A changed engine build starts cold.
The search options remain `--motion-search sampled|adaptive|bisection|screened`.

Ordinary Work Folder runs use their separate pair result files. A new
selection can consult up to eight successful receipt files from the same
instance, profile and game, with 32 MiB of compressed input combined. The
reader checks the recorded digest, build, geometry policy and timeout, then
the exact query key. New results can evict unused prior entries. Only queried
prior answers are carried forward. Candidate and order decisions still run
through their normal validation. `ordersweep --no-pair-results` disables this
reuse as well.

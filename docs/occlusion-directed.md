# Directed occlusion search

`occlprobe --directed REQUEST.json --occlusion-rule RULE.json --out RESULT.json`
investigates a finite exterior scope using the existing attribution and station
proof owners. `--measure-directed` adds exact-camera rendering of proven
candidates. It does not sample a route through the whole worldspace.

Requests use schema `occlprobe/directed-request/1`, state `load-time`, and a
`worlds` array. Each world has a plugin-qualified `worldspace`, explicit `cells`
and explicit `childWorldspaces`. The command also accepts the usual load-order
and instance arguments. `--target PLUGIN` may be repeated.

For selected mods, worklist construction asks the existing conservative
version/enable-parent ownership question once per distinct reference. A plane
that may involve the selection keeps every content candidate. Other planes
share a filtered content list. Missing or unread dependencies remain eligible.
The later attribution rule still decides whether a selected mod is responsible.
Without targets, the instrument search retains its unfiltered order.

Coverage separates `inventoryPairs`, `excludedTargetPairs`, and `potentialPairs`
(the eligible worklist). `completedPairs`, `notAttempted` and `counts` describe
that eligible worklist only. Excluded pairs do not get individual checkpoint
rows. An interrupted inventory remains unknown; it is not a completed empty
search. Stable dense ordinals apply to the eligible worklist. Checkpoints from
another build are refused by their existing binding.

The default allowance is 120 seconds for setup, geometry and requested renders
together. Exit 3 preserves incomplete work. Final input verification is
mandatory and may extend the allowance. `--resume CHECKPOINT.work.jsonl`
continues only when configuration, assets, rules, code, camera and renderer
identities still match; every invocation writes a new output/checkpoint.

Sampling without a witness is not a clear-world conclusion. The measured path
retains exact camera, attribution, input refusals and pixel facts under its
declared static scene policy. Game admission remains held; this optimization
changes neither the pixel threshold nor the behavioral claim.

The automatic scope builder reads each selected plugin's placed sections once
and follows global holder directories, including moved and deleted versions.
It retains every lightweight exterior cell in each touched world, so a plane
filed outside the selected cell is not lost. Child navigation footprints come
from the shared world-metadata owner's declared parent relations. Interior
cells, missing world metadata, parent cycles and absent exterior footprints
stay explicit. Physical geometry is still read only by the directed search.

This scope covers source/holder worlds. It does not claim a global survey of
indirect reverse dependencies in other worlds. An absent exterior footprint
supplies no visibility negative.

`occlprobe --check --target PLUGIN --out RESULT.json` derives this scope for
every plugin owned by the selected mod and measures proven candidates under
one allowance, including scope preparation. It uses the packaged held A10
research rule unless `--occlusion-rule` names another rule. World topology
comes from world records only and is reused by later scene preparation.

The normal result uses `skywright.occlusion-check/1`. It carries held possible
witnesses with their exact cameras and pixel facts, unassessed pairs and views,
unknown inventory, remaining work, and hashed portable artifacts. Exit 3 is a
partial result, including a budget exhausted before scope construction. A
finished finite search still makes no clear-world or admitted game claim.
`--resume` accepts its portable checkpoint and writes a new segment. If scope
preparation never completed there is no checkpoint; retry the check.

The registry exposes `environment.occlusion` as a held, optional opt-in check
on the selected order. Runcontrol accepts exit 3 only for a validated partial
result whose configuration and targets match the plan. Both partial and
finished results remain inconclusive while admission is held. Every portable
artifact becomes a receipt output. Run integrity, reuse checks and bundle
verification reject an artifact omitted from the receipt even if the remaining
files and manifest were rehashed.

An explicit runcontrol `resume` schedules one further bounded segment of an
unfinished accepted search. It checks the previous result and artifacts before
launching, then the probe rechecks its checkpoint binding. Every segment has a
fresh destination. Receipts and the recovery journal retain the last accepted
result across interruption or rejection; finite completion clears that marker
and is reused on later resumes. If scope never finished, resume retries scope
without inventing a checkpoint. There is no automatic loop. App witness views
and the app's Continue action are subsequent integration steps.

Portable checkpoint export copies the exact completed measurement reports beside
the new checkpoint and stores contained relative paths. Moving that package
does not depend on the original run folder. Export checks report bytes before
and after copying; changed bytes invalidate the attempted export. Existing
destinations are refused. Continuation still enforces the original input and
code binding and revalidates assets and measurement semantics. Older run-local
checkpoints with absolute report paths remain readable.

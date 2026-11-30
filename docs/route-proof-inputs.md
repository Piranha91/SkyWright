# Route proof inputs

An ordered `blockprobe --rows` result now includes `Inputs` with the configuration
identity, the question actually measured, and winning-source/hash receipts for
consumed models and controller skeletons, including missing inputs. The question
keeps alternate positions attached to each reference in a batch. It also records
targets, excluded plugins, geometry mode, actor band and BOS mode.

Before publication the probe re-resolves provider priority and overlays, hashes
plugin and overlay files directly, and revalidates consumed assets. The proof's
single-reference and batch route paths bind those rows to their primary probe's
unpatched or patched configuration and to the requested positions. Only the
patch-domain suffix of the primary probe's population is removed for comparison;
load-time/flags and world state must still agree. After both runs, the consumer
resolves each configuration again and checks its recorded assets against the
current winning providers and bytes.

`proof-receipt.json` carries `routeArms`: exact row hashes, build digests,
configuration fingerprints, question hashes and unjudged counts. The existing
per-reference route comparison still owns created cuts, lost judgeability and
the distinction between an absent scan check and an inconclusive proof. These
route receipts are separate from the row/contact arm coverage totals.

Historical route rows remain readable. Rows without input receipts cannot prove
a current repair. Legacy profile-only CLI rows have `Inputs: null`; the current
repair path always passes an explicit order. Rule thresholds, candidate domains,
route verdicts and physical interpretation are unchanged. This adds verification
I/O; its cost belongs in the combined production benchmark.

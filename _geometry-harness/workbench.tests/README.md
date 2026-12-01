# Workbench checks

Build this checkout with `scripts/build.ps1` before running its test assembly. Use
an isolated checkout and outputs when another session is running. Follow the
repository's targeted-tests and shared machine-resource rules.

## Frame pacing

The ordinary `FramePacerTests` check counter-based switching and a real native
timer/drawing path. The compositor can remain blocked until three frames draw;
the test checks the timer's requested due time and returned handle, independently
of when Windows schedules the UI callback. `NudgeFastTests` synchronize on actual
reader starts, including a replacement after a write invalidates an old read.

Four pacing cases also measure elapsed frame intervals. They keep their strict
assertions, but require an idle machine with an exclusive performance hold:

```powershell
$env:SKYWRIGHT_PACER_TIMING = '1'
dotnet test <Release-workbench.tests.dll> --filter 'resource=exclusive-timing'
Remove-Item Env:SKYWRIGHT_PACER_TIMING
```

The environment variable does not acquire that hold; the caller must do so before
running the command. Without it, those three test methods (one with two cases)
are explicitly skipped with a message. The correctness cases still run. A timing
failure is measurement evidence to investigate; increasing the thresholds or
rerunning until one passes is not a fix.

## Retained real-data checks

`test_real_data.py` runs the existing `tier=real-run` cases: five probe-output
reader cases, two results-reader cases, and one World index case. It needs Python
3.11+, Windows, dotnet, a built test assembly, and retained datasets. It does not
build, download data, launch MO2, or acquire the shared machine hold. Run it under
the repository's appropriate hold; an ordinary lab profile fits the small lane
only when its measured memory and duration fit that lane's limits.

Keep the local manifest and private paths outside the repository:

```json
{
  "schema": 1,
  "environment": {
    "WB_READER_OUTPUTS": "C:/retained/evaluation",
    "WB_RESULTS": "C:/retained/results",
    "WB_RESULTS_EXPECT": "C:/retained/expected-counts.json",
    "WB_WORLD_INSTANCE": "C:/lab/MO2",
    "WB_WORLD_PROFILE": "Test",
    "WB_WORLD_GAME": "C:/lab/Skyrim",
    "WB_WORLD_INPUTS_EXPECT": "C:/retained/world-inputs.json"
  },
  "pins": [
    {"path": "C:/retained/expected-counts.json", "sha256": "<64 lowercase hex digits>"}
  ]
}
```

The example is abbreviated. Pin both expectation files, the scoring receipt, the
reader receipts and referenced outputs, results inputs, and the instance/profile
configuration files. The runner verifies every supplied file before and after
the tests; the results reader also verifies the payloads against its own scoring
and bundle receipts. Those owners remain responsible for interpreting evidence.
The runner does not independently discover all transitive files a reader might
open. Retain the original expected counts and their provenance; do not replace
them with values produced by the code being checked.

The World index test resolves folders and plugins through `Mo2Instance` and
`Mo2LoadOrder`. It hashes the resolved plugin files before and after indexing and,
when `WB_WORLD_INPUTS_EXPECT` is set, requires the exact ordered list of paths and
hashes. Its JSON format is `{"plugins":[{"path":"...","sha256":"..."}]}`.
To establish the initial identity for a deliberately selected dataset, run that
existing test with `WB_WORLD_INPUTS_REPORT` naming a scratch file and review the
reported load order. Keep that file as the expectation for later runs. The report
records identity, not an independent oracle of correct World index results; those
are checked against a separate traversal inside the test.

Run from this checkout:

```powershell
python _geometry-harness/workbench.tests/test_real_data.py --manifest C:/retained/real-data.json --assembly <workbench.tests.dll> --out C:/scratch/new-real-data-run
```

`--out` must be new and separate from inputs and the test build. All reports,
logs, temporary files, and run stores go beneath it. Inherited `WB_*`,
`SKYWRIGHT_*`, and `HOUSECARL_*` overrides are removed before setting the manifest's
inputs. The default test timeout is 600 seconds (`--timeout-seconds` changes it).
A timeout stops only the child process tree this runner started.

The World index case uses `TestCorpus.Path` (`TestWorld.cs`): the compiled
`SkyWright.Rulebook.CorpusGenerator` generates its corpus under the runner's
private TEMP. It does not read the build's `Data/corpus.json`; inherited
`WB_CORPUS` is removed. The runner records the test assembly, but does not pin
every dependent assembly or retain/hash that generated corpus. Use the same
reviewed build when comparing runs; the receipt is not a complete build manifest.

Success requires the exact eight cases, no failures or skips, an exit code of
zero, and unchanged pinned inputs, manifest and test assembly. Evidence is
`inputs.json`, `invocation.json`, `test.log`, `real-data.trx`, `world-inputs.json`,
`world-report.txt`, `results-report.json`, and `result.json`. A preflight refusal
creates no output folder. Missing inputs stay failures, not an all-skipped pass.
These tests read retained evaluations; they do not rerun a game or prove the
original detectors' accuracy afresh.

Check the runner's failure handling without lab data:

```powershell
python _geometry-harness/workbench.tests/test_real_data_runner.py -v
```

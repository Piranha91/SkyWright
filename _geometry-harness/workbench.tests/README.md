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

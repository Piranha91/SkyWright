# The pinned run log's bytes (RunLogMoveTests' oracle)

What houseCARL's run log wrote, as the pinned core had it (`external/houseCARL` at `0ddd0592`,
`src/housecarl-core/Progress`), for the calls `RunLogMoveTests` makes. Until decoupling stage 2d the test compiled
that core in and called it beside SkyWright.RunLog; these files replace it, so no test project references the pin.

| File | What the pin wrote |
|---|---|
| `scripted-run.events.jsonl` | the scripted run's event file (`events/<run id>.jsonl`), the run id replaced by `<run>` |
| `scripted-run.history.jsonl` | the scripted run's history line, the run id replaced by `<run>` and the host and process fields masked (`host`, `pid`, `processStartUtc`, `toolVersion`, `compatKey`: `RunLogMoveTests.HostMask`) |
| `compat-key.txt` | `RunContract.ComputeCompatKey("movecheck", "scan", 1, host, resources)` on a fixed host (machine `0123456789`, `windows`, 16 cores), since the history line's own key is masked |
| `records.history.jsonl` | `history.jsonl` after `RunStore.WriteHistory` of the seven fixed records |
| `records.prediction.json` | `Estimator.Predict` over those lines for record 99 with 15 cells at 2026-11-30, serialized with `RunContract.Json` |

## How they were made

Recorded once, on 2026-11-30, by the program in `recorder/` (`Program.cs.txt`, `oracle-recorder.csproj.txt`; renamed so
they are not compiled here): a .NET 9 console program referencing the pin's `housecarl-core` project that makes the
test's own calls (`OldRun`, `OldRecord`, `Seconds`, `Now`, as the test had them at `14f9bcc9`) and writes these files.
It was run twice; both outputs were identical. To make them again, copy the two files out with their real names, set
the project reference to a checkout of the pin, and run `dotnet run -- <output folder>`.

These files are compared byte for byte, so `.gitattributes` keeps git from converting their line endings.

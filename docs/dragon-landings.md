# Dragon landing spots

The first implementation is a read-only catalog and perch display. It identifies landing interactions, records the dragon size inputs that a load order provides, and keeps every full landing-fit result **not measured**. It does not certify a live actor from the Creation Kit's posed dragon or landing-pad dimensions.

In the app, choose **Dragon landing spots** on the Start page. **Read profile load order** reads the selected MO2 profile's enabled plugins and asset providers, independently of the mod checkboxes used for a clash scan. Choose a work folder outside the mod instance and game. **Open saved report** opens an earlier report; its date and load order remain visible. Reading a saved report does not recheck the current load order.

The separate `dragonlandingprobe` program accepts:

```text
dragonlandingprobe --instance DIR --profile NAME --game DIR --output DIR --cache DIR [--order FILE] [--wing-site FORMKEY --roof FORMKEY]
```

Resolve the executable through `CheckoutLayout.ProgramExe` or the Python `buildlayout` helper. The output and cache must be outside the game and mod instance. The command writes `dragon-landings.json` and `dragon-landings.md`; it never writes a plugin or changes the MO2 profile. `--order` uses the existing candidate-load-order reader, including its master/order validation.

The report includes disabled references and special quest interactions. A site count is not a count of native combat landing choices. Dragon records and template alternatives do not prove which dragons will spawn. Missing templates, cycles, unresolved assets and unsupported effective inheritance retain reasons. Nominal scale is reported only for direct, readable race/actor height inputs; it is not a measured body envelope. Stored weight and placed actor scales are separate facts.

The placed-actor section covers direct references to discovered NPC records. It does not enumerate placed leveled-list spawn references or predict their chosen actors. Generic 3D Nudge/Disable behavior remains governed by the existing app rules; this report adds no editing permission or new patch action.

The Markers layer now shows the editor shapes of dragon furniture, including tower, rock and word-wall perches. Classification uses the winning perch flags, interaction keyword and known special forms. It does not depend on an English editor name. Physical shapes remain in the normal scene. An unreadable or absent editor shape falls back to a selectable diamond. The ordinary landing pad/posed-dragon setting is unchanged, and neither preview establishes fit.

## Ownership

| Rule | Owner |
|---|---|
| Ground/crash defaults and furniture classification | `SkyWright.Core/DragonLandingCatalog` |
| Winning race/actor inputs and template alternatives | `SkyWright.Core/DragonTypeCatalog` |
| Placed references and plugin freshness | existing `SkyWright.Engine/WorldRead` |
| Enable-parent state | existing `SkyWright.Core/EnableState` |
| Candidate load order and asset providers | existing `HarnessOrderCli` and `AssetResolver` |
| Three-state aggregation and supplied static-surface clearance | `SkyWright.Engine/DragonLandingFit` |
| Saved-report schema and claim validation | `SkyWright.Engine/DragonLandingReportIo` |
| Patch availability | `SkyWright.Core/DragonLandingEditPolicy` |
| Editor-shape choice | existing `MarkerShapeTable`, consuming catalog classification |

The core, probe and app do not depend on `integration/housecarl`.

## Evidence behind the rules

The implementation reads record fields through Mutagen 0.54.4 and the existing world/asset readers. The ground and crash identities come from the load order's DLZM/DCZM default objects. Furniture classification uses the flags documented in the pinned [CommonLibSSE-NG TESFurniture source](https://github.com/alandtse/CommonLibSSE-NG/blob/98f770bff0b3ea4e3be5be4a12b2cf385c270554/include/RE/T/TESFurniture.h). Direct actor/race height multiplication follows [TESNPC::GetHeight](https://github.com/alandtse/CommonLibSSE-NG/blob/98f770bff0b3ea4e3be5be4a12b2cf385c270554/src/RE/T/TESNPC.cpp); effective template inheritance and runtime scale are deliberately not inferred from that function.

The reference comparison uses a separately written raw-plugin census retained with the research report. It checks reference identities and placements, not just aggregate counts. None of these sources establishes native landing selection, a general per-type landing filter, or the consequences of a failed clearance test in the game.

## What happened in the game

At the Whiterun ground marker `10D8C4:Skyrim.esm`, an ordinary fire dragon passed through a solid floor tile during descent in three fresh games. In all three it reached the grounded state and flew away again. A separate player drop confirmed the tile supported the player about 480 units above the marker. The dragon's first grounded position was below that surface in every trial. A future clearance warning can describe that visible intersection. Predicting a failed landing would require different evidence.

With Capital Whiterun Expansion active and its shack `00FCDC:SurWR.esp` loaded, all three directed dragons reached the original marker and departed. An overhead capture shows a folded wing protruding through the thatch. [Before and after landing](C:/hc-runs/2026-12-11-dragon-landing-e4/whiterun-roof.jpg)

Moving the same reference in two unsaved games redirected the dragon. Both trials ended in departure. A third game exited during approach with the same crash signature seen during two control setups. The 1.5× dragon lost its loaded 3D before a landing could be verified. Verifying a fix for a load order still requires clearance from the surrounding geometry, local ground support and patch readback.

At tower `10D8CA:Skyrim.esm`, the dragon reached the roof and flew away. During that approach, landing and departure the furniture reported no use or reservation, and the actor's sit state stayed zero. At an authored Skuldafn word-wall perch, the placed frost dragon's package, linked reference, occupied furniture, sit state 3 and flight state 5 agreed. CommonLib names flight state 5 "perching". A dragon arriving at a perch's coordinates is insufficient evidence for a furniture-based permission check. [ActorState.h](https://ng.commonlib.dev/_actor_state_8h.html)

The controlled runs assigned a target to a dragon already airborne in combat. In an unsteered baseline run, a dragon with its forced target unset grounded 1.1 horizontal units from the same marker, about 134 seconds after sampling began. It later died in combat before a departure could be measured. Separate observations of ordinary combat and authored packages, trial counts, refusals and actual game footage are recorded in the [DevBench results](C:/hc-runs/2026-12-11-dragon-landing-e4/E4-RESULTS.md).

## Folded wing and roof

The normal scan checks the ordinary fire dragon (`01CA03:Skyrim.esm`) at Whiterun's ground marker (`10D8C4:Skyrim.esm`) against the Capital Whiterun shack (`00FCDC:SurWR.esp`). The two command-line options select another placed ground marker or roof. This first check recognizes the reviewed Whiterun shack mesh. The saved report and the app identify the selected pair.

SkyWright poses the winning dragon skin on its external skeleton at the first frame of the ground combat idle. It places that preview upright at the marker's position and heading, using the actor's nominal scale. The check selects triangles weighted to the same wing in both skin weight sources. Each source is posed and checked independently. It compares them with the opaque pitched sheathing on the shack's two gables. For the unchanged Whiterun marker and stock-scale actor, it also replays the three grounded positions recorded in the Whiterun trial. These are sample positions from a past landing. The footage supplied no per-frame bone transforms or grounded heading. Each comparison uses the stated preview orientation and animation. Only crossings reproduced under both skin weight sources produce a warning. The JSON gives the number of crossings and the world-space envelope of the contacting triangle pairs.

An absent, deleted, disabled or other-worldspace roof clears this particular warning. An unavailable pose, changed mesh or unreadable enable parent yields **not measured**. Zero crossings in the sampled poses also give **not measured**. The centered preview missed the clipping recorded at Whiterun. The report keeps each pose's counts so you can see what was tested. The full landing fit still requires the approach, motion, other body parts, support and other obstacles. Existing reports without the check remain readable.

## Remaining gates

The catalog is stage 1 of the researched plan; the perch display and report window provide the report-only portion of stage 3. The static-surface primitive is an instrument, not a completed stage 2 landing detector.

Stage 2 needs a verified external skeleton/skin actor assembly, effective template inheritance, named settled poses and contact points, and calibration against the game. Existing `NifMotion` poses a supported mesh and its graph; it does not establish the game's assembly of separate actor assets or which dragon landing pose applies. Missing ground, unsupported skin/animation data or unknown actor state must remain not measured.

Stage 4 must compose existing Nudge, proof and patch/undo owners only after a measured candidate passes all required checks. Moving a marker and proving that the dragon can use it are separate requirements. This catalog supplies no permission to move, disable or restrict a site.

Stage 5 needs supported animation sweeps and an established approach model. Stage 6 additionally needs a complete dragon population and reviewed script/package/quest dependencies before disabling a site. Stage 7 is a research gate: no general per-spot dragon-type filter has been established, and furniture cloning can break exact-base animation conditions. No restriction control is exposed.

The [research report](C:/hc-runs/2026-12-11-dragon-landing-research/REPORT.md) contains the original experiment design and the sources for the remaining gates.

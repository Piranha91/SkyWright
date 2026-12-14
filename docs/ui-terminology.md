# SkyWright UI terminology

Use the label a modder sees on screen when directing them to an action. Keep stable check IDs, saved verdicts, file keys and automation arguments in their existing formats.

Aim for one short line. If the control already explains the action, remove the hint. An error gets one sentence naming the problem and the next useful action. “Patch not written — wait for the checks on Riverwood” is enough. Put file lists, paths and technical causes in details. A filename or explanation belongs on screen when leaving it out would hide a risk, such as restoring a whole plugin.

| Concept | Wording and use |
| --- | --- |
| Scan and check | A **scan** runs the selected **checks** against a load order. Name the check by the game condition it looks for. Use **Continue** when it can search additional viewpoints while keeping earlier results. |
| Issue and conflict | **Issue** covers findings such as a missing master or a possible pathing problem. **Conflict** fits an interaction between mods. Use **overlap** or **blocked path** when the check establishes that specific condition. A possible issue stays **possible**. |
| Confidence and severity | Explain what was measured and what still needs checking in game. **Severity** describes the potential impact. A high rank or severe consequence alone says nothing about how certain the evidence is. |
| Object, reference and base object | Use **object** for a selection or action in the 3D view. Use **reference** for the placed instance in a plugin and **base object** for the record it uses. Show the FormID and plugin when identifying the exact record matters. |
| Load order and visibility | The **Load order** panel lets you compare plugin choices in the viewer. **Hide**, **isolate** and **see through** affect the view. **Disable** stages an initially disabled reference for a plugin write. |
| Review decisions | **Real problem**, **Intentional** and **Unsure** record the reviewer’s judgment and reason. Filtering decided rows affects the list. Reserve **resolved** for an outcome demonstrated by a suitable check. |
| Staged changes and writes | A **staged edit** changes the preview until written. **Preview write** checks the destination. **Write patch** creates a patch. **Update plugin** writes into the selected existing plugin. State when enabling the resulting plugin in MO2 is a separate step. |
| Undo, remove and restore | **Undo** reverses a staged action. **Discard edit** drops the selected object’s staged edits. **Remove override** changes a written patch. **Restore plugin** restores one backup and affects every record in that write. Name the affected file before restoring it. |
| Recheck and refresh | **Recheck** runs a check against the edited result. **Refresh** rereads or redraws existing information. Say **couldn’t check**, **stopped** or **skipped** where appropriate. An empty result establishes only what the completed check covered. |
| Patch comparisons | **Matching patch edit** means an edit corresponds to a predicted issue. **No matching edit** describes the comparison data. Each still needs interpretation. Refer to the patch’s position when a later plugin could supply the final value. |

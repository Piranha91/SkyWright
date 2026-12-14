# Editing and patch review

The editing surface starts in `WorkbenchHost.RunWindow`. `ToolsRow` builds the controls in C#. The same actions also run through script and state-tool commands. The inventory below covers the sources behind the controls as well as the messages returned after using them.

| Surface | Sources reviewed in the workbench | What changed or was retained |
| --- | --- | --- |
| Object editing and visibility | WorkbenchHost, EditBar, MoveRules, ViewGestures, ViewState | Edit scenes have separate Edit object, Visibility and Review decision tabs. Read-only scenes open directly on visibility tools. The offset, optional mod and required review reason now have labels. Restore visibility takes space only when there is something to restore. |
| Selecting a move | Nudge, NudgeBatch, NudgeProofLayout, Disable, EditSession | Nudge stays in the edit toolbar. Nudge options holds alternate positions, cell or plugin batches, and dropping rejected moves. Consent to moving another mod’s objects stays outside the tabs. The staged-move messages name the overlap, support and route checks. |
| Decisions and pending edits | WorkbenchHost.ToolsRow, PendingPanel, EditSession, Decisions, InPlaceWrites | Decision choices keep the stored verdict and use the original command. Discard edit drops a staged change. Remove override acts on one object in a written patch. Restore plugin opens an owned confirmation naming the plugin, the time of the backup and every affected reference. Cancel has initial focus and is the default. Recovery options explains how to recover a plugin written without a backup. |
| Patch destination, preview and writing | WorkbenchHost, PatchWriter, WriteToChoice, EditingSwitches, ExistingPlugin, OutputFolderRule | Preview write checks the selected destination. The write button switches from Write patch to Update plugin when the destination is an existing file. Changing the staged objects returns the destination to a new patch. The status line shows the profile and any selected plugin. Full paths are available in its tooltip and accessibility help. Undo and both write actions follow the staging count, with write-specific reasons kept visible or on the disabled control. |
| Parent records | WorkbenchHost.Parents, ParentChoices, ParentGate, ParentRecordTools, RepairParentGate | Parent-record controls explain which values must be chosen before writing. Menus distinguish records in the staged patch from records already written. Keep the FormID and plugin when identifying a record. |
| Closing and recovery | WriteCloser, WriteRecord, ExistingPlugin, InPlaceWrites, EditSession | The close dialog distinguishes a new patch, a backed-up plugin and a plugin written without a backup. Recovery instructions keep the file, backup and affected write identifiable. |
| Rechecking and repairs | Recheck, RecheckRule, RecheckDelta, RecheckPairReuse, RecheckSnapshot, TrialLane, RouteArm, NavRepairLane, RepairLedger | Recheck progress describes the comparison with and without the patch. Results keep the distinction between an overlap clearing, objects remaining supported, a new route obstruction, an existing obstruction, and an unchecked route. Trial records and detailed comparison output remain available to diagnostics. |

## Examples

| Previously | Revised |
| --- | --- |
| A line of view controls, move controls, nudge scopes, three decisions and an unlabeled reason box | Edit object, Visibility and Review decision tabs, with batch nudges under Nudge options |
| “Read-only scene: view tools only.” underneath the read-only scene status | Removed |
| “the conflict’s own probe, placement contact and walking routes still to report” | “Checking overlap, object support and walking routes” |
| “Dry run” | “Preview write” |
| “Write patch” with an existing plugin selected | “Update plugin” |
| “The Edits list marks each one written.” after a successful patch write | Removed. The message gives the destination and reminds the user to enable the patch. |

## Future design work

Nudge eligibility, rejected positions and saved sessions currently share some internal text markers. This pass preserves them and changes the text shown to users independently. A future session-format change could store those states as explicit values with migration for existing sessions. A dedicated history of plugin writes would make earlier writes easier to locate. New patch writes check whether nudges passed. The existing-plugin writer has a separate validation path that does not call the same nudge check.

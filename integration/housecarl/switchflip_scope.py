"""switchflip_scope — which switches the runtime state-switch check (`runtime.state-switch-flip`) is about, on one arm.

A client, not an entry point: flipplan (the generator's population) calls `population`; the caller owns the run.
The rule has one owner, this module's evalcontrol (`evalcontrol/SwitchFlipScope.cs`), which the live import and the
overlay's evaluate call in process. This file holds no copy of the rule: each function asks
`evalcontrol switchflip-scope` (HOUSECARL_EVALCONTROL, else the module's build) through switchflip_outcome's asker and
returns its answer.

  population(census, scope) -> {status: not-applicable | open, causes: [{code, detail}],
                                population: [{key, edid, trigger, by}], counts}
  sentence(result)          -> one sentence for the ledger: why the arm is not applicable, or what keeps it open

The census is switchprobe --json (the arm's `state.switch-census` output); the scope is the evaluation scope (targets
and their placed cells). What counts, and each cause that keeps the answer open, is documented at the owner. A
controller that cannot be started, or that refuses the request, raises RuntimeError with one sentence; nothing here
answers in its place.
"""
from __future__ import annotations

import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
if str(HERE) not in sys.path:
    sys.path.insert(0, str(HERE))
import switchflip_outcome as _client  # noqa: E402  (the asker of evalcontrol's rule verbs)

VERB = "switchflip-scope"
RULE = "the switch-scope rule"


def population(census: dict, scope: dict) -> dict:
    return _client._ask({"population": {"census": census, "scope": scope}}, VERB, RULE)


def sentence(result: dict) -> str:
    return _client._ask({"sentence": result}, VERB, RULE)["sentence"]

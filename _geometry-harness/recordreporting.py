"""Read-only projection of the engine's reporting policy for Python consumers."""
import json
import re
from pathlib import Path

POLICY = Path(__file__).resolve().parents[1] / "data" / "record-reporting.json"
_CONTEXT = re.compile(json.loads(POLICY.read_bytes())["contextOnly"], re.I)


def context_only(kind, record_type, field, paths=None):
    fields = ([field] if field else []) + list(paths or ())
    return bool(fields) and all(_CONTEXT.fullmatch(f"{kind}|{record_type or ''}|{path}") for path in fields)


def metadata(conflict, necessary):
    alt = next(iter(conflict.get("Alternative") or ()), {})
    field = conflict.get("Field") or necessary.get("Field")
    if not field and alt.get("Role") == "field":
        field = alt.get("Label") or (alt.get("FormKey") or "").partition("#")[2].partition("#")[0]
    paths = necessary.get("Paths") or conflict.get("Paths") or []
    return {"recordType": conflict.get("RecordType") or necessary.get("RecordType") or conflict.get("Type") or necessary.get("Type"),
            "field": field or (paths[0] if len(paths) == 1 else None), "paths": paths}


def is_context(conflict, necessary):
    info = metadata(conflict, necessary)
    return context_only(conflict.get("Kind"), info["recordType"], info["field"], info["paths"])

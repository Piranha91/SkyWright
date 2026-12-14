"""Read both forms of stored scan JSON for the state generator and report compiler."""
from __future__ import annotations

import gzip
import hashlib
import io
import json
import zlib
from pathlib import Path


def is_json(path: str | Path) -> bool:
    return str(path).endswith((".json", ".json.gz"))


def load(path: Path, data: bytes | None = None):
    """Expand only the recorded gzip file and, for deltas, the hash-bound sibling."""
    if not path.name.endswith(".json.gz"):
        return json.loads(data if data is not None else path.read_bytes())

    def unpack(stream):
        try:
            with gzip.GzipFile(fileobj=stream) as gz:
                body = gz.read((256 << 20) + 1)
        except (zlib.error, EOFError) as exc:
            raise ValueError("Damaged scan result") from exc
        if len(body) > 256 << 20:
            raise ValueError("Oversized scan result")
        return json.loads(body)

    with (path.open("rb") if data is None else io.BytesIO(data)) as stream:
        doc = unpack(stream)
    if path.parent.name != "state.switch-census":
        return doc
    if not isinstance(doc, dict) or not isinstance(doc.get("switches"), list):
        raise ValueError("Invalid switch census")
    if "skywrightCensusBaseSha256" not in doc:
        return doc
    digest = doc.pop("skywrightCensusBaseSha256")
    base = path.with_name("baseline.json.gz")
    if base == path or base.is_symlink() or base.resolve().parent != path.resolve().parent:
        raise ValueError("Invalid switch census baseline")
    with base.open("rb") as stream:
        if not isinstance(digest, str) or hashlib.file_digest(stream, "sha256").hexdigest() != digest.lower():
            raise ValueError("The baseline switch census changed")
        stream.seek(0)
        full = unpack(stream)
    if not isinstance(full, dict) or "skywrightCensusBaseSha256" in full or not isinstance(full.get("switches"), list):
        raise ValueError("Invalid switch census baseline")
    rows = full["switches"]

    def resolve(row):
        if isinstance(row, dict):
            return row
        if type(row) is int and 0 <= row < len(rows) and isinstance(rows[row], dict):
            return rows[row]
        raise ValueError("Invalid switch census index")

    doc["switches"] = [resolve(row) for row in doc["switches"]]
    return doc

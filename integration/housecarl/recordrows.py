"""recordrows - record-lane rows derived from a record import's own MCP transcripts.

  python integration/housecarl/recordrows.py --request REQ.jsonl --response RESP.jsonl --configuration CONF.json --out ROWS.json

A record import carries the raw `housecarl_read_plugin_file` requests and responses it was counted from. This reads
them back and writes one row per record, field and losing plugin on the setup: a plugin wrote the field with a value
different from the one it overrides (it authored a change), and the setup's winning value differs from its own. The
row names the losing plugin (A) and the winner (B), the field, the three values and the reads they came from, in the
conflict-file shape the report compiler reads. It measures nothing: the output is a pure function of the transcript
bytes, the setup's plugin order and the field scope.

The fields compared come from the paired app build's generated schema reference (Data/reference, through its marker): a field
whose type is, or transitively contains, another major record is a child record and is not a field of this one; the
identity field is not compared; file bookkeeping, group bookkeeping and runtime-merged fields are named in skill data
(data/record-field-scope.json) by their schema names. A field the
capture did not read, a field the schema does not know, a field the read printed without its values (an item shown
only as its type name, a list only as its summary) and a record whose read failed are unjudged with the reason, never
treated as equal (a difference in the part that was read is still a row), and listed (`Unjudged`: the record, field, reason and the plugins whose versions were compared).
On a houseCARL 2.0 capture the same holds for its by-name reads (a failed answer, or one without the record, is a failed
read) and its tree answers (a plugin the tree could not compare in full, a narrowed tree's unselected fields, a cut-off
plugin list).
The field scope leaves out generated bookkeeping such as LargeReferences. Lists are compared as multisets.
A plugin's change to a list is lost only where the winning list drops an item change (list_change_kept).
For scalar leaves the paired engine compares the two raw values at the original field path. Each master
and the winner get their own comparison.
"""
from __future__ import annotations

import argparse
import collections
import hashlib
import json
import re
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import skywright_paths as SW  # noqa: E402  where SkyWright's checkout is
from recordvalues import equal_value
from evalrecords import parse_delta

REF_DIR = SW.reference_dir()
SCOPE_FILE = SW.DATA / "record-field-scope.json"
HEAD = re.compile(r"^type=(\S+)\s+formid=(\S+)\s+editorid=(.*)$")
INDEX = re.compile(r"\[\d+\]")
LIST_SUMMARY = re.compile(r"^\[list: \d+ item\(s\)\]$")
NUM = re.compile(r"^-?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?$")

REASON_NOT_READ = "a field the capture did not read"
REASON_DEPTH = "a field not read at the same depth by every plugin"
REASON_TRUNCATED = "a field the read's expansion was cut off before"
TRUNCATED = "\u2026"
REASON_UNKNOWN = "a field the schema does not name"
REASON_FAILED = "the record read failed for one plugin"
REASON_UNEXPANDED = "a field the read printed without its values (an item or a list it did not expand)"
REASON_TREE_PART = "a field the tree answer could not compare in full for one plugin"
REASON_TREE_CUT = "the tree answer's list of plugins was cut off"
#: what a read prints for an item or struct it did not expand: its type name (`[KeyValue`2]`, `[CellMaxHeightData]`)
TYPE_NAME = re.compile(r"^\[[A-Za-z_][A-Za-z0-9_]*(?:`\d+)?\]$")
LIST_COUNT = re.compile(r"^\[list: (\d+) item\(s\)\]$")
#: field categories whose value is its leaves, never a printed line of its own
COMPOSITE = {"substruct", "list", "polymorphic", "dict"}
#: struct types the reads print as one line of text (a translated string, an asset path)
TEXT_TYPES = {"ITranslatedStringGetter", "IAssetType"}
MERGED = "merged at runtime, not compared"
CONTAINER = "a worldspace's persistent cell, a container whose own fields are not compared"


def sha256(p: Path) -> str:
    return hashlib.sha256(Path(p).read_bytes()).hexdigest()


def _jsonl(path: Path) -> dict[str, list]:
    return {r["name"]: r for r in (json.loads(x) for x in Path(path).read_text(encoding="utf-8").splitlines() if x.strip())}


class Scope:
    """The field scope: the schema reference plus the skill's named exclusions."""

    def __init__(self, ref_dir: Path, scope_file: Path):
        self.reference_dir, self.scope_file = Path(ref_dir), Path(scope_file)
        self.schema_sha256, self.scope_sha256 = sha256(self.reference_dir / "records.jsonl"), sha256(self.scope_file)
        self.records = _jsonl(ref_dir / "records.jsonl")
        self.structs = _jsonl(ref_dir / "structs.jsonl")
        self.poly = _jsonl(ref_dir / "polymorphic.jsonl")
        self.arms = _jsonl(ref_dir / "arms.jsonl")
        self.data = json.loads(Path(scope_file).read_text(encoding="utf-8"))
        self.file_bk = set(self.data.get("fileBookkeeping") or [])
        self.struct_bk = set(self.data.get("structBookkeeping") or [])
        self.group_bk = {k: set(v) for k, v in (self.data.get("groupBookkeeping") or {}).items()}
        self.generated = {k: set(v) for k, v in (self.data.get("generatedBookkeeping") or {}).items()
                          if isinstance(v, list)}
        self.merged = {k: set(v) for k, v in (self.data.get("runtimeMerged") or {}).items()}
        self.merged_records = set(self.data.get("runtimeMergedRecords") or [])
        self.angles = set(self.data.get("anglesRadians") or [])
        # integer fields the game reads only in part: {record type: {field path: mask of the bytes it reads}}
        # and the names Mutagen prints for values its enum names ({record type: {field path: {name: value}}})
        names = self.data.get("integerEnumNames") or {}
        self.masks = {t: {k: _Mask(int(m), (names.get(t) or {}).get(k)) for k, m in (v or {}).items()}
                      for t, v in (self.data.get("integerMasks") or {}).items() if isinstance(v, dict)}
        # record flags (`recordFlags`, the record stage's rule): compared without the storage-only bits (Compressed);
        # the base field's names read by the table, a per-type view's names left as printed; on a record whose base
        # field is compared, its views are not compared again
        rf = self.data.get("recordFlags") or {}
        bits = {str(k): int(v) for k, v in (rf.get("bits") or {}).items()}
        keep = ~sum(bits[n] for n in rf.get("storageOnly") or [] if n in bits) & 0xFFFFFFFF
        self.flags_field = rf.get("field")
        self.flags_views = set(rf.get("sameBitsAs") or [])
        self.flag_masks = ({self.flags_field: _FlagsMask(keep, bits), **{v: _FlagsMask(keep) for v in self.flags_views}}
                           if self.flags_field else {})
        self._contains = {}

    def masks_for(self, rtype) -> dict:
        """The masks one record type's integer fields are compared under: the record flags and integerMasks."""
        return {**self.flag_masks, **(self.masks.get(rtype) or {})}

    def one_flags_view(self, tops) -> list:
        """Top-level fields with the record flags' per-type views dropped where the base field is among them."""
        tops = list(tops)
        return [t for t in tops if t not in self.flags_views] if self.flags_field in tops else tops

    def _type(self, name):
        if name in self.records:
            return self.records[name]
        if name in self.structs:
            return self.structs[name]
        return self.poly.get(name) or self.arms.get(name)

    def is_record(self, name) -> bool:
        if not name:
            return False
        if name in self.records:
            return True
        p = self.poly.get(name)
        return bool(p and p.get("arms") and all(a in self.records for a in p["arms"]))

    def contains_record(self, name, seen=None) -> bool:
        """A type that is a major record, or a struct that holds one at any depth (a worldspace block's cells)."""
        if not name:
            return False
        if name in self._contains:
            return self._contains[name]
        if self.is_record(name):
            return True
        seen = set(seen or ()) | {name}
        t = self.structs.get(name) or self.poly.get(name)
        out = False
        for f in (t or {}).get("fields") or []:
            ref = f.get("ref") or f.get("elemRef")
            if ref and ref not in seen and self.contains_record(ref, seen):
                out = True
                break
        self._contains[name] = out
        return out

    def problems(self) -> list[str]:
        """Every listed name that the schema does not carry, one sentence each."""
        out = []
        every = None
        for r in self.records.values():
            names = {f["n"] for f in r.get("fields") or []}
            every = names if every is None else every | names
        for n in sorted(self.file_bk):
            if n not in (every or set()):
                out.append(f"fileBookkeeping names {n}, which no record type in the schema has")
        struct_fields = {f["n"] for t in list(self.structs.values()) + list(self.poly.values())
                         for f in t.get("fields") or []}
        for n in sorted(self.struct_bk):
            if n not in struct_fields:
                out.append(f"structBookkeeping names {n}, which no struct in the schema has")
        for kind, table in (("groupBookkeeping", self.group_bk), ("generatedBookkeeping", self.generated),
                            ("runtimeMerged", self.merged)):
            for rtype, names in sorted(table.items()):
                r = self.records.get(rtype)
                if r is None:
                    out.append(f"{kind} names record type {rtype}, which the schema does not have")
                    continue
                have = {f["n"] for f in r.get("fields") or []}
                out += [f"{kind} names {rtype}.{n}, which the schema does not have" for n in sorted(names - have)]
        out += [f"runtimeMergedRecords names {n}, which the schema does not have"
                for n in sorted(self.merged_records - set(self.records))]
        for t, ms in sorted(self.masks.items()):
            for k in sorted(ms):
                if self.classify(t, k) != "compared":
                    out.append(f"integerMasks names {t}.{k}, which is not a compared field of that record type in the schema")
        for a in sorted(self.angles):
            if not any(self.classify(t, a) == "compared" for t in self.records):
                out.append(f"anglesRadians names {a}, which is a compared field of no record type in the schema")
        return out

    def classify(self, rtype: str, path: str) -> str:
        if rtype in self.merged_records:
            return "merged"
        segs = INDEX.sub("", path).split(".")
        t = self.records.get(rtype)
        if t is None:
            return "unknown"
        top = segs[0]
        if top in self.file_bk or top in self.group_bk.get(rtype, ()) or top in self.generated.get(rtype, ()):
            return "bookkeeping"
        if top in self.merged.get(rtype, ()):
            return "merged"
        for i, seg in enumerate(segs):
            if i == 0 and rtype in self.poly:
                t = self._merged_type(rtype)
            f = next((x for x in (t or {}).get("fields") or [] if x["n"] == seg), None)
            if f is None:
                return "unknown"
            if i == 0 and f.get("id"):
                return "identity"
            if i > 0 and seg in self.struct_bk:
                return "bookkeeping"
            ref = f.get("ref") or f.get("elemRef")
            if ref and self.contains_record(ref):
                return "child-record"
            if i + 1 < len(segs):
                t = (self._entry_type(f) if segs[i + 1] in ("Key", "Value") else None) or (
                    self._merged_type(ref) if ref else None)
                if t is None:
                    return "unknown"
        return "compared"

    def field_kind(self, rtype: str, path: str):
        """The schema's category of the field a path names (scalar, value, enum, formlink, substruct, list,
        polymorphic, dict); None where the schema does not resolve it."""
        segs = INDEX.sub("", path).split(".")
        t = self._merged_type(rtype) if rtype in self.poly else self.records.get(rtype)
        f = None
        for i, seg in enumerate(segs):
            f = next((x for x in (t or {}).get("fields") or [] if x["n"] == seg), None)
            if f is None:
                return None
            if i + 1 < len(segs):
                ref = f.get("ref") or f.get("elemRef")
                t = (self._entry_type(f) if segs[i + 1] in ("Key", "Value") else None) or (
                    self._merged_type(ref) if ref else None)
        if f and f.get("t") in TEXT_TYPES:
            return "scalar"
        return f.get("c") if f else None

    @staticmethod
    def _entry_type(f):
        """A dictionary's entries as read (`Field[i].Key`, `Field[i].Value`); None for any other field."""
        if f.get("c") != "dict":
            return None
        val = {"n": "Value", "c": "polymorphic" if f.get("elemRef") else "value"}
        if f.get("elemRef"):
            val["ref"] = f["elemRef"]
        return {"name": f.get("t"), "fields": [{"n": "Key", "c": "value"}, val]}

    def _merged_type(self, name):
        """A struct, or a polymorphic base with its arms' fields (a condition's Data names the arm's own fields)."""
        t = self._type(name)
        if t is not None and str(name).startswith("ReadOnlyArray2d<"):
            # a grid is read as its entries, each a key (x,y) and a value
            return dict(t, fields=list(t.get("fields") or []) + [{"n": "Key", "c": "value"}, {"n": "Value", "c": "value"}])
        if t is None or name not in self.poly:
            return t
        fields = list(t.get("fields") or [])
        seen = {f["n"] for f in fields}
        arms = list(self.poly[name].get("arms") or []) + [a for a, t in self.arms.items() if t.get("base") == name]
        for a in dict.fromkeys(arms):
            for f in (self._type(a) or {}).get("fields") or []:
                if f["n"] not in seen:
                    seen.add(f["n"])
                    fields.append(f)
        return {"name": name, "fields": fields}


class ReferenceUnavailable(ValueError):
    """The requested record schema cannot be read; this is never an empty field scope."""


def load_scope(ref_dir: Path | None = None, scope_file: Path | None = None) -> Scope:
    refs, fields = Path(ref_dir or REF_DIR), Path(scope_file or SCOPE_FILE)
    required = [refs / name for name in ("records.jsonl", "structs.jsonl", "polymorphic.jsonl", "arms.jsonl")] + [fields]
    missing = next((p for p in required if not p.is_file()), None)
    if missing is not None:
        import buildlayout
        raise ReferenceUnavailable(f"the record schema or field scope is missing at {missing}; build SkyWright {buildlayout.configuration()} with scripts/build.ps1 and retry.")
    try:
        return Scope(refs, fields)
    except (OSError, ValueError) as ex:
        raise ReferenceUnavailable(f"the record schema or field scope at {refs} / {fields} could not be read ({type(ex).__name__}); build SkyWright with scripts/build.ps1 or check the explicit files and retry.") from ex


# ------------------------------------------------------------------------------------------ transcript

def _messages(path: Path):
    """(batch marker, message) per JSON line; a batch starts at each `batchMarker` line."""
    batch = None
    for line in Path(path).read_text(encoding="utf-8").splitlines():
        if not line.strip():
            continue
        m = json.loads(line)
        if isinstance(m, dict) and "batchMarker" in m:
            batch = m["batchMarker"]
            continue
        for x in (m if isinstance(m, list) else [m]):
            if isinstance(x, dict):
                yield batch, x


def parse_json19(text: str) -> dict:
    """houseCARL 1.9.0's JSON answer to a record read (`record` {type, formid, editorid, fields [{path, value | note}]}):
    the same shape parse_text gives; a field the answer notes instead of valuing ("(absent)", "(null link)") carries
    the note as its value, so two versions noting it alike are equal."""
    try:
        d = json.loads(text)
    except ValueError:
        return {"status": "error", "error": text.strip()[:300], "fields": {}}
    r = d.get("record") if isinstance(d, dict) else None
    if not isinstance(r, dict) or not r.get("type"):
        return {"status": "error", "error": text.strip()[:300], "fields": {}}
    fields = {}
    for f in r.get("fields") or []:
        if isinstance(f, dict) and f.get("path"):
            fields[str(f["path"])] = str(f["value"]) if "value" in f else str(f.get("note", ""))
    return {"status": "ok", "fields": fields, "type": r.get("type"), "formKey": r.get("formid"),
            "editorId": str(r.get("editorid") or "").strip()}


def parse_text(text: str) -> dict:
    rec = {"status": "ok", "fields": {}}
    if not text.strip() or text.lstrip().startswith("error"):
        return {"status": "error", "error": text.strip()[:300], "fields": {}}
    if text.lstrip().startswith("{"):
        return parse_json19(text)
    infields = False
    for ln in text.splitlines():
        if not infields:
            m = HEAD.match(ln.strip())
            if m:
                rec["type"], rec["formKey"], rec["editorId"] = m.group(1), m.group(2), m.group(3).strip()
            if ln.startswith("fields (raw"):
                infields = True
            continue
        if ln.startswith("  ") and " = " in ln:
            k, v = ln[2:].split(" = ", 1)
            rec["fields"][k] = v
        elif ln.startswith("  ") and ln.rstrip().endswith(" ="):
            rec["fields"][ln[2:].rstrip()[:-2]] = ""
    if "type" not in rec:
        return {"status": "error", "error": text.strip()[:300], "fields": {}}
    return rec


def parse_transcript(request: Path, response: Path) -> dict:
    """Every record read (a `housecarl_read_plugin_file` call that names a formid), paired with its answer by batch
    and id. Reads with no formid (whole-plugin enumerations) and other calls are counted under `ignored`."""
    calls = {}
    ignored = collections.Counter()
    for batch, m in _messages(request):
        if m.get("method") != "tools/call":
            continue
        params = m.get("params") or {}
        args = params.get("arguments") or {}
        if params.get("name") != "housecarl_read_plugin_file" or not args.get("formid"):
            ignored["call that is not a record read"] += 1
            continue
        calls[(batch, m.get("id"))] = args
    reads = []
    for batch, m in _messages(response):
        args = calls.pop((batch, m.get("id")), None)
        if args is None:
            continue
        text = "".join(c.get("text", "") for c in ((m.get("result") or {}).get("content") or []) if isinstance(c, dict))
        if m.get("error"):
            text = "error: " + json.dumps(m["error"])
        rec = parse_text(text)
        rec.pop("formKey", None)
        reads.append({"batch": batch, "id": m.get("id"), "plugin": args["plugin"], "formKey": args["formid"],
                      "selection": args.get("fields"), "depth": args.get("depth"), **rec})
    ignored["request with no answer"] += len(calls)
    return {"reads": reads, "ignored": {k: v for k, v in ignored.items() if v}}


# ---------------------------------------------------------------------------------------------- rows

PATH_RUN = re.compile(r"[\w .'()\\/-]+")          # one character class: linear, no backtracking
PATH_END = re.compile(r"\.[A-Za-z0-9]{2,4}\s*$")


def _fold_paths(v: str) -> str:
    """Every run of path characters that holds a slash and ends in a file extension, lower-cased with forward slashes."""
    def one(m):
        t = m.group(0)
        return t.replace("\\", "/").lower() if ("\\" in t or "/" in t) and PATH_END.search(t) else t
    return PATH_RUN.sub(one, v)


def _norm(v: str) -> str:
    v = str(v).strip()
    parts = [p.strip() for p in v.split(",")]
    if parts and all(NUM.match(p) for p in parts):
        out = []
        for p in parts:
            x = round(float(p), 4)
            out.append("0" if x == 0 else f"{x:.4f}".rstrip("0").rstrip("."))
        return ",".join(out)
    # a file path is read by the game without regard to letter case or slash direction
    return _fold_paths(v)


class Field(dict):
    """Scalar leaves of one provider. Keep paths and values intact even for a near match with the winner."""

    def __init__(self, rtype, leaves):
        super().__init__(leaves)
        self.rtype = rtype


class Mixed(tuple):
    """A field that holds single leaves beside a list. The tuple is the value as recorded. `scalars` holds its single
    leaves, compared pair by pair like a Field's, and `rest` its list content, compared whole."""

    def __new__(cls, shown, scalars, rest):
        self = super().__new__(cls, shown)
        self.scalars, self.rest = scalars, rest
        return self


def different_paths(a, b):
    """List deltas keep their content semantics. Numeric proximity applies to single leaves only."""
    if isinstance(a, Mixed) and isinstance(b, Mixed):
        return {None} if a.rest != b.rest or different_paths(a.scalars, b.scalars) else set()
    if isinstance(a, Field) and isinstance(b, Field):
        def compared(val):
            return _fold_paths(val) if val is not None else None
        return {path for path in a.keys() | b.keys()
                if not equal_value(a.rtype, path, compared(a.get(path)), compared(b.get(path)))}
    return set() if a == b else {None}


def same(a, b):
    return not different_paths(a, b)


class _Mask(int):
    """The mask of the bytes the game reads of an integer field, with the names its enum prints values by."""

    def __new__(cls, value, names=None):
        m = super().__new__(cls, value)
        m.names = {str(k): int(x) for k, x in (names or {}).items()}
        return m


class _FlagsMask(_Mask):
    """A record-flags mask: a value printed as comma-separated flag names is the sum of their bits."""


def _masked(v: str, mask: int) -> str:
    """An integer field compared on the bytes the game reads (a value its enum prints by name, as that value; any other
    value that is not an integer, as read)."""
    t = str(v).strip()
    if isinstance(mask, _FlagsMask):
        # compared without the storage-only bits, and said as Mutagen prints it: the flag names where the table names
        # every bit left, else the number
        if re.fullmatch(r"-?\d+", t):
            x = int(t) & 0xFFFFFFFF
        else:
            parts = [p.strip() for p in t.split(",") if p.strip()]
            if not parts or any(p not in mask.names for p in parts):
                return _norm(v)
            x = sum(mask.names[p] for p in set(parts))
        x &= int(mask)
        by_bit = {b: n for n, b in mask.names.items()}
        bits = [1 << i for i in range(32) if x >> i & 1]
        return ", ".join(by_bit[b] for b in bits) if bits and all(b in by_bit for b in bits) else str(x)
    t = str(getattr(mask, "names", {}).get(t, t))
    try:
        return str(int(t) & mask)
    except ValueError:
        return _norm(v)


def _keyed(fields: dict) -> dict[str, tuple]:
    """Stripped field path -> the multiset of its raw leaf values (list order and summary lines ignored)."""
    parents = set()
    for p in fields:
        for i, ch in enumerate(p):
            if ch in ".[" and i:
                parents.add(p[:i])
    out = collections.defaultdict(list)
    for p, v in fields.items():
        if LIST_SUMMARY.match(str(v).strip()):
            continue
        if p in parents:
            continue  # a struct's or list's own summary line; its leaves are compared
        k = INDEX.sub("", p)
        out[k].append(_norm(v) if k != p else str(v))
    return {k: tuple(sorted(v)) for k, v in out.items()}


ITEM = re.compile(r"^([A-Za-z0-9_]+)\[(\d+)\](.*)$")


def _items(fields: dict, masks=None) -> dict[str, collections.Counter]:
    """Each list field's items as wholes: field -> the multiset of its items, an item being all of its normalised leaves
    (`Conditions[1].Data.Function = IsUndead` and its siblings are one item). Only fields read as a list."""
    parents = {p[:i] for p in fields for i, ch in enumerate(p) if ch in ".[" and i}
    per = collections.defaultdict(list)
    for p, v in fields.items():
        if p in parents or LIST_SUMMARY.match(str(v).strip()):
            continue
        m = ITEM.match(p)
        if not m:
            continue
        k = INDEX.sub("", p)
        nv = _masked(v, masks[k]) if masks and k in masks else _norm(v)
        per[(m.group(1), m.group(2))].append(INDEX.sub("", m.group(3)) + "=" + nv)
    out = collections.defaultdict(collections.Counter)
    for (top, _), leaves in per.items():
        out[top][tuple(sorted(leaves))] += 1
    return dict(out)


def list_change_kept(inherited, mine, winner, others=()) -> bool | None:
    """Whether a plugin's change to a list survives in the winning list, item by item (Pilgrim's review B1): every item
    it added (against the list it inherits) the winner still holds as often, every item it removed the winner still
    lacks as much. A changed item is one removed and one added. None where it changed no item."""
    inherited, mine, winner = (collections.Counter(x or {}) for x in (inherited, mine, winner))
    changed = [x for x in set(inherited) | set(mine) if inherited[x] != mine[x]]
    if not changed:
        return None
    for other in others:
        counts = collections.Counter(other or {})
        changed = [x for x in changed if counts[x] != mine[x]]
    return all(winner[x] >= mine[x] if mine[x] > inherited[x] else winner[x] <= mine[x] for x in changed)


def _show(vals) -> str:
    return "; ".join(vals) if vals else "(absent)"


def _show_field(val, paths=None, masks=None) -> str:
    """A field's value for the record: its own value, or `leaf=value` for each leaf of a struct or list. A 2.0 tree
    answer's value is the provider's differences from the winner (strings); none is the winner's value."""
    if isinstance(val, Field):
        def show(k):
            if val.get(k) is None:
                return "(absent)"
            # a field the game reads in part is said as it is compared: record flags without their storage bits
            return _masked(val[k], masks[k]) if masks and k in masks else val[k]
        if len(paths) == 1 and "." not in paths[0]:
            return show(paths[0])
        return "; ".join(f"{k.partition('.')[2] or k}={show(k)}" for k in paths)
    if any(isinstance(x, str) for x in val):
        return "; ".join(val)
    if not val:
        return "(the winning value)"
    if len(val) == 1 and "." not in val[0][0]:
        return _show(val[0][1])
    return "; ".join(f"{k.split('.', 1)[1] if '.' in k else k}={_show(v)}" for k, v in val)


def _norm_path(p: str) -> str:
    return str(p).replace("\\", "/").lower()


class _View:
    """One plugin's reads of one record. A read covers a top-level field when it selected it, or selected nothing and
    was not cut off before it (a text dump prints every top-level field, absent ones included, so a read cut off at its line limit
    covers every name it printed in full, that is every name but the one it was cut off in). A field is taken from the narrowest covering read."""

    def __init__(self, reads, kind=None):
        self.reads = reads
        self.kind = kind            # path -> the schema's category of the field (Scope.field_kind), or None
        self._k = {}
        self._u = {}
        self.cut = {}
        for r in reads:
            f = r["fields"]
            if TRUNCATED in f:
                tops = [k.split(".")[0].split("[")[0] for k in f if k != TRUNCATED]
                self.cut[id(r)] = (tops[-1] if tops else "", set(tops))
        self.keys = set()
        for r in reads:
            self.keys |= {k for k in self.keyed(r) if not k.startswith(TRUNCATED)}

    def keyed(self, r):
        if id(r) not in self._k:
            self._k[id(r)] = _keyed({k: v for k, v in r["fields"].items() if k != TRUNCATED})
        return self._k[id(r)]

    def covers(self, r, top) -> bool:
        if r.get("selection"):
            return top in set(r["selection"]) and id(r) not in self.cut
        if id(r) in self.cut:
            last, seen = self.cut[id(r)]
            return top in seen and top != last
        return True

    def read_for(self, top):
        """The read a field is taken from: one that covers it and gave its values, the narrowest first."""
        ok = [r for r in self.reads if self.covers(r, top)]
        return min(ok, key=lambda r: (self.unexpanded(r, top), 0 if r.get("selection") else 1)) if ok else None

    def unexpanded(self, r, top) -> bool:
        """Whether this read printed some of a field's content without its value (`blind`)."""
        return bool(self.blind(r, top))

    def blind(self, r, top) -> dict:
        """The leaf paths (indexes stripped) of a field this read printed without a value, each with how many items it
        printed so: a non-empty list as its summary with no item under it (its count), or an item or struct as its type
        name with nothing under it (one each). Such a line is not a value, and two versions printing the same one can
        differ; only the count is known."""
        key = (id(r), top)
        if key not in self._u:
            f = {k: v for k, v in r["fields"].items() if k != TRUNCATED}
            mine = [k for k in f if k == top or k.startswith(top + ".") or k.startswith(top + "[")]
            parents = {k[:i] for k in mine for i, ch in enumerate(k) if ch in ".[" and i}
            out = collections.Counter()
            for k in mine:
                if k in parents:
                    continue
                v = str(f[k]).strip()
                m = LIST_COUNT.match(v)
                if m and int(m.group(1)) > 0:
                    out[INDEX.sub("", k)] += int(m.group(1))
                elif TYPE_NAME.match(v):
                    kind = self.kind(k) if self.kind else None
                    if kind is None or kind in COMPOSITE:
                        out[INDEX.sub("", k)] += 1
            self._u[key] = out
        return self._u[key]

    def truncated_at(self, top) -> bool:
        return any(id(r) in self.cut and not self.covers(r, top) for r in self.reads)


TOPCELL = re.compile(r"TopCell\.FormKey = ([0-9A-Fa-f]{6}:[^\\\"]+?\.es[mpl])")


def persistent_cells(response: Path) -> set[str]:
    """Every persistent cell a worldspace read in this capture names as its TopCell (one pass over the raw bytes)."""
    return set(TOPCELL.findall(Path(response).read_text(encoding="utf-8")))


def supplying_masters(masters, plugin):
    """All direct and transitive masters. None distinguishes a legacy chain with no header data."""
    key = str(plugin).lower()
    if masters is None or key not in masters:
        return None
    seen, todo = set(), list(masters[key] or ())
    while todo:
        name = str(todo.pop()).lower()
        if name not in seen:
            seen.add(name)
            todo.extend(masters.get(name) or ())
    return seen


def supplier_indices(providers, i, masters):
    """Newest first. Only old captures without master metadata use their predecessor as a reference."""
    if masters is None:
        return [i - 1] if i > 0 else []
    names = {str(m).lower() for m in masters}
    return [j for j in range(i - 1, -1, -1) if str(providers[j]).lower() in names]


def inherited_index(providers: list, i: int, masters=None):
    """The nearest supplying master, for comparisons that need a reference without a field value."""
    return next(iter(supplier_indices(providers, i, masters)), None)


def _ownership(providers, values, i, masters):
    """Return (owned paths, reference). None means an unread comparison. A split carry has no single source."""
    mine = values[i]
    if mine is None:
        return None, None
    suppliers = supplier_indices(providers, i, masters)
    if not suppliers:
        return set(mine) if isinstance(mine, Field) else {None}, None
    common = None
    unread = False
    for j in suppliers:
        if values[j] is None:
            unread = True
            continue
        changed = different_paths(mine, values[j])
        if not changed:
            return set(), j
        common = changed if common is None else common & changed
    if common == set():
        return set(), None
    return (None, None) if unread else (common, suppliers[0])


def own_change(providers: list, values: list, i: int, masters=None) -> tuple[bool | None, int | None]:
    """Any matching supplier settles a leaf, even if another supplier was unreadable."""
    paths, j = _ownership(providers, values, i, masters)
    return (None if paths is None else bool(paths)), j


def attribute(providers: list, values: list, i: int, masters_of=None) -> dict:
    """Follow explicit carries. Check the target against each ancestor before crediting a single origin."""
    own = [own_change(providers, values, k, supplying_masters(masters_of, p)) for k, p in enumerate(providers)]

    def origin(k):
        target = values[k]
        while own[k][0] is False:
            k = own[k][1]
            if k is None or not same(target, values[k]):
                return None
        return k if own[k][0] else None

    source = origin(i)
    independent, carriers = [], []
    if source is not None:
        independent = [k for k in range(source) if own[k][0] and same(values[k], values[i])]
        carriers = [k for k in range(source + 1, len(values))
                    if origin(k) == source and same(values[k], values[i])]
    return {"own": own[i][0], "inherits": own[i][1], "origin": source, "owner": source,
            "sameAs": independent, "carriers": carriers}


def _record_chains(reads: list[dict], plugins: list[dict], scope: Scope, containers=None, line=None, unjudged=None,
                   formkeys=None):
    """Each record's provider chain in this setup: {formKey: {type, editorId, providers [names, load order],
    values {field: [raw value per provider]}, reads {field: [the read each value came from]}}}. A record or
    field that cannot be compared is reported through `line` / `unjudged` (coverage) and left out."""
    order = {}
    for i, p in enumerate(plugins):
        if p.get("path"):
            order[_norm_path(p.get("path"))] = (i, p["name"])
        order.setdefault(_norm_path(p["name"]), (i, p["name"]))
    by_fk = collections.defaultdict(list)
    for r in reads:
        hit = order.get(_norm_path(r["plugin"]))
        if hit is None or (formkeys is not None and r["formKey"] not in formkeys):
            continue
        by_fk[r["formKey"]].append((hit[0], hit[1], r))
    out = {}
    for fk in sorted(by_fk):
        per = collections.OrderedDict()
        for i, name, r in sorted(by_fk[fk], key=lambda x: x[0]):
            per.setdefault((i, name), []).append(r)
        chain = [(i, name, rs) for (i, name), rs in per.items()]
        rtype = next((r.get("type") for _, _, rs in chain for r in rs if r.get("type")), "unknown")
        c = line(rtype) if line else None
        if len(chain) < 2:
            continue
        names = [name for _, name, _ in chain]

        def unjudge(field, reason):
            # counted on the coverage line and listed with the plugins whose versions were compared, so a report can
            # say how many unjudged fields lie on records two given mods both change
            if c is not None:
                c["Unjudgeable"][reason] += 1
            if unjudged is not None:
                unjudged.append({"FormKey": fk, "Type": rtype, "Field": field, "Reason": reason, "Plugins": names})
        if any(r["status"] != "ok" for _, _, rs in chain for r in rs):
            unjudge(None, REASON_FAILED)
            continue
        if fk in (containers or ()):
            if c is not None:
                c["SetAside"][CONTAINER] += 1
            continue
        if c is not None:
            c["Judged"] += 1
        views = [_View(rs, lambda p, t=rtype: scope.field_kind(t, p))
                 for _, _, rs in chain]
        keys = sorted(set().union(*[set(v.keys) for v in views]))
        # The unit is one top-level field of the record, as the schema names it: a struct or list is one field whose
        # value is all of its compared leaves (the accepted scorecard's unit, 2026-09-28).
        by_top = collections.OrderedDict()
        for key in keys:
            cls = scope.classify(rtype, key)
            if cls in ("identity", "bookkeeping", "child-record"):
                continue
            if cls == "merged":
                if c is not None:
                    c["SetAside"][MERGED] += 1
                continue
            if cls == "unknown":
                unjudge(key, REASON_UNKNOWN)
                continue
            by_top.setdefault(key.split(".")[0], []).append(key)
        rec = {"type": rtype, "providers": names, "values": {}, "reads": {},
               "editorId": next((r.get("editorId") for _, _, rs in chain for r in rs
                                 if r.get("editorId") not in (None, "", "<none>")), None)}
        for top in scope.one_flags_view(by_top):
            leaves = by_top[top]
            picked = [v.read_for(top) for v in views]
            if any(x is None for x in picked):
                unjudge(top, REASON_TRUNCATED if any(v.truncated_at(top) for v in views) else REASON_NOT_READ)
                continue
            # a part printed without its values is left out of the comparison and the field marked partial: a
            # difference in the rest still shows, sameness does not (rows_for_setup unjudges it)
            blinds = [v.blind(x, top) for v, x in zip(views, picked)]
            blind = sorted(set().union(*[set(b) for b in blinds]))
            if blind:
                leaves = [k for k in leaves if k not in blind and not any(k.startswith(b + ".") for b in blind)]
            got = [v.keyed(x) for v, x in zip(views, picked)]
            if len({x.get("depth") for x in picked}) > 1 and any(k not in g for k in leaves for g in got):
                unjudge(top, REASON_DEPTH)
                continue
            # what is known of a part printed without values is how many items it has
            indexed = any("[" in key and key.split(".")[0].split("[")[0] == top for x in picked for key in x["fields"])
            if blind or indexed:
                # a single leaf beside the list is still one value the engine compares; the list keeps its multiset
                listed = {INDEX.sub("", key) for x in picked for key in x["fields"] if "[" in key}
                single = [k for k in leaves if k not in listed and all(len(g.get(k, ())) <= 1 for g in got)]
                rec["values"][top] = [
                    Mixed(tuple((k, g.get(k, ())) for k in leaves) + counts,
                          Field(rtype, {k: g[k][0] if k in g else None for k in single}),
                          tuple((k, g.get(k, ())) for k in leaves if k not in single) + counts)
                    for g, counts in ((g, tuple((b + "#items", (str(bl.get(b, 0)),)) for b in blind))
                                      for g, bl in zip(got, blinds))]
            else:
                rec["values"][top] = [Field(rtype, {k: g[k][0] if k in g else None for k in leaves}) for g in got]
            rec["reads"][top] = picked
            if blind:
                rec.setdefault("partial", set()).add(top)
                continue
            its = [_items({k: v for k, v in x["fields"].items() if k.startswith(top + "[")},
                          scope.masks_for(rtype)).get(top) for x in picked]
            if any(its):
                rec.setdefault("items", {})[top] = [i or collections.Counter() for i in its]
        out[fk] = rec
    return out


#: the reason a plugin's change is left unjudged when its masters cannot all be read (the record capture's own words)
MASTERS_UNREAD = "a removal by a plugin whose masters' headers could not all be read"


def rows_for_setup(reads: list[dict], plugins: list[dict], scope: Scope, containers: set | None = None,
                   masters: dict | None = None, masters_unread: set | None = None, chains: dict | None = None,
                   chain_unjudged: list | None = None) -> dict:
    """The conflict-file emit for one setup: `plugins` in load order, each {name, path}. `containers`: persistent cells
    known from other captures of the same evaluation (a capture that read no worldspace cannot name them). `masters`:
    {plugin (lower case): its masters}; a value is a plugin's change only if it differs from the one it inherits from
    them (`own_change`); without them, from the plugin before it. `chains`: provider chains already read
    (`chains_for_setup`, a 2.0 capture) in place of `reads`, with `chain_unjudged` what they could not judge."""
    conflicts, unjudged = [], []
    cov = collections.OrderedDict()
    # A worldspace's persistent cell (the one its TopCell names) holds the worldspace's persistent references; its
    # own fields (a grid of 0,0 and flags) describe no place, so it is a container and is not compared.
    containers = ({r["fields"].get("TopCell.FormKey") for r in reads
                   if r.get("type") == "Worldspace" and r.get("status") == "ok"} - {None}) | set(containers or ())

    def line(rtype):
        return cov.setdefault(rtype, {"Population": f"contested {rtype} records", "Judged": 0,
                                      "Unjudgeable": collections.Counter(), "SetAside": collections.Counter()})
    if chains is not None:
        chains = {fk: rec for fk, rec in chains.items() if fk not in containers}
        for rec in chains.values():
            line(rec["type"])["Judged"] += 1
        # counted on the coverage line and listed, as the text-read path does; a persistent cell is set aside instead
        for u in chain_unjudged or []:
            if u["FormKey"] in containers:
                continue
            line(u["Type"])["Unjudgeable"][u["Reason"]] += 1
            unjudged.append(u)
    for fk, rec in (chains if chains is not None else _record_chains(reads, plugins, scope, containers, line,
                                                                     unjudged)).items():
        names, rtype = rec["providers"], rec["type"]
        win_i = len(names) - 1
        for top, vals in rec["values"].items():
            picked = (rec.get("reads") or {}).get(top)
            partial = top in (rec.get("partial") or ())
            unsure = False
            for i in range(1, win_i):
                ms = supplying_masters(masters, names[i])
                owned, j = _ownership(names, vals, i, ms)
                lost = different_paths(vals[win_i], vals[i])
                changed = bool(owned)
                if owned is None or (masters_unread and names[i].lower() in masters_unread and (changed or ms is None)):
                    # whose value it inherits cannot be told without its masters: counted by name, never guessed from
                    # the plugin loaded before it
                    if lost:
                        line(rtype)["Unjudgeable"][MASTERS_UNREAD] += 1
                        # listed as well as counted, so a report can say how many lie on records both mods change
                        unjudged.append({"FormKey": fk, "Type": rtype, "Field": top, "Reason": MASTERS_UNREAD,
                                         "Plugins": names})
                    continue
                its = (rec.get("items") or {}).get(top)
                if its and j is not None and list_change_kept(its[j], its[i], its[win_i],
                        [its[k] for k in supplier_indices(names, i, ms) if k != j]):
                    continue           # every item it added or removed the winning list keeps so: nothing of it is lost
                if partial and not (owned & lost):
                    unsure = True      # the part read agrees; the part printed without values may not
                    continue
                if owned & lost:
                    paths = sorted(owned & lost) if isinstance(vals[i], Field) else None
                    shown = scope.masks_for(rtype)
                    reads_ = ([{"batch": picked[k]["batch"], "id": picked[k]["id"], "plugin": names[k]}
                               for k in (j, i, win_i) if k is not None] if picked else None)
                    a, b = names[i], names[win_i]
                    eid = rec["editorId"]
                    conflicts.append({
                        "Kind": "LOST-EDIT", "A": a, "B": b, "Field": top, "RecordType": rtype,
                        "Summary": f"{rtype} {eid or fk}: {top} - {a}'s value lost to {b}'s",
                        # a cell is a place and is labelled by its editor ID, as placed-object rows label theirs;
                        # any other record names no place
                        "Necessary": [{"FormKey": fk, "Label": (eid if rtype == "Cell" and eid else None),
                                       **({"Paths": paths} if paths else {}),
                                       "Values": {"lost": _show_field(vals[i], paths, shown), "winner": _show_field(vals[win_i], paths, shown),
                                                  "overridden": _show_field(vals[j], paths, shown) if j is not None else None},
                                       **({"Reads": reads_} if reads_ else {})}]})
            if unsure:
                line(rtype)["Unjudgeable"][REASON_UNEXPANDED] += 1
                unjudged.append({"FormKey": fk, "Type": rtype, "Field": top, "Reason": REASON_UNEXPANDED,
                                 "Plugins": names})
    coverage = [{"Population": v["Population"], "Judged": v["Judged"],
                 "Unjudgeable": dict(v["Unjudgeable"]), "SetAside": dict(v["SetAside"])} for v in cov.values()]
    return {"Population": "contested records", "State": "baseline", "Conflicts": conflicts, "Coverage": coverage,
            "Unjudged": unjudged}


# ------------------------------------------------------------------------------- houseCARL 2.0 captures

TREE_KEY = re.compile(r"^([A-Za-z0-9_\[\]\.]+?)(=| only in |: )")
# houseCARL's tree answer for a list holding the winner's items in another order (core FieldsDiff's words, after the
# field name): lists are compared as multisets here, so it is the winner's value, not a difference
TREE_ORDER_ONLY = re.compile(r"^: same \d+ item\(s\), ORDER DIFFERS from ")


def chain_holds(chain, field) -> bool:
    """Whether a provider chain (read_chains) gives every provider's value of `field`: the field is in its values, or
    the chain is a tree answer (`allListed`: a field it does not list is the winner's in every provider) and the field,
    or the top-level field it is a leaf of, is not named in the chain's `unjudged` (left out of the comparison, so not
    the winner's value). The one read of that rule; a reader of a chain asks it, never `allListed` alone."""
    if not chain or not field:
        return False
    if field in (chain.get("values") or {}):
        return True
    if not chain.get("allListed"):
        return False
    un = chain.get("unjudged") or {}
    return field not in un and str(field).split(".")[0].split("[")[0] not in un


def _answers(request: Path, response: Path, formkeys=None):
    """(call arguments, parsed answer) of every `housecarl_records` call, in capture order; a by-name read naming none
    of `formkeys` is skipped unread."""
    calls = {}
    for batch, m in _messages(request):
        params = m.get("params") or {}
        if m.get("method") == "tools/call" and params.get("name") == "housecarl_records":
            args = params.get("arguments") or {}
            # a by-name read names its records; a tree call may name a selection of them, so it is always read
            if formkeys is None or not args.get("source") or set(args.get("formids") or ()) & formkeys:
                calls[(batch, m.get("id"))] = args
    for batch, m in _messages(response):
        args = calls.pop((batch, m.get("id")), None)
        if args is None:
            continue
        # a failed answer (an error, or text that is not JSON) is yielded with no body, so its records are unjudged
        if "result" not in m or m["result"].get("isError"):
            yield args, None
            continue
        text = "".join(c.get("text", "") for c in (m["result"].get("content") or []) if isinstance(c, dict))
        try:
            body = json.loads(text)
        except ValueError:
            body = None
        yield args, body


def reads_of(request: Path, response: Path, plugins: list[dict], formkeys=None) -> list[dict]:
    """Every record read a capture holds, in recordrows' read shape: the pre-2.0 `housecarl_read_plugin_file` text
    reads, and the 2.0 `housecarl_records` by-name reads of one plugin's version (`source`, form fields or
    everything). Where one plugin's record has a by-name read, its everything read (cut off inside child collections)
    is not used."""
    path_of = {p["name"].lower(): p.get("path") or p["name"] for p in plugins}
    reads = [r for r in parse_transcript(request, response)["reads"] if formkeys is None or r["formKey"] in formkeys]
    for args, body in _answers(request, response, formkeys):
        form = (args.get("project") or {}).get("form")
        src = args.get("source")
        if form not in ("everything", "fields") or not src:
            continue
        got = {r.get("formid"): r for r in (body.get("records") or [] if isinstance(body, dict) else [])
               if isinstance(r, dict)}
        for fk in args.get("formids") or []:
            if formkeys is not None and fk not in formkeys:
                continue
            r = got.get(fk)
            if r is None:
                # a failed answer, or one without a record it was asked for: that plugin's read of it failed
                reads.append({"batch": None, "id": None, "plugin": path_of.get(str(src).lower(), src), "formKey": fk,
                              "selection": None, "depth": None, "status": "error", "fields": {},
                              "error": "the answer failed" if body is None else "the answer does not hold the record"})
                continue
            reads.append({"batch": None, "id": None, "plugin": path_of.get(str(src).lower(), src), "formKey": fk,
                          "selection": (args.get("project") or {}).get("fields") if form == "fields" else None,
                          "depth": (args.get("project") or {}).get("depth"), "status": "ok", "type": r.get("type"),
                          "editorId": r.get("editorid") or "",
                          "fields": {f["path"]: f.get("value", f.get("note", "")) for f in r.get("fields") or []
                                     if isinstance(f, dict) and f.get("path")}})
    narrow = {(r["plugin"], r["formKey"]) for r in reads if r.get("selection")}
    return [r for r in reads if r.get("selection") or (r["plugin"], r["formKey"]) not in narrow]


def _tree_chains(request: Path, response: Path, scope: Scope, formkeys=None, unjudged=None) -> dict:
    """The 2.0 tree answers (`housecarl_records` form tree): each record's providers, and each provider's value of a
    field as its listed differences from the winner (none: the winner's value). A tree narrowed to named fields stands
    for a cell's or worldspace's own fields, whose full tree is cut off inside child records. What a tree cannot judge
    is listed in `unjudged` (a failed answer's records, a cut-off plugin list, a difference in a field the schema does
    not name, a plugin it could not compare in full, a narrowed tree's unselected fields) and the record's `unjudged`
    {field: reason} names the fields left out, which are not the winner's value."""
    rows, narrowed, failed = {}, {}, set()
    for args, body in _answers(request, response, formkeys):
        proj = args.get("project") or {}
        if proj.get("form") != "tree":
            continue
        if not isinstance(body, dict):
            failed |= {fk for fk in args.get("formids") or [] if formkeys is None or fk in formkeys}
            continue
        for r in body.get("rows") or []:
            if formkeys is not None and r.get("formid") not in formkeys:
                continue
            if proj.get("fields"):
                narrowed[r.get("formid")] = (r, list(proj["fields"]))
            else:
                rows[r.get("formid")] = (r, None)
    for fk, (r, sel) in narrowed.items():
        if r.get("type") in ("Cell", "Worldspace") or fk not in rows:
            rows[fk] = (r, sel)

    def unjudge(fk, rtype, field, reason, plugins):
        if unjudged is not None:
            unjudged.append({"FormKey": fk, "Type": rtype, "Field": field, "Reason": reason, "Plugins": plugins})
    for fk in sorted(failed - set(rows)):
        unjudge(fk, "unknown", None, REASON_FAILED, [])
    out = {}
    for fk, (r, sel) in rows.items():
        rtype, nodes = r.get("type") or "unknown", r.get("nodes") or []
        names = [n.get("plugin") for n in nodes if n.get("plugin")]
        if any(not n.get("plugin") for n in nodes):
            unjudge(fk, rtype, None, REASON_TREE_CUT, names)
            continue
        if len(nodes) < 2:
            continue
        winner = str(nodes[-1].get("plugin"))
        masks = scope.masks_for(rtype)
        # the record's compared top-level fields the tree answers for: its selection, or every one the schema names
        tops_all = scope.one_flags_view(f["n"] for f in (scope.records.get(rtype) or {}).get("fields") or []
                                        if scope.classify(rtype, f["n"]) == "compared")
        left_out, unknown = {}, set()
        if sel is not None:
            for t in tops_all:
                if t not in sel:
                    left_out[t] = REASON_NOT_READ
        per_node, won_vals = [], {}
        for n in nodes:
            per = collections.defaultdict(list)
            listed = set()                     # the top-level fields this node's answer lists, a difference or not
            for d in ([] if n.get("is_winner") else n.get("deltas") or []):
                m = TREE_KEY.match(d)
                key = m.group(1) if m else d.split("=")[0]
                cls = scope.classify(rtype, key)
                if cls == "unknown":
                    unknown.add(INDEX.sub("", key))
                if cls != "compared":
                    continue
                listed.add(key.split(".")[0].split("[")[0])
                val = d[len(key):]
                if TREE_ORDER_ONLY.match(val):
                    continue                   # the winner's items in another order: the same multiset
                top = key.split(".")[0].split("[")[0]
                part = parse_delta(d, names)
                if part and part[4] in ("value", "absent", "own-absent"):
                    _, own, other, won, _ = part
                    if other.lower() != winner.lower() or (key in won_vals and won_vals[key] != won):
                        left_out[top] = REASON_TREE_PART
                    won_vals[key] = won
                    if "[" in key:
                        # Keep the list representation used by provider_fields. Compare the original pair first.
                        path = INDEX.sub("", key)
                        if not equal_value(rtype, path, own, won):
                            if own is None:
                                per[top].append(d)
                            else:
                                item = _masked(own, masks[path]) if path in masks else _norm(own)
                                per[top].append(key + "=" + item)
                    else:
                        per[top].append((key, own))
                elif "UNREADABLE" in d or "NOT COMPARED" in d or (val.startswith("=") and not part):
                    left_out[top] = REASON_TREE_PART
                else:
                    per[top].append(d)
            per_node.append(per)
            # a plugin the tree could not compare in full: a field it lists was compared (a difference, or the winner's
            # value by the read-same rules above), any other is not known
            if not n.get("is_winner") and n.get("complete") is False:
                for t in tops_all:
                    if t not in listed and (sel is None or t in sel):
                        left_out.setdefault(t, REASON_TREE_PART)
        tops = scope.one_flags_view(sorted(set().union(*[set(v) for v in per_node]) - set(left_out)))
        for f in sorted(unknown):
            unjudge(fk, rtype, f, REASON_UNKNOWN, names)
        for t in sorted(left_out):
            unjudge(fk, rtype, t, left_out[t], names)
        # a field no provider differs in is absent: every provider holds the winner's value (`allListed`), except the
        # fields named in `unjudged`
        values = {}
        for top in tops:
            parts = [v.get(top, ()) for v in per_node]
            if all(isinstance(p, tuple) for group in parts for p in group):
                # Missing deltas are exact copies. A near value is still needed against every other provider.
                won = {k: v for k, v in won_vals.items() if k.split(".")[0] == top}
                values[top] = [Field(rtype, {**won, **dict(group)}) for group in parts]
            else:
                def display(leaf):
                    if isinstance(leaf, str):
                        return leaf
                    key, own = leaf
                    return f"{key}={own}" if own is not None else f"{key} only in {winner}: {won_vals[key]}"
                # a single leaf beside the list is compared like any other, so a value the game reads as the
                # winner's (path case, a rounding) is no difference
                won = {k: v for k, v in won_vals.items() if "[" not in k and k.split(".")[0] == top}
                values[top] = [Mixed(tuple(sorted(map(display, group))),
                                     Field(rtype, {**won, **dict(p for p in group if isinstance(p, tuple))}),
                                     tuple(sorted(p for p in group if isinstance(p, str))))
                               for group in parts]
        out[fk] = {"type": rtype, "editorId": r.get("editorid"), "providers": names,
                   "values": values, "reads": {}, "allListed": True,
                   "winnerValues": won_vals, **({"unjudged": left_out} if left_out else {})}
    return out


def provider_fields(rec: dict, top: str, i: int) -> dict:
    """Provider i's full value of one top-level field as {leaf path: value}, from either capture form: a by-name read's
    compared leaves, or a tree answer's differences from the winner laid over the winner's values (each difference's
    parenthesis). A leaf the capture gives no value for is absent."""
    vals = (rec.get("values") or {}).get(top)
    if not vals or i >= len(vals):
        return {}
    if isinstance(vals[i], Field):
        return {k: v for k, v in vals[i].items() if v is not None}
    if not rec.get("allListed"):
        return {k: ",".join(str(x) for x in v) for k, v in vals[i]}
    out = {k: v for k, v in (rec.get("winnerValues") or {}).items() if k.split(".")[0].split("[")[0] == top and v is not None}
    for d in vals[i]:
        m = TREE_KEY.match(d)
        if m and m.group(2) == "=":
            out[m.group(1)] = d[len(m.group(1)) + 1:]
        elif m:
            out.pop(m.group(1), None)
    return out


def _plugin_rows(plugins) -> list[dict]:
    """A configuration's plugin list as {name, path}, whichever key case it was recorded in."""
    return [{"name": p.get("name") or p.get("Name"), "path": p.get("path") or p.get("Path")}
            for p in plugins or [] if isinstance(p, dict) and (p.get("name") or p.get("Name"))]


def read_chains(request: Path, response: Path, plugins: list[dict], scope: Scope, formkeys=None,
                unjudged: list | None = None) -> dict:
    """Each record's provider chain in one setup, from a record import's own transcripts in any capture form:
    {formKey: {type, providers, values {field: [value per provider]}}}. Use same() to compare pairs. A field no provider differs in is absent (every provider holds the winner's value). `unjudged`, if
    given, receives what the source used for each record could not judge (a record's by-name chain replaces its tree
    chain, and its entries the tree's); a record no source gives a chain for keeps every entry."""
    fks = set(formkeys) if formkeys is not None else None
    plugins = _plugin_rows(plugins)
    tree_u, named_u = [], []
    out = _tree_chains(request, response, scope, fks, tree_u)
    reads = reads_of(request, response, plugins, fks)
    named = _record_chains(reads, plugins, scope, formkeys=fks, unjudged=named_u) if reads else {}
    out.update(named)
    if unjudged is not None:
        unjudged += [u for u in tree_u if u["FormKey"] not in named]
        unjudged += [u for u in named_u if u["FormKey"] in named or u["FormKey"] not in out]
    return out


def chains_for_setup(request: Path, response: Path, plugins: list[dict], scope: Scope,
                     unjudged: list | None = None) -> dict:
    """A 2.0 capture's provider chains (read_chains: tree answers and by-name reads), each put in this configuration's
    load order. A tree lists a record's providers in the order the reader loaded them; a configuration with the same
    plugins in another order (a reversed pair) permutes them, and each value goes with its provider. A record holding a
    provider the configuration does not load is left out (it was read in another setup), and so are its `unjudged`
    entries; the others name their plugins in this order."""
    rows = _plugin_rows(plugins)
    idx = {}
    for i, p in enumerate(rows):
        idx.setdefault(str(p["name"]).lower(), i)
        if p.get("path"):
            idx.setdefault(_norm_path(p["path"]), i)
    got = []
    chains = read_chains(Path(request), Path(response), rows, scope, unjudged=got)
    if unjudged is not None:
        for u in got:
            ps = list(u.get("Plugins") or [])
            pos = [idx.get(str(n).lower(), idx.get(_norm_path(str(n)))) for n in ps]
            if any(x is None for x in pos):
                continue
            unjudged.append(dict(u, Plugins=[rows[x]["name"] for x in sorted(pos)]))
    out = {}
    for fk, rec in chains.items():
        provs = list(rec.get("providers") or [])
        pos = [idx.get(str(n).lower(), idx.get(_norm_path(str(n)))) for n in provs]
        if not provs or any(x is None for x in pos):
            continue
        order = sorted(range(len(provs)), key=lambda k: pos[k])
        new = dict(rec, providers=[rows[pos[k]]["name"] for k in order],
                   values={t: [v[k] for k in order] for t, v in (rec.get("values") or {}).items()},
                   reads={t: [v[k] for k in order] for t, v in (rec.get("reads") or {}).items()})
        if rec.get("items"):
            new["items"] = {t: [v[k] for k in order] for t, v in rec["items"].items()}
        out[fk] = new
    return out


def derive(request: Path, response: Path, configuration: dict, scope: Scope, rel: dict | None = None,
           containers: set | None = None, masters: dict | None = None, masters_unread: set | None = None) -> dict:
    """rows_for_setup over one import's transcripts, citing the bytes it read: `rel` maps each file to the path a
    reader of the output finds it at (inside the bundle). A capture with no pre-2.0 record reads is read through its
    2.0 forms (chains_for_setup), in the configuration's order."""
    parsed = parse_transcript(Path(request), Path(response))
    plugins = list(configuration.get("plugins") or [])
    chain_unjudged = []
    chains = None if parsed["reads"] else chains_for_setup(Path(request), Path(response), plugins, scope, chain_unjudged)
    emit = rows_for_setup(parsed["reads"], plugins, scope, containers, masters, masters_unread, chains=chains,
                          chain_unjudged=chain_unjudged)
    rel = rel or {}
    emit["derivedFrom"] = [{"path": str(rel.get(p, p)).replace("\\", "/"), "sha256": sha256(p), "role": role}
                           for role, p in (("request", Path(request)), ("response", Path(response)))]
    emit["tool"] = {"name": "recordrows", "sha256": sha256(Path(__file__)),
                    "scopeSha256": scope.scope_sha256,
                    "schemaSha256": scope.schema_sha256}
    emit["ignored"] = parsed["ignored"]
    return emit


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--request", required=True)
    ap.add_argument("--response", required=True)
    ap.add_argument("--configuration", required=True, help="a JSON file holding {plugins: [{name, path}, ...]} in order")
    ap.add_argument("--out", required=True)
    a = ap.parse_args(argv)
    sys.path.insert(0, str(SW.SCRIPTS))
    from runlog import Run  # noqa: E402
    with Run("recordrows", stage_source="counted") as r:
        try:
            sc = load_scope()
        except ReferenceUnavailable as ex:
            print(f"REFUSED: {ex}", file=sys.stderr)
            r.refuse(str(ex))
            return 2
        probs = sc.problems()
        if probs:
            msg = "the field scope names fields the schema does not have: " + "; ".join(probs)
            print(f"REFUSED: {msg}", file=sys.stderr)
            r.refuse(msg)
            return 2
        cfg = json.loads(Path(a.configuration).read_text(encoding="utf-8"))
        emit = derive(Path(a.request), Path(a.response), cfg, sc)
        Path(a.out).write_text(json.dumps(emit, indent=1), encoding="utf-8")
        r.feature("rows", len(emit["Conflicts"]), "rows")
        print(json.dumps({"rows": len(emit["Conflicts"]), "out": a.out}))
        return 0


if __name__ == "__main__":
    raise SystemExit(main())

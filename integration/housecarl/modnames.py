"""The review reel's mod names: each plugin's Nexus page name, with where it came from kept as evidence.

    resolve(plans, targets, declared) -> (names, doc)

A plugin's spoken name is, in order: the declared one (`evalreport plan --mod-name`); the name on the Nexus page of its
mod, read from a Nexus page catalogue on disk (the scope target's `footprint.nexusId`, else `[General] modid` in its MO2
mod folder's meta.ini); else the MO2 folder's name, with one sentence saying why no Nexus name was found. A plugin read
from the game's Data folder has no folder and no entry (the reel refuses to speak about it by name).

The catalogue is a folder of stored pages that the caller names with `HOUSECARL_NEXUS_CATALOG_DIR` (else
`HOUSECARL_DATA_DIR/nexus-catalog`, else `%LOCALAPPDATA%/houseCARL/nexus-catalog`). Only each page's stored name is
read. Nothing here asks Nexus or starts a server: a page the catalogue lacks is added by whoever keeps the catalogue
(SkySteward's `nexuscatalog catalog add=<id>`), and until then the folder name stands with its reason. It never stops
the reel.
"""
from __future__ import annotations

import hashlib
import json
import os
import re
from pathlib import Path

SCHEMA = "mod-names-v1"


def meta_ini_mod_id(path: Path):
    """The Nexus mod id in a mod folder's meta.ini ([General] modid=N), or None when there is none."""
    try:
        text = Path(path).read_text(encoding="utf-8", errors="replace")
    except OSError:
        return None
    section = None
    for line in text.splitlines():
        s = line.strip()
        if s.startswith("["):
            section = s.lower()
        elif section == "[general]" and s.lower().startswith("modid="):
            v = s.split("=", 1)[1].strip()
            return int(v) if v.isdigit() and int(v) > 0 else None
    return None


def catalogue_dir() -> Path:
    """The Nexus page catalogue folder the caller names, else the folder the earlier reader defaulted to."""
    if os.environ.get("HOUSECARL_NEXUS_CATALOG_DIR", "").strip():
        return Path(os.environ["HOUSECARL_NEXUS_CATALOG_DIR"].strip())
    if os.environ.get("HOUSECARL_DATA_DIR", "").strip():
        return Path(os.environ["HOUSECARL_DATA_DIR"].strip()) / "nexus-catalog"
    return Path(os.environ.get("LOCALAPPDATA") or Path.home()) / "houseCARL" / "nexus-catalog"


def _sha(p: Path) -> str:
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""):
            h.update(b)
    return h.hexdigest()


def plugin_folders(plans: list[dict]) -> dict:
    """{plugin: MO2 mod folder path} from where each arm's plugins were read (<instance>/mods/<folder>/<plugin>)."""
    out = {}
    for plan in plans:
        for arm in (plan or {}).get("arms") or []:
            for p in ((arm.get("requested") or {}).get("plugins") or []):
                raw = str(p.get("path") or "")
                parts = re.split(r"[\\/]+", raw)
                if len(parts) >= 3 and parts[-3].lower() == "mods" and p.get("name"):
                    out.setdefault(str(p["name"]), Path(raw).parent)
    return out


def page_name(store: Path, nexus_id) -> tuple[str | None, dict | None]:
    snap = store / "pages" / str(nexus_id) / "snapshot.json"
    try:
        doc = json.loads(snap.read_text(encoding="utf-8")) if snap.is_file() else None
    except (OSError, ValueError):
        doc = None
    if isinstance(doc, dict) and str(doc.get("name") or "").strip():
        return str(doc["name"]).strip(), {"path": str(snap), "sha256": _sha(snap), "readDate": doc.get("readDate"),
                                          "sourceUrl": doc.get("sourceUrl")}
    return None, None


def resolve(plans: list[dict], targets: list | None, declared: dict) -> tuple[dict, dict]:
    """({plugin: {name, source, ...}}, the evidence document). `declared` is {plugin: name}."""
    store = catalogue_dir()
    folders = plugin_folders(plans)
    footprint = {str(t.get("name")): (t.get("footprint") or {}).get("nexusId")
                 for t in targets or [] if isinstance(t, dict) and t.get("name")}
    names: dict = {}
    want: dict = {}
    for plugin in sorted(set(folders) | {k for k in declared}):
        if declared.get(plugin):
            names[plugin] = {"name": declared[plugin], "source": "declared"}
            continue
        folder = folders.get(plugin)
        if folder is None:
            continue
        e = {"name": folder.name, "source": "mo2-folder", "folder": folder.name}
        meta = folder / "meta.ini"
        nid = footprint.get(plugin)
        if meta.is_file():
            e["metaIni"] = {"path": str(meta), "sha256": _sha(meta), "modid": meta_ini_mod_id(meta)}
            nid = nid or e["metaIni"]["modid"]
        if str(nid or "").isdigit() and int(nid) > 0:
            e["nexusId"] = int(nid)
            want.setdefault(int(nid), []).append(plugin)
        elif meta.is_file():
            e["reason"] = f"the meta.ini of mod folder {folder.name!r} names no Nexus mod id"
        else:
            e["reason"] = f"mod folder {folder.name!r} has no meta.ini, so no Nexus mod id is known"
        names[plugin] = e
    for nid, plugins in want.items():
        nm, src = page_name(store, nid)
        for plugin in plugins:
            e = names[plugin]
            if nm:
                e.update(name=nm, source="nexus-catalogue", catalogue=src, fetched=False)
            else:
                e["reason"] = (f"Nexus mod {nid} has no page in the catalogue at {store}, and names were read offline")
    # mode, fetches and transcript keep the document's shape for readers of earlier ones: this reader never fetches
    doc = {"schema": SCHEMA, "mode": "offline", "catalogue": str(store), "mods": names, "fetches": [], "transcript": []}
    return names, doc


def summary(names: dict) -> str:
    """One line: how many names came from where, and why each fallback fell back."""
    by = {}
    for v in names.values():
        by[v.get("source")] = by.get(v.get("source"), 0) + 1
    fb = [f"{p}: {v.get('reason')}" for p, v in sorted(names.items()) if v.get("source") == "mo2-folder"]
    return (f"Mod names: {by.get('nexus-catalogue', 0)} from the Nexus catalogue, {by.get('declared', 0)} declared, "
            f"{by.get('mo2-folder', 0)} from MO2 folders" + (f" ({'; '.join(fb)})" if fb else "") + ".")

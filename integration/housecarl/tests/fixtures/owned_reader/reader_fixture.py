"""Synthetic, redistributable inputs for the real record-reader Session; no game data."""
from pathlib import Path
import hashlib
import json
import os
import re
import struct


def make_world(root: Path):
    data, mods, profile = root / 'Data', root / 'mods', root / 'profiles' / 'Default'
    for folder in (data, mods / 'ReaderMod', profile, root / 'overwrite'):
        folder.mkdir(parents=True, exist_ok=True)
    def sub(tag, body):
        return tag + struct.pack('<H', len(body)) + body
    def rec(tag, form, body):
        return tag + struct.pack('<IIIIHH', len(body), 0, form, 0, 44, 0) + body
    records = b''.join(rec(b'STAT', 0x800 + n,
        sub(b'EDID', f'ReaderFixture{n:04d}'.encode() + b'\0') +
        sub(b'MODL', b'meshes\\reader\\fixture.nif\0')) for n in range(400))
    header = rec(b'TES4', 0, sub(b'HEDR', struct.pack('<fII', 1.7, 400, 0x990)))
    group = b'GRUP' + struct.pack('<I', len(records) + 24) + b'STAT' + struct.pack('<IIHH', 0, 0, 44, 0) + records
    plugin = mods / 'ReaderMod' / 'ReaderFixture.esp'
    plugin.write_bytes(header + group)
    os.utime(plugin, (1700000000, 1700000000))
    (profile / 'plugins.txt').write_text('*ReaderFixture.esp\n', encoding='utf-8')
    (profile / 'loadorder.txt').write_text('ReaderFixture.esp\n', encoding='utf-8')
    (profile / 'modlist.txt').write_text('+ReaderMod\n', encoding='utf-8')
    (profile / 'Skyrim.ini').write_text('[Archive]\nsResourceArchiveList=\nsResourceArchiveList2=\n', encoding='utf-8')
    (mods / 'ReaderMod' / 'meta.ini').write_text('[General]\nmodid=0\n', encoding='utf-8')
    for folder, content in ((mods / 'ReaderMod', b'lower copy'), (root / 'overwrite', b'winning overwrite')):
        asset = folder / 'meshes' / 'reader' / 'fixture.nif'
        asset.parent.mkdir(parents=True, exist_ok=True)
        asset.write_bytes(content)
    return {'HouseCarl__DataDir': str(data), 'HouseCarl__ModsDir': str(mods),
            'HouseCarl__ProfileDir': str(profile), 'HouseCarl__OverwriteDir': str(root / 'overwrite'),
            'HOUSECARL_DATA_DIR': str(root / 'store'), 'HOUSECARL_RUNLOG_DIR': str(root / 'runlog-pin'),
            'SKYWRIGHT_RUNLOG_DIR': str(root / 'runlog-owned')}


def calls(root):
    return [
        ('records', 'housecarl_records', {'formids': ['000800:ReaderFixture.esp'],
            'project': {'form': 'fields', 'fields': ['EditorID', 'Model.File']}, 'format': 'json'}),
        ('check', 'housecarl_check', {'plugins': ['ReaderFixture.esp'], 'findings': ['errors'], 'format': 'json'}),
        ('asset-status', 'housecarl_asset_status', {'asset_paths': ['meshes/reader/fixture.nif', 'meshes/reader/absent.nif'],
            'hash': True, 'format': 'json'}),
        ('large', 'housecarl_records', {'types': ['STAT'], 'format': 'json', 'limit': 400, 'max_chars': 2000000}),
        ('spill', 'housecarl_records', {'types': ['STAT'], 'format': 'json', 'limit': 400, 'max_chars': 4000}),
        ('to-file', 'housecarl_records', {'formids': ['000800:ReaderFixture.esp'], 'format': 'json', 'to_file': str(root / 'rows.jsonl')})]


def stable_body(text, root):
    # Owner: _geometry-harness/workbench.tests/BinderContractTests.cs, Canon.
    # This JSON-only test subset deliberately repeats its normalization classes; keep changes aligned.
    # Drift is a documented test-maintenance limit, not a second production normalization rule.
    # Keep whitespace, member order, number spelling, text and all other reply bytes untouched.
    # a recorded root is the placeholder the fixtures carry for the private folder they were made in, taken as written
    full = root if isinstance(root, str) else str(root.resolve())
    for spelling in (full.replace('\\', '\\\\'), full, full.replace('\\', '/')):
        text = text.replace(spelling, '<world>')
    text = re.sub(r'("epoch"\s*:\s*")[^"]+("|$)', r'\1<epoch>\2', text)
    text = re.sub(r'("[a-z_]*_ms"\s*:\s*)[0-9]+(?:\.[0-9]+)?', r'\g<1>0', text)
    text = re.sub(r'results[\\/]+[^\\/"\s]+\.jsonl', 'results/<artifact>.jsonl', text)
    text = re.sub(r'("created"\s*:\s*")[^"]+("|$)', r'\1<created>\2', text)
    # The measured reply length includes the machine-specific path's separator escaping (binder Canon rule 7).
    text = re.sub(r'this response is [0-9]+ chars(, over the max_chars=[0-9]+ it was given: .*? raise max_chars to at least )[0-9]+\.',
                  r'this response is <n> chars\1<n>.', text)
    return text


def snapshot(root):
    return {str(p.relative_to(root)): hashlib.sha256(p.read_bytes()).hexdigest()
            for folder in ('Data', 'mods', 'profiles', 'overwrite')
            for p in (root / folder).rglob('*') if p.is_file()}

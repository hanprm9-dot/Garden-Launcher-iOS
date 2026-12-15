#!/usr/bin/env python3
"""Independently verify candidate IPA contents against the rebuilt managed outputs.

No installation/device execution is performed. Inputs stay outside the repository.
"""
import argparse
import hashlib
import json
from pathlib import Path
import plistlib
import re
import struct
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'scripts'))
from package_embedded import validate_macho

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--managed-dir', type=Path, required=True)
parser.add_argument('--mobile-dll', type=Path, required=True)
parser.add_argument('--json', type=Path)
parser.add_argument('ipa', nargs='+', type=Path)
args = parser.parse_args()

source = (ROOT / 'ModGarden/HarmonyEngine.m').read_text()
addresses = {name: int(value, 16) for name, value in re.findall(r'#define\s+(SDV_ORIG_VA_\w+)\s+(0x[0-9a-fA-F]+)', source)}
fingerprints = re.findall(r'sdvVerifyCodeWords\(\(uintptr_t\)\((SDV_ORIG_VA_\w+) \+ slide\),\s*'
                          r'(0x[\da-f]+)u, (0x[\da-f]+)u, (0x[\da-f]+)u, (0x[\da-f]+)u', source)
assert len(fingerprints) >= 6, 'Could not read native runtime fingerprints from source'


def bytes_at_va(data, address, size):
    count = struct.unpack_from('<I', data, 16)[0]
    pos = 32
    for _ in range(count):
        cmd, length = struct.unpack_from('<II', data, pos)
        if cmd == 0x19:
            va, _, offset, file_size = struct.unpack_from('<4Q', data, pos + 24)
            if va <= address and address + size <= va + file_size:
                return data[offset + address - va:offset + address - va + size]
        pos += length
    raise AssertionError(f'Runtime address {address:#x} is not file-backed')


app = 'Payload/SDViOS.app/'
framework = app + 'Frameworks/SDVModGarden.framework/'
smapi = framework + 'BundledSMAPI/smapi-internal/'
managed = {
    'v3-host.dll': app + 'SDViOS.dll',
    'v3-monogame.dll': app + 'MonoGame.Framework.dll',
    'v3-0Harmony.dll': app + '0Harmony.dll',
    'v3-MonoMod.Common.dll': app + 'MonoMod.Common.dll',
    'v3-touch.dll': app + 'Mods/SDViOSTouchControls/SDViOSTouchControls.dll',
}
results = []
for path in args.ipa:
    with zipfile.ZipFile(path) as archive:
        names = archive.namelist()
        assert len(names) == len(set(names)), 'Duplicate ZIP entries'
        assert archive.testzip() is None, 'ZIP CRC failure'
        info = plistlib.loads(archive.read(app + 'Info.plist'))
        fw_info = plistlib.loads(archive.read(framework + 'Info.plist'))
        jit = info['CFBundleIdentifier'].endswith('.jit')
        classic = 'iOS14-15' in path.name
        expected_os = '14.0' if classic else '16.0'
        assert info['CFBundleIdentifier'] == 'com.gardenlauncher.sdvios' + ('.jit' if jit else '')
        assert info['MinimumOSVersion'] == fw_info['MinimumOSVersion'] == expected_os
        assert info['CFBundleVersion'] == fw_info['CFBundleVersion'] == '30011'
        assert bool(info.get('UIApplicationSceneManifest')) == (not classic)
        for name in names:
            assert '/BundledGame/' not in name and '/BundledCompatibility/' not in name
            assert '/Content/' not in name
            assert Path(name).name.lower() not in {'stardew valley.dll', 'xtile.dll', 'bmfont.dll', 'stardewvalley.gamedata.dll'}
        hashes = {}
        for name, entry in managed.items():
            data = archive.read(entry)
            assert data == (args.managed_dir / name).read_bytes(), f'Stale/wrong DLL: {entry}'
            hashes[name] = hashlib.sha256(data).hexdigest()
        assert archive.read(smapi + '0Harmony.dll') == archive.read(app + '0Harmony.dll')
        assert archive.read(smapi + 'MonoMod.Common.dll') == archive.read(app + 'MonoMod.Common.dll')
        assert archive.read(app + 'Mods/SDViOSTouchControls/SDViOSTouchControlsMod.dll') == archive.read(managed['v3-touch.dll'])
        mobile = archive.read(framework + 'BundledMods/SDVMobileControls/SDVMobileControls.dll')
        assert mobile == args.mobile_dll.read_bytes(), 'Stale mobile controls DLL'
        hashes['SDVMobileControls.dll'] = hashlib.sha256(mobile).hexdigest()
        native = archive.read(app + 'SDViOS')
        validate_macho(native, path.name + ' executable', is_dylib=False)
        validate_macho(archive.read(framework + 'SDVModGarden'), path.name + ' framework', is_dylib=True)
        checked_fingerprints = 0
        if not jit:
            for name, *words in fingerprints:
                expected = struct.pack('<4I', *(int(word, 16) for word in words))
                assert bytes_at_va(native, addresses[name], 16) == expected, f'Runtime ABI fingerprint mismatch: {name}'
                checked_fingerprints += 1
        else:
            assert archive.read(app + 'universal.js') == (ROOT / 'scripts/jit/universal.js').read_bytes()
        results.append(dict(file=path.name, bytes=path.stat().st_size, sha256=hashlib.sha256(path.read_bytes()).hexdigest(),
                            bundle=info['CFBundleIdentifier'], minOS=expected_os, scene=not classic,
                            native_fingerprints=checked_fingerprints, managed_sha256=hashes))
    print('PASS', path.name, '(ZIP, metadata, DLL copies, Mach-O, runtime fingerprints)')
assert all(result['managed_sha256'] == results[0]['managed_sha256'] for result in results), 'Managed outputs differ between editions'
if args.json:
    args.json.write_text(json.dumps(results, indent=2) + '\n')
print(f'{len(results)} candidate IPA(s) verified; device execution still required')

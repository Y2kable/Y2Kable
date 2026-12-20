"""Read-only check for two candidate installers. Never installs, signs or uploads."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import zipfile

def require(condition, message):
    if not condition:
        raise ValueError(message)

def validate(name):
    parts = name.rstrip('/').split('/')
    require(not any(p in ('', '.', '..') or p.endswith((' ', '.')) for p in parts)
            and ':' not in name and '\\' not in name, 'Unsafe path in package')
    return name.casefold()

def check(folder, role, version, setup, manual):
    f = folder / ('Y2Kable ' + role + '.zip')
    numbered = folder / f'Y2Kable {role} {version} - Setup {setup}.zip'
    require(f.is_file() != numbered.is_file(), 'Provide exactly one matching ZIP per role')
    if numbered.is_file():
        f = numbered
    with f.open('rb') as stream:
        digest = hashlib.file_digest(stream, 'sha256').hexdigest()
    with zipfile.ZipFile(f) as z:
        names = [validate(n) for n in z.namelist()]
        require(len(set(names)) == len(names), 'Duplicate ZIP path')
        m = json.loads(z.read('release.json'))
        require((m['Role'], m['Version'], m['SetupVersion']) == (role, version, setup),
                'Role or version mismatch')
        require(m['ComponentVersions'][role] == version, 'Viewer version mismatch')
        files, payload, aliases = {}, {}, {}
        for item in m['Files']:
            name, h = item['Path'], item['Sha256']
            key = validate(name)
            require(key not in files and re.fullmatch('[0-9a-f]{64}', h), 'Invalid inventory')
            require(h not in payload or payload[h] == item['Bytes'], 'Inconsistent size')
            files[key] = h
            payload[h] = item['Bytes']
            aliases.setdefault(h, []).append(name)
        require(files.get('docs/y2kable user manual.pdf') == manual, 'Wrong installed manual')
        launcher = 'Y2Kable ' + role + ' Setup.exe'
        fixed = {'release.json', 'Read me.txt', launcher, 'Y2Kable User Manual.pdf'}
        expected = {n[len('programs/server/starter channels/'):] : h for n,h in files.items()
                    if n.startswith('programs/server/starter channels/')}
        blobs, channels, flags = set(), set(), set()
        for info in z.infolist():
            if info.is_dir():
                continue
            name = info.filename
            data = z.read(info)
            h = hashlib.sha256(data).hexdigest()
            if name.startswith('Payload/'):
                require(name == 'Payload/'+h and payload.get(h) == len(data), 'Invalid payload')
                blobs.add(h)
            elif name.startswith('Channels/') and role == 'Host':
                key = name[9:].casefold()
                require(expected.get(key) == h, 'Starter differs from manifest')
                channels.add(key)
            else:
                require(name in fixed, 'Unexpected top-level file')
                fixed.remove(name)
                if name == launcher:
                    require(h == m['LauncherHash'], 'Wrong Setup')
                if name.endswith('.pdf'):
                    require(h == manual, 'Wrong manual')
            # Pattern checks supplement review of binaries and compressed resources.
            for enc in ('ascii', 'utf-16le'):
                for word in ('\\Users\\', '/Users/', 'github_pat_', '-----BEGIN PRIVATE KEY',
                             '192.168.', '-Build-Work', 'AppData\\Local\\Temp'):
                    if word.encode(enc) in data:
                        flags.add(aliases.get(h, [name])[0])
                        break
        require(not fixed and set(payload) == blobs and set(expected) == channels, 'Inventory differs')
        print(f'{role}: {len(files)} paths, {len(blobs)} unique payloads, {len(channels)} starter files')
        print(digest, f.name)
        for path in sorted(flags):
            print('Review embedded strings in', path)
        return flags

if __name__ == '__main__':
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument('folder', type=Path)
    cli.add_argument('version')
    cli.add_argument('setup')
    args = cli.parse_args()
    doc = Path(__file__).resolve().parents[1]/'docs'/'Y2Kable User Manual.pdf'
    manual = hashlib.sha256(doc.read_bytes()).hexdigest()
    flags = [check(args.folder, role, args.version, args.setup, manual) for role in ('Host', 'Client')]
    if any(flags):
        raise SystemExit('HOLD. Review embedded strings before distribution.')
    print('Structural checks passed. Installation, privacy and licensing review still required.')

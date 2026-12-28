"""Verify registered asset identities and binary payloads without starting Unity."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
from pathlib import Path

from content_paths import ROOT, layout


BINARY = {'.glb', '.png', '.ogg', '.bin', '.bytes', '.otf', '.ttf'}


def check_files(entries):
    errors = []
    for relative, guid, digest in entries:
        path = ROOT / relative
        if '..' in path.parts or not (path.is_relative_to(ROOT / 'Assets') or
                                      path.is_relative_to(ROOT / 'Tools/SourceData') and path.suffix == '.json'):
            raise ValueError('Invalid content path: ' + relative)
        if not path.is_file():
            errors.append('Missing ' + relative)
            continue
        if guid:
            meta = Path(str(path) + '.meta')
            if not meta.is_file() or 'guid: ' + guid not in meta.read_text(encoding='utf-8').splitlines():
                errors.append('GUID ' + relative)
        if path.suffix.lower() in BINARY:
            with path.open('rb') as stream:
                if hashlib.file_digest(stream, 'sha256').hexdigest() != digest:
                    errors.append('Binary changed ' + relative)
    return errors


def verify(entries):
    if not entries:
        raise ValueError('The content registry is missing or empty.')
    # Model clips, mesh sub-assets and aliases can share one physical file.
    paths = sorted({(e['path'], e['guid'], e['sha256']) for e in entries})
    chunks = (paths[i:i+256] for i in range(0, len(paths), 256))
    with ThreadPoolExecutor(max_workers=6) as pool:
        errors = [message for group in pool.map(check_files, chunks) for message in group]
    return {'assets': len(entries), 'errors': errors}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=['verify'])
    parser.parse_args()
    result = verify(layout()['entries'])
    output = ROOT / 'Logs/ContentVerification.json'
    output.parent.mkdir(exist_ok=True)
    output.write_text(json.dumps(result, indent=2), encoding='utf-8')
    print(json.dumps(dict(assets=result['assets'], errors=len(result['errors']), first=result['errors'][:10])))
    raise SystemExit(1 if result['errors'] else 0)

"""Check external GLB references relative to the actual model files in Assets."""
import json
import os
from pathlib import Path
import struct
from urllib.parse import unquote

from content_paths import ROOT, layout


def read_uris(path):
    with path.open('rb') as source:
        magic, version, total, length, kind = struct.unpack('<4sIII4s', source.read(20))
        if (magic != b'glTF' or version != 2 or kind != b'JSON' or
                total != path.stat().st_size or length > total - 20):
            raise ValueError('Bad GLB header')
        document = json.loads(source.read(length).rstrip(b' \0'))
    # Only direct image and buffer URIs are glTF dependencies. extras.ffone
    # preserves the source mip chain even when the GLB embeds the texture.
    return {item['uri'] for key in ('images', 'buffers') for item in document.get(key, [])
            if 'uri' in item and not item['uri'].startswith('data:')}


def audit(entries):
    assets = ROOT / 'Assets'
    models = {ROOT / e['path'] for e in entries if e['old'].endswith('.glb')}
    # Include newly authored models that have no legacy address.
    models.update(assets.rglob('*.glb'))
    if not models:
        raise ValueError('No models found.')
    errors = []
    count = 0
    for path in sorted(models):
        relative = path.relative_to(ROOT).as_posix()
        try:
            targets = read_uris(path)
        except (OSError, ValueError, struct.error) as exc:
            errors.append({'source': relative, 'error': str(exc)})
            continue
        for uri in sorted(targets):
            count += 1
            # glTFast resolves from the current GLB location. The archived
            # extras.ffoneSourceUri and address aliases cannot satisfy this link.
            target = Path(os.path.normpath(path.parent / unquote(uri)))
            if not target.is_relative_to(assets) or not target.is_file() or not Path(str(target) + '.meta').is_file():
                errors.append({'source': relative, 'uri': uri})
    return dict(models=len(models), uris=count, errors=errors,
                maximumAssetPath=max((len(e['path']) for e in entries), default=0))


if __name__ == '__main__':
    report = audit(layout()['entries'])
    output = ROOT / 'Logs/ContentReferences.json'
    output.parent.mkdir(exist_ok=True)
    output.write_text(json.dumps(report, indent=2), encoding='utf-8')
    print(json.dumps({**report, 'errors': len(report['errors'])}))
    raise SystemExit(1 if report['errors'] else 0)

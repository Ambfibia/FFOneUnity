"""Compare the production server's XDT with the Unity publication source."""

import argparse
import hashlib
import json
import re
from collections import Counter
from copy import deepcopy
from pathlib import Path


def read_document(path):
    data = path.read_bytes()
    document = json.loads(data.decode("utf-8-sig"))
    if not isinstance(document, dict) or not document.get("m_pInstanceTable"):
        raise ValueError(f"Invalid XDT document: {path}")
    return document, hashlib.sha256(data).hexdigest()


def character_routes(metadata):
    tables = metadata.get("tables") if isinstance(metadata, dict) else None
    if not isinstance(tables, list):
        return None
    values = [table.get("value") for table in tables
              if isinstance(table, dict) and table.get("name") == "native_asset_routes"]
    if len(values) != 1 or not isinstance(values[0], dict):
        return None
    rows = values[0].get("m_pCharacterModelData")
    if isinstance(rows, list) and all(isinstance(row, dict) and
                                     isinstance(row.get("logicalName"), str) for row in rows):
        return rows
    return None


def compare_publication(server, unity):
    """Allow only additional Unity prefab routes preserved by XdtModelRoutePublication."""
    if server == unity:
        return True, []
    normalized = deepcopy(unity)
    incoming = character_routes(server)
    published = character_routes(normalized)
    if incoming is None or published is None:
        return False, []

    server_names = {row["logicalName"] for row in incoming}
    counts = Counter(row["logicalName"] for row in published)
    local_names = set()
    for row in published:
        name = row["logicalName"]
        address = row.get("glb")
        if (name.strip() and name not in server_names and counts[name] == 1
                and isinstance(address, str) and re.fullmatch(r"ffone/[0-9a-fA-F]{32}", address)):
            local_names.add(name)
    published[:] = [row for row in published if row["logicalName"] not in local_names]
    return server == normalized, sorted(local_names)


def compare_xdt(server_path, unity_path):
    server, server_hash = read_document(server_path)
    unity, unity_hash = read_document(unity_path)
    server_metadata = server.pop("_ffone", None)
    unity_metadata = unity.pop("_ffone", None)
    publication_matches, local_routes = compare_publication(server_metadata, unity_metadata)
    publication_status = "identical"
    if not publication_matches:
        publication_status = "unexpected_difference"
    elif local_routes:
        publication_status = "expected_unity_prefab_routes"
    common = server.keys() & unity.keys()
    missing_in_unity = sorted(server.keys() - unity.keys())
    missing_in_server = sorted(unity.keys() - server.keys())
    unity_canonical = lambda section: json.dumps(section, sort_keys=True, separators=(",", ":"))
    changed = sorted(key for key in common if unity_canonical(server[key]) != unity_canonical(unity[key]))
    matches = not (missing_in_unity or missing_in_server or changed)
    return {
        "serverSha256": server_hash,
        "unitySha256": unity_hash,
        "gameplayMatches": matches,
        "publicationMetadataMatches": publication_matches,
        "publicationMetadataStatus": publication_status,
        "unityOnlyPrefabRouteCount": len(local_routes),
        "changedSections": changed,
        "missingInUnity": missing_in_unity,
        "missingInServer": missing_in_server,
    }


def main():
    unity_root = Path(__file__).resolve().parents[2]
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server-xdt", type=Path,
                        default=unity_root.parent / "RustyFusion/tabledata/xdt.json")
    parser.add_argument("--unity-xdt", type=Path,
                        default=unity_root / "Tools/SourceData/data/tables/xdt.json")
    args = parser.parse_args()
    report = compare_xdt(args.server_xdt, args.unity_xdt)
    print(json.dumps(report, indent=2))
    return 0 if report["gameplayMatches"] else 1


if __name__ == "__main__":
    raise SystemExit(main())

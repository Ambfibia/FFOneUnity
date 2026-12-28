"""Compare MeshFilter and MeshCollider references in Unity players.

Requires UnityPy (tested with 1.25.4) and the unity67 adapter for UnityFS 9.
Run once with --save before.json and
again with --compare before.json, passing the directory containing the platform's
.bundle files. Use clean output directories to avoid stale bundle versions.
"""

import argparse
from collections import Counter
import gc
import hashlib
import json
from pathlib import Path
import re

from UnityPy.helpers.ResourceReader import get_resource_data

from unity67 import load as load_bundle


# Interactables and vehicles moved into Environment. Compare the whole prefab
# library across those moves but preserve every individual world cell boundary.
ENVIRONMENT = ("environment-", "interactables-environment_", "vehicles-environment_")
BUILTIN = "Library/unity default resources"


def fingerprint(obj, cache):
    raw = obj.get_raw_data()
    key = hashlib.sha256(raw).hexdigest()
    if key in cache:
        return cache[key]
    tree = obj.read_typetree()
    stream = tree.get("m_StreamData")
    if stream and stream["size"]:
        payload = get_resource_data(stream["path"], obj.assets_file, stream["offset"], stream["size"])
        if len(payload) != stream["size"]:
            raise ValueError(f"Truncated mesh stream: {obj.assets_file.name}/{obj.path_id}")
        tree["m_StreamData"] = hashlib.sha256(payload).hexdigest()
        key = hashlib.sha256(raw + payload).hexdigest()
    # A placed visual copy can omit the prefab's bake flag. Colliders
    # always use the entire serialized mesh, including all cooking data.
    tree.pop("m_PreBakeTriangleCollisionMesh", None)
    visual = hashlib.sha256(json.dumps(tree, sort_keys=True, separators=(",", ":"),
                                      default=bytes.hex).encode()).hexdigest()
    result = (tree["m_Name"], key, visual, len(raw))
    if not stream or not stream["size"]:
        cache[key] = result
    return result


def scan_bundle(path, meshes, links, cache):
    bundle = re.sub(r"_[0-9a-f]{32}\.bundle$", "", path.name)
    if bundle.startswith(ENVIRONMENT):
        bundle = "environment"
    env = load_bundle(path)
    for obj in env.objects:
        kind = obj.type.name
        source = obj.assets_file
        if kind == "Mesh":
            meshes[source.name, obj.path_id] = fingerprint(obj, cache)
        elif kind in ("MeshFilter", "MeshCollider") and (bundle == "environment" or bundle.startswith("world-")):
            reference = obj.read_typetree()["m_Mesh"]
            index, target_id = reference["m_FileID"], reference["m_PathID"]
            if not 0 <= index <= len(source.externals):
                raise ValueError(f"Invalid mesh reference in {path.name}: {reference}")
            target = source.externals[index - 1].path if index else source.name
            if target != BUILTIN:
                target = target.rsplit("/", 1)[-1]
            links[bundle, kind, target, target_id] += 1


def report(directory):
    prefixes = (*ENVIRONMENT, "world-", "terrain-meshes-")
    paths = sorted(p for p in directory.glob("*.bundle") if p.name.startswith(prefixes)
                   or "_unitybuiltinassets_" in p.name)
    if not paths:
        raise ValueError(f"No world bundles in {directory}")
    meshes, links, cache = {}, Counter(), {}
    for i, path in enumerate(paths):
        if i % 25 == 0:
            gc.collect()
        scan_bundle(path, meshes, links, cache)
    names, counts = {}, Counter()
    unresolved = Counter()
    for (bundle, kind, file, path_id), count in links.items():
        if not path_id:
            digest = "unassigned"
        elif file == BUILTIN:
            # Built-in primitives have stable player IDs but no corresponding
            # serialized Mesh in the Addressables bundles.
            digest = f"builtin:{path_id}"
        elif (file, path_id) not in meshes:
            unresolved[file] += count
            continue
        else:
            name, raw, visual, _ = meshes[file, path_id]
            digest = raw if kind == "MeshCollider" else visual
            names[digest] = name
        counts[bundle, kind, digest] += count
    if unresolved:
        raise ValueError(f"{sum(unresolved.values())} mesh links unresolved: {unresolved.most_common(5)}")
    visual_meshes = [(raw, size) for name, raw, _, size in meshes.values() if name.startswith("visual__")]
    duplicate_count = len(visual_meshes) - len(set(visual_meshes))
    duplicate_bytes = sum(size for _, size in visual_meshes) - sum(size for _, size in set(visual_meshes))
    summary = {"visual_meshes": len(visual_meshes), "duplicates": duplicate_count,
               "duplicate_bytes": duplicate_bytes, "scanned_bundle_bytes": sum(p.stat().st_size for p in paths)}
    for kind in ("MeshFilter", "MeshCollider"):
        summary[kind] = sum(n for (_, cls, _), n in counts.items() if cls == kind)
        summary[kind + "_unassigned"] = sum(n for (_, cls, key), n in counts.items()
                                            if cls == kind and key == "unassigned")
    if not all(summary[k] for k in ("visual_meshes", "MeshFilter", "MeshCollider")):
        raise ValueError("Missing mesh data")
    return {"summary": summary, "names": names, "links": sorted([*k, v] for k, v in counts.items())}


def compare(before, after):
    def counts(data):
        return Counter({(bundle, kind, digest): n for bundle, kind, digest, n in data["links"]})

    first, second = counts(before), counts(after)
    for label, report_data, delta in [("missing", before, first - second), ("added", after, second - first)]:
        if delta:
            print(label, sum(delta.values()))
            for (bundle, kind, digest), n in delta.most_common(8):
                print(n, bundle, kind, report_data["names"].get(digest, digest))
    if first != second:
        raise SystemExit("Mesh assignments or contents differ.")
    if after["summary"]["duplicate_bytes"] >= before["summary"]["duplicate_bytes"]:
        raise SystemExit("No reduction in byte-identical visual mesh copies.")
    saved = before["summary"]["duplicate_bytes"] - after["summary"]["duplicate_bytes"]
    print(f"Mesh references match per cell and across the prefab library. Removed {saved:,} duplicate bytes before compression.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundles", type=Path)
    parser.add_argument("--save", type=Path)
    parser.add_argument("--compare", type=Path)
    args = parser.parse_args()
    baseline = json.loads(args.compare.read_text(encoding="utf-8")) if args.compare else None
    current = report(args.bundles)
    print(json.dumps(current["summary"], indent=2))
    if args.save:
        args.save.write_text(json.dumps(current), encoding="utf-8")
    if baseline is not None:
        compare(baseline, current)


if __name__ == "__main__":
    main()

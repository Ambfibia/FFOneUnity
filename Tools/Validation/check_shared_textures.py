"""Audit built character textures, including every mip byte and material binding.

Run on the output of two content builds for the same target with UnityPy 1.25.4.
This only reads actual UnityFS files. It never writes to Assets or the editor.
"""
from pathlib import Path
from collections import Counter, defaultdict
import argparse
import gc
import hashlib
import json
from unity67 import load


def pointer(file, p):
    if not p.m_PathID:
        return None
    cab = file.name if not p.m_FileID else file.externals[p.m_FileID - 1].path.rsplit("/", 1)[-1]
    return cab, p.m_PathID


def scan(root):
    textures, addresses, materials = {}, [], []
    guids = defaultdict(set)
    counts = Counter()
    bundles = sorted(p for p in root.glob("*.bundle") if
                     p.name.startswith("characters-") or "shared-character-textures" in p.name)
    if not bundles:
        raise RuntimeError(f"No character bundles found under {root}")
    # Some native materials intentionally use a global toon ramp. Resolve
    # those references without including the renderer's pack in the savings.
    for i, bundle in enumerate(bundles + sorted(root.glob("rendering-textures*.bundle"))):
        env = load(bundle)
        external = i >= len(bundles)
        if not external:
            counts["bundles"] += 1
            counts["disk_bytes"] += bundle.stat().st_size
        if i % 50 == 0:
            gc.collect()
            print(f"{i} / {len(bundles)}", flush=True)
        for obj in env.objects:
            file = obj.assets_file
            key = file.name, obj.path_id
            if obj.type.name == "Texture2D":
                texture = obj.read()
                data = texture.get_image_data()
                settings = obj.read_typetree()
                settings.pop("image data", None)
                settings.pop("m_StreamData", None)
                if not data or len(data) != settings["m_CompleteImageSize"]:
                    raise RuntimeError(f"Invalid image data {bundle.name}, {key}")
                fields = json.dumps(settings, sort_keys=True, default=str).encode()
                textures[key] = (texture.m_Name, hashlib.sha256(fields + data).hexdigest())
                if not external:
                    counts["texture_bytes"] += len(data)
                    counts["textures"] += 1
            elif obj.type.name == "AssetBundle" and not external:
                container = obj.read().m_Container
                entries = Counter(address for address, _ in container)
                for address, record in container:
                    p = pointer(file, record.asset)
                    addresses.append((address, p, bool(record.asset.m_FileID), entries[address] == 1))
                    guids[p].add(address)
            elif obj.type.name == "Material":
                material = obj.read()
                for slot, entry in material.m_SavedProperties.m_TexEnvs:
                    p = pointer(file, entry.m_Texture)
                    if p:
                        materials.append((key, material.m_Name, slot, p))
    keys = sorted((address, *textures[p]) for address, p, _, _ in addresses if p in textures)
    # Resolving a pointer alone does not guarantee LoadAsset succeeds. The
    # primary texture of a standalone PNG must reside in the same bundle.
    counts["external_primary_textures"] = sum(
        external and solo for _, p, external, solo in addresses if p in textures)
    counts["external_subasset_textures"] = sum(
        external and not solo for _, p, external, solo in addresses if p in textures)
    slots, unresolved = [], []
    for key, name, slot, p in materials:
        for address in guids[key] or [""]:
            if p in textures:
                slots.append((address, name, slot, *textures[p]))
            else:
                unresolved.append((address, name, slot))
    counts.update({"address_textures": len(keys), "material_textures": len(slots),
                   "other_material_textures": len(unresolved)})
    return dict(counts=dict(counts), addresses=keys, materials=sorted(slots), unresolved=sorted(unresolved))


def compare(before, after):
    error = False
    for name in ("addresses", "materials", "unresolved"):
        left = Counter(map(tuple, before[name]))
        right = Counter(map(tuple, after[name]))
        if left == right:
            continue
        error = True
        print(f"{name}: missing {sum((left-right).values())}, added {sum((right-left).values())}")
        print("missing samples", list((left-right).elements())[:5])
        print("added samples", list((right-left).elements())[:5])
    if error:
        raise SystemExit(1)
    for field in ("textures", "texture_bytes", "disk_bytes"):
        print(field, before["counts"][field] - after["counts"][field], "saved")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bundles", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--baseline", type=Path)
    args = parser.parse_args()
    result = scan(args.bundles)
    print(result["counts"])
    args.output.write_text(json.dumps(result), encoding="utf8")
    if args.baseline:
        compare(json.loads(args.baseline.read_text(encoding="utf8")), result)
    if result["counts"]["external_primary_textures"]:
        raise SystemExit("External primary textures cannot be loaded by their standalone addresses.")

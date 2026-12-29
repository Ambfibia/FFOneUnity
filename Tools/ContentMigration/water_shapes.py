"""Migrate Unity YAML without reserializing embedded collision or unrelated prefab overrides.

Run from the client root. Default is a read-only audit. --apply is idempotent.
"""
import argparse
from collections import Counter
from pathlib import Path
import re
import subprocess


ROOT = Path("Assets/Environment/Water")
SHAPE = "a246724287070204592bc9ba1b974735"
SURFACES = {"Water": 4, "FusionMatter": 6}
# Non-native water passes also occur on animated decorations. The stone surround,
# statues, floors, pipes and particle systems must keep their own authoring.
EFFECTS = (
    "WaterSurface_WaterE", "Waterfall_JUGW_", "Waterfall_E",
    "Frostbite_JUGW_WaterfallstatueWater", "Fountain_SDTS_Water_",
    "Fountain_MTDB_Waterfall", "Fountain_MTDB_Water2", "Fountain_MTDB_0103",
    "DexTechHeadquarters_SDTS_Water", "Pond_SDAT_0104",
    "WaterFoam", "WaterSplash",
)


def guid(path):
    return re.search(r"^guid: (\w+)$", Path(str(path) + ".meta").read_text(), re.M)[1]


def materials():
    files = list(ROOT.rglob("*.mat"))
    files.extend(Path("Assets/Environment/Buildings/Landmarks").glob("*/Materials/*_Water.mat"))
    return {guid(p): SURFACES.get(p.stem, 0) for p in files
            if p.stem in SURFACES or p.stem == "Waterfall" or p.stem.startswith(EFFECTS)}


def blocks(text, kind):
    for m in re.finditer(rf"^--- !u!{kind} &(-?\d+)\n[\s\S]*?(?=^--- !u!|\Z)", text, re.M):
        yield m[1], m[0]


def owner(block):
    return re.search(r"m_GameObject: \{fileID: (-?\d+)\}", block)[1]


def component(text, go, collider=0):
    for ident, block in blocks(text, 114):
        if SHAPE in block and owner(block) == go:
            if collider and f"SurfaceCollider: {{fileID: {collider}}}" not in block:
                raise ValueError(f"Incorrect collider on {go}")
            return text, ident
    game = next(b for i, b in blocks(text, 1) if i == go)
    if "  m_Component:" not in game or "  m_Layer:" not in game:
        raise ValueError(f"Not a local game object: {go}")
    ident = 772345000000000001
    while f"&{ident}" in text:
        ident += 1
    amended = game.replace("  m_Layer:", f"  - component: {{fileID: {ident}}}\n  m_Layer:")
    record = f"""--- !u!114 &{ident}
MonoBehaviour:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {{fileID: 0}}
  m_PrefabInstance: {{fileID: 0}}
  m_PrefabAsset: {{fileID: 0}}
  m_GameObject: {{fileID: {go}}}
  m_Enabled: 1
  m_EditorHideFlags: 0
  m_Script: {{fileID: 11500000, guid: {SHAPE}, type: 3}}
  m_Name:
  m_EditorClassIdentifier: FFOne.Runtime::FFOne.World.WaterShape
  Shape: 7
  Points: []
  SurfaceCollider: {{fileID: {collider}}}
"""
    return text.replace(game, amended + record, 1), str(ident)


def migrate_prefab(text, water, refs, path, counts):
    for _, block in blocks(text, 23):
        used = set(re.findall(r"fileID: 2100000, guid: (\w+)", block)) & water.keys()
        if not used:
            continue
        go = owner(block)
        if not any(owner(m) == go for _, m in blocks(text, 33)):
            raise ValueError(f"Renderer without mesh filter in {path}")
        text, ident = component(text, go)
        layer = max(water[g] for g in used)
        if layer and "TwoStageWaterfall" not in path.parts:
            refs[guid(path)] = (layer, ident)
            counts["surface prefabs"] += 1
        else:
            counts["flow, foam, fountain and other renderers"] += 1
    return text


def migrate_scene(text, refs, counts):
    if not re.search(r"^  m_Layer: [46]$", text, re.M):
        return text
    colliders = {owner(b): i for i, b in blocks(text, 64)}
    by_layer = {}
    for go, block in blocks(text, 1):
        layer = re.search(r"^  m_Layer: ([46])$", block, re.M)
        if not layer or go not in colliders or not re.search(r"^  m_Name: '?(ffWater|ffPoison)'?$", block, re.M):
            continue
        key = int(layer[1])
        if key in by_layer:
            raise ValueError("Multiple native liquid colliders on one layer")
        by_layer[key] = (go, colliders[go])
    for _, block in blocks(text, 1001):
        source = re.search(r"m_SourcePrefab: \{fileID: 100100000, guid: (\w+)", block)
        if not source or source[1] not in refs:
            continue
        layer, ident = refs[source[1]]
        _, collider = by_layer.pop(layer)
        entry = f"""    - target: {{fileID: {ident}, guid: {source[1]}, type: 3}}
      propertyPath: SurfaceCollider
      value:
      objectReference: {{fileID: {collider}}}
"""
        if "propertyPath: SurfaceCollider" in block:
            if entry not in block:
                raise ValueError("Unexpected surface binding")
        else:
            anchor = "    m_RemovedComponents:"
            if anchor not in block:
                raise ValueError("Missing prefab override section")
            text = text.replace(block, block.replace(anchor, entry + anchor, 1), 1)
        counts["linked water" if layer == 4 else "linked fusion matter"] += 1
    for go, collider in by_layer.values():
        text, _ = component(text, go, collider)
        counts["physics only"] += 1
    return text


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--apply", action="store_true")
    parser.add_argument("--sample", action="store_true", help="Only update a representative pair of tiles and their dependencies")
    args = parser.parse_args()
    water, refs, counts = materials(), {}, Counter()
    scenes = sorted(Path("Assets/World/Tiles").glob("*/*.unity"))
    if args.sample:
        scenes = [p for p in scenes if p.stem in ("map_05_04", "map_01_01")]
        sample = {g for p in scenes for g in re.findall(r"m_SourcePrefab: .*?guid: (\w+)", p.read_text())}
    paths = subprocess.check_output(["rg", "-l", "-g", "*.prefab", "|".join(water), "Assets"], text=True)
    prefabs = sorted(map(Path, paths.splitlines()))
    if args.sample:
        prefabs = [p for p in prefabs if guid(p) in sample or "TwoStageWaterfall" in p.parts]
    for path in prefabs + scenes:
        raw = path.read_bytes()
        source = raw.decode("utf-8").replace("\r\n", "\n")
        if path.suffix == ".prefab":
            result = migrate_prefab(source, water, refs, path, counts)
        else:
            result = migrate_scene(source, refs, counts)
        if source != result:
            counts["changed " + path.suffix] += 1
            if args.apply:
                if b"\r\n" in raw:
                    result = result.replace("\n", "\r\n")
                path.write_bytes(result.encode("utf-8"))
    print("Applied" if args.apply else "Audit", dict(counts))


if __name__ == "__main__":
    main()

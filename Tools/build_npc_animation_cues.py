"""Publish the original mob clip cues whose GLB extras are not exported by glTFast."""
import argparse
import json
import re
import struct
from pathlib import Path

ASSETS = Path(__file__).resolve().parents[1] / "Assets"
GROUPS = ASSETS / "AddressableAssetsData/AssetGroups"
OUTPUT = ASSETS / "Data/Catalogs/NpcAnimationCues.asset"
SCRIPT = ASSETS / "Runtime/Characters/NpcAnimationCues.cs.meta"
# Serialized NpcAnimationCues.CueKind values.
KINDS = {"sound": 0, "particle": 1, "tag_p": 2}


def addresses(pattern):
    for path in sorted(GROUPS.glob(pattern)):
        yield from re.findall(r"m_Address: (\S+)", path.read_text(encoding="utf-8"))


def sound_index():
    # The world bank and the zone can both publish a version of the same creature.
    # Prefer the world bank, and keep creature SFX ahead of similarly named voices.
    result = {}
    for key in (*addresses("Audio-SFX.asset"), *addresses("Audio-Voice-en*.asset")):
        if key.startswith(("audio/sfx/creatures/", "audio/sfx/characters/", "audio/voice/en/")):
            name = "_".join(key.replace("/world_shared/", "/").split("/")[3:])
            result.setdefault(name, key)
            # Avatar voice addresses repeat the bank name in the clip basename.
            if key.startswith(("audio/voice/en/f_avatar/", "audio/voice/en/m_avatar/")):
                result.setdefault(name.replace("_avatar_avatar_", "_avatar_"), key)
    return result


def variants(parameter, sounds):
    name = parameter.lower().removesuffix(".wav")
    name = re.sub(r"^fusion_", "fusion", name)
    match = re.search(r"\(rand:(\d+)-(\d+)\)", name)
    for i in range(int(match[1]), int(match[2]) + 1) if match else [0]:
        candidates = [name]
        if match:
            # Stand(RAND:2-4) selects stand2, while Stand_(RAND:2-4) selects stand_2.
            # Some published wound banks also collapse Wound_1_(RAND:...) to wound_1.
            prefix = name[:match.start()]
            suffix = str(i) + name[match.end():]
            candidates = [prefix + suffix, prefix + "_" + suffix,
                          re.sub(r"wound_?1_?$", "wound_", prefix) + suffix]
        for take in candidates:
            key = re.sub("[^a-z0-9]+", "_", take).strip("_")
            if key in sounds:
                yield sounds[key]
                break


def read_glb(path):
    with path.open("rb") as stream:
        stream.seek(12)
        length, chunk = struct.unpack("<I4s", stream.read(8))
        if chunk != b"JSON":
            raise ValueError(path)
        return json.loads(stream.read(length))


def events():
    sounds = sound_index()
    effects = set(addresses("VFX*.asset"))
    for folder in ("Mobs", "Fusions"):
        for path in sorted((ASSETS / "Characters" / folder).rglob("*.glb")):
            meta = Path(str(path) + ".meta").read_text(encoding="utf-8")
            guid = re.search(r"^guid: (\w+)", meta, re.M)[1]
            controllers = (path.parents[1] / "Animation").glob("*.overrideController")
            controller = next((p for p in controllers if guid in p.read_text(encoding="utf-8")), None)
            if not controller:
                continue
            data = read_glb(path)
            # The tutorial already embeds these events in the editable clips.
            baked = {(clip, cue["stringParameter"]) for edit in data["extras"].get("ffonePlayback", [])
                     for clip in edit["clips"] for cue in edit.get("events", [])}
            for motion in data.get("animations", []):
                for cue in motion["extras"]["nonTrs"]["events"]:
                    kind, parameter = cue["functionName"], cue["stringParameter"]
                    if (motion["name"], parameter) in baked:
                        continue
                    if kind == "sound":
                        parameter = "|".join(variants(parameter, sounds))
                        if not parameter:
                            continue
                    elif kind in ("particle", "tag_p"):
                        if "vfx/effects/es" + parameter.split(":")[0] not in effects:
                            raise ValueError((path, parameter))
                    else:
                        continue
                    yield controller.stem, motion["name"], cue["time"], KINDS[kind], parameter


def catalog(cues):
    guid = re.search(r"^guid: (\w+)", SCRIPT.read_text(encoding="utf-8"), re.M)[1]
    yield f"""%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!114 &11400000
MonoBehaviour:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {{fileID: 0}}
  m_PrefabInstance: {{fileID: 0}}
  m_PrefabAsset: {{fileID: 0}}
  m_GameObject: {{fileID: 0}}
  m_Enabled: 1
  m_EditorHideFlags: 0
  m_Script: {{fileID: 11500000, guid: {guid}, type: 3}}
  m_Name: NpcAnimationCues
  m_EditorClassIdentifier: FFOne.Runtime::FFOne.Content.NpcAnimationCues
  Cues:
"""
    for controller, motion, time, kind, parameter in cues:
        yield (f"  - Controller: {json.dumps(controller)}\n"
               f"    Motion: {json.dumps(motion)}\n"
               f"    Time: {time:.9g}\n"
               f"    Kind: {kind}\n"
               f"    Parameter: {json.dumps(parameter)}\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    cues = list(events())
    text = "".join(catalog(cues))
    if args.check:
        if OUTPUT.read_text(encoding="utf-8") != text:
            raise SystemExit("Stale NPC animation cues. Run python Tools/build_npc_animation_cues.py")
    else:
        OUTPUT.write_bytes(text.encode("utf-8"))
    print(f"{len(cues)} NPC animation cues")

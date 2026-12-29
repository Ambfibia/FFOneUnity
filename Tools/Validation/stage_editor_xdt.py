"""Stage edits made in Unity using RustyFusion's existing compact-table contract."""

import importlib.util
import json
from pathlib import Path
import sys
import shutil

from check_tabledata import compare_publication


def write_json(path, data):
    path.write_bytes((json.dumps(data, ensure_ascii=False, indent=2, allow_nan=False) + "\n").encode())


def preserve_unchanged_rows(folder, staged, old, new, tables):
    # Hand-authored compact rows may use another field order or omit different
    # default values. Keep their exact spelling when an unrelated row changes.
    for name in ("npc", "mission"):
        spec = tables[name]
        before = old[spec["table"]][spec["data"]]
        after = new[spec["table"]][spec["data"]]
        path = staged / (name + ".jsonl")
        original = (folder / path.name).read_bytes().splitlines(keepends=True)
        lines = path.read_bytes().splitlines(keepends=True)
        if len(original) != len(before) or len(lines) != len(after):
            raise ValueError(f"{name}: ожидалась одна запись на строку.")
        for i, (left, right) in enumerate(zip(before, after)):
            if left == right:
                lines[i] = original[i]
                if i < len(lines) - 1 and not lines[i].endswith(b"\n"):
                    lines[i] += b"\n"
        path.write_bytes(b"".join(lines))


def stage(tabledata, unity, work):
    # Reuse the server validator. Its export and build operate on our private
    # working directory only. Unity commits these files with the native assets.
    folder = tabledata / "authoring"
    spec = importlib.util.spec_from_file_location("xdt", folder / "xdt.py")
    xdt = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(xdt)
    previous = json.loads(xdt.XDT.read_bytes(), object_pairs_hook=xdt.unique)
    client = json.loads(unity.read_bytes(), object_pairs_hook=xdt.unique)
    metadata = client.pop("_ffone")
    incoming = previous.pop("_ffone")
    if previous != client or not compare_publication(incoming, metadata)[0]:
        raise ValueError("XDT Unity и сервера расходятся. Сначала согласуйте таблицы.")
    if xdt.compile_tables(folder, previous):
        raise ValueError("Есть неопубликованные изменения в tabledata/authoring.")
    edits = json.loads((work / "sections.json").read_bytes(), object_pairs_hook=xdt.unique)
    if not edits or edits.keys() - previous.keys():
        raise ValueError("Неизвестный раздел XDT.")
    client.update(edits)
    staged = work / "authoring"
    xdt.export(staged, client)
    preserve_unchanged_rows(folder, staged, previous, client, xdt.schema(staged))
    # Validate against the old ID sequence, reserved rows and legacy broken
    # links. Only the server's own compiler may expand compact rows.
    shutil.copyfile(folder / "base.sha256", staged / "base.sha256")
    for section in edits:
        if section not in ("m_pNpcTable", "m_pMissionTable"):
            raise ValueError(f"Недоступный для записи раздел {section}")
        group = previous[section]
        keep = "m_pNpcData" if section == "m_pNpcTable" else "m_pMissionData"
        previous[section] = dict(client[section], **{keep: group[keep]})
    xdt.compile_tables(staged, previous)
    if previous != client:
        raise ValueError("Сжатые таблицы не воспроизводят изменения без потерь.")
    xdt.save_revision(staged, previous, xdt.schema(staged))
    write_json(work / "server.json", {"_ffone": incoming, **previous})


if __name__ == "__main__":
    try:
        stage(*(Path(arg).resolve() for arg in sys.argv[1:]))
    except (OSError, ValueError, KeyError, TypeError) as error:
        sys.exit(str(error))

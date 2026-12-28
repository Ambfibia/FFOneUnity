import contextlib
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

from Tools.Validation import check_tabledata


def route(name, address="ffone/" + "a" * 32):
    return {"logicalName": name, "glb": address}


def metadata(*rows):
    return {"tables": [{"name": "native_asset_routes", "value": {"m_pCharacterModelData": list(rows)}}]}


class PublicationTests(unittest.TestCase):
    def test_expected_routes_can_precede_shared_rows(self):
        server = metadata(route("shared"))
        unity = metadata(route("local"), route("shared"))
        self.assertEqual(check_tabledata.compare_publication(server, server), (True, []))
        self.assertEqual(check_tabledata.compare_publication(server, unity), (True, ["local"]))
        self.assertEqual(len(check_tabledata.character_routes(unity)), 2)

    def test_unexpected_differences_are_visible(self):
        shared = route("shared")
        local = route("local")
        for unity in (
            metadata(),
            metadata(route("shared", "ffone/" + "b" * 32)),
            metadata(shared, local, local),
            metadata(shared, route("")),
            metadata(shared, route("local", "ffone/invalid")),
            metadata(shared, route("local", "models/local.glb")),
            {**metadata(shared, local), "schema": 2},
            None,
        ):
            with self.subTest(unity=unity):
                self.assertFalse(check_tabledata.compare_publication(metadata(shared), unity)[0])

    def test_expected_metadata_cannot_mask_gameplay_changes(self):
        with tempfile.TemporaryDirectory() as folder:
            server = Path(folder) / "server.json"
            unity = Path(folder) / "unity.json"
            server.write_text(json.dumps({"m_pInstanceTable": [1], "_ffone": metadata()}))
            unity.write_text(json.dumps({"m_pInstanceTable": [2], "_ffone": metadata(route("local"))}))
            argv = ["check_tabledata", "--server-xdt", str(server), "--unity-xdt", str(unity)]
            with patch.object(sys, "argv", argv), contextlib.redirect_stdout(io.StringIO()) as output:
                self.assertEqual(check_tabledata.main(), 1)
            report = json.loads(output.getvalue())
            self.assertEqual(report["changedSections"], ["m_pInstanceTable"])
            self.assertTrue(report["publicationMetadataMatches"])
            self.assertEqual(report["publicationMetadataStatus"], "expected_unity_prefab_routes")
            self.assertEqual(report["unityOnlyPrefabRouteCount"], 1)

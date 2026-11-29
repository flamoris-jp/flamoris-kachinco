"""Run with the installed Hub parser/dependencies on PYTHONPATH."""
import copy
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

SPEC = importlib.util.spec_from_file_location("rollout", Path(__file__).parents[1] / "refresh-kachinco-lime-catalog.py")
ROLLOUT = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(ROLLOUT)
NAMES = "mcp.context get_project edit_batch undo redo clapper_resolve recipe_validate preview_frame author_script text_outlines export_begin export_status export_cancel export_read media_upload_begin media_upload_write media_upload_finish media_upload_cancel project_save".split()


class RolloutTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.root = Path(self.directory.name)
        self.catalog = [dict(name=n, description="fixture", input_schema=dict(type="object", properties={})) for n in NAMES]
        self.catalog[2]["input_schema"]["properties"]["trackKind"] = dict(type="string", enum=["Video", "EditNote"])
        self.old = dict(id="kachinco-lime", namespace="kachinco_lime", product_id="flamoris.kachinco",
                        transport="reverse-websocket", connector_token_env="KEPT_REFERENCE",
                        tools=[copy.deepcopy(t) for t in self.catalog if t["name"] not in {"author_script", "text_outlines"}])
        self.old["tools"][2]["input_schema"]["properties"]["trackKind"]["enum"] = ["Video"]
        self.path = self.root / "deployment-local-name.yaml"
        self.save()

    def save(self):
        self.path.write_text(json.dumps(self.old))

    def prepare(self):
        return subprocess.run([sys.executable, "-c", ROLLOUT.PREPARE],
                              input=json.dumps(self.catalog).encode(), capture_output=True,
                              env=dict(os.environ, FLAMORIS_MCP_HUB_CONFIG_DIR=str(self.root)), timeout=20)

    def test_adds_queries_updates_schema_preserves_identity_and_other_files(self):
        other = copy.deepcopy(self.old)
        other.update(id="kachinco", namespace="kachinco", connector_token_env="OTHER_REFERENCE")
        other_path = self.root / "mango.yaml"
        other_path.write_text(json.dumps(other))
        original, untouched = self.path.read_bytes(), other_path.read_bytes()
        result = self.prepare()
        self.assertEqual(0, result.returncode, result.stderr)
        receipt = json.loads(result.stdout)
        self.assertEqual(["author_script", "text_outlines"], receipt["added"])
        self.assertEqual(["edit_batch"], receipt["changed_schemas"])
        replacement = json.loads(receipt["content"])
        self.assertEqual({k:v for k,v in self.old.items() if k != "tools"}, {k:v for k,v in replacement.items() if k != "tools"})
        self.assertTrue(next(t for t in replacement["tools"] if t["name"] == "author_script")["annotations"]["readOnlyHint"])
        self.assertEqual(original, self.path.read_bytes())
        self.assertEqual(untouched, other_path.read_bytes())

    def test_refuses_to_drop_extra_existing_tool(self):
        self.old["tools"].append(dict(name="future_tool", description="keep", input_schema=dict(type="object")))
        self.save()
        self.assertNotEqual(0, self.prepare().returncode)

    def test_refuses_namespace_change_and_multiple_matches(self):
        self.old["namespace"] = "another_namespace"
        self.save()
        self.assertNotEqual(0, self.prepare().returncode)
        self.old["namespace"] = "kachinco_lime"
        self.save()
        (self.root / "duplicate.yaml").write_bytes(self.path.read_bytes())
        self.assertNotEqual(0, self.prepare().returncode)

    def test_rejects_invalid_replacement_schema_before_writing(self):
        self.catalog[8]["input_schema"] = dict(type="array")
        original = self.path.read_bytes()
        self.assertNotEqual(0, self.prepare().returncode)
        self.assertEqual(original, self.path.read_bytes())


if __name__ == "__main__":
    unittest.main()

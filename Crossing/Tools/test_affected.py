"""Dispatcher controls for stale approvals and omitted readers.

Use a tiny owned source seal, retained syntax result and the actual rights,
package and registry readers. Revisit with each new external dependency.
No game build, licensing service or installed application is involved.
"""
import ast
from concurrent.futures import ThreadPoolExecutor
from contextlib import ExitStack, nullcontext
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest.mock import patch

import affected
import checks
from test_checks import fixture_unit
from KitTransfer.test_source_rights import Example
import workspace

ROOT = checks.PROJECT.parent
RELEASE = ".agents/skills/crossing-release/scripts/release.py"
with patch.object(sys, "path", [str((ROOT / RELEASE).parent), *sys.path]):
    import release


class Routing(unittest.TestCase):
    def test_saved_disclosure_survey_routes_to_managed_and_editor_consumers(self):
        providers = {key: dict(provider=kind) for key, kind in (
            ("SYNTHETIC_INPUT", "managed"), ("scenario-examples", "examples"),
            ("Tools/test_checks.py", "python"), ("ROSTER_COMBAT", "managed"),
            ("ACTION_QUERY", "managed"))}
        survey = workspace.SITUATIONS + "roster-combat-withdrawal-control/original.rcm"
        plan = affected.selection([survey], {}, providers)
        self.assertCountEqual(plan["checks"], providers.keys() - {"ACTION_QUERY"})
        self.assertEqual(plan["followup"], [
            "Run the affected Editor cases from Crossing: Tools/editor.sh pipeline test-role unity-editmode "
            "Crossing.Editor.RidgePlantingTests.PlantingFollowsDisclosedDeposits "
            "Crossing.Editor.RidgeSelectionTests.ResourceDisclosureDrivesAssaysAndOrders"])
        self.assertEqual((plan["official"], plan["unclassified"]), ([], []))
        other = affected.selection([workspace.SITUATIONS + "action-query-courier-0/original.rcm"], {}, providers)
        self.assertCountEqual(other["checks"], providers.keys() - {"ROSTER_COMBAT"})
        self.assertEqual(other["followup"], [])

    def test_saved_disclosure_survey_refuses_an_unknown_editor_consumer(self):
        inventory = json.loads(affected.scenario.scenario_source_index())
        recipe = "roster-combat-withdrawal-control"
        inventory["editorSituationConsumers"][recipe].append("Crossing.Editor.Missing.Disclosure")
        with patch.object(affected.scenario, "scenario_source_index", return_value=json.dumps(inventory).encode()):
            with self.assertRaisesRegex(ValueError, "invalid ordinary Editor consumer.*" + recipe):
                affected.selection([workspace.SITUATIONS + recipe + "/original.rcm"], {}, {})

    def test_declared_changes_reach_the_actual_providers(self):
        inventory = checks.inventory({})
        watch_readers = {"Tools/test_watch.py", "Tools/test_watch_stops.py", "Tools/test_watch_graphics.py"}
        for path, expected in (
                ("Tools/scenario_examples.sh", {"Tools/scenario_examples.sh", "scenario-examples", "Tools/test_checks.py"}),
                ("Diagnostics/registry.json", {"Diagnostics/test_registry.py", "Diagnostics/test_discovery.py",
                                                "Tools/test_checks.py"}),
                ("Tools/KitTransfer/products.json", {"Tools/KitTransfer/test_source_rights.py",
                                                      "Tools/test_affected.py", "Tools/test_stage_build.py",
                                                      "Tools/Atlas/library/test_uses.py"}),
                ("Tools/checkout_inventory.json", {"Tools/test_toolchain.py", "Tools/test_checks.py"}),
                ("Tools/editor_pipeline.py", {"Tools/test_toolchain.py", "Tools/test_checks.py"}),
                ("Tools/watch-landscape.json", {"Tools/test_watch.py", "Tools/test_watch_stops.py"}),
                ("Tools/watch.py", {"Tools/test_watch.py", "Tools/test_watch_stops.py"}),
                ("Tools/watch_graphics.py", watch_readers),
                ("Tools/watch_stops.py", watch_readers),
                ("Tools/dependencies/stage-imports.json", {"Tools/test_workspace.py",
                                                          "Tools/test_stage_build.py"}),
                ("Tools/Atlas/inspection/stage.py", {"Tools/Atlas/inspection/test_harness.py",
                                                     "Tools/Atlas/inspection/test_inspection.py",
                                                     "Tools/Atlas/inspection/test_lod_views.py"}),
                ("Tools/affected.py", {"Tools/test_checks.py", "Tools/test_affected.py"})):
            with self.subTest(path=path):
                plan = affected.selection(["Crossing/" + path], {}, inventory)
                self.assertNotEqual(plan["area"], "full")
                self.assertLessEqual(expected, set(plan["checks"]))
                self.assertEqual(checks.select(checks.options(["targeted", *plan["checks"]]), {}, inventory),
                                 plan["checks"])
                for name in expected:
                    with self.assertRaisesRegex(ValueError, "Missing affected providers"):
                        affected.selection([path], {}, {k: v for k, v in inventory.items() if k != name})
        watch = affected.selection(["Crossing/Tools/watch_graphics.py", "Crossing/Tools/watch_stops.py",
                                    "Crossing/Tools/Watch.md"], {}, inventory)
        self.assertEqual(watch["areas"], ["guides", "watch"])
        self.assertFalse(watch["unclassified"])
        self.assertFalse(watch["official"])
        self.assertCountEqual(watch["checks"], watch_readers | {"spelling", "skill-shell", "Tools/test_workflow.py"})
        checkout_readers = {"Tools/test_checks.py", "Tools/test_checkout_checks.py",
                            "Tools/test_feature_evidence.py", "Tools/test_workspace.py", "Tools/test_workflow.py"}
        for path in ("Crossing/Tools/feature_evidence.py", "Crossing/Tools/test_feature_evidence.py"):
            with self.subTest(path=path):
                plan = affected.selection([path], {}, inventory)
                self.assertEqual(plan["area"], "checkout")
                self.assertEqual(plan["unclassified"], [])
                self.assertCountEqual(plan["checks"], checkout_readers)
                without_consumer = {key: row for key, row in inventory.items() if key != "Tools/test_checkout_checks.py"}
                with self.assertRaisesRegex(ValueError, "Missing affected providers.*test_checkout_checks"):
                    affected.selection([path], {}, without_consumer)
        # Check both compiler inputs and the live consumer. A changed
        # helper must still be routed to its original checks as well.
        runtime = checks.inventory({"SCENARIOS": dict(execution="managed")})
        participant = dict(inventory, ROSTER_SCHEMA=dict(provider="managed", recording="Managed", host=False))
        for path in ("Tools/multiplayer.py", "Tools/test_multiplayer.py"):
            plan = affected.selection([path], {}, participant)
            self.assertEqual(plan["area"], "participant lint")
            self.assertEqual(set(plan["checks"]), {"ROSTER_SCHEMA", "Tools/test_multiplayer.py"})
            with self.assertRaisesRegex(ValueError, "Missing affected providers.*ROSTER_SCHEMA"):
                affected.selection([path], {}, inventory)
        adapters = "Tools/test_generate_semantic_adapters.py"
        required = {"SCENARIOS", "Tools/test_scenario.py", adapters}
        for path in ("Tools/preparation_operations.json", "Tools/generate_semantic_adapters.py",
                     "Tests/ScenarioPreparationOperationCatalogue.g.cs", "Tests/ScenarioSemanticSetup.cs",
                     "Tools/preparation_source.py", "Tests/RidgeShelterChecks.cs"):
            with self.subTest(preparation=path):
                available = runtime
                expected = required
                if path.endswith("RidgeShelterChecks.cs"):
                    available = runtime | {"DUEL_MANAGED": dict(provider="managed")}
                    expected = required | {"DUEL_MANAGED"}
                plan = affected.selection(["Crossing/" + path], {}, available)
                self.assertLessEqual(expected, set(plan["checks"]))
                if path.endswith("RidgeShelterChecks.cs"):
                    self.assertEqual(plan["areas"], ["preparation", "test sources"])
                    self.assertEqual(plan["official"], ["DUEL_MANAGED"])
                    self.assertFalse(plan["unclassified"])
                for name in expected:
                    with self.assertRaisesRegex(ValueError, "Missing affected providers"):
                        affected.selection([path], {}, {k: v for k, v in available.items() if k != name})
        generators = {"Tools/test_generate_preparation_markers.py", "Tools/test_generate_preparation_partitions.py"}
        converter = "Tools/test_convert_preparation.py"
        for path, consumers in (
                ("Tools/PreparationDiscovery/Program.cs", generators | {converter, "Tools/test_compile.py"}),
                ("Tools/PreparationDiscovery/Discovery.csproj", generators | {converter, "Tools/test_compile.py"}),
                ("Tools/generate_preparation_markers.py", {"Tools/test_generate_preparation_markers.py"}),
                ("Tools/generate_preparation_partitions.py", {"Tools/test_generate_preparation_partitions.py"}),
                ("Tools/convert_preparation.py", generators | {converter}),
                ("Tools/convert_inherited_preparation.py", {converter})):
            plan = affected.selection([path], {}, runtime)
            self.assertFalse(plan["unclassified"])
            self.assertEqual(required | consumers, set(plan["checks"]))
            with self.assertRaisesRegex(ValueError, "Missing affected providers"):
                affected.selection([path], {}, {k: v for k, v in runtime.items() if k not in consumers})
        prose = affected.selection(["Tests/SCENARIOS.md"], {}, inventory)
        self.assertNotIn(adapters, prose["checks"])
        self.assertIn("skill-shell", prose["checks"])
        self.assertNotIn("scenario-examples", prose["checks"])
        both = affected.selection(["Tests/SCENARIOS.md", "Tools/scenario_examples.sh"], {}, inventory)
        self.assertNotEqual(both["area"], "full")
        self.assertLessEqual({"skill-shell", "scenario-examples"}, set(both["checks"]))
        # Neither the Atlas owner nor the package owner covers the other's reader.
        mixed = affected.selection(["Crossing/Tools/Atlas/inspection/stage.py",
                                    "Crossing/Tools/dependencies/stage-imports.json"], {}, inventory)
        self.assertFalse(mixed["unclassified"])
        self.assertLessEqual({"Tools/test_workspace.py", "Tools/Atlas/inspection/test_harness.py"},
                             set(mixed["checks"]))
        self.assertEqual(len(mixed["checks"]), len(set(mixed["checks"])))
        fixtures = checks.inventory({"SYNTHETIC_INPUT": dict(execution="managed")})
        for part in ("original.rcm", "original.json", "wrong.json", "source.json"):
            path = f"Crossing/Tests/Fixtures/Scenarios/watch-clock/{part}"
            plan = affected.selection([path], {}, fixtures)
            self.assertEqual({"SYNTHETIC_INPUT", "scenario-examples", "Tools/test_checks.py"},
                             set(plan["checks"]))
            with self.assertRaisesRegex(ValueError, "Missing affected providers"):
                affected.selection([path], {}, inventory)
        saved = "Crossing/Tests/Fixtures/Situations/"
        direct = json.loads((ROOT / saved / "catalogue.json").read_bytes())["cases"]
        nested = json.loads((ROOT / "Crossing/Tools/checkout_inventory.json").read_bytes())["scenarioNestedRuns"]
        owners = {case.partition(".")[0] for case in direct.keys() | nested.keys()}
        available = checks.inventory({suite: dict(execution="managed") for suite in owners | {"SYNTHETIC_INPUT"}})
        baseline = {"SYNTHETIC_INPUT", "scenario-examples", "Tools/test_checks.py"}
        all_inputs = affected.selection([saved + "catalogue.json"], {}, available)
        self.assertEqual(baseline | owners, set(all_inputs["checks"]))
        with self.assertRaisesRegex(ValueError, "Missing affected providers"):
            affected.selection([saved + "catalogue.json"], {}, fixtures)
        with self.assertRaisesRegex(ValueError, "Unbound saved situation"):
            affected.selection([saved + "missing-reader/original.rcm"], {}, available)
        for recipe in ("action-query-courier-0", "prerequisite-assembly-bay"):
            expected = {case.partition(".")[0] for case, ids in direct.items() if recipe in ids}
            if "RULE_PREREQUISITES" in expected:
                expected.add("SCENARIOS")
            for companion in ("original.rcm", "inputs.json", "source.json", "expected.json"):
                plan = affected.selection([saved + recipe + "/" + companion], {}, available)
                self.assertEqual(baseline | expected, set(plan["checks"]))
        authority = "Crossing/Tests/Fixtures/Scenarios/position-issue-authority/deposits.json"
        plan = affected.selection([authority], {}, fixtures)
        self.assertLessEqual({"SYNTHETIC_INPUT", "Tools/test_positions.py", "scenario-examples"}, set(plan["checks"]))
        for part in ("PositionIssueFixture.cs", "Fixtures/PositionIssue/match.rcm",
                     "Fixtures/PositionIssue/issue.json", "Fixtures/PositionIssue/steps.json"):
            plan = affected.selection(["Crossing/Tests/" + part], {}, inventory)
            self.assertLessEqual({"Tools/test_positions.py", "scenario-examples"}, set(plan["checks"]))

        catalogue = json.loads((ROOT / "Crossing/Tools/checkout_inventory.json").read_bytes())["inventory"]
        capabilities = {role: [key for key, row in catalogue.items() if role in row.get("capabilities", ())]
                        for role in ("network", "memory")}
        common = {"SCENARIOS", "SCENARIO_LIMITS", "SAVE_HOST", "RECORDED_PAIR", "CHAIN_HOST", "scenario-examples"}
        host = {"HISTORY_HOST", "ROSTER_SCHEMA", "Tools/test_multiplayer.py"}
        playback = {"TIMELINE", "Tools/test_compile.py", "Tools/test_watch.py", "Tools/test_watch_stops.py",
                    "Tools/test_stage_smoke.py"}
        atlas_sequence = {"Tools/Atlas/test_cli.py", "Tools/Atlas/evidence/test_revisions.py",
                          "Tools/Atlas/inspection/test_harness.py", "Tools/Atlas/inspection/test_lod_views.py"}
        watch_authority = {"WATCH_PRESSURE", "ACTOR_COLUMNS", "LEGAL_EXPLORE", "ROSTER_LIFETIME", "RIDGE_ROLES",
                           "AUDIENCE_PROJECTION", "AUDIENCE_HANDOFFS", "CONTENTION_1", "CONTENTION_6"}
        recording_paths = {
            "Assets/Core/MatchChain.cs": set(),
            "Assets/Core/MatchPlayback.cs": set(),
            "Assets/Core/MatchIssue.cs": {"DUEL_MANAGED", "SCALE_OPENING", "STANDARD", "PACKET_CHANGES", "ARCHIVE_ASYNC"},
            "Assets/Core/RidgeWatch.cs": playback | watch_authority | {"DUEL_MANAGED", "SCALE_OPENING", "STANDARD",
                                                                     "ARCHIVE_ASYNC"},
            "Server/HostRecordings.cs": host,
            "Server/HostLibrary.cs": host | {"ARCHIVE_ASYNC"},
            "Assets/Link/DuelSession.cs": host | {"ARCHIVE_ASYNC"},
            "Assets/Client/RidgeReplay.cs": playback,
            "Assets/Client/RidgeSpectator.cs": playback,
            "Assets/Client/RidgeLibrary.cs": playback,
            "Assets/Client/RidgeIssue.cs": playback,
            "Assets/Client/WatchReplayDiagnostics.cs": playback | {"WATCH_READBACK"},
            "Tools/Atlas/inspection/WatchSequence.cs": playback | {"WATCH_READBACK"} | atlas_sequence,
            "Native/PrivateMatch.c": {"Tools/test_compile.py", "Tools/test_watch.py", "Tools/test_stage_smoke.py"},
        }
        for path, checks_for_path in recording_paths.items():
            with self.subTest(path=path):
                plan = affected.selection([path], capabilities, catalogue)
                self.assertEqual(plan["area"], "codec")
                self.assertFalse(plan["unclassified"])
                self.assertLessEqual(common | checks_for_path, set(plan["checks"]))
                self.assertEqual("WATCH_READBACK" in checks_for_path, "WATCH_READBACK" in plan["checks"])
                self.assertNotIn("SIGHT_SHOT", plan["checks"])
                if path not in ("Assets/Core/MatchChain.cs", "Assets/Core/MatchPlayback.cs",
                                "Server/HostRecordings.cs", "Native/PrivateMatch.c"):
                    self.assertNotIn("ACTIVE_SCALE", plan["checks"])

        mixed = affected.selection([*recording_paths, "Tests/SCENARIOS.md"], capabilities, catalogue)
        self.assertEqual(mixed["areas"], ["codec", "guides"])
        self.assertFalse(mixed["unclassified"])
        self.assertEqual(len(mixed["checks"]), len(set(mixed["checks"])))
        self.assertLessEqual({"DUEL_MANAGED", "NETWORK", "SCALE", "SCALE_OPENING", "STANDARD"},
                             set(mixed["official"]))
        self.assertTrue(any("RidgeIssueTests" in obligation for obligation in mixed["followup"]))
        managed = affected.authorized_checks(mixed, catalogue, "local", allow_native=False)
        with_native = affected.authorized_checks(mixed, catalogue, "local", allow_native=True)
        self.assertLessEqual({"SCENARIO_LIMITS", "scenario-examples", "skill-shell", "WATCH_READBACK",
                              "ARCHIVE_ASYNC", "PACKET_CHANGES", "Tools/test_watch_stops.py"} |
                             watch_authority | atlas_sequence,
                             set(managed))
        self.assertNotIn("CHAIN_HOST", managed)
        self.assertIn("CHAIN_HOST", with_native)
        self.assertFalse(set(mixed["official"]).intersection(with_native))
        for changed, missing in (("Server/HostLibrary.cs", "CHAIN_HOST"),
                                 ("Server/HostLibrary.cs", "ARCHIVE_ASYNC"),
                                 ("Assets/Link/DuelSession.cs", "ARCHIVE_ASYNC"),
                                 ("Assets/Client/RidgeReplay.cs", "Tools/test_watch_stops.py"),
                                 ("Assets/Core/MatchIssue.cs", "ARCHIVE_ASYNC"),
                                 ("Assets/Core/MatchIssue.cs", "PACKET_CHANGES"),
                                 *(("Assets/Core/RidgeWatch.cs", key)
                                   for key in sorted(watch_authority | {"ARCHIVE_ASYNC"})),
                                 *(("Tools/Atlas/inspection/WatchSequence.cs", key)
                                   for key in sorted(atlas_sequence | {"WATCH_READBACK"}))):
            with self.subTest(changed=changed, missing=missing):
                with self.assertRaisesRegex(ValueError, f"Missing affected providers:.*{missing}"):
                    affected.selection([changed], capabilities,
                                       {key: row for key, row in catalogue.items() if key != missing})

    def test_csharp_producers_route_to_reviewed_providers(self):
        index = json.loads((ROOT / "Crossing/Tools/checkout_inventory.json").read_bytes())
        items = index["inventory"]
        native = {"CHAIN_HOST", "ESTUARY_HOST", "FRONTIER", "RECORDED_PAIR", "RIDGE_FOCUS", "ROLE_HOST",
                  "SAVE_HOST", "SITING_HOST", "TRAIL_HOST"}
        official = {"DUEL_MANAGED", "NETWORK", "SCALE"}
        lint = {"Tools/test_multiplayer.py"}
        plans = {
            "CoastExpedition": {
                "COAST_EXPEDITION", "COAST_OPENING", "DUEL_MANAGED", "RIDGE_FOCUS", "RIDGE_OPENINGS", "SITING_HOST",
            } | lint,
            "NetworkChecks": native | official | lint | {
                "COMBAT_WIRE", "CONTENTION_5", "CONTENTION_7", "HOST_CADENCE", "PACKET_CHANGES",
                "READINESS_CODEC", "REPORT_DEMAND", "RIDGE_MANAGED", "RIDGE_ROLES", "RIDGE_SCENARIOS", "ROLE_SURVEY",
                "ROSTER_WIRE", "SCENARIOS", "SIGHTING_GAP", "SIGHT_SHOT", "SURVEY_STORAGE", "WATCH_PRESSURE",
            },
            "ScenarioCase": {
                "COMBAT_ARCHIVE", "LEGAL_EXPLORE", "RIDGE_FOCUS", "RIDGE_ROLES", "ROSTER_AI_ORDERS",
                "SCENARIOS", "SCENARIO_LIMITS", "SITING_HOST", "SYNTHETIC_INPUT", "scenario-examples",
                "Tools/test_scenario.py",
            } | lint,
            "ScenarioCommand": {"scenario-examples", "ROSTER_TOOLS"} | lint,
        }
        for name, required in plans.items():
            path = f"Crossing/Tests/{name}.cs"
            with self.subTest(producer=name):
                plan = affected.selection([path], {}, items)
                self.assertEqual(plan["areas"], ["test sources"])
                self.assertFalse(plan["unclassified"])
                self.assertEqual(set(plan["checks"]), required)
                self.assertEqual(set(plan["official"]), required & official)
                if name == "ScenarioCase":
                    self.assertIn("fixture capture, promotion and comparison", " ".join(plan["followup"]))
                self.assertEqual(set(affected.authorized_checks(plan, items, "local", False)),
                                 required - native - official)
                self.assertEqual(set(affected.authorized_checks(plan, items, "local", True)),
                                 required - official)
                for missing in required:
                    with self.assertRaisesRegex(ValueError, f"Missing affected providers:.*{missing}"):
                        affected.selection([path], {}, {key: row for key, row in items.items() if key != missing})
        changed = [f"Crossing/Tests/{name}.cs" for name in plans]
        mixed = affected.selection([*changed, "Crossing/Tools/affected.py"], {}, items)
        expected = set().union(*plans.values(), {"Tools/test_checks.py", "Tools/test_affected.py", "Tools/test_scenario.py"})
        self.assertEqual(mixed["areas"], ["routing", "test sources"])
        self.assertEqual(mixed["checks"], [key for key in items if key in expected])
        self.assertFalse(mixed["unclassified"])
        unknown = affected.selection([*changed, "Tests/UnknownCase.cs"], {}, items)
        self.assertEqual(unknown["unclassified"], ["Tests/UnknownCase.cs"])
        self.assertEqual(set(unknown["checks"]), set().union(*plans.values(), {"Tools/test_scenario.py"}))
        self.assertIn("Trace consumers of unclassified inputs", " ".join(unknown["followup"]))
        index["managedRoutes"] = [row for row in index["managedRoutes"] if not row[3].endswith("/TransportChecks.cs")]
        with patch.object(affected.scenario, "scenario_source_index", return_value=json.dumps(index).encode()):
            with self.assertRaisesRegex(ValueError, "Unbound test helper consumer: Tests/TransportChecks.cs"):
                affected.selection(["Tests/NetworkChecks.cs", "Tests/TransportChecks.cs"], {}, items)

    def test_private_authority_is_outside_the_public_dispatch(self):
        with self.assertRaisesRegex(ValueError, "private"):
            affected.selection(["design/review/private/status.json"], {}, {})

    def test_shared_visual_inputs_reach_transitive_consumers(self):
        inventory = checks.inventory({"SCALE": dict(execution="managed")})
        for path, expected in (
                ("Tools/KitTransfer/Blender/atlas_metrics.py",
                 {"Tools/KitTransfer/Blender/test_atlas_metrics.py","Tools/KitTransfer/Blender/test_atlas_compare.py",
                  "Tools/KitTransfer/Blender/test_atlas_components.py"}),
                ("Tools/KitTransfer/Blender/atlas_stage.py",
                 {"Tools/KitTransfer/Blender/test_atlas_compare.py"}),
                ("Tools/Atlas/inspection/observations.py",{"Tools/Atlas/inspection/test_observations.py"}),
                ("Tools/Atlas/regions/atlas_regions.py",{"Tools/Atlas/regions/test_regions.py",
                                                       "Tools/Atlas/inspection/test_inspection.py"}),
                ("Tools/Atlas/evidence/revisions.py",{"Tools/Atlas/evidence/test_evidence.py"}),
                ("Assets/Walkers/Resources/WalkerPose.hlsl",{"Tools/KitTransfer/Blender/test_heavy_motion.py",
                    "Tools/test_walker_indirect.py","Tools/test_valley_variants.py","Tools/Atlas/library/test_uses.py"}),
                ("Assets/Valley/Resources/Valley/ValleyRiver.shader",{"Tools/test_valley_variants.py"})):
            with self.subTest(changed=path):
                result = affected.selection([path], {}, inventory)
                self.assertNotEqual(result["area"],"full")
                if path.startswith("Tools/Atlas/") or "Blender/" in path:
                    expected.update(("Tools/Atlas/test_cli.py","Tools/Atlas/evidence/test_revisions.py"))
                    self.assertNotIn("SCALE", result["checks"])
                self.assertLessEqual(expected, set(result["checks"]))
                for key in expected:
                    with self.assertRaisesRegex(ValueError,"Missing affected providers"):
                        affected.selection([path],{}, {k:v for k,v in inventory.items() if k!=key})
    def test_atlas_dispatch_and_heavy_stage_have_exact_routes(self):
        inventory = checks.inventory({"SCALE": dict(execution="managed")})
        cli = "Tools/Atlas/atlas_cli.py"
        components = "Tools/Atlas/library/components.py"
        evidence = "Tools/Atlas/evidence/atlas_evidence.py"
        heavy = "Tools/KitTransfer/Blender/heavy_stage.py"
        comparison = "Tools/KitTransfer/Blender/test_atlas_compare.py"
        base = {"Tools/Atlas/test_cli.py", "Tools/Atlas/evidence/test_revisions.py"}
        library = {"Tools/Atlas/library/test_components.py", "Tools/Atlas/library/test_uses.py"}
        for paths, expected in (
                ([cli], base | library),
                ([components], base | library),
                ([evidence], base | library | {"Tools/Atlas/evidence/test_evidence.py"}),
                ([heavy], base | {comparison}),
                ([comparison], base | {comparison}),
                ([cli, components, heavy, comparison], base | library | {comparison})):
            with self.subTest(paths=paths):
                plan = affected.selection(paths, {}, inventory)
                self.assertEqual(plan["area"], "visual")
                self.assertCountEqual(plan["checks"], expected)
                self.assertEqual(plan["unclassified"], [])
                self.assertEqual(checks.select(checks.options(["targeted", *plan["checks"]]), {}, inventory),
                                 plan["checks"])
                for provider in expected:
                    missing = {key: value for key, value in inventory.items() if key != provider}
                    with self.assertRaisesRegex(ValueError, "Missing affected providers"):
                        affected.selection(paths, {}, missing)

        new_adapter = "Tools/KitTransfer/Blender/unlisted.py"
        plan = affected.selection([heavy, new_adapter], {}, inventory)
        self.assertEqual(plan["areas"], ["boundary", "visual"])
        self.assertEqual(plan["unclassified"], [new_adapter])
        self.assertEqual(set(plan["checks"]), base | {comparison, "Tools/KitTransfer/test_source_rights.py",
                                                      "Tools/KitTransfer/test_transfer.py"})
        new_library_source = "Tools/Atlas/library/unlisted.py"
        plan = affected.selection([components, new_library_source], {}, inventory)
        self.assertEqual(plan["areas"], ["boundary", "visual"])
        self.assertEqual(plan["unclassified"], [new_library_source])
        self.assertCountEqual(plan["checks"], base | library)
        lod = affected.selection(["Tools/lod.py"], {}, inventory)
        self.assertEqual(lod["area"], "visual")
        self.assertEqual(set(lod["checks"]), base | {"Tools/test_lod.py", "Tools/Atlas/inspection/test_lod_views.py"})

    def test_mixed_skill_code_and_guides_select_every_owner_once(self):
        inventory = checks.inventory({})
        edition = ".agents/skills/crossing-atlas-edition/scripts/"
        release_tools = ".agents/skills/crossing-release/scripts/"
        edition_source = edition + "check_edition.py"
        edition_provider = edition + "test_edition.py"
        standalone = affected.selection([edition_source], {}, inventory)
        self.assertEqual(standalone["checks"], [edition_provider])
        self.assertEqual(standalone["unclassified"], [])
        self.assertEqual(checks.select(checks.options(["targeted", edition_provider]), {}, inventory),
                         standalone["checks"])
        paths = [edition_source, release_tools + "release.py",
                 release_tools + "test_release.py", "Crossing/Tests/SCENARIOS.md"]
        expected = {edition_provider, release_tools + "test_release.py",
                    "skill-shell", "Tools/test_workflow.py"}
        for changed in (paths, paths[::-1]):
            plan = affected.selection(changed, {}, inventory)
            self.assertEqual(plan["areas"], ["guides", "skill tools"])
            self.assertEqual(plan["checks"], [key for key in inventory if key in expected])
            self.assertEqual(plan["official"], [])
            self.assertEqual(plan["unclassified"], [])
        inventory.pop(edition_provider)
        with self.assertRaisesRegex(ValueError, "test_edition.py"):
            affected.selection(paths, {}, inventory)


class WarmInputs(unittest.TestCase):
    key = "Tools/scenario_examples.sh"

    def setUp(self):
        self.base = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.root = self.base / "checkout"
        self.root.mkdir(mode=0o700)
        private = self.base / "Quixel"
        private.mkdir(mode=0o700)
        self.enterContext(patch.object(workspace.source_rights, "PRIVATE", private))
        self.source = Example(private)
        self.source.bind(self.enterContext(ExitStack()))
        self.write(workspace.source_rights.PRODUCT_KEY, self.source.project.read_bytes())
        self.write(self.source.key, self.source.permitted)
        self.write(affected.VERIFIER, (ROOT / affected.VERIFIER).read_bytes())
        self.registry = self.write("Crossing/Diagnostics/registry.json",
                                   (ROOT / "Crossing/Diagnostics/registry.json").read_bytes())
        self.script = self.write("Crossing/" + self.key, (ROOT / "Crossing" / self.key).read_bytes())
        self.prose = self.write("Crossing/Tests/SCENARIOS.md", b"# Instructions\n")
        self.enterContext(patch.object(affected, "PROJECT", self.root / "Crossing"))
        self.first = self.plan()
        self.prior = self.base / "result"
        self.prior.mkdir()
        self.assertEqual(self.syntax(self.first, self.prior), 0)
        self.assertEqual(self.retry()["matches"][self.key]["decision"], "reprocessed")

    def write(self, name, content):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(content)
        return path

    def plan(self):
        info = self.root.stat()
        seal = dict(version=1, revision="c"*40, path=str(self.root), device=info.st_dev, inode=info.st_ino,
                    files=workspace.files(self.root), executables=[], privateSources=workspace.source_rights.inventory_id())
        checks.atomic(self.root / workspace.SEAL, seal)
        identity, sealed = affected.verified_source()
        plan = dict(profile="targeted", purpose="local", selected=[self.key], workspace=identity,
                    timeout=30, inventory={self.key: dict(provider="shell")})
        plan["dependencies"] = affected.dependencies(plan, sealed, None)
        return plan

    def syntax(self, plan, folder):
        return self.provider(plan, folder, "syntax")

    def provider(self, plan, folder, kind):
        # Run the actual parser or Python provider. Never execute the shell input.
        with patch.object(checks, "PROJECT", self.root / "Crossing"):
            (key, argv, _), = checks.independent(plan)
        if kind == "syntax":
            self.assertEqual(argv[:2], ["bash", "-n"])
        else:
            project = self.root / "Crossing"
            self.assertEqual(argv[-2:], ["_unit", project / key])
            argv = fixture_unit(project, project / key, synthetic_seal=True)
        output = folder / (kind + ".log")
        with output.open("xb") as log:
            status = subprocess.run(argv, stdout=log, stderr=log, timeout=10).returncode
        rows = {key: dict(status=status, evidence=str(output), log=workspace.sha(output), cause=kind)}
        checks.atomic(folder / "plan.json", plan)
        checks.atomic(folder / "results.json", rows)
        return checks.summarize(folder, plan, [key], rows, time.monotonic())

    def retry(self):
        return affected.reuse(self.prior, self.plan())

    def test_changed_fixture_runs_again_and_rejects_bad_command(self):
        self.prose.write_text("# Different instructions\n")
        current = self.plan()
        out = self.base / "warm"
        opts = checks.options(["targeted", self.key, "--reuse", str(self.prior), "--out", str(out)])
        current["reuse"] = affected.reuse(self.prior, current)
        self.assertEqual(current["reuse"]["run"], {})
        self.assertEqual(checks.dispatch(opts, current), 0)
        self.assertEqual(checks.runner.read(out / "summary.json")["reprocessed"], 1)
        self.script.write_text("if then\n")
        with self.assertRaisesRegex(ValueError, "Staged input changed"):
            affected.verified_source()
        changed = self.plan()
        self.assertEqual(affected.reuse(out, changed)["run"], {self.key: "inputs changed"})
        retry = self.base / "retry"
        retry.mkdir()
        self.assertEqual(self.syntax(changed, retry), 1)
        self.assertEqual(affected.reuse(retry, changed)["run"], {self.key: "previous failure"})

    def assert_relabelled_failure_rejected(self, plan, kind):
        key, = plan["selected"]
        failed = self.base / (kind + "-failed")
        failed.mkdir()
        self.assertEqual(self.provider(plan, failed, kind), 1)
        self.assertEqual(affected.reuse(failed, plan)["run"], {key: "previous failure"})
        rows = checks.runner.read(failed / "results.json")
        output = Path(rows[key]["evidence"])
        self.assertIn("syntax error" if kind == "syntax" else "FAILED (failures=1)", output.read_text())
        rows[key]["status"] = 0
        # A mutable summary can agree with a forged status, even if the
        # original diagnostic has been erased and every digest refreshed.
        for erase in (False, True):
            with self.subTest(kind=kind, erase=erase):
                if erase:
                    output.write_bytes(b"")
                    rows[key]["log"] = workspace.sha(output)
                checks.atomic(failed / "results.json", rows)
                checks.summarize(failed, plan, [key], rows, time.monotonic())
                retry = affected.reuse(failed, plan)
                self.assertNotIn(key, retry["matches"])
                self.assertIn(key, retry["run"])

    def test_forged_success_cannot_hide_parser_failure(self):
        self.script.write_text("if then\n")
        self.assert_relabelled_failure_rejected(self.plan(), "syntax")

    def test_mutable_python_results_require_fresh_provider(self):
        for kind, key in (("render", "Tools/test_lod.py"), ("source", "Tools/test_multiplayer.py")):
            for value in (1, 2):
                source = ("import unittest\nclass Case(unittest.TestCase):\n"
                          f"    def test_extent(self): self.assertEqual(1, {value})\n")
                self.write("Crossing/" + key, source.encode())
                plan = dict(self.plan(), selected=[key], inventory={key: dict(provider="python")})
                _, seal = affected.verified_source()
                plan["dependencies"] = affected.dependencies(plan, seal, None)
                self.assertEqual(plan["dependencies"][key]["kind"], kind)
                if value == 1:
                    good = self.base / (kind + "-good")
                    good.mkdir()
                    self.assertEqual(self.provider(plan, good, kind), 0)
                    self.assertIn(key, affected.reuse(good, plan)["run"])
                else:
                    self.assert_relabelled_failure_rejected(plan, kind)

    def test_stale_python_provider_refuses_before_execution(self):
        key = "Tools/test_lod.py"
        provider = self.write("Crossing/" + key, b"import unittest\n")
        plan = dict(self.plan(), selected=[key], inventory={key: dict(provider="python")})
        provider.write_text("print('stale provider entered')\n")
        with self.assertRaisesRegex(ValueError, "Staged input changed"):
            affected.verified_source()
        folder = self.base / "stale-provider"
        folder.mkdir()
        self.assertEqual(self.provider(plan, folder, "render"), 1)
        log = (folder / "render.log").read_text()
        self.assertIn("Changed or undeclared sealed check", log)
        self.assertNotIn("stale provider entered", log)

    def test_approval_renewal_revocation_and_missing_product(self):
        app = self.base / release.APP
        data = app / "Contents/Resources/Data/resources.assets"
        data.parent.mkdir(parents=True)
        data.write_bytes(self.source.permitted)
        files, original = release.product_files(app)
        # Independently check the three authored vertices in the packaged derivative.
        rows = dict(line.strip().split(" = ") for line in self.source.mesh.read_text().splitlines() if " = " in line)
        points = ast.literal_eval(rows["point3f[] points"])
        triangle = ast.literal_eval(rows["int[] faceVertexIndices"])
        self.assertEqual(list(struct.iter_unpack("<3f",data.read_bytes())), [points[i] for i in triangle])
        self.assertEqual(files[data.relative_to(app).as_posix()][2],
                         affected.verified_source()[1]["files"][self.source.key])
        data.write_bytes(self.source.permitted + self.source.image.read_bytes())
        with self.assertRaisesRegex(ValueError, "Extractable"):
            release.product_files(app)
        data.write_bytes(self.source.permitted)
        self.source.review.write_text(json.dumps(self.source.approval | dict(reviewer="second")))
        with self.assertRaisesRegex(ValueError, "private source"):
            affected.verified_source()
        self.assertNotEqual(original, release.product_files(app)[1])
        self.assertEqual(self.retry()["run"], {self.key: "inputs changed"})
        for decision in ("held", "revoked"):
            self.source.review.write_text(json.dumps(self.source.approval | dict(decision=decision)))
            with self.subTest(decision=decision), self.assertRaisesRegex(ValueError, "private source"):
                affected.verified_source()
            with self.assertRaisesRegex(ValueError, "private source"):
                release.product_files(app)
        self.source.review.write_text(json.dumps(self.source.approval))
        self.assertEqual(self.retry()["run"], {})
        (self.root / self.source.key).unlink()
        with self.assertRaisesRegex(ValueError, "product"):
            self.plan()

    def test_same_bytes_in_another_workspace_and_unrelated_acquisition(self):
        (self.source.root.parent/"6573ca9b-1c45-42f9-83f2-19ec389adea6").mkdir(mode=0o700)
        self.assertEqual(affected.workspace_id(),self.first["workspace"])
        self.assertEqual(self.retry()["run"],{})
        self.root=shutil.copytree(self.root,self.base/"second")
        with patch.object(affected,"PROJECT",self.root/"Crossing"):
            with self.assertRaisesRegex(ValueError,"workspace"):
                affected.verified_source()  # copied seal is still pinned to the original
            self.assertEqual(self.retry()["run"],{self.key:"inputs changed"})

    def test_relabelled_provider_cannot_reuse_a_matching_digest(self):
        plan = dict(self.first, inventory={self.key:dict(provider="python")})
        checks.atomic(self.prior/"plan.json",plan)
        summary = checks.runner.read(self.prior/"summary.json")
        checks.atomic(self.prior/"summary.json",summary | dict(plan=workspace.sha(self.prior/"plan.json")))
        with self.assertRaisesRegex(ValueError,"provider"):
            self.retry()

    def test_independent_readers_refuse_interrupted_evidence_then_recover(self):
        # Both readers hold the owned seal together, each rechecking current
        # grants, files and retained output independently. No shared verdict.
        ready = threading.Barrier(2)
        def read():
            with workspace.lease(self.root, None, read_only=True):
                ready.wait(timeout=10)
                stamp, seal = affected.verified_source()
                plan = dict(self.first,workspace=stamp)
                plan["dependencies"] = affected.dependencies(plan,seal,None)
                return affected.reuse(self.prior,plan)
        with ThreadPoolExecutor(max_workers=2) as pool:
            jobs = [pool.submit(read) for _ in range(2)]
            first,second = [job.result() for job in jobs]
        self.assertEqual(first,second)
        self.assertEqual(first["matches"][self.key]["decision"],"reprocessed")
        summary = self.prior/"summary.json"
        saved = summary.read_bytes()
        checks.atomic(summary,checks.runner.read(summary) | dict(complete=False))
        with self.assertRaisesRegex(ValueError,"Incomplete"):
            self.retry()
        summary.write_bytes(saved)
        self.assertEqual(first,self.retry())

    def test_protected_inputs_cannot_disappear_or_change_behind_a_warm_key(self):
        _, seal = affected.verified_source()
        with self.assertRaisesRegex(ValueError, "approval"):
            affected.dependencies(self.first, dict(seal, privateSources=None), None)
        manifest = self.source.project.read_bytes()
        product = json.loads(manifest)
        product["protected"]["pilot"]["status"] = "held"
        self.source.project.write_text(json.dumps(product))
        with self.source.reviewed(), self.assertRaisesRegex(ValueError, "Held"):
            affected.verified_source()
        self.source.project.write_bytes(manifest)
        self.assertEqual(self.retry()["run"], {})
        self.source.image.write_bytes(b"not the reviewed texture")
        with self.assertRaisesRegex(ValueError, "private source"):
            affected.verified_source()

    def test_managed_selectors_and_approval_scope_are_bound_but_prose_is_not(self):
        suite = dict(key="SIGHT_SHOT", host=False, execution="managed", recording="Managed",
                     capabilities=["combat", "interface"])
        names, tags = checks.coverage_registry.selectors([suite])
        key = suite["key"]
        target = str(affected.PROJECT / "Tests/bin/Checks.dll")
        build = dict(source=dict(profile=dict(TargetPath=target), files={}), outputs={})
        plan = dict(self.first, inventory={key: dict(suite, provider=names[key]["execution"])},
                    capabilities=tags, selected=[key])
        def inputs(**changes):
            _, seal = affected.verified_source()
            return affected.dependencies(plan | changes, seal, build)[key]["inputs"]
        with patch.dict(os.environ, MERIDIAN_CONTENTION=""), \
                patch.object(checks.scenario.managed.toolchain, "resolve", return_value=dict(versions={})):
            original = inputs()
            self.assertNotEqual(original, inputs(capabilities=tags | {"combat": []}))
            self.assertNotEqual(original, inputs(purpose="official", releaseSource="a"*64))
            self.prose.write_text("# Different instructions\n")
            self.plan()
            self.assertEqual(original, inputs())
            self.source.review.write_text(json.dumps(self.source.approval | dict(reviewer="second")))
            self.plan()
            self.assertNotEqual(original, inputs())

        self.assertTrue(affected.managed_scope(plan))
        mixed = dict(plan, selected=[key, self.key], inventory=plan["inventory"] | self.first["inventory"])
        self.assertFalse(affected.managed_scope(mixed))
        auxiliary = "Tools/test_multiplayer.py"
        mixed = dict(plan, selected=[key, auxiliary], inventory=plan["inventory"] | {auxiliary: dict(provider="python")})
        self.assertFalse(affected.managed_scope(mixed))
        self.assertTrue(affected.managed_scope(mixed, {auxiliary}))
        self.assertFalse(affected.managed_scope(dict(mixed, selected=[auxiliary]), {auxiliary}))
        self.assertFalse(affected.managed_scope(dict(plan, purpose="official")))

        consumed = self.write("Crossing/Assets/Valley/Patrol.asset", b"mesh")
        actual = {consumed.relative_to(self.root).as_posix(): workspace.sha(consumed)}
        admission = {self.registry.relative_to(self.root).as_posix(): workspace.sha(self.registry)}
        graph_key = "Crossing/Assets/Resources/RidgeTrace.vfx"
        graph = self.write(graph_key, b"projection-only bytes")
        graph_observed = {graph_key: workspace.sha(graph)}
        projection_seal = dict(files=admission | graph_observed, executables=[])
        bind = affected.scenario.projections.verify_sealed_inputs
        bind(self.root, projection_seal, admission | graph_observed)
        with self.assertRaisesRegex(ValueError, "undeclared projection input"):
            bind(self.root, dict(projection_seal, files=admission), graph_observed)
        graph.write_bytes(b"changed but still parseable projection")
        with self.assertRaisesRegex(ValueError, "Changed or undeclared projection input"):
            bind(self.root, projection_seal, {graph_key: workspace.sha(graph)})
        graph.write_bytes(b"projection-only bytes")
        graph.chmod(0o700)
        with self.assertRaisesRegex(ValueError, "Changed or undeclared projection input"):
            bind(self.root, projection_seal, graph_observed)
        with patch.object(affected.scenario.projections, "patrol_inputs", return_value=[consumed]):
            # Only bytes used by this operation are reread at its boundary.
            (self.root / self.source.key).unlink()
            affected.recheck_managed_inputs(actual, admission)
            self.registry.write_bytes(b"changed checked input")
            with self.assertRaisesRegex(ValueError, "Changed managed input"):
                affected.recheck_managed_inputs(actual, admission)
            self.registry.write_bytes((ROOT / "Crossing/Diagnostics/registry.json").read_bytes())
            consumed.write_bytes(b"changed mesh")
            with self.assertRaisesRegex(ValueError, "Changed managed input"):
                affected.recheck_managed_inputs(actual, admission)

        python = self.write("Crossing/Tools/multiplayer.py", b"# imported reader\n")
        editor = self.write("Crossing/Assets/Editor/Example.cs", b"class Example {}\n")
        observed = {path.relative_to(self.root).as_posix(): workspace.sha(path) for path in (python, editor)}
        seal = dict(observed)
        checks.atomic(self.root / workspace.SEAL, dict(path=str(self.root), files=seal))
        with patch.object(workspace, "lease", side_effect=lambda *args, **kwargs: nullcontext(
                dict(files=seal, executables=[]))), \
                patch.object(affected.workspace_lifecycle, "check_seal"):
            identity = affected.verified_python_source(observed)
            for path in (python, editor):
                prior = path.read_bytes()
                path.write_bytes(prior + b" ")
                with self.assertRaisesRegex(ValueError, f"Changed scoped Python input .*{path.name}"):
                    affected.verified_python_source(observed, identity=identity)
                path.write_bytes(prior)
            self.assertEqual(affected.verified_python_source(observed, identity=identity), identity)

            key = "Tools/test_multiplayer.py"
            added = editor.with_name("ArrivesAfterWorker.cs")
            for change in (None, python, editor, added):
                out = self.base / (change.name if change else "accepted")
                opts = checks.options(["targeted", key, "--out", str(out)])
                opts.python_source = {}
                plan = dict(selected=[key], inventory={key: dict(provider="python")}, workspace=identity,
                            scopedPython=[key], sourceScope="python")

                def worker(_, plan, folder, order, suites, results):
                    results[key] = dict(status=0, python=dict(inputs=observed))
                    checks.atomic(folder / "results.json", results)
                    if change == added:
                        change.write_text("class ArrivesAfterWorker {}\n")
                    elif change:
                        change.write_bytes(change.read_bytes() + b" ")

                with patch.object(checks, "execute_plan", side_effect=worker), \
                        patch.object(affected, "workspace_id", side_effect=AssertionError("full source scan")):
                    if change == added:
                        with self.assertRaisesRegex(ValueError, "Changed scoped multiplayer source membership"):
                            checks.dispatch(opts, plan)
                        added.unlink()
                    elif change:
                        prior = change.read_bytes()
                        with self.assertRaisesRegex(ValueError, "Changed scoped Python input"):
                            checks.dispatch(opts, plan)
                        change.write_bytes(prior)
                    else:
                        self.assertEqual(checks.dispatch(opts, plan), 0)
                summary = checks.runner.read(out / "summary.json")
                self.assertIs(summary["complete"], change is None)

    def test_registry_and_selector_changes_cannot_preserve_the_verdict(self):
        registry = checks.coverage_registry
        suite = dict(key="SIGHT_SHOT", host=False, execution="managed", recording="Managed",
                     capabilities=["combat", "interface"])
        self.assertEqual(registry.selectors([suite])[1]["combat"], ["SIGHT_SHOT"])
        original = self.registry.read_bytes()
        altered = json.loads(original)
        altered["unrelated"] = altered.pop("combat")
        self.registry.write_text(json.dumps(altered))
        self.assertEqual(self.retry()["run"], {self.key: "inputs changed"})
        with patch.object(registry, "REGISTRY", json.loads(self.registry.read_bytes())), \
                self.assertRaisesRegex(ValueError, "combat"):
            registry.selectors([suite])
        self.registry.write_bytes(original)
        self.assertEqual(self.retry()["run"], {})
        for key in (RELEASE, "Crossing/Tests/test_case.json", "Crossing/Tools/test_fixture.json"):
            with self.subTest(input=key):
                path = self.write(key, b"{}")
                self.assertEqual(self.retry()["run"], {self.key: "inputs changed"})
                path.unlink()


if __name__ == "__main__":
    unittest.main()

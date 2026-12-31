"""Convert explicitly identified, zero-live-out preparation factories or prefixes.

The original source must match exactly. All existing callers and suffix
assertions remain untouched. This only edits source and catalogue declarations;
the existing fixture prepare/verify/compare workflow must qualify the result.
After production exports a verified opening, retireOpening plans remove the
exact provisional author, replace its registry entry, and carry the exported
data into the existing four-file fixture. Regeneration and comparison remain
mandatory before accepting the change.
"""
import argparse
import difflib
import hashlib
import json
from pathlib import Path
import re


IDENTIFIER = re.compile(r"[A-Za-z_][A-Za-z_0-9]*")
RECIPE = re.compile(r"[a-z0-9]+(?:-[a-z0-9]+)*")
MARKER = "                return recipes;\n"


def one(text, old, new):
    if text.count(old) != 1:
        raise ValueError("Expected exactly one unchanged source anchor")
    return text.replace(old, new, 1)


def convert(source, registry, catalogue, plan):
    """Pure transformation, refusing unknown/conflicting or changed inputs."""
    method, recipe = plan["method"], plan["recipe"]
    if not IDENTIFIER.fullmatch(method) or not RECIPE.fullmatch(recipe):
        raise ValueError("Invalid method or recipe identifier")
    old = plan["original"]
    author = "Author" + method
    mode = plan.get("mode", "factory")
    retire = plan.get("retireOpening", False)
    if type(retire) is not bool or plan.get("authority"):
        raise ValueError("Only actual original capture followed by data-backed retirement is supported")
    if mode == "factory":
        header = f"        private static Duel {method}() =>\n"
        if not old.startswith(header) or not old.endswith(";\n"):
            raise ValueError("Only explicitly reviewed expression-bodied Duel factories are supported")
        # Copy the entire reviewed original expression, including spacing.
        new = f"        internal static Duel {author}() =>\n" + old.removeprefix(header)
        new += f"\n        private static Duel {method}() =>\n"
        new += f'            Scenario.Situation.LoadPreparation("{recipe}");\n'
        retired = header + f'            Scenario.Situation.LoadOpening("{recipe}");\n'
    elif mode == "prefix":
        # This deliberately accepts just one ordinary local Duel assignment.
        # No syntax guessing, implicit branch movement or inferred live-outs.
        # The unchanged suffix is compiled with the replacement local in scope.
        game = plan["game"]
        if not IDENTIFIER.fullmatch(game):
            raise ValueError("Invalid prepared game local")
        header = next((f"        {access} static void {method}()\n        {{\n"
                       for access in ("private", "internal")
                       if old.startswith(f"        {access} static void {method}()\n        {{\n")), None)
        if header is None:
            raise ValueError("Only explicit parameterless void test methods are supported")
        prefix = old.removeprefix(header)
        # Accept multiline argument lists and leading comments, not nested
        # statement blocks, additional locals, assertions or expression lambdas.
        lines = prefix.splitlines(keepends=True)
        body = "".join(line for line in lines if not line.lstrip().startswith("//"))
        pattern = rf"            (?:var|Duel) {re.escape(game)}\s*= [^;{{}}]+;\n"
        if not re.fullmatch(pattern, body) or "=>" in body:
            raise ValueError("Only a single ordinary Duel initialization is supported")
        new = (f"        internal static Duel {author}()\n        {{\n" + prefix
               + f"            return {game};\n        }}\n\n" + header
               + f'            var {game} = Scenario.Situation.LoadPreparation("{recipe}");\n')
        comments = "".join(line for line in lines if line.lstrip().startswith("//"))
        retired = header + comments + f'            var {game} = Scenario.Situation.LoadOpening("{recipe}");\n'
    else:
        raise ValueError("Unknown conversion mode")
    if not retire and (author in source or json.dumps(recipe) in registry):
        raise ValueError("Conflicting recipe or author")
    cases = plan["cases"]
    if not cases or len(set(cases)) != len(cases):
        raise ValueError("Unknown or duplicate cases")
    if retire:
        actual = {key for key, ids in catalogue["cases"].items() if recipe in ids}
        if actual != set(cases) or any(catalogue["cases"][key] != [recipe] for key in cases):
            raise ValueError("Retiring recipe has changed or shared case membership")
    elif any(key in catalogue["cases"] for key in cases):
        raise ValueError("Previously bound case")
    if catalogue["version"] != 1:
        raise ValueError("Unknown catalogue version")
    if not plan.get("boundary") or not plan.get("predicate"):
        raise ValueError("An independent boundary predicate and description are required")
    count, history = plan.get("historyInputs"), plan.get("verifyHistory")
    if (count is None) != (history is None) or (count is not None and (type(count) is not int or count < 0)):
        raise ValueError("History cursor and independent proof must be paired")
    if history is not None and not IDENTIFIER.fullmatch(history):
        raise ValueError("Invalid history proof identifier")
    registration = (
        f'                recipes.Add("{recipe}", DefinePreparation(DuelChecks.{author},\n'
        f'                    {json.dumps(plan["boundary"])},\n'
        f'                    {plan["predicate"]}'
    )
    if history is not None:
        registration += f", historyInputs:{count}, verifyHistory:DuelChecks.{history}"
    registration += "));\n"
    if retire:
        if count != 2 or history != "VerifyPairedReadyHistory":
            raise ValueError("Only exact ordinary paired Ready openings can be retired")
        data = (f'                recipes.Add("{recipe}", DefineOpening("{recipe}",\n'
                f'                    {json.dumps(plan["boundary"])},\n'
                f'                    {plan["predicate"]}));\n')
        return one(source, new, retired), one(registry, registration, data), catalogue
    updated = one(source, old, new)
    registry = one(registry, MARKER, registration + MARKER)
    cases_updated = dict(catalogue["cases"])
    cases_updated.update({key: [recipe] for key in cases})
    return updated, registry, {**catalogue, "cases": dict(sorted(cases_updated.items()))}


def batch(project, plans):
    """Validate every conversion against one source snapshot before any write."""
    if not isinstance(plans, list) or not plans:
        raise ValueError("Expected a nonempty list of reviewed conversion plans")
    registry_path = project / "Tests/ScenarioSaved.cs"
    catalogue_path = project / "Tests/Fixtures/Situations/catalogue.json"
    original = {registry_path: registry_path.read_text(), catalogue_path: catalogue_path.read_text()}
    changed = dict(original)
    catalogue = json.loads(original[catalogue_path])
    for plan in plans:
        source_name = plan["source"]
        if (Path(source_name).name != source_name or not source_name.endswith(".cs")
                or source_name == registry_path.name):
            raise ValueError("Source must name one individual Tests C# file")
        path = project / "Tests" / source_name
        if path not in original:
            original[path] = changed[path] = path.read_text()
        if plan.get("retireOpening"):
            if not RECIPE.fullmatch(plan["recipe"]):
                raise ValueError("Invalid retired recipe identifier")
            if "private static Recipe DefineOpening(" not in changed[registry_path]:
                raise ValueError("Data-backed opening support is not implemented in this checkout")
            folder = catalogue_path.parent / plan["recipe"]
            input_path = folder / "inputs.json"
            export_path = Path(plan["openingInput"])
            if not export_path.is_absolute() or export_path == input_path or input_path in original:
                raise ValueError("Use one separate verified opening export per fixture")
            exported = export_path.read_text()
            spec = json.loads(exported)
            digest = hashlib.sha256((folder / "original.rcm").read_bytes()).hexdigest().upper()
            if spec.get("Format") != 1 or spec.get("CapturedArchiveSha256") != digest:
                raise ValueError("Opening export does not identify the exact original capture")
            # The compiled exporter proves state; regeneration verifies the
            # new four-file bundle. Python checks input identity only.
            original[input_path] = input_path.read_text()
            changed[input_path] = exported
        source, registry, catalogue = convert(changed[path], changed[registry_path], catalogue, plan)
        changed[path], changed[registry_path] = source, registry
    changed[catalogue_path] = json.dumps(catalogue, indent=2, sort_keys=True) + "\n"
    return original, changed


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("plan", type=Path, help="one reviewed plan or a JSON array of plans")
    parser.add_argument("--apply", action="store_true", help="write the reviewed changes (default: show diff)")
    args = parser.parse_args()
    project = Path(__file__).resolve().parent.parent
    plan = json.loads(args.plan.read_text())
    before, after = batch(project, plan if isinstance(plan, list) else [plan])
    if args.apply:
        # All validation succeeds before a single change. Recheck the same
        # original source snapshot immediately before writing.
        for path, text in before.items():
            if path.read_text() != text:
                raise ValueError(f"Concurrent source change: {path}")
    for path, text in before.items():
        if args.apply:
            if text != after[path]:
                path.write_text(after[path])
        else:
            print("".join(difflib.unified_diff(text.splitlines(True), after[path].splitlines(True),
                                              fromfile=str(path), tofile=str(path))), end="")


if __name__ == "__main__":
    main()

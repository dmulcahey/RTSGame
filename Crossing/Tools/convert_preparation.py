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


SCALAR_TYPE = re.compile(r"(?:[A-Za-z_]\w*)(?:\.[A-Za-z_]\w*)*")
PROPERTY = re.compile(r"[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*")
LITERAL = re.compile(r"(?:true|false|null|-?\d+[uUlL]*|[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)+)")


def split_fields(text):
    """Split immediate named value-tuple/anonymous fields, not nested fields."""
    depth, start, result = 0, 0, []
    for i, ch in enumerate(text):
        if ch in "({":
            depth += 1
        elif ch in ")}":
            depth -= 1
            if depth < 0:
                raise ValueError("Unbalanced compiler projection")
        elif ch == "," and depth == 0:
            result.append(text[start:i].strip())
            start = i + 1
    if depth:
        raise ValueError("Unbalanced compiler projection")
    result.append(text[start:].strip())
    return result


def typed_binding(expression, names, game):
    """Only direct captured fields, structural projection and immutable rules."""
    if expression == game + ".Config":
        return []
    match = re.fullmatch(r"values\.([A-Za-z_]\w*)", expression)
    if match:
        if match[1] not in names:
            raise ValueError("Projection references uncaptured field")
        return [match[1]]
    if expression.startswith("(") and expression.endswith(")"):
        body, separator = expression[1:-1], ":"
        min_fields = 2
    elif expression.startswith("new {") and expression.endswith("}"):
        body, separator = expression[5:-1], "="
        min_fields = 1
    else:
        raise ValueError("Unsupported compiler binding")
    fields = split_fields(body)
    if len(fields) < min_fields:
        raise ValueError("Incomplete compiler projection")
    used, labels = [], set()
    for field in fields:
        label, sep, value = field.partition(separator)
        label = label.strip()
        if not sep or not IDENTIFIER.fullmatch(label) or label in labels:
            raise ValueError("Invalid compiler projection field")
        labels.add(label)
        used += typed_binding(value.strip(), names, game)
    return used


def compiler_timeline(source, registry, catalogue, plan, *, retire=False):
    """Install/retire compiler-described preparation cuts; the unchanged
    suffix compiles with exact typed projections. Unknown variants remain
    ordinary original code until a complete caller-domain proof is supplied."""
    method, game, declaring = (plan[k] for k in ("method", "gameLocal", "declaringType"))
    if not IDENTIFIER.fullmatch(method) or not IDENTIFIER.fullmatch(game) or not SCALAR_TYPE.fullmatch(declaring):
        raise ValueError("Invalid compiler method owner")
    original, header = (plan[k] for k in ("exactOriginal", "exactHeader"))
    if (not original.startswith(header) or not original.endswith(";\n") or
            sha256(original.encode()).lower() != plan["prefixSha256"].lower()):
        raise ValueError("Changed compiler prefix digest")
    parameters, variants, outputs, bindings = (plan[k] for k in ("parameters", "variants", "outputs", "bindings"))
    params = [row["name"] for row in parameters]
    types = [row["type"] for row in parameters]
    if (len(set(params)) != len(params) or game in params or "values" in params or
            not all(IDENTIFIER.fullmatch(n) for n in params) or not all(SCALAR_TYPE.fullmatch(t) for t in types)):
        raise ValueError("Unsupported compiler parameters")
    signature = ", ".join(f"{t} {n}" for t,n in zip(types,params,strict=True))
    if not re.fullmatch(r"\s*(?:private|internal|public)\s+static\s+void\s+" + re.escape(method) +
                        r"\s*\(\s*" + r"\s*,\s*".join(re.escape(t) + r"\s+" + re.escape(n)
                                                        for t,n in zip(types,params,strict=True)) +
                        r"\s*\)\s*\{\s*", header):
        raise ValueError("Header disagrees with compiler parameters")
    recipes = [row["recipe"] for row in variants]
    args = [tuple(row["args"]) for row in variants]
    if (not variants or catalogue["version"] != 1 or len(set(recipes)) != len(recipes) or
            not all(RECIPE.fullmatch(r) for r in recipes) or len(set(args)) != len(args) or
            any(len(a) != len(params) or not all(LITERAL.fullmatch(v) for v in a) for a in args)):
        raise ValueError("Invalid compiler variant mapping")
    for row in variants:
        cases = row["cases"]
        if not cases or len(set(cases)) != len(cases) or not all("." in k for k in cases):
            raise ValueError("Invalid compiler case ownership")
        if not row.get("originalRoot") or not row.get("originalPredicate"):
            raise ValueError("Missing frozen original predicate")
    names = [o["name"] for o in outputs]
    if (len(set(names)) != len(names) or not all(IDENTIFIER.fullmatch(n) for n in names) or
            not all(SCALAR_TYPE.fullmatch(o["type"]) and PROPERTY.fullmatch(o["expression"]) for o in outputs)):
        raise ValueError("Unsupported typed compiler output")
    used, locals_, rebuilt = [], {game,"values","__preparedRecipe",*params}, []
    for binding in bindings:
        local, expression = binding["local"], binding["expression"]
        if local in locals_ or not IDENTIFIER.fullmatch(local):
            raise ValueError("Conflicting compiler reconstruction")
        locals_.add(local)
        used += typed_binding(expression, names, game)
        rebuilt.append(f"            var {local}={expression};\n")
    if set(used) != set(names) or len(used) != len(names):
        raise ValueError("Missing or repeated captured output binding")
    typ, author = method + "Outputs", "Author" + method
    owner = "global::" + declaring
    declaration = (f"        internal sealed record {typ}(" +
                   ", ".join(o["type"] + " " + o["name"] for o in outputs) + ");\n\n")
    setup = (f"        internal static (Duel Game,{typ} Outputs) {author}({signature})\n        {{\n" +
             original.removeprefix(header) + f"            return ({game},new {typ}(" +
             ",".join(o["expression"] for o in outputs) + "));\n        }\n\n")

    def wrapper(selected, *, fallback):
        chosen = [row for row in variants if row["recipe"] in selected]
        if not chosen:
            return header + original.removeprefix(header)
        if not params:
            if len(chosen) != 1:
                raise ValueError("Parameterless method has ambiguous variants")
            return (header + f'            var ({game},values)=Scenario.Situation.LoadTimeline<{typ}>("{chosen[0]["recipe"]}");\n' +
                    "".join(rebuilt))
        key = params[0] if len(params) == 1 else "(" + ",".join(params) + ")"
        arms = []
        for row in chosen:
            pattern = row["args"][0] if len(params)==1 else "(" + ",".join(row["args"]) + ")"
            arms.append(f'                {pattern} => "{row["recipe"]}",\n')
        arms.append("                _ => " + ("null" if fallback else 'throw new ArgumentOutOfRangeException("prepared variant")') + "\n")
        mapping = f"            string{'?' if fallback else ''} __preparedRecipe={key} switch\n            {{\n" + "".join(arms) + "            };\n"
        if fallback:
            load = (f"            var ({game},values)=__preparedRecipe is string prepared\n" +
                    f"                ? Scenario.Situation.LoadTimeline<{typ}>(prepared)\n" +
                    f"                : {author}({','.join(params)});\n")
        else:
            load = f"            var ({game},values)=Scenario.Situation.LoadTimeline<{typ}>(__preparedRecipe);\n"
        return header + mapping + load + "".join(rebuilt)

    def registration(row, original):
        recipe = row["recipe"]
        line = (f'                recipes.Add("{recipe}", DefineTimeline<{owner}.{typ}>("{recipe}",\n'
                f'                    {json.dumps(plan["boundary"])}')
        if original:
            line += f", original:() => {owner}.{author}({','.join(row['args'])})"
        return line + "));\n"

    before = catalogue["cases"]
    updated = dict(before)
    if retire:
        qualified = plan.get("qualified", recipes)
        if not qualified or len(set(qualified)) != len(qualified) or not set(qualified).issubset(recipes):
            raise ValueError("Unknown qualified compiler variant")
        for row in variants:
            recipe = row["recipe"]
            if {k for k,ids in before.items() if recipe in ids} != set(row["cases"]):
                raise ValueError("Changed compiler variant owner")
            registry = one(registry, registration(row, True), registration(row,False) if recipe in qualified else "")
            if recipe not in qualified:
                for key in row["cases"]:
                    updated[key] = [r for r in updated[key] if r != recipe]
                    if not updated[key]:
                        del updated[key]
        complete = plan.get("completeVariants") is True and set(qualified) == set(recipes)
        if complete:
            caller = plan.get("callerAnchors", [])
            if not caller or any(source.count(anchor) != 1 for anchor in caller):
                raise ValueError("Missing exact caller-domain proof")
        source = one(source,wrapper(recipes,fallback=True),wrapper(qualified,fallback=not complete))
        if complete:
            source = one(source,setup,"")
    else:
        if author in source or any(json.dumps(r) in registry for r in recipes):
            raise ValueError("Conflicting compiler recipe or author")
        # Explicitly exclude direct independent oracles from the retired prefix.
        if re.search(r"\b(?:Require|Assert|Check|Expect)\s*\(", original.removeprefix(header)):
            raise ValueError("Compiler prefix contains an independent test oracle")
        source = one(source,original,declaration+setup+wrapper(recipes,fallback=True))
        registry = one(registry,MARKER,"".join(registration(row,True) for row in variants)+MARKER)
        for row in variants:
            for key in row["cases"]:
                updated[key] = [*updated.get(key,[]), row["recipe"]]
    return source, registry, {**catalogue,"cases":dict(sorted(updated.items()))}


def timeline_prefix(source, registry, catalogue, plan, retire=False):
    """Exact shared two-seat prefix extraction. Live-outs are reviewed scalars;
    no syntax guesses, hidden branch edits, or alternate setup logic."""
    method, game, predicate = (plan[k] for k in ("method", "game", "predicate"))
    if not all(IDENTIFIER.fullmatch(v) for v in (method, game, predicate)):
        raise ValueError("Invalid timeline identifier")
    prefix = plan["original"]
    header = f"        private static void {method}(int seat)\n        {{\n"
    if not prefix.startswith(header) or not prefix.endswith(";\n"):
        raise ValueError("Expected one exact paired original prefix")
    recipes, cases, outputs, locals_ = (plan[k] for k in ("recipes", "cases", "outputs", "locals"))
    if (len(recipes) != 2 or len(set(recipes)) != 2 or not all(RECIPE.fullmatch(r) for r in recipes) or
            not cases or len(set(cases)) != len(cases) or catalogue["version"] != 1):
        raise ValueError("Invalid paired recipe membership")
    names = [field for field, _ in outputs]
    if (not names or len(set(names)) != len(names) or
            not all(IDENTIFIER.fullmatch(field) and re.fullmatch(r"[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*", expression)
                    for field, expression in outputs)):
        raise ValueError("Only typed scalar property live-outs are supported")
    used, seen = [], {game, "values"}
    rebuilt = []
    for local, fields in locals_:
        if local in seen or not IDENTIFIER.fullmatch(local) or not fields:
            raise ValueError("Invalid reconstructed local")
        seen.add(local)
        if (len({field for field, _ in fields}) != len(fields) or
                not all(IDENTIFIER.fullmatch(field) and value in names for field, value in fields)):
            raise ValueError("Invalid reconstructed scalar")
        used.extend(value for _, value in fields)
        if len(fields) == 1:
            field, value = fields[0]
            rebuilt.append(f"            var {local}=new {{ {field}=values.{value} }};\n")
        else:
            args = ",".join(f"{field}:values.{value}" for field, value in fields)
            rebuilt.append(f"            var {local}=({args});\n")
    if len(used) != len(names) or set(used) != set(names):
        raise ValueError("Every captured scalar must reconstruct one original field")
    typ, author = method + "Outputs", "Author" + method
    declaration = f"        internal sealed record {typ}(" + ", ".join("int " + n for n in names) + ");\n\n"
    setup = (f"        internal static (Duel Game,{typ} Outputs) {author}(int seat)\n        {{\n" +
             prefix.removeprefix(header) + f"            return ({game},new {typ}(" +
             ",".join(value for _, value in outputs) + "));\n        }\n\n")
    wrapper = (header + f"            var ({game},values)=Scenario.Situation.LoadTimeline<{typ}>(seat==0\n" +
               f'                ? "{recipes[0]}" : "{recipes[1]}");\n' + "".join(rebuilt))
    registrations = []
    retired_registrations = []
    for seat, recipe in enumerate(recipes):
        line = (f'                recipes.Add("{recipe}", DefineTimeline<DuelChecks.{typ}>("{recipe}",\n'
                f'                    {json.dumps(plan["boundary"])}, (game, values) => DuelChecks.{predicate}(game, values, {seat})')
        registrations.append(line + f",\n                    original:() => DuelChecks.{author}({seat})));\n")
        retired_registrations.append(line + "));\n")
    before_cases = catalogue["cases"]
    if retire:
        qualified = plan.get("qualified", recipes)
        if (not qualified or len(set(qualified)) != len(qualified) or
                not set(qualified).issubset(recipes)):
            raise ValueError("Unknown or duplicate qualified site")
        for r, old, new in zip(recipes, registrations, retired_registrations, strict=True):
            if {k for k, ids in before_cases.items() if r in ids} != set(cases):
                raise ValueError("Changed timeline owner membership")
            registry = one(registry, old, new if r in qualified else "")
        if len(qualified) == len(recipes):
            return one(source, setup, ""), registry, catalogue
        # A red aggregate may stop before a sibling cut. Restore its exact
        # executable setup; never create, hide or credit an unexecuted case.
        selected = recipes.index(qualified[0])
        partial = (header + f"            var ({game},values)=seat=={selected}\n" +
                   f'                ? Scenario.Situation.LoadTimeline<{typ}>("{qualified[0]}")\n' +
                   f"                : {author}(seat);\n" + "".join(rebuilt))
        changed = dict(before_cases)
        for key in cases:
            changed[key] = [r for r in changed[key] if r not in recipes or r in qualified]
        return one(source, wrapper, partial), registry, {**catalogue, "cases": dict(sorted(changed.items()))}
    if author in source or any(json.dumps(r) in registry for r in recipes):
        raise ValueError("Conflicting existing timeline recipe")
    if any(key in before_cases and any(r in before_cases[key] for r in recipes) for key in cases):
        raise ValueError("Duplicate timeline binding")
    source = one(source, prefix, declaration + setup + wrapper)
    registry = one(registry, MARKER, "".join(registrations) + MARKER)
    changed = dict(before_cases)
    for key in cases:
        changed[key] = [*changed.get(key, []), *recipes]
    return source, registry, {**catalogue, "cases": dict(sorted(changed.items()))}


def strict_json(data):
    def unique(pairs):
        result = {}
        for key, value in pairs:
            if key in result:
                raise ValueError("Duplicate preparation JSON field")
            result[key] = value
        return result
    return json.loads(data, object_pairs_hook=unique)


def canonical_json(value, *, newline=True):
    # The production companion schema has only ASCII field values.
    return (json.dumps(value, indent=2, ensure_ascii=True) + ("\n" if newline else "")).encode()


def sha256(data):
    return hashlib.sha256(data).hexdigest().upper()


def validate_final_timeline(folder, recipe):
    """No rewrite: final typed data was captured by the original case."""
    leaves = {"original.rcm", "inputs.json", "expected.json", "source.json"}
    if {p.name for p in folder.iterdir()} != leaves or any(not p.is_file() or p.is_symlink() for p in folder.iterdir()):
        raise ValueError("Incomplete or linked timeline")
    files = {name: (folder / name).read_bytes() for name in leaves}
    expected, source, inputs = (strict_json(files[n]) for n in ("expected.json", "source.json", "inputs.json"))
    if (source.get("recipe") != recipe or source.get("origin") != "simulator-generated" or
            not str(expected.get("inputType", "")).startswith("TimelineInputs`") or
            canonical_json(expected).replace(b"`", b"\\u0060") != files["expected.json"] or
            canonical_json(source) != files["source.json"] or
            any(source.get(key) != sha256(files[name]) for key, name in
                (("archiveSha256", "original.rcm"), ("inputsSha256", "inputs.json"), ("expectedSha256", "expected.json"))) or
            inputs.get("Opening", {}).get("CapturedArchiveSha256") != source["archiveSha256"] or
            inputs.get("Timeline", {}).get("Applied") != expected.get("applied") or
            inputs.get("Timeline", {}).get("EndTick") != source.get("EndTick")):
        raise ValueError("Changed final timeline closure")


def finalize_timeline_companions(folder, exported, spec, original, changed):
    """Reuse the exact old archive after the compiled exporter proved equality.

    No game state, recording header, commands or archive bytes are rewritten.
    Production loading/comparison remains the independent final gate.
    """
    leaves = {"original.rcm", "inputs.json", "expected.json", "source.json"}
    if {p.name for p in folder.iterdir()} != leaves or any(not p.is_file() or p.is_symlink() for p in folder.iterdir()):
        raise ValueError("Incomplete or linked original timeline capture")
    files = {name: (folder / name).read_bytes() for name in leaves}
    expected, source = strict_json(files["expected.json"]), strict_json(files["source.json"])
    if (list(expected) != ["boundary", "applied", "inputType"] or
            expected["inputType"] != "ProjectRoadCaptureInputs" or
            canonical_json(expected) != files["expected.json"] or
            list(source) != ["format", "recipe", "origin", "simulation", "state", "Seed", "Staged",
                             "EndTick", "FinalFingerprint", "archiveSha256", "inputsSha256", "expectedSha256"] or
            canonical_json(source) != files["source.json"] or source["format"] != 1 or
            source["recipe"] != folder.name or source["origin"] != "simulator-generated" or
            source["Staged"] is not True or source["archiveSha256"] != sha256(files["original.rcm"]) or
            source["inputsSha256"] != sha256(files["inputs.json"]) or
            source["expectedSha256"] != sha256(files["expected.json"])):
        raise ValueError("Changed original timeline companion or metadata")
    capture, opening = spec.get("Capture"), spec.get("Opening")
    if (not isinstance(capture, dict) or not isinstance(opening, dict) or
            canonical_json(capture,newline=False) != files["inputs.json"] or
            capture.get("Applied") != expected["applied"] or
            opening.get("CapturedArchiveSha256") != source["archiveSha256"] or
            opening.get("Simulation") != source["simulation"] or opening.get("State") != source["state"] or
            opening.get("Seed") != source["Seed"] or spec.get("AdvanceTicks") != source["EndTick"]):
        raise ValueError("Export changed the original semantic timeline capture")
    expected["inputType"] = "ProjectRoadTimelineInputs"
    expected_bytes = canonical_json(expected)
    source["inputsSha256"] = sha256(exported.encode("utf-8"))
    source["expectedSha256"] = sha256(expected_bytes)
    for name, replacement in (("inputs.json", exported), ("expected.json", expected_bytes.decode("utf-8")),
                              ("source.json", canonical_json(source).decode("utf-8"))):
        path = folder / name
        original[path] = files[name].decode("utf-8")
        changed[path] = replacement


def include_export(folder, path, original, changed, *, timeline=False):
    """Attach only data exported from the exact old capture, not a receipt."""
    input_path = folder / "inputs.json"
    export_path = Path(path)
    if not export_path.is_absolute() or export_path == input_path or input_path in original:
        raise ValueError("Use one separate verified preparation export per fixture")
    exported = export_path.read_bytes().decode("utf-8")
    spec = strict_json(exported)
    opening = spec.get("Opening") if timeline else spec
    digest = hashlib.sha256((folder / "original.rcm").read_bytes()).hexdigest().upper()
    if not isinstance(opening, dict) or opening.get("Format") != 1 or opening.get("CapturedArchiveSha256") != digest:
        raise ValueError("Preparation export does not identify the exact original capture")
    # Only the production exporter proves actual semantic state. New
    # fixture prepare/compare remain required after this transformation.
    if timeline:
        finalize_timeline_companions(folder, exported, spec, original, changed)
    else:
        original[input_path] = input_path.read_text()
        changed[input_path] = exported
    return spec


def retire_project_road(registry, catalogue, plan):
    """Switch one shared provisional scalar-output recipe to its data author."""
    recipe, seat, kind, fog = plan["recipe"], plan["seat"], plan["kind"], plan.get("fog", False)
    if (not RECIPE.fullmatch(recipe) or type(seat) is not int or seat not in (0, 1)
            or kind not in ("Procession", "Mover") or type(fog) is not bool):
        raise ValueError("Unsupported ProjectRoad recipe variant")
    cases = plan["cases"]
    actual = {key for key, ids in catalogue["cases"].items() if recipe in ids}
    if not cases or len(set(cases)) != len(cases) or actual != set(cases) or any(catalogue["cases"][key] != [recipe] for key in cases):
        raise ValueError("Retiring timeline has changed or shared case membership")
    extra = ",fog:true" if fog else ""
    before = f'                recipes.Add("{recipe}", DefineProjectRoadCapture({seat},Hull.{kind}{extra}));\n'
    after = f'                recipes.Add("{recipe}", DefineProjectRoadTimeline("{recipe}",{seat},Hull.{kind}{extra}));\n'
    return one(registry, before, after)


def project_road_batch(source, registry, catalogue, manifest, requested, *, rollback=False):
    """Transform or undo only reviewed provisional call sites; preserve original tests."""
    leaves = manifest["sharedAuthorLandmark"]["leaves"]
    by_selector = {row["selector"]: row for row in leaves}
    if len(by_selector) != len(leaves) or not requested or len(set(requested)) != len(requested):
        raise ValueError("Expected distinct reviewed ProjectRoad leaves")
    grouped = {}
    cases = dict(catalogue["cases"])
    for selector in requested:
        row = by_selector.get(selector)
        if row is None or (selector in cases) != rollback:
            raise ValueError("Unknown or unexpectedly bound ProjectRoad leaf")
        args, method, anchor = row["arguments"], row["method"], row["sourceAnchor"]
        seat, kind, fog = args["seat"], args["kind"], args["fog"]
        if (row["source"] != "Crossing/Tests/LandmarkChecks.cs" or not IDENTIFIER.fullmatch(method)
                or type(seat) is not int or seat not in (0, 1) or kind not in ("Procession", "Mover")
                or type(fog) is not bool or args["payload"] != "Radiator"
                or args["firstExit"] or args["river"] or args["solo"] or args["survey"] is not None
                or selector != f"RIDGE_ROLES.DuelChecks.LandmarkChecks.{method}.{seat}"
                or row["anchorSha256"] != hashlib.sha256(anchor.encode()).hexdigest()):
            raise ValueError("Unsupported or changed ProjectRoad manifest leaf")
        expected = r"ProjectRoad\(seat,\s*Hull\." + kind + (r",\s*fog:\s*true" if fog else "") + r"\);$"
        if not re.search(expected, anchor) or not anchor.startswith("var ("):
            raise ValueError("Changed exact ProjectRoad invocation")
        rows = grouped.setdefault(method, (anchor, kind, fog, {}))
        if rows[:3] != (anchor, kind, fog) or seat in rows[3]:
            raise ValueError("Conflicting ProjectRoad call site")
        slug = re.sub(r"(?<!^)(?=[A-Z])", "-", method).lower()
        recipe = f"project-road-{slug}-{seat}"
        if not RECIPE.fullmatch(recipe):
            raise ValueError("Invalid generated ProjectRoad recipe")
        rows[3][seat] = recipe
        extra = ",fog:true" if fog else ""
        registration = f'                recipes.Add("{recipe}", DefineProjectRoadCapture({seat},Hull.{kind}{extra}));\n'
        if rollback:
            # Only a newly generated, uniquely bound provisional recipe may
            # be undone. A qualified data recipe or shared original binding
            # cannot match these exact anchors.
            actual = {key for key, ids in cases.items() if recipe in ids}
            if cases[selector] != [recipe] or actual != {selector}:
                raise ValueError("Rollback requires one exact provisional binding")
            registry = one(registry, registration, "")
            del cases[selector]
        else:
            if json.dumps(recipe) in registry:
                raise ValueError("Conflicting generated ProjectRoad recipe")
            cases[selector] = [recipe]
            registry = one(registry, MARKER, registration + MARKER)
    for method, (anchor, kind, fog, selected) in grouped.items():
        header = f"        private static void {method}(int seat)\n        {{\n"
        if source.count(header) != 1:
            raise ValueError("Unknown exact ProjectRoad method")
        start = source.index(header) + len(header)
        next_method = re.search(r"^        (?:private|internal|public) static ", source[start:], re.M)
        end = start + next_method.start() if next_method else len(source)
        body = source[start:end]
        split = anchor.index("ProjectRoad(")
        prefix, invocation = anchor[:split], anchor[split:].removesuffix(";")
        existing = {}
        for seat in (0, 1):
            key = f"RIDGE_ROLES.DuelChecks.LandmarkChecks.{method}.{seat}"
            bound = catalogue["cases"].get(key)
            if bound is not None:
                if len(bound) != 1:
                    raise ValueError("Ambiguous existing ProjectRoad binding")
                existing[seat] = bound[0]
        def expression(mapping):
            if not mapping:
                return anchor
            if len(mapping) == 1:
                seat, recipe = next(iter(mapping.items()))
                return (prefix + f'seat == {seat} ? Scenario.Situation.LoadProjectRoad("{recipe}") :\n'
                        + "                " + invocation + ";")
            return (prefix + 'seat switch\n            {\n'
                    + f'                0 => Scenario.Situation.LoadProjectRoad("{mapping[0]}"),\n'
                    + f'                1 => Scenario.Situation.LoadProjectRoad("{mapping[1]}"),\n'
                    + '                _ => throw new ArgumentOutOfRangeException(nameof(seat))\n            };')
        old = expression(existing)
        remaining = {seat:recipe for seat,recipe in existing.items() if seat not in selected} if rollback else {**existing, **selected}
        new = expression(remaining)
        source = source[:start] + one(body, old, new) + source[end:]
    return source, registry, {**catalogue, "cases": dict(sorted(cases.items()))}


def timeline_retire_plans(catalogue, plan):
    """Derive retirement plans from actual exported files in an approved batch."""
    manifest_path, exported = Path(plan["manifest"]), Path(plan["exports"])
    capture_plan = Path(plan["capturePlan"])
    if (not manifest_path.is_absolute() or not capture_plan.is_absolute()
            or not exported.is_absolute() or not exported.is_dir() or exported.is_symlink()):
        raise ValueError("Use the reviewed manifest, capture plan and exact exported directory")
    leaves = json.loads(manifest_path.read_text())["sharedAuthorLandmark"]["leaves"]
    by_selector = {row["selector"]: row for row in leaves}
    approved = json.loads(capture_plan.read_text())["selectors"]
    if len(by_selector) != len(leaves) or not approved or len(set(approved)) != len(approved):
        raise ValueError("Expected distinct approved ProjectRoad leaves")
    by_recipe = {}
    for key in approved:
        row, bound = by_selector.get(key), catalogue["cases"].get(key)
        if row is None or bound is None or len(bound) != 1 or bound[0] in by_recipe:
            raise ValueError("Unknown, ambiguous or shared provisional ProjectRoad capture")
        by_recipe[bound[0]] = (key, row)
    results = []
    for file in sorted(exported.iterdir()):
        if file.is_symlink() or not file.is_file() or file.suffix != ".json" or file.stem not in by_recipe:
            raise ValueError("Unexpected data in ProjectRoad export directory")
        recipe = file.stem
        key, row = by_recipe[recipe]
        args = row["arguments"]
        # The manifest is only a selector map; the compiled exporter and
        # original-capture digest checks certify each actual data input.
        if args["firstExit"] or args["river"] or args["solo"] or args["survey"] is not None or args["payload"] != "Radiator":
            raise ValueError("Unsupported captured ProjectRoad leaf")
        results.append(dict(retireTimeline=True, recipe=recipe, seat=args["seat"], kind=args["kind"],
                            fog=args["fog"], cases=[key], timelineInput=str(file)))
    if not results:
        raise ValueError("No successful ProjectRoad exports")
    return results


def batch(project, plans):
    """Validate every conversion against one source snapshot before any write."""
    if not isinstance(plans, list) or not plans:
        raise ValueError("Expected a nonempty list of reviewed conversion plans")
    registry_path = project / "Tests/ScenarioSaved.cs"
    catalogue_path = project / "Tests/Fixtures/Situations/catalogue.json"
    original = {registry_path: registry_path.read_text(), catalogue_path: catalogue_path.read_text()}
    changed = dict(original)
    catalogue = json.loads(original[catalogue_path])
    expanded = []
    for plan in plans:
        expanded.extend(timeline_retire_plans(catalogue, plan) if plan.get("retireProjectRoadBatch") else [plan])
    for plan in expanded:
        if plan.get("projectRoadBatch") or plan.get("rollbackProjectRoadBatch"):
            manifest_path = Path(plan["manifest"])
            if not manifest_path.is_absolute() or (plan.get("projectRoadBatch") and plan.get("rollbackProjectRoadBatch")):
                raise ValueError("Use one operation and the absolute reviewed ProjectRoad manifest")
            rollback = bool(plan.get("rollbackProjectRoadBatch"))
            if rollback:
                capture = Path(plan["capturePlan"])
                if not capture.is_absolute():
                    raise ValueError("Use the exact original reviewed capture plan")
                approved = json.loads(capture.read_text())
                if (not approved.get("projectRoadBatch") or Path(approved["manifest"]) != manifest_path or
                        not set(plan["selectors"]).issubset(approved["selectors"])):
                    raise ValueError("Rollback cannot change leaves outside this capture batch")
                for key in plan["selectors"]:
                    bound = catalogue["cases"].get(key)
                    if not bound or len(bound) != 1:
                        raise ValueError("Rollback requires one exact provisional fixture")
                    folder = catalogue_path.parent / bound[0]
                    if folder.exists() or folder.is_symlink():
                        raise ValueError("Preserve and verify the provisional fixture outside the checkout before rollback")
            path = project / "Tests/LandmarkChecks.cs"
            if path not in original:
                original[path] = changed[path] = path.read_text()
            changed[path], changed[registry_path], catalogue = project_road_batch(
                changed[path], changed[registry_path], catalogue, json.loads(manifest_path.read_text()),
                plan["selectors"], rollback=rollback)
            continue
        if plan.get("retireTimeline"):
            if not RECIPE.fullmatch(plan["recipe"]) or "private static Recipe DefineProjectRoadTimeline(" not in changed[registry_path]:
                raise ValueError("Data-backed ProjectRoad support is not implemented in this checkout")
            registry = retire_project_road(changed[registry_path], catalogue, plan)
            spec = include_export(catalogue_path.parent / plan["recipe"], plan["timelineInput"],
                                  original, changed, timeline=True)
            if spec.get("CommissionSeat") != plan["seat"] or not isinstance(spec.get("Capture"), dict):
                raise ValueError("Wrong exported ProjectRoad variant")
            changed[registry_path] = registry
            continue
        source_name = plan["source"]
        if (Path(source_name).name != source_name or not source_name.endswith(".cs")
                or source_name == registry_path.name):
            raise ValueError("Source must name one individual Tests C# file")
        path = project / "Tests" / source_name
        if path not in original:
            original[path] = changed[path] = path.read_text()
        if plan.get("timelinePrefix") and "exactOriginal" in plan:
            retire = plan.get("retireGenericTimeline", False)
            if retire:
                for row in plan["variants"]:
                    recipe = row["recipe"]
                    folder = catalogue_path.parent / recipe
                    if recipe in plan.get("qualified", [v["recipe"] for v in plan["variants"]]):
                        validate_final_timeline(folder, recipe)
                    elif folder.exists() or folder.is_symlink():
                        raise ValueError("Preserve unqualified captures outside checkout before rollback")
            elif sha256(original[path].encode()).lower() != plan["sourceSha256"].lower():
                raise ValueError("Changed compiler input source")
            changed[path], changed[registry_path], catalogue = compiler_timeline(
                changed[path], changed[registry_path], catalogue, plan, retire=retire)
            continue
        if plan.get("timelinePrefix"):
            retire = plan.get("retireGenericTimeline", False)
            if retire:
                for recipe in plan["recipes"]:
                    folder = catalogue_path.parent / recipe
                    if recipe in plan.get("qualified", plan["recipes"]):
                        validate_final_timeline(folder, recipe)
                    elif folder.exists() or folder.is_symlink():
                        raise ValueError("Preserve unqualified capture outside checkout before rollback")
            changed[path], changed[registry_path], catalogue = timeline_prefix(
                changed[path], changed[registry_path], catalogue, plan, retire=retire)
            continue
        if plan.get("retireOpening"):
            if not RECIPE.fullmatch(plan["recipe"]):
                raise ValueError("Invalid retired recipe identifier")
            if "private static Recipe DefineOpening(" not in changed[registry_path]:
                raise ValueError("Data-backed opening support is not implemented in this checkout")
            include_export(catalogue_path.parent / plan["recipe"], plan["openingInput"], original, changed)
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

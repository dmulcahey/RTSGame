"""Inspect and resize Ridge designs. Only the last three catalogue values change."""
import argparse
import csv
from decimal import Decimal, InvalidOperation, ROUND_HALF_UP
import io
import os
from pathlib import Path
import re
import sys
from tempfile import NamedTemporaryFile

SOURCE = Path(__file__).resolve().parents[1] / "Assets/Core/RidgeScale.cs"
# Both factions use the same surveyed foundation for these roles.
FOUNDATIONS = {"Base", "Tower", "Depot", "Dock"}
ROW = re.compile(
    r'new RidgeSize\("(?P<key>[\w-]+)", (?:Side\.\w+|null), (?:Hull\.(?P<role>\w+)|null), '
    r'(?P<source>\d+, \d+, \d+), (?P<size>\d+, \d+, \d+)\)')
FIELDS = ("key", "width_mm", "depth_mm", "height_mm")
AXES = ("width", "depth", "height")


def catalogue(text):
    rows = {m["key"]: m for m in ROW.finditer(text)}
    if not rows or len(rows) != text.count('new RidgeSize("'):
        raise ValueError("Unknown catalogue format or duplicate keys. No edits made.")
    return rows


def dimensions(row):
    return tuple(map(int, row["size"].split(", ")))


def positive(value):
    try:
        value = Decimal(value)
    except InvalidOperation as exc:
        raise ValueError("Enter a positive decimal number.") from exc
    if not value.is_finite() or value <= 0 or value > 2147483647:
        raise ValueError("Expected a positive finite number within integer range.")
    return value


def mm(value):
    value = int(value.to_integral_value(rounding=ROUND_HALF_UP))
    if not 0 < value < 2147483647:
        raise ValueError("Dimension must round to a positive millimetre value.")
    return value


def read_sheet(path, rows):
    changes = {}
    with path.open(encoding="utf-8-sig", newline="") as f:
        reader = csv.reader(f)
        if tuple(next(reader, ())) != FIELDS:
            raise ValueError("Expected headers " + ", ".join(FIELDS))
        for key, *numbers in reader:
            if key not in rows or key in changes or len(numbers) != 3 or not all(n.isdecimal() for n in numbers):
                raise ValueError("Check the key and three whole millimetre values for " + key)
            changes[key] = tuple(mm(positive(n)) for n in numbers)
    if not changes:
        raise ValueError("No dimensions supplied.")
    return changes


def resize(rows, args):
    values = [getattr(args, a) for a in AXES]
    if (args.by is not None) == any(v is not None for v in values):
        raise ValueError("Choose --by or supply one or more dimensions in metres.")
    if args.all and (args.keys or args.by is None):
        raise ValueError("Use --all only with a proportional --by operation.")
    keys = list(rows) if args.all else args.keys
    if not keys or len(keys) != len(set(keys)):
        raise ValueError("Choose distinct catalogue keys or use --all.")
    changes = {}
    for key in keys:
        if key not in rows:
            raise ValueError("Unknown design " + key)
        before = dimensions(rows[key])
        if args.by is not None:
            changes[key] = tuple(mm(v * positive(args.by)) for v in before)
        else:
            changes[key] = tuple(mm(1000 * positive(n)) if n is not None else v
                                 for n, v in zip(values, before))
    return changes


def update(text, rows, changes):
    # Treat one named design as a request to change its shared pad too.
    # Two incompatible explicit requests are an error, never a silent override.
    for key, size in list(changes.items()):
        role = rows[key]["role"]
        if role not in FOUNDATIONS:
            continue
        for other, row in rows.items():
            if row["role"] != role:
                continue
            if other in changes and changes[other][:2] != size[:2]:
                raise ValueError(f"{role} uses one shared foundation. Choose the same width and depth.")
            changes.setdefault(other, (*size[:2], dimensions(row)[2]))
    result = text
    for key, row in reversed(list(rows.items())):
        if key not in changes or changes[key] == dimensions(row):
            continue
        a, b = row.span("size")
        result = result[:a] + ", ".join(map(str, changes[key])) + result[b:]
    return result


def replace(path, original, output):
    temporary = None
    try:
        with NamedTemporaryFile(dir=path.parent, delete=False) as f:
            temporary = Path(f.name)
            f.write(output)
        temporary.chmod(path.stat().st_mode & 0o777)
        if path.is_symlink() or path.read_bytes() != original:
            raise ValueError("The catalogue changed. Review the new values and retry.")
        os.replace(temporary, path)
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)


def main(argv=None, path=SOURCE):
    parser = argparse.ArgumentParser(description=__doc__)
    cmds = parser.add_subparsers(dest="action", required=True)
    show = cmds.add_parser("list", help="CSV with current dimensions in millimetres")
    show.add_argument("keys", nargs="*")
    edit = cmds.add_parser("resize", help="Edit dimensions in metres or multiply the current dimensions")
    edit.add_argument("keys", nargs="*")
    edit.add_argument("--all", action="store_true")
    edit.add_argument("--by", metavar="FACTOR")
    for axis in AXES:
        edit.add_argument("--" + axis, metavar="METRES")
    sheet = cmds.add_parser("import", help="Edit from a complete or partial list CSV")
    sheet.add_argument("sheet", type=Path)
    for command in (edit, sheet):
        command.add_argument("--apply", action="store_true", help="Write the changes after validation")
    args = parser.parse_args(argv)
    try:
        original = path.read_bytes()
        text = original.decode()
        rows = catalogue(text)
        if args.action == "list":
            output = io.StringIO()
            writer = csv.writer(output, lineterminator="\n")
            writer.writerow(FIELDS)
            for key in args.keys or rows:
                if key not in rows:
                    raise ValueError("Unknown design " + key)
                writer.writerow((key, *dimensions(rows[key])))
            sys.stdout.write(output.getvalue())
            return
        changes = resize(rows, args) if args.action == "resize" else read_sheet(args.sheet, rows)
        result = update(text, rows, changes)
        if result == text:
            print("Already at the requested dimensions.")
            return
        for key, new in catalogue(result).items():
            if new["size"] != rows[key]["size"]:
                print(f"{key} (width, depth, height in mm)   {rows[key]['size']} -> {new['size']}")
        if args.apply:
            replace(path, original, result.encode())
            print("Updated RidgeScale.cs. Recheck geometry, gameplay, recordings and Atlas measurements.")
        else:
            print("Preview only. Add --apply to write the displayed changes.")
    except (ValueError, csv.Error, OSError) as exc:
        parser.error(str(exc))


if __name__ == "__main__":
    main()

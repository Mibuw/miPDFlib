"""Writes a Markdown summary of the line and branch coverage in the Cobertura reports below a directory.

Usage: python tests/coverage-summary.py <directory with coverage.cobertura.xml files> [number of files to list]

Lines are counted once per file and line number (a line that several reports or classes list counts as covered if
one of them covers it); branches are the conditions of a line, also counted once. The summary lists the libraries,
the folders of each library and the files with the most branches not covered. It only reports: CI does not fail on
the numbers.
"""

import os
import re
import sys
import xml.etree.ElementTree as ElementTree

CONDITIONS = re.compile(r"\((\d+)/(\d+)\)")


def read(directory):
    """Returns {file: {line: (hit, covered conditions, conditions)}} from every report below the directory."""
    files = {}
    for root, _, names in os.walk(directory):
        for name in names:
            if name != "coverage.cobertura.xml":
                continue
            for cls in ElementTree.parse(os.path.join(root, name)).getroot().iter("class"):
                lines = files.setdefault(cls.get("filename").replace("\\", "/"), {})
                container = cls.find("lines")
                for line in container if container is not None else []:
                    number = int(line.get("number"))
                    hit = int(line.get("hits", "0")) > 0
                    covered, total = 0, 0
                    match = CONDITIONS.search(line.get("condition-coverage", ""))
                    if line.get("branch") == "True" and match:
                        covered, total = int(match.group(1)), int(match.group(2))
                    old = lines.get(number, (False, 0, 0))
                    lines[number] = (old[0] or hit, max(old[1], covered), max(old[2], total))
    return files


def totals(lines):
    """(lines covered, lines, branches covered, branches) of the given line maps."""
    result = [0, 0, 0, 0]
    for per_line in lines:
        for hit, covered, total in per_line.values():
            result[0] += hit
            result[1] += 1
            result[2] += covered
            result[3] += total
    return result


def percent(part, whole):
    return f"{100.0 * part / whole:.1f} %" if whole else "–"


def row(name, t):
    return f"| {name} | {percent(t[0], t[1])} | {t[1] - t[0]} | {percent(t[2], t[3])} | {t[3] - t[2]} |"


def main():
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    listed = int(sys.argv[2]) if len(sys.argv) > 2 else 20
    files = read(sys.argv[1])
    if not files:
        sys.exit(f"No coverage.cobertura.xml below {sys.argv[1]}")

    header = ["| | Lines | Not covered | Branches | Not covered |", "|---|---:|---:|---:|---:|"]
    libraries, folders = {}, {}
    for path, lines in files.items():
        parts = path.split("/")
        libraries.setdefault(parts[0], []).append(lines)
        folder = "/".join(parts[:2]) if len(parts) > 2 else parts[0] + " (top level)"
        folders.setdefault(folder, []).append(lines)

    out = ["## Coverage", "", *header, row("**All**", totals(files.values()))]
    out += [row(name, totals(lines)) for name, lines in sorted(libraries.items())]
    out += ["", "### Folders", "", *header]
    out += [row(name, totals(lines)) for name, lines in sorted(folders.items())]
    out += ["", f"### The {listed} files with the most branches not covered", "", *header]
    ranked = sorted(files.items(), key=lambda item: -(totals([item[1]])[3] - totals([item[1]])[2]))
    out += [row(path, totals([lines])) for path, lines in ranked[:listed]]
    sys.stdout.reconfigure(encoding="utf-8")
    print("\n".join(out))


if __name__ == "__main__":
    main()

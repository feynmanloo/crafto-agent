#!/usr/bin/env python3
"""Check restored, built and published app outputs for retired UI dependencies."""

import argparse
import collections
import json
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET


# Retain the existing internal assembly and product names for storage and upgrade compatibility.
RETIRED_NAME = re.compile(r"^(?:lib)?avalonia(?:$|[. _-]|native)|^tkcode\.arc(?:$|[. _-])", re.I)
MSBUILD_MARKER = re.compile(r"Avalonia\.[a-f\d]{8}\.Up2Date", re.I)


def retired_identity(identity):
    return bool(RETIRED_NAME.match(identity.split("/", 1)[0].strip()))


def retired_path(value):
    return any(retired_identity(part) for part in value.replace("\\", "/").split("/"))


def collect_document(path, findings):
    with path.open(encoding="utf-8-sig") as stream:
        data = json.load(stream)
    for identity in data.get("libraries", {}):
        if retired_identity(identity):
            findings.add((path, identity))
    targets = data.get("targets")
    if not isinstance(targets, dict) or not targets:
        raise ValueError(f"no resolved targets in {path}")
    for target in targets.values():
        for identity, library in target.items():
            if retired_identity(identity):
                findings.add((path, identity))
            for dependency in library.get("dependencies", {}):
                if retired_identity(dependency):
                    findings.add((path, dependency))
            for kind in ("compile", "runtime", "runtimeTargets", "native", "resources", "build", "buildTransitive"):
                for asset in library.get(kind, {}):
                    if retired_path(asset):
                        findings.add((path, asset))


def collect_projects(root, findings):
    paths = [*root.glob("Directory.*.props"), *root.glob("Directory.*.targets")]
    paths.extend(path for path in root.rglob("*.csproj")
                 if not {"bin", "obj", ".claude", ".git"}.intersection(path.relative_to(root).parts))
    for path in paths:
        for element in ET.parse(path).iter():
            name = element.tag.rsplit("}", 1)[-1]
            if name in {"PackageReference", "PackageVersion", "GlobalPackageReference", "FrameworkReference", "Reference"}:
                for attribute in ("Include", "Update"):
                    for identity in element.get(attribute, "").split(";"):
                        if retired_identity(identity.split(",", 1)[0]):
                            findings.add((path, identity))
            elif name in {"Import", "HintPath"}:
                value = element.get("Project", "") if name == "Import" else (element.text or "")
                if retired_path(value):
                    findings.add((path, value))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source-root", type=Path, default=Path(__file__).resolve().parent.parent)
    parser.add_argument("--artifacts", type=Path, action="append", required=True,
                        help="fresh build or publish directory (repeatable)")
    args = parser.parse_args()
    findings = set()
    evidence = collections.Counter()
    try:
        collect_projects(args.source_root, findings)
        for root in args.artifacts:
            if not root.is_dir():
                parser.error(f"not an artifact directory: {root}")
            files = [path for path in root.rglob("*") if path.is_file()]
            if not files:
                parser.error(f"empty artifact directory: {root}")
            for path in files:
                evidence["files"] += 1
                relative = path.relative_to(root)
                if retired_path(relative.as_posix()):
                    # MSBuild derives an empty marker from our project name, not a NuGet asset.
                    if not ((root.name == "obj" or "obj" in relative.parts[:-1])
                            and MSBUILD_MARKER.fullmatch(path.name) and path.stat().st_size == 0):
                        findings.add((path, "retired assembly or asset filename"))
                if path.name == "project.assets.json" or path.name.endswith(".deps.json"):
                    collect_document(path, findings)
                    evidence["graphs"] += 1
    except (OSError, ValueError, TypeError, ET.ParseError) as error:
        parser.exit(2, f"error reading dependency evidence: {error}\n")
    if findings:
        for path, item in sorted(findings):
            print(f"{path}: {item}", file=sys.stderr)
        return 1
    if not evidence["graphs"]:
        parser.error("no project.assets.json or .deps.json found; include the restored build directory")
    print(f"No Avalonia or TKCode.Arc dependencies in {evidence['graphs']} dependency graphs and {evidence['files']} artifact files.")
    return 0


if __name__ == "__main__":
    sys.exit(main())

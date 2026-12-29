#!/usr/bin/env python3
import argparse
import json
from pathlib import Path


PACKAGE_ROOTS = ("Editor", "Runtime", "creator assets", "debug")
ROOT_FILES = ("LICENSE.md", "README.md", "package.json")
# Scripts a version's files (a base's logic prefab) point to by GUID. Their .meta ships, so the GUID is the same in
# every project; every other file gets a GUID of the project's own. Keep in step with validate-package-archive.py.
PUBLISHED_METAS = ("Runtime/NativeRendererMaterialLibrary.cs.meta",)


def to_posix(path):
    return path.as_posix()


def validate_source_tests(root):
    # CI runs this step from the checkout. The editor suite belongs there, outside the VPM archive.
    tests = root / "Tests/Editor"
    definition = tests / "mcb.Editor.Tests.asmdef"
    if not definition.is_file() or not any(tests.rglob("*.cs")):
        raise SystemExit("Tests/Editor: missing mcb.Editor.Tests assembly definition or test sources")
    assembly = json.loads(definition.read_text(encoding="utf-8"))
    if assembly.get("name") != "mcb.Editor.Tests":
        raise SystemExit(f"{definition}: expected assembly mcb.Editor.Tests")
    if "TestAssemblies" not in assembly.get("optionalUnityReferences", []):
        raise SystemExit(f"{definition}: must reference optional Unity TestAssemblies")
    if "Editor" not in assembly.get("includePlatforms", []):
        raise SystemExit(f"{definition}: must include the Editor platform")


def collect_package_files(root):
    files = set()

    for root_file in ROOT_FILES:
        path = root / root_file
        if path.is_file() and not path.is_symlink():
            files.add(to_posix(path.relative_to(root)))

    for package_root in PACKAGE_ROOTS:
        package_root_path = root / package_root
        if package_root_path.is_dir() and not package_root_path.is_symlink():
            for path in package_root_path.rglob("*"):
                if path.is_file() and not path.is_symlink() and path.suffix.lower() not in (".meta", ".py"):
                    files.add(to_posix(path.relative_to(root)))

    for published in PUBLISHED_METAS:
        if not (root / published).is_file():
            raise SystemExit(f"Published .meta is missing: {published}")
        files.add(published)

    return sorted(files, key=str.lower)


def main():
    parser = argparse.ArgumentParser(description="Build the explicit MCB package release file list.")
    parser.add_argument("--root", default=".", help="Package root to scan.")
    parser.add_argument("--output", default="packageFiles", help="Output file path.")
    parser.add_argument("--meta-output", help="Optional output path for the .meta file list used by create-unitypackage.")
    args = parser.parse_args()

    root = Path(args.root).resolve()
    output = Path(args.output)
    if not output.is_absolute():
        output = root / output

    validate_source_tests(root)
    files = collect_package_files(root)
    if not files:
        raise SystemExit("Package allowlist produced no files.")

    output.write_text("\n".join(files) + "\n", encoding="utf-8")
    print(f"Wrote {len(files)} package file entries to {output}")

    if args.meta_output:
        meta_output = Path(args.meta_output)
        if not meta_output.is_absolute():
            meta_output = root / meta_output

        meta_output.write_text("", encoding="utf-8")
        print(f"Wrote 0 package .meta file entries to {meta_output}")


if __name__ == "__main__":
    main()

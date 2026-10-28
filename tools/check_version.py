"""Check the Moxzk release policy before CI tests and packaging."""
import argparse
import ast
import os
from pathlib import Path
import re
import subprocess

from app.version import VERSION, revision_build


def release_parts(version: str) -> tuple[int, int, int]:
    if not re.fullmatch(r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)", version):
        raise ValueError(f"Invalid stable release version: {version!r}; expected major.minor.patch")
    return tuple(map(int, version.split(".")))


def check_version(root: Path, base: str | None = None) -> str:
    current = release_parts(VERSION)
    build = revision_build(root)
    if not all(0 <= part <= 65535 for part in (*current, build)) or build == 0:
        raise ValueError("Version must fit Windows' four 16-bit components and have a known positive build")
    if base and set(base) != {"0"}:
        source = subprocess.check_output(
            ["git", "show", f"{base}:app/version.py"], cwd=root, text=True, encoding="utf-8", timeout=5,
        )
        previous = next(
            ast.literal_eval(node.value) for node in ast.parse(source).body
            if isinstance(node, ast.Assign) and any(
                isinstance(target, ast.Name) and target.id == "VERSION" for target in node.targets)
        )
        if current < release_parts(previous):
            raise ValueError(f"Release version went backwards: {previous} -> {VERSION}")
    return f"{VERSION}+build.{build:04d}"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", default=os.environ.get("VERSION_BASE"), help="Previous push or PR base commit")
    args = parser.parse_args()
    print(check_version(Path(__file__).resolve().parents[1], args.base))


if __name__ == "__main__":
    main()

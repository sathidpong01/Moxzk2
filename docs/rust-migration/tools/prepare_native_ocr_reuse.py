"""Prepare the ignored, development-only clipper GNU/LLVM build fix. No models/network."""
import argparse
from pathlib import Path
import shutil

ROOT = Path(__file__).resolve().parents[3]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--cargo-home", type=Path, default=ROOT / "build/rust-tools/cargo")
    args = parser.parse_args()
    candidates = list((args.cargo_home / "registry/src").glob("*/clipper-sys-0.8.0"))
    if len(candidates) != 1:
        raise ValueError("fetch the pinned clipper-sys 0.8.0 development crate first")
    destination = ROOT / "build/ocr-reuse-clipper-sys"
    if destination.exists():
        raise ValueError("development copy exists; refusing overwrite")
    shutil.copytree(candidates[0], destination)
    path = destination / "build.rs"
    source = path.read_text(encoding="utf-8")
    if source.count('.cpp(true)') != 1 or source.count('println!("cargo:rustc-link-lib=dylib=stdc++")') != 1:
        raise ValueError("unexpected upstream clipper build recipe")
    source = source.replace('.cpp(true)', '.cpp(true).cpp_link_stdlib("c++")')
    source = source.replace('println!("cargo:rustc-link-lib=dylib=stdc++")',
                            'println!("cargo:rustc-link-lib=dylib=c++")')
    path.write_text(source, encoding="utf-8")
    print(destination)


if __name__ == "__main__":
    main()

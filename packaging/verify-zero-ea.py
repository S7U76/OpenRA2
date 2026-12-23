#!/usr/bin/env python3
"""
Cross-platform Zero-EA asset verifier for OpenRA2 (repo root, engine root,
launcher assets, mods/ra2, and mods/yr).

Performs a multi-layer audit:
  1. Rejects banned EA/development extensions and backup/scratch patterns in mods/.
  2. Rejects any file matching generated EA art entries (known EA paths,
     installer map/campaign recipes, or an optional --art-manifest sha256 file).
  3. Rejects any binary/art asset (.shp, .pal, .png, .bin, .oramap, .zip) in mods/
     not explicitly allowlisted in packaging/asset-manifest.json.
  4. Scans repo root, engine/ root (when present), and launcher Assets/ to block
     stray extracted images, sprites, INI dumps, or EA artwork outside mods/.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import sys
from pathlib import Path


DEV_PATTERN = re.compile(r"\.bak(?:-|$)|\.v14-real$|(^|/)_")
GENERATED_EA_PATTERN = re.compile(
    r"^bits/(?:v3rocket-\d+\.png|structures/gtgcan-dense-barrel-\d+\.shp|"
    r"(?:cons|gi|ivan|rock|spy|yuri)-native\.png)$",
    re.IGNORECASE,
)


def load_json(path: Path):
    with path.open("r", encoding="utf-8") as handle:
        return json.load(handle)


def collect_generated_map_paths(repo_root: Path) -> tuple[set[str], set[str]]:
    ra2_generated: set[str] = set()
    yr_generated: set[str] = set()

    map_inputs = repo_root / "mods" / "ra2" / "installer" / "map-inputs.json"
    if map_inputs.is_file():
        for entry in load_json(map_inputs):
            name = entry["map"]
            ra2_generated.add(f"maps/{name}/map.bin")
            ra2_generated.add(f"maps/{name}/map.png")

    camp_inputs = repo_root / "mods" / "ra2" / "installer" / "campaign-inputs.json"
    if camp_inputs.is_file():
        for entry in load_json(camp_inputs):
            name = entry["map"]
            for f in ("campaign.ini", "map.bin", "map.png", "map.yaml"):
                ra2_generated.add(f"maps/{name}/{f}")

    mpr_inputs = repo_root / "mods" / "ra2" / "installer" / "ra2-mpr-inputs.json"
    if mpr_inputs.is_file():
        for name in load_json(mpr_inputs):
            ra2_generated.add(f"maps/{name}.mpr")

    yr_camp_inputs = repo_root / "mods" / "yr" / "installer" / "yr-campaign-inputs.json"
    if yr_camp_inputs.is_file():
        for entry in load_json(yr_camp_inputs):
            name = entry["map"]
            for f in ("campaign.ini", "map.bin", "map.png", "map.yaml"):
                yr_generated.add(f"maps/{name}/{f}")

    yr_yrm_inputs = repo_root / "mods" / "yr" / "installer" / "yr-yrm-inputs.json"
    if yr_yrm_inputs.is_file():
        for name in load_json(yr_yrm_inputs):
            yr_generated.add(f"maps/{name}.yrm")

    return ra2_generated, yr_generated


def load_optional_art_manifest(manifest_path: Path | None) -> tuple[set[str], set[str]]:
    ra2_set: set[str] = set()
    yr_set: set[str] = set()
    if manifest_path is None:
        return ra2_set, yr_set

    with manifest_path.open("r", encoding="utf-8") as handle:
        for raw_line in handle:
            line = raw_line.strip()
            if not line or "  " not in line:
                continue
            _, rel = line.split("  ", 1)
            rel = rel.strip().replace("\\", "/")
            if rel.lower().startswith("yr/"):
                yr_set.add(rel[3:].lower())
            else:
                ra2_set.add(rel.lower())
    return ra2_set, yr_set


def verify_repo(repo_root: Path, manifest_path: Path, art_manifest_path: Path | None) -> int:
    manifest = load_json(manifest_path)
    ra2_allow = {p.lower() for p in manifest["ra2FreeArt"]}
    yr_allow = {p.lower() for p in manifest["yrFreeArt"]}
    launcher_allow = {p.lower() for p in manifest.get("launcherFreeAssets", [])}
    banned_exts = {e.lower() for e in manifest["bannedExtensions"]}
    root_forbidden_exts = {e.lower() for e in manifest.get("rootForbiddenExtensions", manifest["bannedExtensions"])}
    checked_binary_exts = {e.lower() for e in manifest["checkedBinaryExtensions"]}
    ignored_build = {p.lower() for p in manifest.get("ignoredBuildArtifacts", [])}
    known_ea = {p.lower() for p in manifest.get("knownGeneratedEaPaths", [])}

    ra2_recipe_ea, yr_recipe_ea = collect_generated_map_paths(repo_root)
    ra2_manifest_ea, yr_manifest_ea = load_optional_art_manifest(art_manifest_path)

    violations: list[str] = []
    skipped_build: list[str] = []
    scanned = 0

    for mod_id, allowlist, recipe_ea, manifest_ea in (
        ("ra2", ra2_allow, {p.lower() for p in ra2_recipe_ea}, ra2_manifest_ea),
        ("yr", yr_allow, {p.lower() for p in yr_recipe_ea}, yr_manifest_ea),
    ):
        mod_dir = repo_root / "mods" / mod_id
        if not mod_dir.is_dir():
            violations.append(f"[Missing] Expected mod directory not found: mods/{mod_id}")
            continue

        for root, _, files in os.walk(mod_dir):
            for filename in sorted(files):
                full_path = Path(root) / filename
                rel_mod = full_path.relative_to(mod_dir).as_posix()
                rel_repo = f"mods/{mod_id}/{rel_mod}"
                rel_mod_lower = rel_mod.lower()

                if rel_repo.lower() in ignored_build:
                    skipped_build.append(rel_repo)
                    continue

                scanned += 1
                ext = full_path.suffix.lower()

                # Layer 1: Banned EA / dev extensions and backup patterns
                if ext in banned_exts or DEV_PATTERN.search(rel_mod):
                    violations.append(f"[Layer 1 - Banned EA/Dev] {rel_repo}")
                    continue

                # Layer 2: Generated EA art entries
                if (
                    rel_mod_lower in known_ea
                    or rel_mod_lower in recipe_ea
                    or rel_mod_lower in manifest_ea
                    or GENERATED_EA_PATTERN.match(rel_mod)
                ):
                    violations.append(f"[Layer 2 - Generated EA Art] {rel_repo}")
                    continue

                # Layer 3: Unaudited binary/art assets
                if ext in checked_binary_exts and rel_mod_lower not in allowlist:
                    violations.append(f"[Layer 3 - Unaudited Binary/Art] {rel_repo}")

    # Layer 4: Stray EA/image/INI files in repo root and engine/ root
    for label, check_dir in (("", repo_root), ("engine/", repo_root / "engine")):
        if not check_dir.is_dir():
            continue
        for entry in sorted(check_dir.iterdir()):
            if not entry.is_file():
                continue
            scanned += 1
            ext = entry.suffix.lower()
            if ext in root_forbidden_exts or DEV_PATTERN.search(entry.name):
                violations.append(f"[Layer 4 - Stray Root File] {label}{entry.name}")

    # Layer 4b: Launcher Assets allowlist (both source repo and staged runtime)
    for assets_dir in (repo_root / "OpenRA.RA2Launcher" / "Assets", repo_root / "Assets"):
        if not assets_dir.is_dir():
            continue
        rel_prefix = assets_dir.relative_to(repo_root).as_posix()
        for root, _, files in os.walk(assets_dir):
            for filename in sorted(files):
                full_path = Path(root) / filename
                rel_asset = full_path.relative_to(assets_dir).as_posix()
                scanned += 1
                if rel_asset.lower() not in launcher_allow:
                    violations.append(f"[Layer 4 - Unaudited Launcher Asset] {rel_prefix}/{rel_asset}")

    if skipped_build:
        print(f"Note: skipped {len(skipped_build)} ignored build artifact(s): {', '.join(skipped_build)}")

    if violations:
        print(f"FAILED Zero-EA verification: {len(violations)} violation(s) found across {scanned} scanned files:")
        for item in violations:
            print(f"  - {item}")
        return 1

    print(f"PASSED Zero-EA verification: 0 violations across {scanned} scanned files (mods, root, engine root, and launcher assets).")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="Verify repository/runtime contains zero EA or stray dev-backup assets.")
    parser.add_argument(
        "--root",
        type=Path,
        default=Path(__file__).resolve().parent.parent,
        help="Repository or runtime root directory (defaults to parent of packaging/).",
    )
    parser.add_argument(
        "--manifest",
        type=Path,
        default=None,
        help="Path to asset-manifest.json (defaults to <root>/packaging/asset-manifest.json).",
    )
    parser.add_argument(
        "--art-manifest",
        type=Path,
        default=None,
        help="Optional path to local-art.sha256 for additional generated-file cross-checking.",
    )
    args = parser.parse_args()

    repo_root = args.root.resolve()
    manifest_path = (args.manifest or (repo_root / "packaging" / "asset-manifest.json")).resolve()
    art_manifest_path = args.art_manifest.resolve() if args.art_manifest else None

    return verify_repo(repo_root, manifest_path, art_manifest_path)


if __name__ == "__main__":
    sys.exit(main())

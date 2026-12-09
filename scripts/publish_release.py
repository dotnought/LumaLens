#!/usr/bin/env python3
"""Verify a GitHub release's assets and publish it only after the draft is complete."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import tempfile
import time
from zipfile import ZipFile

from release_notes import CINEMACHINE_LICENSE, VERSION_TAG, numeric_version, package_name, render

INSTALL_DLL = "BepInEx/plugins/LumaLens/LumaLens.dll"


def gh(*arguments):
    return subprocess.check_output(["gh", *map(str, arguments)], text=True).strip()


def api(path):
    return json.loads(gh("api", path))


def releases(repo, tag):
    rows = gh("api", "--paginate", f"repos/{repo}/releases?per_page=100", "--jq", ".[] | @json")
    found = [item for item in map(json.loads, rows.splitlines()) if item["tag_name"] == tag]
    if len(found) > 1:
        raise ValueError(f"More than one release is associated with {tag}.")
    return found[0] if found else None


def wait_for_release(repo, tag, *, public=False, assets=0):
    for attempt in range(8):
        release = releases(repo, tag)
        if release and (not public or not release["draft"]) and len(release["assets"]) >= assets:
            return release
        if attempt < 7:
            time.sleep(2)
    raise ValueError(f"GitHub has not made the expected release state visible for {tag}.")

def check_tag(repo, tag, commit, allow_missing=False):
    refs = api(f"repos/{repo}/git/matching-refs/tags/{tag}")
    exact = next((ref for ref in refs if ref["ref"] == f"refs/tags/{tag}"), None)
    if exact is None:
        if allow_missing:
            return
        raise ValueError(f"Missing remote tag {tag}.")
    target = exact["object"]
    while target["type"] == "tag":
        target = api(f"repos/{repo}/git/tags/{target['sha']}")["object"]
    if target["type"] != "commit" or target["sha"] != commit:
        raise ValueError(f"Remote tag {tag} points to {target['sha']}, expected {commit}.")


def hash_file(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def local_assets(path, tag, development):
    zips = [package_name(tag, False)]
    if development:
        zips.append(package_name(tag, True))
    expected = [name for zip_name in zips for name in (zip_name, f"{zip_name}.sha256")]
    files = {file.name: file for file in path.iterdir() if file.is_file()}
    if set(files) != set(expected):
        raise ValueError(f"Expected exactly {', '.join(sorted(expected))}. Found {', '.join(sorted(files))}.")
    required_members = {INSTALL_DLL, "README.txt", "LICENSE"}
    if tuple(map(int, numeric_version(tag).split("."))) >= (1, 1, 0):
        required_members.add(CINEMACHINE_LICENSE)
    for name in zips:
        checksum = files[f"{name}.sha256"].read_text(encoding="ascii").split()
        if checksum != [hash_file(files[name]), name]:
            raise ValueError(f"Checksum verification failed for {name}.")
        with ZipFile(files[name]) as archive:
            members = archive.namelist()
            if len(members) != len(required_members) or set(members) != required_members or archive.testzip():
                raise ValueError(f"Unexpected or damaged installation ZIP {name}.")
            dll = archive.read(INSTALL_DLL)
            if dll[:2] != b"MZ" or (b"CameraDiagnostics\0" in dll) != (name == package_name(tag, True)):
                raise ValueError(f"Unexpected DLL or build flavor in {name}.")
    return {name: files[name] for name in expected}


def verify_assets(release, files, repo, tag, allow_missing=False):
    actual = {asset["name"]: asset for asset in release["assets"]}
    if len(actual) != len(release["assets"]) or set(actual) - set(files):
        raise ValueError(f"The GitHub release {tag} has duplicate or unexpected assets.")
    for name, asset in actual.items():
        digest = asset.get("digest")
        if not digest:
            with tempfile.TemporaryDirectory() as temp:
                target = Path(temp) / name
                gh("release", "download", tag, "--repo", repo, "--pattern", name, "--output", target)
                digest = f"sha256:{hash_file(target)}"
        if (asset["state"] != "uploaded" or asset["size"] != files[name].stat().st_size or
                digest != f"sha256:{hash_file(files[name])}"):
            raise ValueError(f"{tag} already contains {name} with a different or incomplete upload.")
    missing = set(files) - set(actual)
    if missing and not allow_missing:
        raise ValueError(f"Missing assets for {tag}: {', '.join(sorted(missing))}.")
    return missing


def publish(args):
    tag, repo, commit = args.tag, args.repo, args.commit
    notes = render(tag, commit, args.docs_commit or commit, args.historical_stable, args.development, args.historical)
    files = local_assets(args.assets, tag, args.development)
    check_tag(repo, tag, commit, allow_missing=args.historical)
    release = releases(repo, tag)

    if release and not release["draft"]:
        check_tag(repo, tag, commit)
        verify_assets(release, files, repo, tag)
        print(f"{tag} is already published with all expected assets. {release['html_url']}")
        return

    title = f"Luma Lens {tag}"
    if release is None:
        with tempfile.TemporaryDirectory() as temp:
            notes_path = Path(temp) / "notes.md"
            notes_path.write_text(notes, encoding="utf-8")
            create = ["release", "create", tag, "--repo", repo, "--target", commit, "--title", title,
                      "--notes-file", notes_path, "--draft", "--latest=false"]
            if not args.historical:
                create.append("--verify-tag")
            if not args.historical_stable:
                create.append("--prerelease")
            gh(*create)
        release = wait_for_release(repo, tag)

    if not release or not release["draft"] or release["name"] != title or release["body"].strip() != notes.strip():
        raise ValueError(f"Found an unrelated draft for {tag}; leaving it in place.")
    if args.historical and release["target_commitish"] != commit:
        raise ValueError(f"The draft for {tag} targets a different commit.")
    missing = verify_assets(release, files, repo, tag, allow_missing=True)
    for name, file in files.items():
        if name in missing:
            gh("release", "upload", tag, file, "--repo", repo)
    verify_assets(wait_for_release(repo, tag, assets=len(files)), files, repo, tag)
    check_tag(repo, tag, commit, allow_missing=args.historical)

    stable = args.historical_stable
    gh("release", "edit", tag, "--repo", repo, "--draft=false",
       f"--prerelease={str(not stable).lower()}", f"--latest={str(stable).lower()}")
    published = wait_for_release(repo, tag, public=True, assets=len(files))
    check_tag(repo, tag, commit)
    verify_assets(published, files, repo, tag)
    if published["draft"] or published["prerelease"] == stable:
        raise ValueError(f"GitHub did not publish {tag} with the requested classification.")
    print(published["html_url"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tag")
    parser.add_argument("--repo", required=True)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--assets", type=Path, required=True)
    parser.add_argument("--development", action="store_true")
    parser.add_argument("--historical", action="store_true",
                        help="Backfill original artifacts for an older source commit.")
    parser.add_argument("--docs-commit", help="Pin notes to the commit containing the shared documentation.")
    parser.add_argument("--historical-stable", action="store_true",
                        help="Apply a gameplay-confirmed stable classification during historical backfill.")
    args = parser.parse_args()
    if args.historical_stable and not args.historical:
        parser.error("--historical-stable requires --historical.")
    if not VERSION_TAG.fullmatch(args.tag):
        parser.error("Expected a version tag such as v1.2.3 or v1.2.3-rc1.")
    if not args.historical and not args.development:
        parser.error("Automated releases require both build flavors.")
    if not re.fullmatch(r"[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+", args.repo):
        parser.error("Expected a GitHub repository in owner/name format.")
    try:
        publish(args)
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Release failed: {error}\n")


if __name__ == "__main__":
    main()

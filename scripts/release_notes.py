#!/usr/bin/env python3
"""Validate a release version and render its notes or its packaged player guide."""

import argparse
from pathlib import Path
import re
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
DOCS = ROOT / "docs"
PROJECT = ROOT / "src" / "LumaLens"
VERSION_NUMBER = r"(?:0|[1-9][0-9]*)"
BASE_VERSION = rf"{VERSION_NUMBER}\.{VERSION_NUMBER}\.{VERSION_NUMBER}"
VERSION_SUFFIX = r"(?:-rc[1-9][0-9]*)?"
VERSION_TAG = re.compile(rf"v(?P<base>{BASE_VERSION}){VERSION_SUFFIX}")
CINEMACHINE_LICENSE = "Unity-Cinemachine.txt"
REPO_URL = "https://github.com/dotnought/LumaLens"


def numeric_version(tag):
    match = VERSION_TAG.fullmatch(tag)
    if not match:
        raise ValueError(f"Expected a tag such as v1.2.3 or v1.2.3-rc1, received {tag!r}.")
    return match["base"]


def package_name(tag, development):
    version = tuple(map(int, numeric_version(tag).split(".")))
    if version < (1, 0, 12):
        suffix = "-dev" if development else ""
    else:
        suffix = "-Development" if development else "-Consumer"
    return f"LumaLens-{tag}{suffix}.zip"


def release_sections(tag):
    numeric_version(tag)
    changelog = (ROOT / "CHANGELOG.md").read_text(encoding="utf-8")
    blocks = re.split(rf"^## ({BASE_VERSION}{VERSION_SUFFIX})[ \t]*$", changelog, flags=re.M)
    matches = [block for version, block in zip(blocks[1::2], blocks[2::2]) if version == tag[1:]]
    if len(matches) != 1:
        raise ValueError(f"CHANGELOG.md must contain exactly one section for {tag}.")
    pieces = re.split(r"^### (.+?)[ \t]*$", matches[0], flags=re.M)
    if pieces[0].strip():
        raise ValueError(f"Place all notes for {tag} under third-level headings in CHANGELOG.md.")
    sections = dict(zip(pieces[1::2], (body.strip() for body in pieces[2::2])))
    if len(sections) != len(pieces[1::2]):
        raise ValueError(f"Duplicate changelog subheading for {tag}.")
    for key in ("What's New", "Compatibility", "Known Issues"):
        if not sections.get(key):
            raise ValueError(f"Missing {key!r} in the {tag} section of CHANGELOG.md.")
    return sections


def validate_version(tag):
    sections = release_sections(tag)
    version = ET.parse(PROJECT / "LumaLens.csproj").findtext("PropertyGroup/Version")
    plugin = (PROJECT / "Plugin.cs").read_text(encoding="utf-8")
    constants = re.findall(r'\bconst string Version\s*=\s*"([^"]+)"\s*;', plugin)
    loader_constants = re.findall(r'\bconst string LoaderVersion\s*=\s*"([^"]+)"\s*;', plugin)
    if tag[1:] != version or constants != [version]:
        raise ValueError(f"Tag {tag} does not match the project version {version!r} and plugin version {constants!r}.")
    if loader_constants != [numeric_version(tag)]:
        raise ValueError(f"BepInEx LoaderVersion must equal {numeric_version(tag)}.")
    return sections


def doc(name):
    return (DOCS / f"{name}.md").read_text(encoding="utf-8").strip()


def player_guide(docs_commit=None):
    body = doc("playing").split("\n", 1)[1].strip()
    link = f"{REPO_URL}/blob/{docs_commit}/docs/configuration.md" if docs_commit else f"{REPO_URL}/releases"
    return body.replace("(configuration.md)", f"({link})")


def package_guide(tag, development):
    flavor = "Development" if development else "Consumer"
    guidance = f"# Luma Lens {tag} ({flavor})\n\nSee Luma Island your way.\n\n{player_guide()}\n"
    if development:
        guidance += "\n#" + doc("diagnostics") + "\n"
    guidance = re.sub(r"\[([^]]+)\]\((https?://[^)]+)\)", r"\1 (\2)", guidance)
    guidance = re.sub(r"^#{1,3} (.+)$", lambda match: match[1].upper(), guidance, flags=re.M)
    return guidance.replace("**", "").replace("`", "")


def render(tag, commit, docs_commit, stable, development, historical):
    sections = release_sections(tag) if historical else validate_version(tag)
    for sha in (commit, docs_commit):
        if not re.fullmatch(r"[0-9a-f]{40}", sha):
            raise ValueError("Source and documentation references must be full commit SHAs.")
    consumer = package_name(tag, False)
    downloads = f"{REPO_URL}/releases/download/{tag}"
    flavor = ""
    diagnostics = ""
    if development:
        development_name = package_name(tag, True)
        flavor = (
            f"**[Development ZIP]({downloads}/{development_name})** · For diagnostics, profiling, and testing. "
            "It uses the same installation path and player settings. Its matching checksum verifies that ZIP."
        )
        diagnostics = "\n#" + doc("diagnostics").replace("# Development diagnostics", "# Development Diagnostics", 1) + "\n"

    guide = player_guide(docs_commit).replace(
        "\n## Installation", "\n" + sections["Compatibility"] + "\n\n## Installation"
    )
    configuration = sections.get("Configuration")
    if configuration:
        guide = guide.replace("\n## Uninstall", "\n" + configuration + "\n\n## Uninstall")
    classification = "Originally published as a pre-release"
    if historical:
        classification = "Stable release" if stable else "Pre-release"
    values = dict(
        TAG=tag, CLASSIFICATION=classification,
        SOURCE_URL=f"{REPO_URL}/tree/{commit}", CHANGES=sections["What's New"],
        FEATURES=sections.get("Features") or doc("features"),
        PLAYING=guide,
        CONSUMER=consumer, CONSUMER_URL=f"{downloads}/{consumer}", BUILD_FLAVORS=flavor, REPO_URL=REPO_URL,
        KNOWN_ISSUES=sections["Known Issues"], DIAGNOSTICS=diagnostics,
    )
    result = re.sub(r"\{\{([A-Z_]+)\}\}", lambda match: values[match[1]], doc("release-template"))
    if "{{" in result or "}}" in result:
        raise ValueError("The release notes contain unresolved template placeholders.")
    return re.sub(r"\n{3,}", "\n\n", result).strip() + "\n"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tag")
    parser.add_argument("--commit", help="Exact source commit for the release.")
    parser.add_argument("--docs-commit", help="Commit containing the shared documentation. Defaults to --commit.")
    parser.add_argument("--output", type=Path, help="Write the notes to this path.")
    parser.add_argument("--stable", action="store_true")
    parser.add_argument("--development", action="store_true")
    parser.add_argument("--historical", action="store_true", help="Use release history instead of the checkout's version.")
    args = parser.parse_args()
    try:
        if not args.output:
            validate_version(args.tag)
        elif not args.commit:
            parser.error("--output requires --commit.")
        else:
            args.output.write_text(
                render(args.tag, args.commit, args.docs_commit or args.commit, args.stable, args.development, args.historical),
                encoding="utf-8",
            )
    except (ValueError, KeyError) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()

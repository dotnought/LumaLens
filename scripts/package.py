#!/usr/bin/env python3
"""Package the Release DLL and verify the resulting install archive."""

import argparse
import hashlib
import xml.etree.ElementTree as ET
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

ROOT = Path(__file__).resolve().parents[1]
PLUGIN = ROOT / "src" / "LumaLens"
PROJECT = ET.parse(PLUGIN / "LumaLens.csproj")
VERSION = PROJECT.findtext("PropertyGroup/Version")
FRAMEWORK = PROJECT.findtext("PropertyGroup/TargetFramework")
DLL = PLUGIN / "bin" / "Release" / FRAMEWORK / "LumaLens.dll"
PAYLOAD = {
    "BepInEx/plugins/LumaLens/LumaLens.dll": DLL,
    "README.txt": ROOT / "README.txt",
    "LICENSE": ROOT / "LICENSE",
}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT / "dist")
    parser.add_argument("--expected-tag", help="Verify that the build version matches a Git tag.")
    options = parser.parse_args()

    if options.expected_tag and options.expected_tag != f"v{VERSION}":
        parser.error(f"{options.expected_tag} does not match the plugin version v{VERSION}.")
    if not DLL.is_file() or DLL.read_bytes()[:2] != b"MZ":
        parser.error(f"Build the Release plugin before packaging. Expected {DLL}.")

    options.output.mkdir(parents=True, exist_ok=True)
    package = options.output / f"LumaLens-v{VERSION}.zip"
    with ZipFile(package, mode="w", compression=ZIP_DEFLATED, compresslevel=9) as archive:
        for name, path in PAYLOAD.items():
            member = ZipInfo(name, date_time=(2020, 1, 1, 0, 0, 0))
            member.create_system = 3
            member.external_attr = 0o100644 << 16
            archive.writestr(member, path.read_bytes(), compress_type=ZIP_DEFLATED, compresslevel=9)

    with ZipFile(package) as archive:
        if archive.namelist() != list(PAYLOAD) or archive.testzip() is not None:
            raise RuntimeError("Unexpected or damaged package contents.")
        for name, path in PAYLOAD.items():
            if archive.read(name) != path.read_bytes():
                raise RuntimeError(f"Packaged file differs from the input: {name}")

    digest = hashlib.sha256(package.read_bytes()).hexdigest()
    checksum = package.with_suffix(".zip.sha256")
    checksum.write_bytes(f"{digest}  {package.name}\n".encode("ascii"))
    print(f"{digest}  {package}")


if __name__ == "__main__":
    main()

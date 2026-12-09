#!/usr/bin/env python3
"""Package and verify an installation ZIP for the selected build."""

import argparse
import hashlib
from datetime import datetime, timedelta
import xml.etree.ElementTree as ET
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

from release_notes import CINEMACHINE_LICENSE, package_guide, package_name

ROOT = Path(__file__).resolve().parents[1]
PLUGIN = ROOT / "src" / "LumaLens"
PROJECT = ET.parse(PLUGIN / "LumaLens.csproj")
VERSION = PROJECT.findtext("PropertyGroup/Version")
FRAMEWORK = PROJECT.findtext("PropertyGroup/TargetFramework")

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--configuration", choices=("Release", "Development"), default="Release")
    parser.add_argument("--output", type=Path, default=ROOT / "dist")
    parser.add_argument("--expected-tag", help="Verify that the build version matches a Git tag.")
    options = parser.parse_args()

    if options.expected_tag and options.expected_tag != f"v{VERSION}":
        parser.error(f"{options.expected_tag} does not match the plugin version v{VERSION}.")
    dll = PLUGIN / "bin" / options.configuration / FRAMEWORK / "LumaLens.dll"
    if not dll.is_file():
        parser.error(f"Build the {options.configuration} plugin before packaging. Expected {dll}.")
    binary = dll.read_bytes()
    development = options.configuration == "Development"
    if binary[:2] != b"MZ" or (b"CameraDiagnostics\0" in binary) != development:
        parser.error(f"{dll} does not match the requested {options.configuration} build.")
    payload = {
        "BepInEx/plugins/LumaLens/LumaLens.dll": binary,
        "README.txt": package_guide(f"v{VERSION}", development).encode("utf-8"),
        "LICENSE": (ROOT / "LICENSE").read_bytes(),
        CINEMACHINE_LICENSE: (ROOT / "licenses" / CINEMACHINE_LICENSE).read_bytes(),
    }

    # BepInEx TypeLoader caches plugin metadata by the DLL's last-write timestamp.
    # Give different binaries different DOS timestamps while keeping rebuilds reproducible.
    slots = 20 * 365 * 24 * 60 * 15
    slot = int.from_bytes(hashlib.sha256(binary).digest()[:8], "big") % slots
    dll_timestamp = (datetime(2000, 1, 1) + timedelta(seconds=4 * slot + 2 * development)).timetuple()[:6]

    options.output.mkdir(parents=True, exist_ok=True)
    package = options.output / package_name(f"v{VERSION}", development)
    with ZipFile(package, mode="w", compression=ZIP_DEFLATED, compresslevel=9) as archive:
        for name, data in payload.items():
            member = ZipInfo(name, date_time=dll_timestamp if name.endswith(".dll") else (2020, 1, 1, 0, 0, 0))
            member.create_system = 3
            member.external_attr = 0o100644 << 16
            archive.writestr(member, data, compress_type=ZIP_DEFLATED, compresslevel=9)

    with ZipFile(package) as archive:
        if archive.namelist() != list(payload) or archive.testzip() is not None:
            raise RuntimeError("Unexpected or damaged package contents.")
        for name, data in payload.items():
            if archive.read(name) != data:
                raise RuntimeError(f"Packaged file differs from the input: {name}")

    digest = hashlib.sha256(package.read_bytes()).hexdigest()
    checksum = package.with_suffix(".zip.sha256")
    checksum.write_bytes(f"{digest}  {package.name}\n".encode("ascii"))
    print(f"{digest}  {package}")


if __name__ == "__main__":
    main()

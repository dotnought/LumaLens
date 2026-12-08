# Maintaining releases

## Publish a version

1. Update `<Version>` in `src/LumaLens/LumaLens.csproj` and the BepInEx `Version` constant in `src/LumaLens/Plugin.cs`.
2. Add a `## X.Y.Z` entry to [CHANGELOG.md](../CHANGELOG.md). Include `### What's New`, `### Compatibility`, and `### Known Issues`. Use the optional `### Features` or `### Configuration` sections only for details specific to that version.
3. Commit the update, then run `git tag -a vX.Y.Z -m "Luma Lens vX.Y.Z"` and `git push origin vX.Y.Z`.
4. GitHub Actions builds both DLLs, verifies them with the existing tests and Mono checks, generates the notes from the changelog and shared docs, and publishes the completed pre-release. From v1.0.12 its files are `LumaLens-vX.Y.Z-Consumer.zip` and `LumaLens-vX.Y.Z-Development.zip`, each followed by its matching SHA-256 file. Ordinary branch and PR runs upload CI artifacts.
5. After successful gameplay validation, edit the GitHub Release, clear **Set as a pre-release**, and select **Set as the latest release**. Keep older tags and assets available for rollback.

The tag, project, and BepInEx versions must match. A rerun verifies assets against an existing release. It preserves the attached files and the release classification. If a published version needs a new binary, publish a new version. An unpublished draft can be resumed if its existing assets match the build.

Keep installation, updating, controls, and basic configuration in [Playing with Luma Lens](playing.md). Use the [configuration reference](configuration.md) for setting details. The release template and packaged quick start share the player guide. Release pages link to documentation pinned to the source commit used to generate the notes.

## Local build and verification

Use the .NET SDK pinned in `global.json`, Python 3, and Mono.

```sh
dotnet restore LumaLens.sln --locked-mode
dotnet build LumaLens.sln -c Release --no-restore
dotnet test LumaLens.sln -c Release --no-build --no-restore
dotnet build LumaLens.sln -c Development --no-restore
bash scripts/check-runtime.sh
python3 scripts/package.py --configuration Release
python3 scripts/package.py --configuration Development
```

The runtime check uses the official Windows BepInEx distribution and public Unity reference assemblies. It audits both DLLs and runs the existing Harmony, tracking, and orbit fixtures. Packaging writes both ZIPs and checksum files to `dist/`.

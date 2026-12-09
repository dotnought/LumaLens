# Third-party references

The Luma Lens ZIP contains the Luma Lens DLL, installation instructions and applicable licenses.

## Adapted source

Parts of the collision pipeline are adapted from Cinemachine 3.1.8, copyright © 2025 Unity Technologies ApS. The source is pinned at `d4eb4f2b90295cdd615a49d5cbbc89f9f0fa46d5`. The adapted portions carry the [Unity Companion Cinemachine Code License](licenses/Unity-Cinemachine.txt), which is included in both ZIPs. The [port notes](docs/cinemachine-port.md) identify the adapted methods.

## Build and installation references

- **BepInEx.Core 5.4.21** and **BepInEx.BaseLib 5.4.20** are MIT-licensed development references from the BepInEx NuGet feed. Installers obtain BepInEx separately. [BepInEx license](https://github.com/BepInEx/BepInEx/blob/master/LICENSE)
- **HarmonyX 2.9.0** is an MIT-licensed development reference matching the Harmony version bundled with BepInEx 5.4.23.6. [HarmonyX license](https://github.com/BepInEx/HarmonyX/blob/master/LICENSE)
- **UnityEngine.Modules 2022.3.62** is a compile-time Unity API reference package from the BepInEx feed. The game supplies the Unity runtime and Unity Input System. [BepInEx package feed](https://nuget.bepinex.dev/)
- **Microsoft.NETFramework.ReferenceAssemblies 1.0.3** supplies the public .NET Framework 4.7.2 compilation references. The Unity Mono runtime supplies the matching runtime APIs. [Microsoft reference assemblies](https://www.nuget.org/packages/Microsoft.NETFramework.ReferenceAssemblies/)
- **ConfigurationManager** is an optional companion plugin distributed by its authors under the MIT license. [ConfigurationManager](https://github.com/BepInEx/BepInEx.ConfigurationManager)
- Exact build and test dependency versions and package hashes are recorded in the project lock files.

Camera Control by devopsdinosaur is a separately licensed project consulted for historical context. Luma Lens contains no Camera Control source or binaries. [Camera Control](https://github.com/devopsdinosaur/luma-island-mods/tree/master/camera_control)

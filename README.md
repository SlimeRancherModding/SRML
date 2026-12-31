# Slime Rancher Mod Loader #
A completely open source mod loader and moddding framework for the game Slime Rancher

## Installation ##
Close the game and run `SRMLInstaller.exe` (Windows) or `SRMLInstaller` (Linux). If it can't find the game, pass the game directory as an argument. Mods go in the game's `SRML/Mods` folder.

Run the installer again to update or uninstall SRML, or to restore it after a game update.

## Building ##
Requires NuGet and MSBuild with the .NET Framework 4.7.2 targeting pack (Mono MSBuild on Linux). On Windows, omit `mono`.

```sh
nuget restore SRML.sln
msbuild tools/Publicize/Publicize.csproj
mono tools/Publicize/bin/Release/SRML.Publicize.exe "<game>/SlimeRancher_Data/Managed/Assembly-CSharp.dll" "<output>/Assembly-CSharp.dll"
msbuild SRML.sln /p:Configuration=Release "/p:GameRoot=<game>" "/p:PublicizedAssemblyPath=<output>/Assembly-CSharp.dll"
```

Publicize the original `Assembly-CSharp.dll`, not one patched by SRML, and use absolute paths.

The native Linux installer also needs the .NET 10 SDK, clang and zlib headers. Build releases on an old distribution such as Ubuntu 20.04, since the result needs a glibc at least as new as the build machine's.

```sh
dotnet publish SRMLInstaller/Linux/SRMLInstaller.Linux.csproj -c Release -o artifacts/linux-x64
```

To run the tests, passing either installer:

```sh
msbuild tests/Tests.csproj
mono tests/bin/Tests.exe SRMLInstaller/bin/Release/SRMLInstaller.exe
```

## Developing with SRML ##
To create a mod, follow the [**wiki**](https://github.com/SlimeRancherModding/SRML/wiki).

## Acknowledgements ##
* CabbageCrow and his wonderful [Assembly Publicizer](https://github.com/CabbageCrow/AssemblyPublicizer)
* The amazing [Harmony Runtime Patching Library](https://github.com/pardeike/Harmony)
* Aidanamite and MegaPiggy for contributing a ton of code via PRs and SRMLRegistryFixes
# Third-party software

The All-in-One Patcher is released under the GNU General Public License version 3 (see `LICENSE`), because the libraries it is built on require that.

Most of these libraries are downloaded from nuget.org when you build the patcher. The exception is Mutagen: the patcher needs a build of it with fixes that aren't in a published version yet, so its three packages are in `packages/`. Their full source is public, as GPL-3.0 asks: https://github.com/Krawphish37/Mutagen, branch `fixes31` (Mutagen's upstream code at commit 9da101acf2847a36d5b8e667c1bb92dedf981ca3, plus the changes on that branch).

The ready-made `AIOPatcher.exe` (on Nexus) has all of these, and the .NET runtime, packed inside it.

| Library | Version | License | Source |
|---|---|---|---|
| Mutagen.Bethesda.Starfield, .Core, .Kernel | 0.55.0-fixes.31 (modified; in `packages/`) | GPL-3.0-only | https://github.com/Krawphish37/Mutagen/branches (branch fixes31) (upstream: https://github.com/Mutagen-Modding/Mutagen) |
| Noggog.CSharpExt | 4.3.0 | GPL-3.0 | https://github.com/Noggog/CSharpExt |
| Loqui | 3.7.0 | GPL-3.0 | https://github.com/Noggog/Loqui |
| GameFinder.Common, .RegistryUtils, .StoreHandlers.GOG, .StoreHandlers.Steam, .StoreHandlers.Xbox, .Wine | 4.9.0 | GPL-3.0-only | https://github.com/erri120/GameFinder |
| NexusMods.Paths | 0.19.1 | GPL-3.0-only | https://github.com/Nexus-Mods/NexusMods.Paths |
| Reloaded.Memory | 9.4.2 | GPL-3.0 (parts MIT) | https://github.com/Reloaded-Project/Reloaded.Memory |
| Microsoft.Extensions.DependencyInjection.Abstractions, .Logging.Abstractions | 9.0.4 | MIT | https://github.com/dotnet/runtime |
| DynamicData | 9.4.31 | MIT | https://github.com/reactivemarbles/DynamicData |
| FluentResults | 3.15.2 | MIT | https://github.com/altmann/FluentResults |
| ini-parser-netstandard | 2.5.3 | MIT | https://github.com/rickyah/ini-parser |
| K4os.Compression.LZ4, .Streams | 1.3.8 | MIT | https://github.com/MiloszKrajewski/K4os.Compression.LZ4 |
| K4os.Hash.xxHash | 1.0.8 | MIT | https://github.com/MiloszKrajewski/K4os.Hash.xxHash |
| OneOf | 3.0.271 | MIT | https://github.com/mcintyre321/OneOf |
| SharpZipLib | 1.4.2 | MIT | https://github.com/icsharpcode/SharpZipLib |
| StrongInject | 1.4.4 | MIT | https://github.com/YairHalberstadt/stronginject |
| System.IO.Abstractions, TestableIO.System.IO.Abstractions, .Wrappers | 22.1.1 | MIT | https://github.com/TestableIO/System.IO.Abstractions |
| System.Reactive | 6.1.0 | MIT | https://github.com/dotnet/reactive |
| Testably.Abstractions.FileSystem.Interface | 10.1.0 | MIT | https://github.com/Testably/Testably.Abstractions |
| TransparentValueObjects.Abstractions | 1.1.0 | MIT | https://github.com/erri120/TransparentValueObjects |
| ValveKeyValue | 0.13.1.398 | MIT | https://github.com/ValveResourceFormat/ValveKeyValue |
| .NET runtime and Windows Forms (inside the ready-made exe only) | 10.0 | MIT | https://github.com/dotnet/runtime, https://github.com/dotnet/winforms |

## Not included

- **Starfield and its plugins, and any mod's plugins or assets.** The patcher ships none of them. It reads the copies already on your computer and writes its patches next to the mod you pick.
- **DarkStar - Total Gameplay Overhaul and DarkStar Manufacturing.** The DSTGO and DSM options build patches for them; you need your own copies, and they belong to their authors.

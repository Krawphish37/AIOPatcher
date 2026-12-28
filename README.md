# All-in-One Patcher for Starfield

One program that builds compatibility patches (`.esm`) for a Starfield weapon or armor mod: SwapNSave, SwapNSavePlus and ModRequired loose-mod patches, Magnetic Weapon Holsters keywords, and Mk.II/Mk.III integration for DarkStar - Total Gameplay Overhaul 2.1 and DarkStar Manufacturing 3.0. It also has two utilities: DSTGO UI Declutter and an OMOD Merger.

**Players:** you don't need this source. Download the ready-made program from the [Releases page](https://github.com/Krawphish37/AIOPatcher/releases/latest): unzip it and double-click `AIOPatcher.exe`. It needs nothing installed, and its `README.txt` explains every option.

This repository is the source code, published under the GNU General Public License v3 (`LICENSE`).

## What it does
- **SwapNSave / SwapNSavePlus / ModRequired:** loose mod items for weapon mods, extra or changed recipes, free standard parts.
- **Magnetic Weapon Holsters** (all, pistols only, melee only): adds the `xR_Holster` / `xR_HolsterMelee` keywords by name, the way DarkStar's native support works, so the Magnetic Weapon Holsters mod is never a master. Polearms, staffs and spears get no holster unless the user chooses it.
- **DarkStar - Total Gameplay Overhaul 2.1 (DSTGO):** Mk.II and Mk.III weapons and Mk.II armor built the way darkstar.esm builds its own, with quality tiers up to Mythic, recipes, legendary codices, leveled enemies and ship pilots. Only darkstar.esm 2.1.0 is accepted.
- **DarkStar Manufacturing 3.0 (DSM):** Mk.II/Mk.III crafting the way DSM builds its own, with tiers up to Relic. Only DSM 3.0.0 is accepted.
- **DSTGO UI Declutter:** hides quality names and empty slot lines in DarkStar's item cards.
- **OMOD Merger:** a three-way merge of weapon and armor mod (OMOD) edits from the active load order.

Every patcher reads only the target mod, its masters and (for DSTGO/DSM) the DarkStar plugin, like the xEdit scripts it grew out of. The OMOD Merger reads the active load order. All tables and settings are built into the program; there are no config files.

## Building
You need:
- Windows
- **The .NET 10 SDK:** `winget install Microsoft.DotNet.SDK.10`

The patcher uses a build of Mutagen with Starfield fixes that aren't in a published version yet. Its three packages are in `packages/`, and `nuget.config` points there (the source: https://github.com/Krawphish37/Mutagen, branch `fixes31`; see `THIRD_PARTY_NOTICES.md`). Everything else comes from nuget.org.

```powershell
dotnet build "ModRequired SwapNSave All-in-One Patcher.csproj" -c Release
```

The one-file exe that ships on Nexus:

```powershell
dotnet publish "ModRequired SwapNSave All-in-One Patcher.csproj" -c Release -o publish
```

`publish\AIOPatcher.exe` is self-contained (the .NET runtime is inside) and carries its own debug information, so error reports show file and line numbers.

## Running
- Double-click: the window.
- `AIOPatcher.exe --console`: the text menu.
- `AIOPatcher.exe --help`: every command-line option, e.g. `AIOPatcher.exe --dstgo MyMod.esm --multiplier 1`.
- `AIOPatcher.exe --data "<folder>"`: work on another copy of the game than the installed one.

Close SF1Edit/xEdit and Vortex before running; they lock `.esm` files. The patch is written next to the target mod. It's written to a temporary file first and swapped in at the end, so an interrupted run never leaves a broken patch.

## With Mod Organizer 2
MO2 shows your mods only to programs it starts, so add `AIOPatcher.exe` to MO2's program list and run it from there (since 1.0.1; version 1.0 crashed there on newer PCs). A new patch lands in MO2's Overwrite; check its box in the Plugins tab. A copied game folder ("Stock Game") is found through MO2's settings, and the window's **Change...** button or `--data` names another one. The steps are in the zip's `README.txt`.

## Credits
- Built on [Mutagen](https://github.com/Mutagen-Modding/Mutagen) by Noggog and contributors.
- DarkStar - Total Gameplay Overhaul and DarkStar Manufacturing belong to their authors; this project only builds compatibility patches for them.

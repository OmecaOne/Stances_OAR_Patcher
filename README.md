# Stances OAR Patcher

Makes any installed Open Animation Replacer (OAR) or DAR moveset play only in the stances you choose, for
[Stances - Dynamic Animation Sets](https://www.nexusmods.com/skyrimspecialedition/mods/40484).
Movesets you don't patch keep playing in Neutral stance.

The original moveset is never changed. The patcher writes a new MO2 mod, `Stances Patch - <moveset> (<stances>)`,
with a `user.json` next to each patched submod. OAR uses a `user.json` instead of the submod's own `config.json`,
so enabling the patch mod above the moveset makes it stance-exclusive, and disabling it undoes everything.

## What it does
- Pick a moveset (any enabled MO2 mod with OAR or DAR animations), tick all or some of its submods.
- Pick one or more stances (High / Mid / Low; several = any of them). The condition is the Stances perk,
  so patches work with Stances 1.5.x and 2.x.
- Priorities: keep, add an offset, or pack into a band (default from 2,120,000,000, same order as before),
  and edit any submod's priority by hand. Duplicate priorities against every enabled mod are flagged.
- DAR folders: upgraded to named OAR submods (pack "<mod> (DAR)") that use the DAR folder's animations through
  `overrideAnimationsFolder`; the DAR folder itself is switched off with a `user.json`. No animation files are copied.
  Or kept as DAR with the stance check put in front of `_conditions.txt` (folders the converter can't read are
  always kept this way).
- Readable names: sections named only by a priority number get a name from the mod's label folders (empty
  "<priority>-<text>" folders some movesets use as separators) or from their conditions ("Sword, Player"), and the
  label goes into the description, so both are searchable in OAR's menu. Every name can be edited before writing.
- Existing Stances conditions in a moveset are replaced by the new ones (optional).

## Requirements
- Windows, [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64).
- Mod Organizer 2 (the patcher reads the mods folder and the profile's `modlist.txt`).
- In game: Stances - Dynamic Animation Sets and Open Animation Replacer.

## Usage
GUI: run `StancesOARPatcher.exe`. It finds your MO2 instance from MO2's own settings (global instances in
`%LOCALAPPDATA%\ModOrganizer`, or the portable MO2 it sits in); if there is none or several, it asks you to choose,
or pick the folder yourself with **Choose folder…** (MO2's mods folder or its base folder). Choose the profile,
pick a mod (disabled mods can be shown too), tick submods and stances, check priorities and names, **Write patch**.
Right-click a mod or submod to open its folder. In MO2: refresh, enable the new mod, keep it below (= after) the moveset.
It can be started directly or as an MO2 executable (it reads the mods folder itself and doesn't need MO2's virtual file
system). "Show disabled mods" off scans only the enabled mods (faster); ticking it later scans the disabled ones and adds them.

Some antivirus programs flag new, unsigned single-file .NET programs by heuristics; the source is in this repository.

Command line (`StancesPatcher.Cli`): `list`, `show`, `patch`, `dar-check`; run it without arguments for the options.

## Source layout
- `src/StancesPatcher.Core`: scanning (`Scanner.cs`), stance forms and conditions (`Stances.cs`), the patch plan and
  priorities (`Planner.cs`), output (`Writer.cs`), DAR handling (`DarConditions.cs`, `DarConverter.cs`), JSON helpers (`Oar.cs`).
- `src/StancesPatcher.App`: WinForms GUI.
- `src/StancesPatcher.Cli`: command line front end.

Build: `dotnet build StancesPatcher.sln -c Release`; release exe: `dotnet publish src/StancesPatcher.App -c Release`.

## License
MIT (see `LICENSE`).

## Credits
- DAR function names and their OAR equivalents follow SARDONYX's [dar-to-oar](https://github.com/SARDONYX-sard/dar-to-oar)
  (MIT OR Apache-2.0).
- Open Animation Replacer by ersh1.

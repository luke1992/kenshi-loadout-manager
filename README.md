# Loadout Manager

A code mod for [MeitouClient](https://github.com/VlcekM/MeitouClient) (not for the original Kenshi): say what your characters may wear, and they
fetch the best of it from your storages.

- **Loadouts** with a list of allowed items for each slot, each with a lowest and highest quality.
- **Best for** protection, or for unarmed fighting (no weapons, gear that helps the fists).
- **Carry**: items to keep in the pack and how many of each, such as food, medicine or bolts. They are fetched from your storages when idle, or at
  work once half is gone, and are not put back.
- **Characters** by squad, with their best weapon skill, what they wear in every slot and its quality, and what is still to change. A cross marks a slot
  closed to the character by its race or limbs.
- **Work, war and travel**: a loadout for each, switched for a whole squad with one click.
- **Automatic**: idle characters look for missing or better gear by themselves. **Equip now** sends them at once.
- **Several bases**: choose one at the top of the window to see its characters alone.

With [Job Manager](https://github.com/luke1992/kenshi-job-manager) installed too, your benches can make whole loadouts, and characters with a base are
equipped from the storages of that base alone.

All my mods for the base share one window with a tab for each: open it with the **BASE** button at the bottom right,
or with **Ctrl+L**. It needs the Meitou interface.

## Install

1. Download the zip from the [latest release](https://github.com/luke1992/kenshi-loadout-manager/releases/latest).
2. Extract it into Kenshi's `mods` folder, so that you get `mods/LoadoutManager`, and enable the mod in the launcher.
3. Do the same with [Base Core](https://github.com/luke1992/kenshi-base-core), which it needs, and put that **above** it in the mod list.

Made for MeitouClient 0.59.2. To build it yourself: `dotnet build src -c Release` (.NET 11 SDK) puts the DLL into `mod/LoadoutManager`. It needs Base Core's repository beside it, built first.

## License

[MIT](LICENSE): use, change and share it freely, keeping the credit to the author.

# Loadout Manager

A code mod for [MeitouClient](https://github.com/VlcekM/MeitouClient) (not for the original Kenshi): say what your characters may wear, and they
fetch the best of it from your storages.

- **Loadouts** with a list of allowed items for each slot, each with a lowest and highest quality.
- **Best for** protection, or for unarmed fighting (no weapons, gear that helps the fists).
- **Automatic**: idle characters look for missing or better gear by themselves. **Equip now** sends them at once.

Open it with **Ctrl+L** or the **GEAR** button. It needs the Meitou interface.

## Install

1. Build it with the .NET 11 SDK: `dotnet build src -c Release`.
2. Copy `mod/LoadoutManager` into Kenshi's `mods` folder and enable it in the launcher.

Made for MeitouClient 0.59.2.

## License

[MIT](LICENSE): use, change and share it freely, keeping the credit to the author.

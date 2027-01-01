using Meitou.Modding;
using Meitou.Simulation;

namespace LoadoutManager;

/// <summary>
/// The mod's entry point.
/// </summary>
public sealed class LoadoutManagerMod : IMod
{
    /// <inheritdoc/>
    public void Initialize(ModContext context)
    {
        context.AddSystem("bases", _ => new ColonyWindow.BasesSystem(), SystemAnchor.End);
        context.RegisterSnapshotExtra("bases", new ColonyWindow.BasesViewCodec());
        context.AddSystem("loadouts", _ => new LoadoutSystem(), SystemAnchor.End);
        context.RegisterCommand("edit-loadout", new EditLoadoutCodec(), (world, command) => world.Players.SeatOf(command) is not null);
        context.RegisterCommand("assign-loadout", new AssignLoadoutCodec(), (world, command) => world.Players.SeatOf(command) is not null);
        context.RegisterCommand("equip-loadout", new EquipLoadoutCodec(), (world, command) => world.Players.SeatOf(command) is not null);
        context.RegisterCommand("switch-situation", new SwitchSituationCodec(), (world, command) => world.Players.SeatOf(command) is not null);
        context.RegisterSnapshotExtra("loadouts", new LoadoutsViewCodec());
        Supplies.Guard(context.Harmony);
        new LoadoutWindow(context).Register();
    }
}

using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace LoadoutManager;

/// <summary>
/// Lets medics get to those the mod sends somewhere. A medic asks a walking patient to stand still and waits where it is; one that walks by a move order
/// goes on whatever it is asked, so the two would wait for each other all the way. Serial phases only.
/// </summary>
static class Treatment
{
    /// <summary>
    /// Whether someone else treats the character or is on the way to.
    /// </summary>
    public static bool Awaited(World world, int slot)
    {
        var patient = world.Characters.IdOf(slot);
        for (int medic = 0; medic < world.Characters.HighWater; medic++)
            if (medic != slot && world.Characters.Next[medic] is { Alive: true, Task: (byte)CharacterTask.Treat }
                && world.Characters.Cold(medic)?.TreatTarget == patient) return true;

        return false;
    }

    /// <summary>
    /// Ends the walk the mod sent the character on by <paramref name="order"/>, also one a load brought back, which stands in no queue. An order the
    /// player gave stays, as does the walk when more orders wait behind it.
    /// </summary>
    public static void StopWalk(World world, int slot, CharacterCold cold, OrderEntry? order)
    {
        bool own = order is not null ? cold.OrderQueue.Count == 1 && ReferenceEquals(cold.OrderQueue.Front, order)
            : cold.OrderQueue.Count == 0 && cold.Running is { Source: TaskSource.Order, Row: TaskType.MoveCusOrdered };
        if (own) PlayerOrders.Stop(world, slot, cold);
    }
}

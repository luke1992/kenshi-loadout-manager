using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace LoadoutManager;

/// <summary>
/// A character on its way to put on its loadout and to fetch what that has carried: it changes what it has in its pack, then walks to one storage
/// after another. The walk is a move
/// order of the game's, so any other order calls it off. Serial phases only.
/// </summary>
sealed class Errand
{
    /// <summary>
    /// The most changes of an errand: what is best in a slot can depend on the others, and two that take turns must not go on for ever.
    /// </summary>
    const int MostChanges = 30;

    int _changes;

    /// <summary>
    /// The slots given up: what they need cannot be changed.
    /// </summary>
    int _skip;

    /// <summary>
    /// The things to carry given up: the pack has no room for them.
    /// </summary>
    readonly HashSet<string> _without = [];

    /// <summary>
    /// The storage it walks to, the move order there and where that ends; null while it does not walk.
    /// </summary>
    string? _site;
    OrderEntry? _order;
    Vector3 _goal;

    /// <summary>
    /// How near the end of its way, flat and in height, a character whose walk is over counts as there: the game's own test wants it to have stopped,
    /// and one with work is off to it again the same moment.
    /// </summary>
    const float Near = 30, NearHeight = 15;

    /// <summary>
    /// The items it walks for, which no other character is sent for.
    /// </summary>
    readonly HashSet<ItemInstance> _meant = new(ReferenceEqualityComparer.Instance);

    public bool Means(ItemInstance item) => _meant.Contains(item);

    /// <summary>
    /// Goes on with the errand; answers how it ended, or null while it lasts.
    /// </summary>
    public Outcome? Step(World world, int slot, CharacterCold cold, Loadout loadout, Wardrobe wardrobe, Func<ItemInstance, bool> taken)
    {
        if (!Able(cold)) return Outcome.Unable;
        if (Treatment.Awaited(world, slot))
        {
            Treatment.StopWalk(world, slot, cold, _order);
            (_site, _order) = (null, null);
            return null;
        }

        string? at = _site;
        if (at is not null)
        {
            bool walks = ReferenceEquals(cold.OrderQueue.Front, _order);
            bool there = Reaches(world, slot, at) || cold.OrderQueue.Count == 0 && AtGoal(world, slot);
            if (!there) return walks ? null : Outcome.Stopped;

            (_site, _order) = (null, null);
        }

        while (true)
        {
            _meant.Clear();
            var changes = wardrobe.Changes(loadout, slot, cold, _skip, _without, taken);
            if (changes.Count == 0 || _changes >= MostChanges) return _skip == 0 && _without.Count == 0 ? Outcome.Done : Outcome.NoRoom;

            // One at a time: a change can move what the next one looks for.
            if (changes.Find(c => c.Site is null || c.Site == at || Reaches(world, slot, c.Site)) is { } here)
            {
                _changes++;
                if (here.Count > 0)
                {
                    if (!wardrobe.Fetch(cold, here)) _without.Add(here.Carried);
                }
                else if (!wardrobe.Change(cold, here))
                {
                    _skip |= 1 << here.Slot;
                }

                continue;
            }

            var from = world.Characters.Next[slot].Position;
            var next = changes.OrderBy(c => Vector3.DistanceSquared(c.Position, from)).ThenBy(c => c.Site, StringComparer.Ordinal).First();
            foreach (var change in changes)
                if (change is { Item: not null, Count: 0 }) _meant.Add(change.Item);

            return Walk(world, slot, cold, next) ? null : Outcome.Stopped;
        }
    }

    /// <summary>
    /// Whether the character can see to its gear now.
    /// </summary>
    static bool Able(CharacterCold cold) =>
        cold is { DiedTick: < 0, InCombat: false, IsImprisoned: false, Inventory: not null } && !CharacterFacts.Down(cold);

    /// <summary>
    /// Whether the character has nothing to do, by what the game asks before it lets one empty its pack: the jobs switch on, no order, no job that can
    /// run, not sneaking. One told to hold its position, following someone, carrying a body or in a bed is left alone too.
    /// </summary>
    public static bool Idle(World world, int slot, CharacterCold cold)
    {
        if (!Free(cold) || GoesToBed(world, slot, cold)) return false;

        // One sitting down for want of work is idle too.
        var task = (CharacterTask)world.Characters.Next[slot].Task;
        if (task != CharacterTask.Idle && !(task == CharacterTask.Rest && cold.Running is { Implicit: true })) return false;

        for (int k = 0; k < cold.Jobs.Count; k++)
            if (world.Decisions.JobCheck(world, slot, k).Can) return false;

        return true;
    }

    /// <summary>
    /// Whether the character is hurt and the game puts it to bed for want of work: that comes before its gear.
    /// </summary>
    static bool GoesToBed(World world, int slot, CharacterCold cold) =>
        (SquadAiRules.For(world, cold) & SquadAi.Sleep) != 0
        && ProductionSystem.WantsBed(world, world.SystemOf<Meitou.Simulation.Population.PopulationSystem>()?.Data, slot, cold)
        && world.SystemOf<Meitou.Simulation.Locks.BedSystem>()?.FindFor(world, slot) is not null;

    static bool Free(CharacterCold cold)
    {
        const CharacterOrders keep = CharacterOrders.Hold | CharacterOrders.Sneak;
        if (!Able(cold) || (cold.Orders & CharacterOrders.Jobs) == 0 || (cold.Orders & keep) != 0) return false;

        return cold.OrderQueue.Count == 0 && cold.FollowOrder.IsNone && cold.Carrying.IsNone && cold.InSomething != Meitou.Simulation.Locks.HeldState.Bed;
    }

    /// <summary>
    /// Whether the character is at a job it can leave for a moment: at a machine or hauling, with no goods under way.
    /// </summary>
    public static bool CanLeaveWork(CharacterCold cold) =>
        Free(cold) && cold is { HaulSite: null, HaulItem: null, Running: { Source: TaskSource.Job, Row: TaskType.OperateMachinery or TaskType.OperateStorage } };

    bool AtGoal(World world, int slot)
    {
        var gap = world.Characters.Next[slot].Position - _goal;

        return new Vector2(gap.X, gap.Z).Length() <= Near && Math.Abs(gap.Y) <= NearHeight;
    }

    static bool Reaches(World world, int slot, string site) =>
        ContainerAccess.PlaceOf(world, site) is { } place && ContainerAccess.InReach(world, slot, site, world.Characters.Next[slot].Position, place);

    bool Walk(World world, int slot, CharacterCold cold, Find to)
    {
        var from = world.Characters.Next[slot].Position;
        var goal = ContainerAccess.IsMachine(world, to.Site) ? world.SystemOf<ProductionSystem>()?.MachineGoal(world, to.Site!, from)
            : ContainerAccess.WalkSpot(world, to.Site, from);
        _goal = goal ?? to.Position;
        world.GiveOrder(world.Characters.IdOf(slot), TaskType.MoveCusOrdered, point: _goal);
        (_site, _order) = (to.Site, cold.OrderQueue.Front);

        return _order is { Row: TaskType.MoveCusOrdered };
    }
}

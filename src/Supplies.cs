using HarmonyLib;
using Meitou.Data.Fcs;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Production;

namespace LoadoutManager;

/// <summary>
/// An item a loadout has carried in the pack and how many: a record, or one of the <see cref="Kinds"/>.
/// </summary>
public readonly record struct Carried(string Item, int Count)
{
    /// <summary>
    /// The most of an item, and the most items a loadout has carried.
    /// </summary>
    public const int MostUnits = 999, Most = 32;

    /// <summary>
    /// The items that stand for any of a kind, by the game's function of an item.
    /// </summary>
    public static readonly (string Item, int Function, string Name)[] Kinds =
    [
        ("#food", FeedSystem.FoodFunction, "Any food"),
        ("#firstaid", ItemInfo.FirstAidKitFunction, "Any first aid kit"),
        ("#splint", ItemInfo.SplintKitFunction, "Any splint kit"),
        ("#repair", ItemInfo.RobotKitFunction, "Any skeleton repair kit"),
    ];

    public bool Takes(ItemInstance item)
    {
        if (item.Type != FcsRecordType.Item) return false;
        if (!Item.StartsWith('#')) return item.Record == Item;

        foreach (var kind in Kinds)
            if (kind.Item == Item) return item.ItemFunction == kind.Function;

        return false;
    }
}

/// <summary>
/// What a loadout has carried, against what is in a character's pack.
/// </summary>
static class Supplies
{
    /// <summary>
    /// The bit of the supplies among the slots not as a loadout says.
    /// </summary>
    public static readonly int Bit = 1 << Slots.Count;

    /// <summary>
    /// The items in a character's grids, the pack's first level included.
    /// </summary>
    static IEnumerable<ItemInstance> Pack(CharacterCold cold) =>
        (cold.Inventory?.Items ?? []).Concat(cold.Inventory?.Backpack?.Contents?.Items ?? []).Where(ProductionSystem.IsLoose);

    /// <summary>
    /// How many units of an item the character still wants.
    /// </summary>
    public static int Lack(Carried carried, CharacterCold cold) => Math.Max(0, carried.Count - Pack(cold).Where(carried.Takes).Sum(i => i.Quantity));

    public static bool Complete(Loadout loadout, CharacterCold cold) => loadout.Carry.All(c => Lack(c, cold) == 0);

    /// <summary>
    /// Whether an item is down to half or less, so that it is worth leaving work for.
    /// </summary>
    public static bool Low(Loadout loadout, CharacterCold cold) => loadout.Carry.Any(c => Lack(c, cold) * 2 >= c.Count);

    /// <summary>
    /// Whether the character carries an item because of its loadout. What is above the number does not count, by whole stacks. A pure read, also
    /// asked from the parallel phases.
    /// </summary>
    public static bool Keeps(Loadout loadout, CharacterCold cold, ItemInstance item)
    {
        foreach (var carried in loadout.Carry)
        {
            if (!carried.Takes(item)) continue;

            int before = 0;
            foreach (var other in Pack(cold))
            {
                if (ReferenceEquals(other, item) || before >= carried.Count) break;
                if (carried.Takes(other)) before += other.Quantity;
            }

            if (before < carried.Count) return true;
        }

        return false;
    }

    #region Haulers

    /// <summary>
    /// Keeps the game's "Hauling to" job from storing what its hauler carries by its loadout. The other way the game empties a pack asks
    /// <see cref="IDitchItemFilter"/>.
    /// </summary>
    public static void Guard(Harmony harmony)
    {
        System.Reflection.MethodInfo Method(string name, params Type[] takes) => AccessTools.Method(typeof(ProductionSystem), name, takes)
            ?? throw new MissingMethodException(nameof(ProductionSystem), name);
        harmony.Patch(Method("Delivered", typeof(World), typeof(CharacterCold), typeof(Inventory), typeof(Machine), typeof(bool)),
            postfix: new HarmonyMethod(typeof(Supplies), nameof(NotKept)));
        harmony.Patch(Method("ForBuilding", typeof(World), typeof(int), typeof(ItemInstance)), postfix: new HarmonyMethod(typeof(Supplies), nameof(OrKept)));
    }

    static void NotKept(World world, CharacterCold cold, ref IEnumerable<ItemInstance> __result)
    {
        if (world.SystemOf<LoadoutSystem>() is { } loadouts) __result = __result.Where(item => !loadouts.Carries(world, cold, item));
    }

    static void OrKept(World world, int slot, ItemInstance item, ref bool __result)
    {
        if (!__result && world.Characters.Cold(slot) is { } cold && world.SystemOf<LoadoutSystem>()?.Carries(world, cold, item) == true) __result = true;
    }

    #endregion
}

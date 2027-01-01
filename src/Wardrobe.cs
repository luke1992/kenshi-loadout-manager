using System.Numerics;
using ColonyWindow;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace LoadoutManager;

/// <summary>
/// An item found for a slot: where it is (<paramref name="Site"/> null: on the character) and the grid that holds it.
/// </summary>
sealed record Find(int Slot, ItemInstance? Item, Inventory? Grid, string? Site, Vector3 Position)
{
    /// <summary>
    /// For something to carry, how many are wanted and what the loadout calls it; 0 for something to wear.
    /// </summary>
    public int Count { get; init; }
    public string Carried { get; init; } = "";
}

/// <summary>
/// Finds what a loadout wants for a character and puts it on: from its own pack, and from its faction's storages within the game's job range. Serial
/// phases only.
/// </summary>
sealed class Wardrobe(World world, PopulationData data)
{
    readonly Performance _performance = new(world, data);

    #region Finding

    /// <summary>
    /// The slots of <paramref name="loadout"/> the character does not wear as it says, a bit each. One closed to it has nothing to change.
    /// </summary>
    public static int Wrong(Loadout loadout, CharacterCold cold)
    {
        int wrong = 0;
        for (int slot = 0; slot < Slots.Count; slot++)
        {
            var rule = loadout.RuleOf(slot);
            var worn = Worn(cold, slot);
            bool right = rule.Mode switch
            {
                SlotMode.Listed => worn.Any(rule.Takes) || Closed(cold, slot, rule),
                SlotMode.Empty => worn.Count == 0,
                _ => true,
            };
            if (!right) wrong |= 1 << slot;
        }

        return Supplies.Complete(loadout, cold) ? wrong : wrong | Supplies.Bit;
    }

    /// <summary>
    /// Whether the character's race or its lost legs close the slot to all that the rule allows.
    /// </summary>
    static bool Closed(CharacterCold cold, int slot, SlotRule rule)
    {
        string section = Slots.Sections[slot];

        return InventoryCommands.SectionClosed(cold, section) && !rule.Items.Any(i => InventoryCommands.OpenedForItem(cold, section, i.Record));
    }

    /// <summary>
    /// The slots the character's race or its lost legs close to it, a bit each.
    /// </summary>
    public static int Closed(CharacterCold cold) =>
        Enumerable.Range(0, Slots.Count).Where(slot => InventoryCommands.SectionClosed(cold, Slots.Sections[slot])).Sum(slot => 1 << slot);

    static List<ItemInstance> Worn(CharacterCold cold, int slot) =>
        cold.Inventory?.Items.FindAll(i => i.Section == Slots.Sections[slot]) ?? [];

    /// <summary>
    /// What is to be changed now: for each slot not in <paramref name="skip"/>, the best allowed item found, when it is better than what is worn, or
    /// what is to be taken off; and what is to be fetched to carry, but for the items in <paramref name="without"/>. <paramref name="taken"/> says which
    /// items are already meant for another character.
    /// </summary>
    public List<Find> Changes(Loadout loadout, int who, CharacterCold cold, int skip, IReadOnlySet<string> without, Func<ItemInstance, bool> taken)
    {
        var changes = new List<Find>();
        var chosen = new HashSet<ItemInstance>(ReferenceEqualityComparer.Instance);
        var stores = Stores(who, cold);
        for (int slot = 0; slot < Slots.Count; slot++)
        {
            var rule = loadout.RuleOf(slot);
            if ((skip & 1 << slot) != 0 || rule.Mode == SlotMode.Any) continue;

            var worn = Worn(cold, slot);
            if (rule.Mode == SlotMode.Empty)
            {
                if (worn.Count > 0 && Nearest(stores, worn[0]) is { } store) changes.Add(new(slot, null, null, store.Site, store.Position));
                continue;
            }

            var best = worn.Where(rule.Takes).OrderByDescending(i => _performance.Of(i, cold, loadout.For)).FirstOrDefault();
            var find = Found(slot, cold, stores)
                .Where(f => rule.Takes(f.Item!) && !chosen.Contains(f.Item!) && !taken(f.Item!) && Fits(f.Item!, slot, cold))
                .OrderByDescending(f => _performance.Of(f.Item!, cold, loadout.For)).FirstOrDefault();
            if (find is null || best is not null && !_performance.Better(find.Item!, best, cold, loadout.For)) continue;

            chosen.Add(find.Item!);
            changes.Add(find);
        }

        changes.AddRange(loadout.Carry.Where(c => !without.Contains(c.Item)).Select(c => ToCarry(c, cold, stores)).OfType<Find>());

        return changes;
    }

    /// <summary>
    /// The nearest of an item the character has too few of; null for enough, or none found.
    /// </summary>
    Find? ToCarry(Carried carried, CharacterCold cold, List<Machine> stores)
    {
        int lack = Supplies.Lack(carried, cold);
        if (lack == 0) return null;

        foreach (var store in stores)
            if (store.Storage!.Items.Find(i => carried.Takes(i) && MayTake(cold, store, i)) is { } item)
                return new(-1, item, store.Storage, store.Site, store.Position) { Count = lack, Carried = carried.Item };

        return null;
    }

    /// <summary>
    /// Every item for a slot, the character's own first and then the storages from the nearest, so of two alike the nearer is taken.
    /// </summary>
    IEnumerable<Find> Found(int slot, CharacterCold cold, List<Machine> stores)
    {
        int type = InventoryCommands.SectionSlot(Slots.Sections[slot]) ?? -1;
        foreach (var grid in new[] { cold.Inventory, cold.Inventory?.Backpack?.Contents })
            foreach (var item in grid?.Items ?? [])
                if (item.AttachSlot == type && InventoryCommands.IsGridSection(item.Section)) yield return new(slot, item, grid, null, default);

        foreach (var store in stores)
            foreach (var item in store.Storage!.Items)
                if (item.AttachSlot == type && MayTake(cold, store, item)) yield return new(slot, item, store.Storage, store.Site, store.Position);
    }

    /// <summary>
    /// Whether other mods let the character take the item from the storage: Job Manager keeps it from what is a stockpile.
    /// </summary>
    bool MayTake(CharacterCold cold, Machine store, ItemInstance item) =>
        world.StorageRank(cold, store.Site, StorageUse.Take, item.Record) != StoragePriority.Forbidden;

    /// <summary>
    /// The faction's open storages in range, nearest first, of its own base alone when it has one. One the player forbids taking from is left alone.
    /// </summary>
    List<Machine> Stores(int who, CharacterCold cold)
    {
        var from = world.Characters.Next[who].Position;

        return [.. world.Machines.All
            .Where(m => m is { Storage: not null, Closed: false } && m.TakePriority != StoragePriority.Forbidden
                && world.Buildings.Find(m.Site) is { Complete: true } site && Owns(cold, site.Owner)
                && Vector3.DistanceSquared(m.Position, from) < ProductionSystem.JobRangeSq && Bases.Serves(world, cold, m.Site))
            .OrderBy(m => Vector3.DistanceSquared(m.Position, from)).ThenBy(m => m.Site, StringComparer.Ordinal)];
    }

    bool Owns(CharacterCold cold, int owner) => owner == cold.Faction || world.Players.OfCharacter(cold)?.Index == owner;

    Machine? Nearest(List<Machine> stores, ItemInstance item) => stores.Find(m => Takes(m, item) && m.Storage!.HasRoomFor(item));

    /// <summary>
    /// Whether a storage takes an item by the game's own rule for one put in by hand.
    /// </summary>
    bool Takes(Machine store, ItemInstance item) =>
        data.Db.Find(store.Data.Id) is { } record && MachineData.TakesByHand(data.Db, record, item.Record, item.Type);

    /// <summary>
    /// Whether the character may wear an item in a slot: its race, its limbs and the slot's size. A bag comes empty.
    /// </summary>
    static bool Fits(ItemInstance item, int slot, CharacterCold cold)
    {
        string section = Slots.Sections[slot];
        var (width, height) = InventoryCommands.SectionSize(section);
        bool small = !InventoryCommands.LiesInCells(section) || Upright(item) is var (w, h) && w <= width && h <= height;

        return small && item.Contents is not { Items.Count: > 0 } && !InventoryCommands.SectionClosedFor(cold, section, item)
            && InventoryCommands.WearableBy(item, cold, section);
    }

    static (int Width, int Height) Upright(ItemInstance item) => item.Rotated ? (item.Height, item.Width) : (item.Width, item.Height);

    #endregion

    #region Changing

    /// <summary>
    /// Makes a change: takes off what is in the way, puts the item on, and puts what came off into the storage at hand or the pack. False, with
    /// everything as it was, when what is worn is locked on or has nowhere to go.
    /// </summary>
    public bool Change(CharacterCold cold, Find change)
    {
        var inventory = cold.Inventory!;
        var off = Worn(cold, change.Slot);
        if (off.Exists(i => i.LockedOn)) return false;

        var store = change.Site is null ? null : world.Machines.Find(change.Site);
        var places = off.ConvertAll(i => (Item: i, i.Section, i.X, i.Y));
        foreach (var item in off) inventory.Items.Remove(item);

        var on = change.Item is null ? null : Lift(change.Grid!, change.Item);
        if (on is not null) Wear(inventory, on, Slots.Sections[change.Slot]);

        var stowed = off.TakeWhile(item => Stow(inventory, store, item)).ToList();
        if (stowed.Count == off.Count && MoveContents(off, on))
        {
            CharacterRefresh.Refresh(data, cold, CharacterRefreshKind.Equipment);
            return true;
        }

        // Back as it was.
        foreach (var item in stowed)
            if (!inventory.Items.Remove(item) && inventory.Backpack?.Contents?.Items.Remove(item) != true) store?.Storage!.Items.Remove(item);
        if (on is not null)
        {
            inventory.Items.Remove(on);
            Lay(change.Grid!, on);
        }

        foreach (var (item, section, x, y) in places)
        {
            (item.Section, item.X, item.Y) = (section, x, y);
            inventory.Items.Add(item);
        }

        return false;
    }

    /// <summary>
    /// Takes as many as wanted of something to carry into the pack; false when it has no room for one.
    /// </summary>
    public bool Fetch(CharacterCold cold, Find find)
    {
        var (item, grid) = (find.Item!, find.Grid!);
        int wanted = Math.Min(find.Count, item.Quantity);
        var part = item;
        if (wanted < item.Quantity)
        {
            part = item.WithQuantity(wanted);
            item.Quantity -= wanted;
        }
        else
        {
            grid.Items.Remove(item);
        }

        var (section, x, y) = (item.Section, item.X, item.Y);
        bool all = cold.Inventory!.Add(part);
        int left = all ? 0 : part.Quantity;
        if (left > 0 && ReferenceEquals(part, item))
        {
            (item.Section, item.X, item.Y) = (section, x, y);
            grid.Items.Add(item);
        }
        else if (left > 0)
        {
            item.Quantity += left;
        }

        world.Machines.Touch();

        return left < wanted;
    }

    /// <summary>
    /// Where <see cref="Lift"/> took the item from, for <see cref="Lay"/>.
    /// </summary>
    (string Section, int X, int Y, bool Rotated, ItemInstance? Stack) _lifted;

    /// <summary>
    /// Takes one unit of an item out of its grid.
    /// </summary>
    ItemInstance Lift(Inventory grid, ItemInstance item)
    {
        if (item.Quantity > 1)
        {
            _lifted = (item.Section, item.X, item.Y, item.Rotated, item);
            var unit = item.WithQuantity(1);
            item.Quantity--;
            return unit;
        }

        _lifted = (item.Section, item.X, item.Y, item.Rotated, null);
        grid.Items.Remove(item);
        return item;
    }

    /// <summary>
    /// Puts the unit <see cref="Lift"/> took back where it was.
    /// </summary>
    void Lay(Inventory grid, ItemInstance item)
    {
        if (_lifted.Stack is { } stack)
        {
            stack.Quantity++;
            return;
        }

        (item.Section, item.X, item.Y, item.Rotated) = (_lifted.Section, _lifted.X, _lifted.Y, _lifted.Rotated);
        grid.Items.Add(item);
    }

    static void Wear(Inventory inventory, ItemInstance item, string section)
    {
        (item.Section, item.X, item.Y, item.Rotated, item.Death) = (section, 0, 0, false, false);
        inventory.Items.Add(item);
    }

    /// <summary>
    /// Moves what a bag taken off holds into the one put on; false, with nothing moved, when it does not all fit, or the bag goes for none.
    /// </summary>
    static bool MoveContents(List<ItemInstance> off, ItemInstance? on)
    {
        if (off.Find(i => i.Contents is { Items.Count: > 0 })?.Contents is not { } old) return true;
        if (on?.Contents is not { } bag) return false;

        var held = old.Items.ConvertAll(i => (Item: i, i.X, i.Y));
        old.Items.Clear();

        // The largest first, as the game's own arranging does.
        foreach (var (item, _, _) in held.OrderByDescending(h => h.Item.Width * h.Item.Height))
        {
            if (bag.FindCell("backpack_content", item.Width, item.Height, out int x, out int y))
            {
                (item.Section, item.X, item.Y) = ("backpack_content", x, y);
                bag.Items.Add(item);
                continue;
            }

            bag.Items.Clear();
            foreach (var (back, bx, by) in held)
            {
                (back.X, back.Y) = (bx, by);
                old.Items.Add(back);
            }

            return false;
        }

        return true;
    }

    /// <summary>
    /// Puts an item taken off into the storage, else into the character's own grids.
    /// </summary>
    bool Stow(Inventory inventory, Machine? store, ItemInstance item)
    {
        // A stack would take it in and lose its place in a change undone: it gets a cell of its own.
        if (store is not null && Takes(store, item) && Put(store.Storage!, "main", item)) return true;
        if (inventory.Backpack?.Contents is { } bag && InventoryCommands.FitsInBag(item) && Put(bag, "backpack_content", item)) return true;

        return Put(inventory, "main", item);
    }

    static bool Put(Inventory grid, string section, ItemInstance item)
    {
        if (!grid.FindCell(section, item.Width, item.Height, out int x, out int y)) return false;

        (item.Section, item.X, item.Y) = (section, x, y);
        grid.Items.Add(item);
        return true;
    }

    #endregion
}

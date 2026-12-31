using Meitou.Data.Fcs;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Trading;

namespace LoadoutManager;

/// <summary>
/// The places a loadout has a rule for, in the order of the window.
/// </summary>
static class Slots
{
    /// <summary>
    /// The game's names of the equipment sections.
    /// </summary>
    public static readonly string[] Sections = ["back", "hip", "head", "armour", "shirt", "legs", "boots", "belt", "backpack_attach"];

    /// <summary>
    /// The names the window shows.
    /// </summary>
    public static readonly string[] Names = ["Back weapon", "Hip weapon", "Head", "Body", "Shirt", "Legs", "Boots", "Belt", "Backpack"];

    public static int Count => Sections.Length;

    public static bool IsWeapon(int slot) => Sections[slot] is "back" or "hip";
}

/// <summary>
/// What a loadout wants in a slot.
/// </summary>
public enum SlotMode : byte
{
    /// <summary>
    /// The slot is left as it is.
    /// </summary>
    Any,

    /// <summary>
    /// The best of the allowed items.
    /// </summary>
    Listed,

    /// <summary>
    /// Nothing.
    /// </summary>
    Empty,
}

/// <summary>
/// What the best armour of a loadout is best for.
/// </summary>
public enum Purpose : byte
{
    /// <summary>
    /// Taking less damage.
    /// </summary>
    Protection,

    /// <summary>
    /// Fighting with bare hands, then protection. No weapon is worn.
    /// </summary>
    Unarmed,
}

/// <summary>
/// An item allowed in a slot, with its lowest and highest quality: the game's six grades, 0 to <see cref="Best"/>.
/// </summary>
public readonly record struct Allowed(string Record, byte Min, byte Max)
{
    public const byte Best = (byte)ShopQuality.MaxGrade;

    /// <summary>
    /// Whether <paramref name="item"/> is this one, in a quality it allows. An item without grades has none to keep to.
    /// </summary>
    public bool Takes(ItemInstance item)
    {
        int grade = ShopQuality.GradeOf(item.Type, item.Level);

        return item.Record == Record && (grade < 0 || grade >= Min && grade <= Max);
    }
}

/// <summary>
/// The rule of a slot.
/// </summary>
public sealed record SlotRule(SlotMode Mode, IReadOnlyList<Allowed> Items)
{
    /// <summary>
    /// The most items a slot allows.
    /// </summary>
    public const int Most = 64;

    public static readonly SlotRule Free = new(SlotMode.Any, []), None = new(SlotMode.Empty, []);

    public bool Takes(ItemInstance item) => Items.Any(a => a.Takes(item));

    /// <summary>
    /// The rule with <paramref name="record"/> allowed in every quality.
    /// </summary>
    public SlotRule Add(string record) =>
        Items.Count >= Most || Items.Any(a => a.Record == record) ? this : new(SlotMode.Listed, [.. Items, new(record, 0, Allowed.Best)]);

    public SlotRule Remove(string record) => this with { Items = [.. Items.Where(a => a.Record != record)] };

    /// <summary>
    /// The rule with the lowest or highest quality of <paramref name="record"/> moved by <paramref name="by"/>; the two never cross.
    /// </summary>
    public SlotRule Grade(string record, bool highest, int by) => this with
    {
        Items = [.. Items.Select(a => a.Record != record ? a
            : highest ? a with { Max = (byte)Math.Clamp(a.Max + by, a.Min, Allowed.Best) }
            : a with { Min = (byte)Math.Clamp(a.Min + by, 0, a.Max) })],
    };

    public void Write(BinaryWriter writer)
    {
        writer.Write((byte)Mode);
        writer.Write(Items.Count);
        foreach (var item in Items)
        {
            writer.Write(item.Record);
            writer.Write(item.Min);
            writer.Write(item.Max);
        }
    }

    public static SlotRule Read(BinaryReader reader)
    {
        var mode = (SlotMode)reader.ReadByte();
        if (!Enum.IsDefined(mode)) throw new InvalidDataException($"a slot mode {mode}");

        return new(mode, Wire.ReadList(reader, r => new Allowed(r.ReadString(), r.ReadByte(), r.ReadByte())));
    }
}

/// <summary>
/// A named set of slot rules, in the order of <see cref="Slots"/>.
/// </summary>
public sealed record Loadout(int Id, string Name, IReadOnlyList<SlotRule> Rules)
{
    /// <summary>
    /// The longest name.
    /// </summary>
    public const int LongestName = 32;

    /// <summary>
    /// Whether those who have it look for something better by themselves when idle.
    /// </summary>
    public bool Auto { get; init; } = true;

    /// <summary>
    /// What the best is counted for.
    /// </summary>
    public Purpose For { get; init; }

    /// <summary>
    /// What is carried in the pack, and how many of each.
    /// </summary>
    public IReadOnlyList<Carried> Carry { get; init; } = [];

    /// <summary>
    /// The loadout with <paramref name="by"/> more or fewer of an item, at least one; one not carried yet starts from none.
    /// </summary>
    public Loadout Carrying(string item, int by)
    {
        static int Within(long count) => (int)Math.Clamp(count, 1, Carried.MostUnits);
        if (Carry.Any(c => c.Item == item)) return this with { Carry = [.. Carry.Select(c => c.Item == item ? c with { Count = Within((long)c.Count + by) } : c)] };

        return Carry.Count >= Carried.Most ? this : this with { Carry = [.. Carry, new(item, Within(by))] };
    }

    public Loadout Leaving(string item) => this with { Carry = [.. Carry.Where(c => c.Item != item)] };

    /// <summary>
    /// The rule a slot goes by: a loadout for bare hands has no weapon, whatever its lists say.
    /// </summary>
    public SlotRule RuleOf(int slot) => For == Purpose.Unarmed && Slots.IsWeapon(slot) ? SlotRule.None : Rules[slot];

    public static Loadout New(int id, string name) => new(id, name, [.. Enumerable.Repeat(SlotRule.Free, Slots.Count)]);

    public Loadout With(int slot, SlotRule rule) => this with { Rules = [.. Rules.Select((r, i) => i == slot ? rule : r)] };

    /// <summary>
    /// A loadout of what a character wears now, each piece in its own quality or better.
    /// </summary>
    public static Loadout Of(int id, string name, Inventory worn)
    {
        var loadout = New(id, name);
        for (int slot = 0; slot < Slots.Count; slot++)
            if (worn.Items.Find(i => i.Section == Slots.Sections[slot]) is { } item)
                loadout = loadout.With(slot, new(SlotMode.Listed,
                    [new(item.Record, (byte)Math.Max(0, (int)ShopQuality.GradeOf(item.Type, item.Level)), Allowed.Best)]));

        return loadout;
    }

    public void Write(BinaryWriter writer)
    {
        writer.Write(Id);
        writer.Write(Name);
        writer.Write(Auto);
        writer.Write((byte)For);
        writer.Write(Rules.Count);
        foreach (var rule in Rules) rule.Write(writer);
        writer.Write(Carry.Count);
        foreach (var carried in Carry)
        {
            writer.Write(carried.Item);
            writer.Write(carried.Count);
        }
    }

    public static Loadout Read(BinaryReader reader) => Read(reader, carries: true);

    /// <summary>
    /// Reads a loadout; one written before loadouts had things carried is without <paramref name="carries"/>.
    /// </summary>
    public static Loadout Read(BinaryReader reader, bool carries)
    {
        int id = reader.ReadInt32();
        string name = reader.ReadString();
        bool auto = reader.ReadBoolean();
        var purpose = (Purpose)reader.ReadByte();
        if (!Enum.IsDefined(purpose)) throw new InvalidDataException($"a purpose {purpose}");

        var rules = Wire.ReadList(reader, SlotRule.Read);
        var carry = carries ? Wire.ReadList(reader, r => new Carried(r.ReadString(), r.ReadInt32())) : [];

        return rules.Count == Slots.Count ? new(id, name, rules) { Auto = auto, For = purpose, Carry = carry }
            : throw new InvalidDataException($"a loadout of {rules.Count} slots");
    }

    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(Id);
        hasher.Add(Auto ? 1 : 0);
        hasher.Add((int)For);
        foreach (char c in Name) hasher.Add((int)c);
        foreach (var rule in Rules)
        {
            hasher.Add((int)rule.Mode);
            foreach (var item in rule.Items)
            {
                foreach (char c in item.Record) hasher.Add((int)c);
                hasher.Add(item.Min * 8 + item.Max);
            }
        }

        foreach (var carried in Carry)
        {
            foreach (char c in carried.Item) hasher.Add((int)c);
            hasher.Add(carried.Count);
        }
    }
}

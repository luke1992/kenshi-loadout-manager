using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace LoadoutManager;

/// <summary>
/// How good an item is for a character, by the game's own numbers: a weapon by its damage with the character's skills, slowed as the game slows one
/// too heavy for its strength; a crossbow by its damage over its reload; armour by its cut and blunt resistance over the parts it covers; a backpack
/// by its room. For bare hands, what is worn is counted by the fists first, and by the above between equals. The character's levels are its own, wounds left out, so the choice does not change with them.
/// </summary>
sealed class Performance(World world, PopulationData data)
{
    readonly CombatSystem? _combat = world.SystemOf<CombatSystem>();

    readonly CharacterAssembly _assembly = new(data);

    /// <summary>
    /// An item's worth: equals are told apart by level, then by the lighter. <c>Fists</c> is 0 for all but a loadout for bare hands.
    /// </summary>
    public (int Fists, float Worth, int Level, float Lightness) Of(ItemInstance item, CharacterCold cold, Purpose purpose) =>
        (purpose == Purpose.Unarmed ? Fists(item, cold) : 0, MathF.Round(Worth(item, cold), 3), item.GearLevel, -item.UnitWeight);

    /// <summary>
    /// Whether <paramref name="item"/> is worth changing <paramref name="worn"/> for: a lighter equal is not.
    /// </summary>
    public bool Better(ItemInstance item, ItemInstance worn, CharacterCold cold, Purpose purpose)
    {
        var (a, b) = (Of(item, cold, purpose), Of(worn, cold, purpose));

        return (a.Fists, a.Worth, a.Level).CompareTo((b.Fists, b.Worth, b.Level)) > 0;
    }

    /// <summary>
    /// How well the character fights with bare hands wearing <paramref name="item"/> with the rest of its gear: the damage of its blows x their rate x
    /// its dodge, a fist fighter's only defence. All the game's own: the gear's unarmed bonus, damage, dexterity, speed and dodge factors, and the
    /// load on its strength. In steps of one percent, so that a difference nobody would notice leaves the choice to the protection.
    /// </summary>
    int Fists(ItemInstance item, CharacterCold cold)
    {
        if (cold.Stats is not { } stats || cold.Inventory is not { } inventory) return 0;

        var fighter = _assembly.MakeFighter(Dressed(item, inventory), cold.Medical, cold.Race?.StringId);
        float load = Load(item, cold, inventory, stats);
        float rating = DamageFormulas.UnarmedRating(stats[StatsEnumerated.MartialArts], fighter.UnarmedBonus, 0, load, stats.Scale);
        var (cut, blunt) = DamageFormulas.Unarmed(rating, stats[StatsEnumerated.Toughness], stats[StatsEnumerated.Strength], data.Combat.Constants);

        float skill = 0.01f * (0.6f * stats[StatsEnumerated.Dexterity] * fighter.DexterityMult + 0.4f * rating);
        float rate = MathF.Min(1.2f, WeaponStats.Lerp(skill, 0.8f, 1.2f) * (0.5f + 0.5f * MathF.Min(1, load + 0.5f)) * fighter.CombatSpeed);
        float dodge = DefenceFormulas.EffectiveDefence(1, load, 1, fighter.DodgeMult - 1, guarding: false);

        return (int)MathF.Round(100 * MathF.Log(MathF.Max(0.001f, (cut + blunt) * DamageFormulas.GeneralMultiplier(fighter.DamageOutput) * rate * MathF.Max(0.01f, dodge))));
    }

    /// <summary>
    /// What the character wears, without weapons, with <paramref name="item"/> in the place of what is in its slot.
    /// </summary>
    static Inventory Dressed(ItemInstance item, Inventory inventory)
    {
        var dressed = new Inventory();
        dressed.Items.AddRange(inventory.Items.Where(i => !InventoryCommands.IsGridSection(i.Section) && i.Section is not ("back" or "hip")
            && i.AttachSlot != item.AttachSlot));
        var worn = item.WithQuantity(1);
        worn.Section = Slots.Sections.First(s => InventoryCommands.SectionSlot(s) == item.AttachSlot);
        dressed.Items.Add(worn);

        return dressed;
    }

    /// <summary>
    /// The game's load factor, 1 unburdened, with <paramref name="item"/> as the only one for its slot and without the worn weapons.
    /// </summary>
    float Load(ItemInstance item, CharacterCold cold, Inventory inventory, CharacterStats stats)
    {
        float weight = world.Players.WeightOf(inventory, skipDeath: true) + item.UnitWeight
            - inventory.Items.Where(i => i.AttachSlot == item.AttachSlot || i.Section is "back" or "hip").Sum(i => i.UnitWeight * i.Quantity);
        if (inventory.Backpack is { Contents: { } bag } pack)
            weight -= bag.Items.Where(i => i.AttachSlot == item.AttachSlot).Sum(i => i.UnitWeight * i.Quantity) * pack.ContentsFactor;

        return Encumbrance.Factor(world.SystemOf<BodySystem>()!.Constants, weight, !cold.Carrying.IsNone, stats[StatsEnumerated.Strength], 1,
            stats.CarryModifiersOrNull);
    }

    float Worth(ItemInstance item, CharacterCold cold) => item.Type switch
    {
        FcsRecordType.Weapon when data.Combat.Weapon(item.Record) is { } weapon => Melee(item, weapon, cold),
        FcsRecordType.Crossbow when data.Combat.Crossbow(item.Record) is { } crossbow => Ranged(item, crossbow, cold),
        FcsRecordType.Armour when data.Combat.Armour(item.Record) is { } armour => Protection(item, armour),
        _ when item.Contents is { } bag => bag.Width * bag.Height,
        _ => 0,
    };

    float Melee(ItemInstance item, WeaponData weapon, CharacterCold cold)
    {
        var made = WeaponInstance.Create(item.Level * 0.01f, weapon, data.Combat.Manufacturer(item.CompanyId),
            data.Combat.WeaponMaterial(item.MaterialId), data.Combat.Constants);
        if (cold.Stats is not { } stats) return made.Stats.CutMultiplier + made.Stats.BluntMultiplier;

        float skill = stats[made.Skill], strength = stats[StatsEnumerated.Strength];
        float damage = DamageFormulas.Cut(skill, stats[StatsEnumerated.Dexterity], made.Stats, data.Combat.Constants)
            + DamageFormulas.Blunt(skill, strength, made.Stats, data.Combat.Constants);

        return damage * Speed(made.Stats.CombatWeight, strength);
    }

    /// <summary>
    /// The part of its attack rate the game leaves a character of this strength with a weapon of this weight: 1 to a half.
    /// </summary>
    float Speed(float weight, float strength)
    {
        if (_combat is null) return 1;

        float most = _combat._constants.WeightStrengthDiffMax > 0 ? _combat._constants.WeightStrengthDiffMax : 1;

        return 1 - 0.5f * Math.Clamp(_combat._xp.WeaponWeightStrengthFactor(weight, strength, 1) / most, 0, 1);
    }

    float Ranged(ItemInstance item, CrossbowData crossbow, CharacterCold cold)
    {
        var made = CrossbowInstance.Create(item.Level * 0.01f, crossbow, data.Combat.Constants, data.BodyOptions.GlobalDamageMultiplier);
        float skill = cold.Stats is { } stats ? RangedFormulas.SkillBlend(stats[StatsEnumerated.Crossbows], stats[StatsEnumerated.Dexterity]) : 0;
        float reload = RangedFormulas.ReloadTime(skill, made.Stats.ReloadMin, made.Stats.ReloadMax);

        return (made.Stats.PierceMin + made.Stats.PierceMax) * 0.5f * made.NumShots / MathF.Max(reload, 0.1f);
    }

    static float Protection(ItemInstance item, ArmourData armour)
    {
        var piece = ArmourPiece.Create(armour, ArmourPiece.QualityOf(armour, item.Level), ArmourPiece.Graded(armour, item.Level));

        return (piece.CutDefence + piece.BluntDefence) * armour.Coverage.Sum(c => c.Percent) * 0.5f;
    }
}

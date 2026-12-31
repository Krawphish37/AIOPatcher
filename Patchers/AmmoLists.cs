using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Starfield;
using System.Collections.Generic;
using System.Linq;

namespace StarfieldMutagenMultiTool.Patchers
{
    // Every gun the DSTGO and DSM generators make comes with an ammo list that hands out the ammo it fires.
    // A mod can give its gun another gun's list by mistake (the CAK 630 fires 7.62 and has the AA-99's 11mm list), and up to 1.0.2 the
    // Mk.II kept that list and the Mk.III got its Volatile twin. Now the list is opened and compared with the gun's ammo.
    internal static class AmmoLists
    {
        private static FormKey S(uint id) => new(ModKey.FromNameAndExtension("Starfield.esm"), id);

        // Vanilla ammo -> the list one of Bethesda's own guns uses for it. The ballistic ones are the lists behind the default Vile lists.
        private static readonly Dictionary<FormKey, FormKey> ListByVanillaAmmo = new()
        {
            { S(0x2B5598), S(0x2B4B0E) }, // Ammo45Caliber -> LLW_Ammo_M1919
            { S(0x0547A1), S(0x2B4B01) }, // AmmoShotgun -> LLW_Ammo_PumpShotgun
            { S(0x2B558D), S(0x2B4B1B) }, // Ammo762mm -> LLW_Ammo_RussianAssaultRifle
            { S(0x2B5590), S(0x2B4B0D) }, // Ammo65mm -> LLW_Ammo_Maelstrom
            { S(0x2B5599), S(0x2B4AFD) }, // Ammo43Ultramag -> LLW_Ammo_UrbanEagle
            { S(0x2B4AFC), S(0x2B4B17) }, // AmmoShotshellCLL -> LLW_Ammo_Breach
            { S(0x2B558F), S(0x2B4B0C) }, // AmmoMIArray65 -> LLW_Ammo_MagPulse
            { S(0x2B559A), S(0x2B4B0A) }, // AmmoMIArray43 -> LLW_Ammo_MagShot
            { S(0x2B5597), S(0x2B4B13) }, // Ammo50Caliber -> LLW_Ammo_HardTarget
            { S(0x2B5594), S(0x2B4B1A) }, // AmmoRivet -> LLW_Ammo_AutoRivet
            { S(0x2B5596), S(0x2B4B0B) }, // AmmoMIArray50 -> LLW_Ammo_MagShear
            { S(0x2B558E), S(0x2B4B00) }, // Ammo75mmWhitehot -> LLW_Ammo_Razorback
            { S(0x2B559C), S(0x2B4AFF) }, // Ammo27Caliber -> LLW_Ammo_Sidestar
            { S(0x2B5592), S(0x26D974) }, // Ammo40mmXPL -> LLW_Ammo_Rocketlauncher
            { S(0x2B4AFB), S(0x26D973) }, // AmmoShotshell -> LLW_Ammo_Shotty
            { S(0x2B5595), S(0x2EF724) }, // Ammo11mm -> LLW_Ammo_AA99
            { S(0x04AD3E), S(0x00E841) }, // Ammo777mm -> LLW_Ammo_Beowulf
            { S(0x2B559B), S(0x2B4B12) }, // Ammo9x39mm -> LLW_Ammo_RussianHuntingRifle
            { S(0x00E8EC), S(0x00E842) }, // AmmoLaser -> LLW_Ammo_Equinox
            { S(0x2BAE3F), S(0x26D976) }, // AmmoLaserSmall -> LLW_Ammo_Solstice
            { S(0x2B558B), S(0x2B4B0F) }, // AmmoParticleFuseHeavy -> LLW_Ammo_InflictorRifle
            { S(0x2B558A), S(0x2B4B10) }, // AmmoParticleFuseLight -> LLW_Ammo_InflictorPistol
        };

        /// <summary>Ammo that is marked non-playable is never in anyone's inventory: the Cutter's Battery Pack (its gun recharges itself),
        /// ship and creature ammo. It needs no list, no Volatile version and no recipe.</summary>
        public static bool IsBuiltIn(FormKey ammo, ILinkCache linkCache) =>
            linkCache.TryResolve<IAmmunitionGetter>(ammo, out var record)
            && (record.MajorFlags.HasFlag(Ammunition.MajorFlag.NonPlayable) || record.Flags.HasFlag(Ammunition.Flag.NonPlayable));

        // The gun has a list, and none of the ammo it can fire is in it. A Mk.II can also fire what a part in its default template sets
        // (a receiver of another caliber); on a Mk.III those parts are copies locked to its own ammo.
        private static bool IsWrong(IWeaponGetter gun, bool isMk3, ILinkCache linkCache)
        {
            if (gun.AmmoType.IsNull || gun.AmmoList.IsNull || IsBuiltIn(gun.AmmoType.FormKey, linkCache)) return false;
            var handed = HandsOut(gun.AmmoList.FormKey, linkCache);
            return !handed.Contains(gun.AmmoType.FormKey) && (isMk3 || !AmmoOfFittedParts(gun, linkCache).Overlaps(handed));
        }

        private static HashSet<FormKey> AmmoOfFittedParts(IWeaponGetter gun, ILinkCache linkCache)
        {
            var ammo = new HashSet<FormKey>();
            var seen = new HashSet<FormKey>();
            var template = gun.ObjectTemplates?.FirstOrDefault(t => t.Default) ?? gun.ObjectTemplates?.FirstOrDefault(); // as the generators pick it
            var queue = new Queue<FormKey>((template?.Includes ?? []).Select(i => i.Mod.FormKey));
            while (queue.TryDequeue(out var next))
            {
                if (!seen.Add(next) || !linkCache.TryResolve<IAObjectModificationGetter>(next, out var part)) continue;
                foreach (var include in part.Includes) queue.Enqueue(include.Mod.FormKey);
                if (part is not IWeaponModificationGetter weaponPart) continue;
                foreach (var property in weaponPart.Properties)
                    if (property is IObjectModFormLinkIntPropertyGetter<Weapon.Property> { Property: Weapon.Property.AmmoType } link) ammo.Add(link.Record.FormKey);
            }
            return ammo;
        }

        /// <summary>The list hands out this ammo and nothing else.</summary>
        public static bool HandsOutOnly(FormKey list, FormKey ammo, ILinkCache linkCache) =>
            HandsOut(list, linkCache) is { Count: 1 } handed && handed.Contains(ammo);

        /// <summary>Gives a new Mk.II or Mk.III a list for the ammo it fires when the one from the base gun doesn't hand it out:
        /// Bethesda's for a vanilla ammo; for any other ammo the list another gun of the mod uses for it, or else a new one (made in
        /// ModVolatileAmmo.FinishLists). A gun without a list stays without one (the Cutter is made that way).</summary>
        public static void Correct(Weapon mk, bool isMk3, IStarfieldModGetter mod, ILinkCache linkCache, ModVolatileAmmo maker)
        {
            if (!IsWrong(mk, isMk3, linkCache)) return;
            var ammo = mk.AmmoType.FormKey;
            FormKey? right = ListByVanillaAmmo.TryGetValue(ammo, out var vanilla) ? vanilla
                : mod.Weapons.Where(w => w.AmmoType.FormKey == ammo && !w.AmmoList.IsNull && HandsOutOnly(w.AmmoList.FormKey, ammo, linkCache))
                    .Select(w => (FormKey?)w.AmmoList.FormKey).FirstOrDefault();
            if (right != null) mk.AmmoList!.SetTo(right.Value);
            else maker.WantList(mk);
            Program.CPrint($"  -> [Notice] {mk.EditorID}: the mod's ammo list doesn't hand out the ammo the gun fires. It gets the right list.");
        }

        // Every ammo a list can hand out, lists inside it included
        private static HashSet<FormKey> HandsOut(FormKey list, ILinkCache linkCache)
        {
            var ammo = new HashSet<FormKey>();
            var seen = new HashSet<FormKey>();
            var queue = new Queue<FormKey>();
            queue.Enqueue(list);
            while (queue.TryDequeue(out var next))
            {
                if (!seen.Add(next) || !linkCache.TryResolve<ILeveledItemGetter>(next, out var record)) continue;
                foreach (var entry in record.Entries ?? [])
                {
                    if (entry.Reference.IsNull) continue;
                    if (linkCache.TryResolve<IAmmunitionGetter>(entry.Reference.FormKey, out _)) ammo.Add(entry.Reference.FormKey);
                    else queue.Enqueue(entry.Reference.FormKey);
                }
            }
            return ammo;
        }
    }
}

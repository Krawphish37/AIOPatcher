using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using System;
using System.Collections.Generic;
using System.Linq;

namespace StarfieldMutagenMultiTool.Patchers
{
    // Volatile ammo for a mod's own caliber, shared by the DSTGO and DSM generators (1.0.2).
    //
    // DarkStar and DSM have Volatile ammo for 18 vanilla calibers only. For a mod's own caliber the official Vigilance patch makes one:
    // ammo_DarkStar_Voliatile50Raven (0008B2:darkstarpatch_vigilance.esm), "DarkStar Vol. .50 Raven", is the mod's ammo under a new
    // name, with a recipe like DarkStar's .50 Cal one. We do the same: the ammo is copied from the mod's, and the recipe and the
    // weapon's ammo list are copied from DarkStar's / DSM's own .50 Cal records, so bench, research, cost and category match.
    // (The official Jaeger-556 patch leaves that gun on its plain ammo; ours makes Volatile ammo for every ballistic Mk.III.)
    // Mk.IIIs on the same caliber share one Volatile ammo. Made in Finish(), after everything else, so a remade patch keeps its FormIDs.
    internal sealed class ModVolatileAmmo
    {
        // The same FormIDs in darkstar.esm and DarkStar_Manufacturing.esm:
        private const uint MoldRecipe = 0x0005EF;   // co_ammo_DarkStar_Volatile_50Caliber / co_DSM_Ammo_Volatile_50Caliber (100 rounds)
        private const uint MoldList = 0x0003EB;     // llw_DarkStar_Ammo_Vile_HardTarget / LLW_Ammo_Vile_HardTarget

        private readonly IStarfieldModGetter _darkStar;
        private readonly StarfieldMod _patchMod;
        private readonly ILinkCache _linkCache;
        private readonly bool _dsm;
        private readonly Func<string, string> _uniqueId;
        private readonly List<(Weapon Mk3, FormKey Ammo)> _wanted = new();

        public ModVolatileAmmo(IStarfieldModGetter darkStar, StarfieldMod patchMod, ILinkCache linkCache, bool dsm, Func<string, string> uniqueId)
        {
            _darkStar = darkStar; _patchMod = patchMod; _linkCache = linkCache; _dsm = dsm; _uniqueId = uniqueId;
        }

        /// <summary>Give this Mk.III a Volatile version of its own ammo. Only a mod's own caliber gets one: a Bethesda ammo that
        /// DarkStar has no Volatile version of keeps its ammo, as in the official patches.</summary>
        public bool Want(Weapon mk3)
        {
            if (mk3.AmmoType == null || mk3.AmmoType.IsNull || DarkstarPatchGenerator.IsBethesdaPlugin(mk3.AmmoType.FormKey.ModKey)) return false;
            _wanted.Add((mk3, mk3.AmmoType.FormKey));
            return true;
        }

        /// <summary>Makes the ammo, its recipe and its list. Returns base ammo -> Volatile ammo and its list.</summary>
        public IReadOnlyDictionary<FormKey, (FormKey Ammo, FormKey List)> Finish()
        {
            var made = new Dictionary<FormKey, (FormKey Ammo, FormKey List)>();
            if (_wanted.Count == 0) return made;
            if (!_darkStar.ConstructibleObjects.TryGetValue(new FormKey(_darkStar.ModKey, MoldRecipe), out var moldRecipe) || moldRecipe.ConstructibleComponents?.Count is not > 0
                || !_darkStar.LeveledItems.TryGetValue(new FormKey(_darkStar.ModKey, MoldList), out var moldList) || moldList.Entries?.Count is not > 0) return made;

            foreach (var guns in _wanted.GroupBy(w => w.Ammo))
            {
                if (!_linkCache.TryResolve<IAmmunitionGetter>(guns.Key, out var original)) continue;
                string tag = original.EditorID ?? $"Ammo_{guns.Key.ID:X6}";
                string name = DarkstarPatchGenerator.SanitizeString(original.Name?.String ?? "") is { Length: > 0 } full ? full : tag;
                string shortName = DarkstarPatchGenerator.SanitizeString(original.ShortName?.String ?? "") is { Length: > 0 } s ? s : name;

                var ammo = _patchMod.Ammunitions.DuplicateInAsNewRecord(original);
                ammo.EditorID = _uniqueId(_dsm ? $"DSMVolatile_{tag}" : $"ammo_DarkStar_Volatile_{tag}");
                ammo.Name = _dsm ? $"DSM Vol. {name}" : $"DarkStar Vol. {name}";
                ammo.ShortName = _dsm ? $"DSM {shortName} Vol." : $"Dx {shortName} Vol.";

                var recipe = _patchMod.ConstructibleObjects.DuplicateInAsNewRecord(moldRecipe);
                recipe.EditorID = _uniqueId(_dsm ? $"co_DSM_Ammo_Volatile_{tag}" : $"co_ammo_DarkStar_Volatile_{tag}");
                recipe.Description = $"Volatile {name} Ammunition for use in Vile weaponry.";
                recipe.ConstructibleComponents![0].Component.SetTo(guns.Key);
                recipe.CreatedObject.SetTo(ammo.FormKey);

                var list = _patchMod.LeveledItems.DuplicateInAsNewRecord(moldList);
                list.EditorID = _uniqueId(_dsm ? $"LLW_Ammo_Vile_{tag}" : $"llw_DarkStar_Ammo_Vile_{tag}");
                list.Entries![0].Reference.SetTo(ammo.FormKey);

                foreach (var (mk3, _) in guns)
                {
                    mk3.AmmoType.SetTo(ammo.FormKey);
                    mk3.AmmoList ??= new FormLinkNullable<ILeveledItemGetter>();
                    mk3.AmmoList.SetTo(list.FormKey);
                }
                made[guns.Key] = (ammo.FormKey, list.FormKey);
                Console.WriteLine($"  -> Volatile ammo made for the mod's own caliber: {ammo.Name} ({guns.Count()} Mk.III weapons).");
            }
            return made;
        }
    }
}

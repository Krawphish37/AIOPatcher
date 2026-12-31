using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Starfield;
using System;
using System.Collections.Generic;
using System.Linq;

namespace StarfieldMutagenMultiTool.Patchers
{
    // The weapon attachments of a mod, read from its records (SwapNSave, SwapNSavePlus and ModRequired).
    //
    // Up to 1.0.1 these modes picked parts and recipes by words in their EditorIDs, like the old xEdit scripts: a recipe counted
    // only if its name held "co_gun" or "co_melee", so mods that name theirs another way (Hawk 50, Vigilance) got no recipes at all.
    // Now a part is a weapon mod with a slot of its own that isn't a skin, legendary, quality or stat-upgrade slot, and a recipe
    // counts when it makes such a part at the weapon workbench. Names are read in two cases only: a recipe whose Created Object is empty,
    // and the words Standard, None and Iron for the parts that stay free (Program.IsStandard, unchanged).
    internal sealed class WeaponParts
    {
        private static FormKey S(uint id) => new(ModKey.FromNameAndExtension("Starfield.esm"), id);
        private static readonly FormKey WorkbenchWeapon = S(0x2CE1C0);  // WorkbenchWeaponKeyword
        private static readonly FormKey UnityTimesEntered = S(0x219529); // PlayerUnityTimesEntered
        private static readonly FormKey DontShowInUi = S(0x374EFA);     // DontShowInUI

        private static readonly HashSet<FormKey> NotAttachmentSlots = new()
        {
            S(0x1F076C),                                                        // ap_AVM_Weapon_Skin
            S(0x1E32C8), S(0x329ABC), S(0x329ABD), S(0x3197E8), S(0x3198F2),    // ap_Legendary_rank_1 to _4, ap_Legendary_rank_4_melee
            S(0x3197C9), S(0x3197C8),                                           // ap_weapon_gun_StatUpgrade, ap_weapon_melee_StatUpgrade
            S(0x155703), S(0x155704), S(0x2AD3EB)                               // ap_CCT_Legendary_Ability, ap_CCT_Legendary_Base, ap_CCT_Skin
        };
        private static readonly HashSet<FormKey> NotAttachmentFilters = new()
        {
            S(0x07C502), S(0x3197C6), S(0x3197C3), S(0x3197C0)  // RecipeGunModSkin, RecipeGunLegendaryRank4, RecipeGunModStatUpgrades, RecipeMeleeModStatUpgrade
        };
        private static readonly HashSet<FormKey> QualityKeywords = new()
        {
            S(0x06288F), S(0x062891), S(0x06288D), S(0x3198FB), S(0x3198FA),    // dn_Weapon_Quality_2 to _6
            S(0x2C0ECE), S(0x2C0D79), S(0x2C0D77), S(0x3198F9), S(0x3198F8)     // dn_MeleeWeapon_Quality_2 to _6
        };
        private static readonly HashSet<string> DarkStarFiles = new(StringComparer.OrdinalIgnoreCase) { "darkstar.esm", DsmPatchGenerator.DsmFileName };

        private readonly Dictionary<FormKey, IWeaponModificationGetter> _parts = new();
        private readonly Dictionary<string, FormKey?> _byModName = new(StringComparer.OrdinalIgnoreCase); // null: more than one part has the name
        private readonly HashSet<FormKey> _free = new();
        private readonly HashSet<FormKey> _carried;

        public WeaponParts(IStarfieldModGetter mod, ILinkCache linkCache)
        {
            // Not OfType: it returns nothing on a mod read with CreateFromBinary (see mutagen-csharp-gotchas)
            var candidates = mod.ObjectModifications.Select(o => o as IWeaponModificationGetter).Where(o => o != null).Select(o => o!)
                .Where(o => !o.AttachPoint.IsNull && !o.MajorFlags.HasFlag(AObjectModification.MajorFlag.ModCollection)).ToList();
            var slotOf = candidates.ToDictionary(o => o.FormKey, o => o.AttachPoint.FormKey);

            var skippedSlots = new HashSet<FormKey>(NotAttachmentSlots);
            foreach (var o in candidates)
                if (AddedKeywords(o).Any(QualityKeywords.Contains)) skippedSlots.Add(o.AttachPoint.FormKey);
            // A mod's own skin slot: every recipe for that slot is filed under skins (or legendaries, or stat upgrades)
            foreach (var slot in mod.ConstructibleObjects.Where(c => slotOf.ContainsKey(c.CreatedObject.FormKey)).GroupBy(c => slotOf[c.CreatedObject.FormKey]))
                if (slot.All(c => c.RecipeFilters?.Any(f => NotAttachmentFilters.Contains(f.FormKey)) == true)) skippedSlots.Add(slot.Key);

            foreach (var o in candidates)
            {
                var slot = o.AttachPoint.FormKey;
                if (skippedSlots.Contains(slot) || DarkStarFiles.Contains(slot.ModKey.FileName)) continue;
                _parts[o.FormKey] = o;
                if (ModName(o.EditorID) is string name && !_byModName.TryAdd(name, o.FormKey)) _byModName[name] = null;
            }
            _carried = CarriedByGuns(mod.Weapons, mod.ObjectModifications);
            FindFreeParts(mod, linkCache);
        }

        public bool IsPart(FormKey omod) => _parts.ContainsKey(omod);

        /// <summary>A part that stays free: what the guns come with, and the slot's None or Standard part. Fitting a free part takes the
        /// real one off as a loose mod, which is how players strip guns, so every slot should have one.</summary>
        public bool IsFree(FormKey omod) => _free.Contains(omod);

        /// <summary>Some gun of the mod can come with this part (in a template or a mod group), so a player can find it.</summary>
        public bool IsCarried(FormKey omod) => _carried.Contains(omod);

        /// <summary>Every part these guns can come with: what their templates hold, and what the mod groups in those hold.</summary>
        public static HashSet<FormKey> CarriedByGuns(IEnumerable<IWeaponGetter> guns, IEnumerable<IAObjectModificationGetter> omods)
        {
            var includes = omods.Where(o => o.Includes.Count > 0).ToDictionary(o => o.FormKey, o => o.Includes.Select(i => i.Mod.FormKey).ToList());
            var carried = new HashSet<FormKey>();
            var queue = new Queue<FormKey>(guns.SelectMany(g => g.ObjectTemplates ?? []).SelectMany(t => t.Includes).Select(i => i.Mod.FormKey));
            while (queue.TryDequeue(out var part))
                if (carried.Add(part) && includes.TryGetValue(part, out var held)) foreach (var inner in held) queue.Enqueue(inner);
            return carried;
        }

        /// <summary>The attachment a recipe makes at the weapon workbench, or null. Repaired: the recipe's Created Object was empty and
        /// the part was found by its name.</summary>
        public (FormKey? Part, bool Repaired) MadeBy(IConstructibleObjectGetter recipe)
        {
            if (recipe.WorkbenchKeyword.FormKey != WorkbenchWeapon) return (null, false);
            if (!recipe.CreatedObject.IsNull) return (_parts.ContainsKey(recipe.CreatedObject.FormKey) ? recipe.CreatedObject.FormKey : null, false);
            string? name = ModName(recipe.EditorID)?.Replace("RussianHR", "RussianHuntingRifle", StringComparison.OrdinalIgnoreCase)
                .Replace("OldEarthAR", "OldEarthAssaultRifle", StringComparison.OrdinalIgnoreCase)
                .Replace("RussianAR", "OldEarthAssaultRifle", StringComparison.OrdinalIgnoreCase);
            return name != null && _byModName.TryGetValue(name, out var part) && part != null ? (part, true) : (null, false);
        }

        private void FindFreeParts(IStarfieldModGetter mod, ILinkCache linkCache)
        {
            var fitted = new HashSet<FormKey>(); // in a gun's default template
            foreach (var weapon in mod.Weapons)
            {
                if (!UniversalItemFilter.IsValidWeapon(weapon, linkCache)) continue;
                var template = weapon.ObjectTemplates?.FirstOrDefault(t => t.Default) ?? weapon.ObjectTemplates?.FirstOrDefault();
                if (template != null) fitted.UnionWith(template.Includes.Select(i => i.Mod.FormKey));
            }
            var recipes = mod.ConstructibleObjects.Select(c => (Recipe: c, MadeBy(c).Part)).Where(r => r.Part != null).ToLookup(r => r.Part!.Value, r => r.Recipe);

            foreach (var slot in _parts.Values.GroupBy(p => (p.AttachPoint.FormKey, string.Join("+", (p.TargetOmodKeywords ?? []).Select(k => k.FormKey.ToString()).Order()))))
            {
                // What the guns come with and what is called Standard, None or Iron Sights, as always. A New Game+ part that a unique
                // gun comes with keeps its price and its condition.
                foreach (var part in slot)
                    if ((fitted.Contains(part.FormKey) || Program.IsStandard(part.EditorID ?? "", part.Name?.String ?? "")) && !recipes[part.FormKey].Any(NeedsNewGamePlus)) _free.Add(part.FormKey);

                // Bethesda hides the plain part of a slot from the item card (DontShowInUI): the only hidden one is free whatever its name
                var hidden = slot.Where(p => IsHidden(p) && recipes.Contains(p.FormKey)).ToList();
                if (hidden.Count == 1) _free.Add(hidden[0].FormKey);
            }
        }

        private static bool NeedsNewGamePlus(IConstructibleObjectGetter recipe) =>
            recipe.Conditions?.Any(c => c.Data is IGetValueConditionDataGetter value && value.FirstParameter.FormKey == UnityTimesEntered) == true;

        public static bool IsHidden(IWeaponModificationGetter part) => AddedKeywords(part).Contains(DontShowInUi);

        private static IEnumerable<FormKey> AddedKeywords(IWeaponModificationGetter part)
        {
            foreach (var p in part.Properties)
                if (p is IObjectModFormLinkIntPropertyGetter<Weapon.Property> link && link.Property == Weapon.Property.Keyword) yield return link.Record.FormKey;
        }

        private static string? ModName(string? editorId)
        {
            int at = editorId?.IndexOf("mod_", StringComparison.OrdinalIgnoreCase) ?? -1;
            return at < 0 ? null : editorId!.Substring(at);
        }
    }
}

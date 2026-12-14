using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using System;
using System.Collections.Generic;
using System.Linq;
using StarfieldMutagenMultiTool.Patchers;

namespace StarfieldMutagenMultiTool
{
    // Codices for the target mod's own legendaries, built the way darkstar.esm builds its 105 codices
    // (spec: notes/tgo/legendary_codex_census.md; user decisions 2026-11-01).
    // Per effect: 3 slot copies (ap_DarkStar_Legendary_rank_1/2/3), 3 slot recipes, codex MiscItem + Resource + actor value,
    // the codex recipe, its research, and Codex machine rows (ANAM into DarkStar's 3 parallel codex lists).
    // Never touches the Injectable legendary lists (Scaling:Master loop bug, blueprint §1).
    public static partial class DarkstarPatchGenerator
    {
        // These are properties, not readonly fields: C# doesn't order static fields across the two files of this partial class,
        // so a field here could be built before Ds/Sf in DarkStarPatchGenerator.cs exist (and get a Null plugin).
        // DarkStar's Chilling codex: the template for our MiscItem, Resource, actor value and codex recipe.
        private static FormKey TplCodexMisc => D(0x001EA2);    // Mfg_DarkStar_Codex_Chilling
        private static FormKey TplCodexRes => D(0x001EA3);     // ResMfg_DarkStar_Codex_Chilling
        private static FormKey TplCodexAvif => D(0x001EA0);    // DarkStar_ResMfg_Codex_Chilling_avif
        private static FormKey TplCodexRecipe => D(0x001EA1);  // co_rss_Codex_W_Chilling

        private static FormKey LegendaryMatrix => D(0x0029E7);       // ResMfg_DarkStar_LegendaryMatrix
        private static FormKey VipModeEnabled => D(0x00B6CA);        // cf_DarkStar_VIPModeEnabled
        private static FormKey OffSlotOption => D(0x008466);         // go_DarkStar_Equipment_EnableOffSlotLegendaries
        private static FormKey ResearchCategory => D(0x001768);      // cat_Category_Research_DarkStar
        private static FormKey WbResearch => S(0x29B044);            // WorkbenchResearchKeyword
        private static FormKey ResearchPlaceholder => S(0x2C7210);   // NOCLUTTER_CF_Drink_Alc_ExclMenuItem_Grog (x0, as DarkStar's)
        private static FormKey PerkSpecialProjects => S(0x04CE2D);   // Skill_SpecialProjects
        private static FormKey PerkWeaponEngineering => S(0x2C890C); // Skill_WeaponEngineering
        private static FormKey PerkSpacesuitDesign => S(0x27CBC3);   // Skill_SpacesuitDesign
        private static FormKey RpLegendaryWeapon => D(0x0009BB);     // rp_DarkStar_Legendary_Weapon_Mod
        private static FormKey RpLegendaryArmor => D(0x000004);      // rp_DarkStar_Legendary_Armor_Mod
        private static FormKey[] RankWeaponKw => new[] { S(0x3BC12C), S(0x3BC12D), S(0x3BC12E) }; // dn_IsRareWeapon / dn_IsEpicWeapon / dn_IsLegendaryWeapon

        // Codex Machine columns (row i of each list belongs together): legendary mod, "keyword" (the same mod), codex.
        private static readonly uint[] WeaponCodexLists = { 0x001D37, 0x001D36, 0x001D35 };
        private static readonly uint[] ArmorCodexLists = { 0x009E09, 0x009E08, 0x001D32 };

        private static readonly int[] CodexMiscValue = { 2290, 3580, 4870 }; // by the effect's own slot (darkstar.esm, 67/67)
        private static readonly float[] ArmorValueBySlot = { 0.1f, 0.2f, 0.3f }; // Value MultAndAdd for an armor copy that has none

        private sealed class LegendaryEffect
        {
            public bool IsWeapon;
            public string Name = "";
            public string? IdSource; // set when another legendary has the same name and rank: this one's records are named after its EditorID
            public Dictionary<int, IAObjectModificationGetter> ByRank = new(); // the mod's own records, by vanilla rank 1-3
            public int NativeRank => ByRank.Keys.Min();
        }

        private sealed class CodexRows
        {
            public List<FormKey> Omods = new(), Codices = new();
        }

        // A DarkStar template record, read from darkstar.esm itself.
        private static T DsTemplate<T>(IGroupGetter<T> group, FormKey fk) where T : class, IStarfieldMajorRecordGetter =>
            group.TryGetValue(fk, out var rec) ? rec : throw new InvalidOperationException($"darkstar.esm has no {typeof(T).Name} {fk} (codex template)");

        private static void BuildLegendaryCodices(RunContext ctx, IStarfieldModGetter darkstarMod)
        {
            var effects = new Dictionary<(bool, string), LegendaryEffect>();
            foreach (var omod in ctx.TargetMod.ObjectModifications)
            {
                if (omod.FormKey.ModKey != ctx.TargetMod.ModKey) continue; // the mod's own records only, never overrides
                int rank = VanillaLegendaryRank(omod.AttachPoint.FormKey);
                if (rank == 0) continue; // not a rank 1-3 legendary (rank 4 has no codex in DarkStar)
                bool isWeapon = omod is IWeaponModificationGetter;
                if (!isWeapon && omod is not IArmorModificationGetter) continue;
                string name = omod.Name?.String ?? omod.EditorID ?? "";
                if (PropertyCount(omod) == 0)
                {
                    ctx.CodexLog.Add($"     needs hand work (no properties, its effect lives outside the mod record): {omod.EditorID} \"{name}\"");
                    continue;
                }
                var key = (isWeapon, name);
                if (!effects.TryGetValue(key, out var effect)) effects[key] = effect = new LegendaryEffect { IsWeapon = isWeapon, Name = name };
                if (!effect.ByRank.TryAdd(rank, omod))
                {
                    // Same name and rank as another legendary: a different effect, so it gets its own codex (it used to be dropped,
                    // and its items kept it on a slot the Mk item can't use). Its records are named after its EditorID.
                    string idSource = omod.EditorID ?? $"Legendary{omod.FormKey.ID:X6}";
                    var altKey = (isWeapon, name + "|" + idSource);
                    if (!effects.TryGetValue(altKey, out var alt)) effects[altKey] = alt = new LegendaryEffect { IsWeapon = isWeapon, Name = name, IdSource = idSource };
                    alt.ByRank.TryAdd(rank, omod);
                    ctx.CodexLog.Add($"     two legendaries share the name \"{name}\" at rank {rank}: {effect.ByRank[rank].EditorID} and {omod.EditorID}; the second gets its own codex, named after its EditorID");
                }
            }
            if (effects.Count == 0) return;

            // The mod's own items that carry each legendary (on their templates): their creator gate becomes the codex's gate.
            var originals = new HashSet<FormKey>(effects.Values.SelectMany(e => e.ByRank.Values.Select(o => o.FormKey)));
            var carriers = new Dictionary<FormKey, List<(FormKey Item, string Name)>>();
            foreach (var item in ctx.TargetMod.Weapons.Cast<IStarfieldMajorRecordGetter>().Concat(ctx.TargetMod.Armors))
            {
                if (item.FormKey.ModKey != ctx.TargetMod.ModKey) continue;
                foreach (var fk in item.EnumerateFormLinks().Select(l => l.FormKey).Where(originals.Contains).Distinct())
                {
                    if (!carriers.TryGetValue(fk, out var list)) carriers[fk] = list = new();
                    list.Add((item.FormKey, item.EditorID ?? item.FormKey.ToString()));
                }
            }

            var weaponRows = new CodexRows();
            var armorRows = new CodexRows();
            foreach (var effect in effects.Values.OrderBy(e => e.IsWeapon ? 0 : 1).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                BuildCodex(ctx, darkstarMod, effect, effect.IsWeapon ? weaponRows : armorRows, CodexGate(ctx, effect, carriers));
                ctx.Codices++;
            }

            string p = $"DarkStar_TGO_Codex_{ctx.ModTag}_Injected";
            if (weaponRows.Omods.Count > 0)
            {
                NewList(ctx, $"{p}_WeaponLegendaryOmods_set", WeaponCodexLists[0], weaponRows.Omods);
                NewList(ctx, $"{p}_WeaponLegendaryKeywords_set", WeaponCodexLists[1], weaponRows.Omods);
                NewList(ctx, $"{p}_WeaponLegendaryCodices_set", WeaponCodexLists[2], weaponRows.Codices);
            }
            if (armorRows.Omods.Count > 0)
            {
                NewList(ctx, $"{p}_ArmorLegendaryOmods_set", ArmorCodexLists[0], armorRows.Omods);
                NewList(ctx, $"{p}_ArmorLegendaryKeywords_set", ArmorCodexLists[1], armorRows.Omods);
                NewList(ctx, $"{p}_ArmorLegendaryCodices_set", ArmorCodexLists[2], armorRows.Codices);
            }
        }

        // The codex's creator gate: the unlock of the items that carry the legendary (CreatorGates verdicts; a one-time item gives
        // the quest that hands it out). None when no item carries it, or when one is obtainable without an unlock.
        private static (List<Condition> Gate, string Detail) CodexGate(RunContext ctx, LegendaryEffect effect, Dictionary<FormKey, List<(FormKey Item, string Name)>> carriers)
        {
            var items = effect.ByRank.Values.SelectMany(o => carriers.TryGetValue(o.FormKey, out var l) ? l : new()).Distinct().ToList();
            if (items.Count == 0) return (new(), "no gate: no item in the mod carries it");

            var gates = new List<(List<Condition> Gate, string Detail)>();
            foreach (var (fk, name) in items)
            {
                if (!ctx.CreatorGates.TryGetValue(fk, out var v)) return (new(), $"no gate: {name} has no creator gate");
                bool oneTime = v.Kind == CreatorGates.Kind.OneTime;
                var g = oneTime ? v.Unlock : v.Gate;
                if (g.Count == 0) return (new(), $"no gate: {name} is obtainable without an unlock");
                gates.Add((g, $"{name}: {(oneTime ? v.UnlockDetail : v.Detail)}"));
            }

            static bool Same(List<Condition> a, List<Condition> b) => a.Count == b.Count && a.Zip(b).All(p => p.First.Equals(p.Second));
            if (gates.All(x => Same(x.Gate, gates[0].Gate)))
                return (gates[0].Gate.Select(c => c.DeepCopy()).ToList(), gates[0].Detail);

            // Different single-condition unlocks: any one of them opens the codex.
            if (gates.All(x => x.Gate.Count == 1))
            {
                var any = new List<Condition>();
                foreach (var c in gates.Select(x => x.Gate[0]))
                    if (!any.Any(a => a.Equals(c))) any.Add(c.DeepCopy());
                for (int i = 0; i < any.Count; i++)
                    if (i < any.Count - 1) any[i].Flags |= Condition.Flag.OR; else any[i].Flags &= ~Condition.Flag.OR;
                return (any, string.Join(" or ", gates.Select(x => x.Detail)));
            }
            return (new(), "no gate: its items have different multi-part unlocks (" + string.Join("; ", gates.Select(x => x.Detail)) + ")");
        }

        private static void BuildCodex(RunContext ctx, IStarfieldModGetter darkstarMod, LegendaryEffect effect, CodexRows rows, (List<Condition> Gate, string Detail) gate)
        {
            string clean = new string((effect.IdSource ?? effect.Name).Where(char.IsLetterOrDigit).ToArray());
            if (clean.Length == 0) clean = $"Legendary{effect.ByRank[effect.NativeRank].FormKey.ID:X6}";
            string x = $"{ctx.ModTag}_{clean}";
            string kind = effect.IsWeapon ? "Weap" : "Armor";
            int native = effect.NativeRank;

            // Actor value, Resource, codex MiscItem: copies of DarkStar's Chilling codex records (EditorID set after the copy).
            var avif = ctx.PatchMod.ActorValueInformation.DuplicateInAsNewRecord(DsTemplate(darkstarMod.ActorValueInformation, TplCodexAvif));
            avif.EditorID = UniqueId(ctx, $"DarkStar_ResMfg_Codex_{x}_avif");

            var res = ctx.PatchMod.Resources.DuplicateInAsNewRecord(DsTemplate(darkstarMod.Resources, TplCodexRes));
            res.EditorID = UniqueId(ctx, $"ResMfg_DarkStar_Codex_{x}");
            res.Name = $".{effect.Name} Codex";
            res.ResourceType = $"Codex{clean}";
            res.ActorValue.SetTo(avif.FormKey);

            var misc = ctx.PatchMod.MiscItems.DuplicateInAsNewRecord(DsTemplate(darkstarMod.MiscItems, TplCodexMisc));
            misc.EditorID = UniqueId(ctx, $"Mfg_DarkStar_Codex_{x}");
            misc.Name = $".Codex: {effect.Name}";
            misc.Value = CodexMiscValue[native - 1];
            misc.Resources![0].Resource.SetTo(res.FormKey);

            // Research: costs the codex itself (you get the first one from the Codex machine), like darkstar.esm's 67 codex researches.
            var rspj = ctx.PatchMod.ResearchProjects.AddNew(UniqueId(ctx, $"rspj_DarkStar_Codex_{kind}_{x}"));
            rspj.Name = $"DarkStar Legendary Fabrication: {effect.Name}";
            rspj.Description = $"Discover how to fabricate the {effect.Name} Legendary Effect.";
            rspj.WorkbenchKeyword.SetTo(WbResearch);
            rspj.CategoryKeyword.SetTo(ResearchCategory);
            rspj.Tier = ResearchProject.TierEnum.Tier0;
            rspj.CreatedItem.SetTo(ResearchPlaceholder);
            rspj.NumberCreated = 0;
            rspj.SortingPriority = 9E-05f;
            var vipOff = ConditionFormCond(VipModeEnabled, Condition.RunOnType.Subject);
            vipOff.ComparisonValue = 0f;
            rspj.Conditions ??= new ExtendedList<Condition>();
            rspj.Conditions.Add(vipOff);
            foreach (var c in gate.Gate) rspj.Conditions.Add(c.DeepCopy()); // hidden until the creator's unlock, like our base recipes
            var item = new ResearchProjectRequiredItem { RequiredCount = 1 };
            item.Resource.SetTo(res.FormKey);
            rspj.RequiredItems ??= new ExtendedList<ResearchProjectRequiredItem>();
            rspj.RequiredItems.Add(item);
            rspj.RequiredPerks ??= new ExtendedList<ResearchProjectRequiredPerk>();
            foreach (var perk in effect.IsWeapon ? new[] { PerkSpecialProjects, PerkWeaponEngineering } : new[] { PerkSpacesuitDesign, PerkSpecialProjects })
            {
                var rq = new ResearchProjectRequiredPerk { RequiredCount = 2 };
                rq.Perk.SetTo(perk);
                rspj.RequiredPerks.Add(rq);
            }

            // Codex recipe at the Legendary bench: Quantum Harness + Matrix x (own slot) + Empty Codex; VIP mode OR the research.
            var codexRecipe = ctx.PatchMod.ConstructibleObjects.DuplicateInAsNewRecord(DsTemplate(darkstarMod.ConstructibleObjects, TplCodexRecipe));
            codexRecipe.EditorID = UniqueId(ctx, $"co_rss_Codex_{(effect.IsWeapon ? "W" : "A")}_{x}");
            codexRecipe.Description = $"Codex: {effect.Name}";
            codexRecipe.CreatedObject.SetTo(misc.FormKey);
            foreach (var comp in codexRecipe.ConstructibleComponents ?? new ExtendedList<ConstructibleObjectComponent>())
                if (comp.Component.FormKey == LegendaryMatrix) comp.RequiredCount = (uint)native;
            codexRecipe.Conditions.Clear();
            var vip = ConditionFormCond(VipModeEnabled, Condition.RunOnType.Subject);
            vip.Flags |= Condition.Flag.OR;
            var researched = ResearchCond(rspj.FormKey);
            if (gate.Gate.Count == 0) researched.Flags |= Condition.Flag.OR; // darkstar.esm flags both; with a gate the pair must end in AND
            codexRecipe.Conditions.Add(vip);
            codexRecipe.Conditions.Add(researched);
            foreach (var c in gate.Gate) codexRecipe.Conditions.Add(c.DeepCopy()); // (VIP OR research) AND the creator's unlock
            res.Produce.SetTo(codexRecipe.FormKey);
            ctx.Cobjs++;

            // One copy per DarkStar slot, and its recipe: the effect's own slot always, the other two behind DarkStar's off-slot option.
            for (int r = 1; r <= 3; r++)
            {
                var source = effect.ByRank.TryGetValue(r, out var own) ? own : effect.ByRank[native];
                var copy = BuildSlotCopy(ctx, source, effect.IsWeapon, r, $"lmod_{x}_{kind}_0{r}");
                rows.Omods.Add(copy.FormKey);
                rows.Codices.Add(misc.FormKey);
                if (source.EditorID != null && effect.ByRank.TryGetValue(r, out var mine) && mine.FormKey == source.FormKey)
                    ctx.LegendaryTwins.TryAdd(source.EditorID, copy.FormKey); // the Mk templates swap the mod's legendary for it

                var recipe = ctx.PatchMod.ConstructibleObjects.AddNew(UniqueId(ctx, $"co_mod_{x}_Legendary_{kind}_0{r}"));
                recipe.Description = source.Description?.String ?? effect.Name;
                recipe.LearnMethod = ConstructibleObject.LearnMethodEnum.DefaultOrConditions;
                recipe.CreatedObject.SetTo(copy.FormKey);
                recipe.WorkbenchKeyword.SetTo(effect.IsWeapon ? WbVanillaWeapon : WbVanillaArmor);
                recipe.AmountProduced = (ushort)(effect.IsWeapon ? 0 : 1); // darkstar.esm: weapons 0, armor 1
                AddComponents(recipe, new[] { (res.FormKey, 1u) });
                recipe.RecipeFilters ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
                recipe.RecipeFilters.Add((effect.IsWeapon ? RpLegendaryWeapon : RpLegendaryArmor).ToLink<IKeywordGetter>());
                recipe.Conditions.Clear();
                if (r != native) recipe.Conditions.Add(OffSlotCond());
                ctx.Cobjs++;
            }

            // The mod's own records too, when the Codex machine can see them go (it needs the item's value to drop).
            foreach (var original in effect.ByRank.OrderBy(kv => kv.Key).Select(kv => kv.Value))
            {
                if (!HasValueProperty(original)) continue;
                rows.Omods.Add(original.FormKey);
                rows.Codices.Add(misc.FormKey);
            }

            ctx.CodexLog.Add($"     codex: {effect.Name} ({(effect.IsWeapon ? "weapon" : "armor")}, own slot {native}) from {string.Join(", ", effect.ByRank.OrderBy(kv => kv.Key).Select(kv => kv.Value.EditorID))}");
            ctx.CodexLog.Add(gate.Gate.Count > 0 ? $"       gated: {gate.Detail}" : $"       {gate.Detail}");
        }

        // A copy of the mod's legendary in DarkStar slot `rank`. It gets a Value property if it has none (the Codex machine
        // needs one), and a weapon's rarity keyword follows the slot like darkstar.esm's copies.
        private static AObjectModification BuildSlotCopy(RunContext ctx, IAObjectModificationGetter source, bool isWeapon, int rank, string edid)
        {
            var copy = (AObjectModification)ctx.PatchMod.ObjectModifications.DuplicateInAsNewRecord(source);
            copy.EditorID = UniqueId(ctx, edid);
            copy.AttachPoint.SetTo(rank == 1 ? ApLegendary1 : rank == 2 ? ApLegendary2 : ApLegendary3);
            if (copy is WeaponModification w)
            {
                foreach (var kw in w.Properties.OfType<ObjectModFormLinkIntProperty<Weapon.Property>>())
                    if (kw.Property == Weapon.Property.Keyword && RankWeaponKw.Contains(kw.Record.FormKey)) kw.Record.SetTo(RankWeaponKw[rank - 1]);
                if (!w.Properties.OfType<ObjectModFloatProperty<Weapon.Property>>().Any(p => p.Property == Weapon.Property.Value))
                    w.Properties.Insert(0, new ObjectModFloatProperty<Weapon.Property> { Property = Weapon.Property.Value, FunctionType = ObjectModProperty.FloatFunctionType.MultAndAdd, Value = 0.6f });
            }
            else if (copy is ArmorModification a)
            {
                // Armor 0.1 / 0.2 / 0.3 by slot: darkstar.esm's own DarkStar-only armor legendaries, and the values that got
                // At Hell's Gate's armor legendaries out of the Codex machine in game (zz_AHG_CodexValueFix, run G, 2026-10-25).
                if (!a.Properties.OfType<ObjectModFloatProperty<Armor.Property>>().Any(p => p.Property == Armor.Property.Value))
                    a.Properties.Insert(0, new ObjectModFloatProperty<Armor.Property> { Property = Armor.Property.Value, FunctionType = ObjectModProperty.FloatFunctionType.MultAndAdd, Value = ArmorValueBySlot[rank - 1] });
            }
            ctx.Omods++;
            return copy;
        }

        private static int VanillaLegendaryRank(FormKey attachPoint) =>
            attachPoint == S(0x1E32C8) ? 1 : attachPoint == S(0x329ABC) ? 2 : attachPoint == S(0x329ABD) ? 3 : 0; // ap_Legendary_rank_1/2/3

        private static int PropertyCount(IAObjectModificationGetter omod) => omod switch
        {
            IWeaponModificationGetter w => w.Properties.Count,
            IArmorModificationGetter a => a.Properties.Count,
            _ => 0
        };

        private static bool HasValueProperty(IAObjectModificationGetter omod) => omod switch
        {
            IWeaponModificationGetter w => w.Properties.OfType<IObjectModFloatPropertyGetter<Weapon.Property>>().Any(p => p.Property == Weapon.Property.Value),
            IArmorModificationGetter a => a.Properties.OfType<IObjectModFloatPropertyGetter<Armor.Property>>().Any(p => p.Property == Armor.Property.Value),
            _ => false
        };

        private static ConditionFloat ResearchCond(FormKey research)
        {
            var data = new IsResearchCompleteConditionData { RunOnType = Condition.RunOnType.Reference, Reference = new FormLink<IPlacedObjectGetter>(PlayerRef) };
            data.FirstParameter.SetTo(research);
            return new ConditionFloat { Data = data, CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1f };
        }

        private static ConditionFloat OffSlotCond()
        {
            var data = new GetGameplayOptionCurrentValueConditionData { RunOnType = Condition.RunOnType.Reference, Reference = new FormLink<IPlacedObjectGetter>(PlayerRef) };
            data.FirstParameter.SetTo(OffSlotOption);
            return new ConditionFloat { Data = data, CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1f };
        }
    }
}

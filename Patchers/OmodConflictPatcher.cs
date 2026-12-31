using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Strings;
using Mutagen.Bethesda.Environments;
using Noggog;
using System;
using System.Collections.Generic;
using System.Linq;

namespace StarfieldMutagenMultiTool.Patchers
{
    // OMOD Merger: when two or more mods change the same OMOD, the last one wins and the others' changes are lost.
    // This merges them the way xEdit's merged patches do (rewritten 2026-11-08, approved release plan):
    //  - the base is the last official version of the OMOD, or else the plugin that first defines it;
    //  - for each later plugin we work out what it added and what it removed compared with that base,
    //    and apply every addition and every removal to the winning version, in load order;
    //  - a property is "the same" only when every field matches (property, function, keyword or value, step),
    //    so keyword A and keyword B are two properties; includes are matched by the OMOD they include;
    //  - when two plugins change the same thing (same property and function, or the same include), the later one wins.
    // Widened 2026-11-19 (your call) from properties, includes and the loose mod to the rest of the OMOD:
    //  - keyword lists merge the same way: Attach Parent Slots, Filter Keywords and the keywords
    //    under Base Form Components;
    //  - single values take the last plugin that changed them from the base: Target OMOD Keywords (as a whole list), Attach Point, Priority, Max Rank,
    //    Level Tier Scaled Offset, record flags, Filter, Name, Description and Model;
    //  - the EditorID, scripts, the other components and the two unknown values stay the winner's.
    public static class OmodConflictPatcher
    {
        // Official files are never merge sources: the engine masters plus the official Creations the old list had.
        private static readonly HashSet<string> OfficialFiles = new HashSet<string>(
            LoadOrderLoader.EngineMasters.Concat(new[] { "sfbgs00a.esm", "sfbgs00b.esm", "sfbgs021.esm" }),
            StringComparer.OrdinalIgnoreCase);

        public static void GeneratePatch(AllInOneState state)
        {
            var env = state.Environment!;
            var patchMod = state.PatchMod!;

            Program.CPrint("  -> [Logic] Scanning for OMOD conflicts across Load Order...");

            var omodContexts = new Dictionary<FormKey, List<(string ModName, IAObjectModificationGetter Omod)>>();
            int modsLoaded = 0;

            // Iterate listed order from top to bottom (Lowest Priority -> Highest Priority)
            foreach (var modListing in env.LoadOrder.ListedOrder) {
                if (modListing.Mod == null) continue;
                string modName = modListing.ModKey.FileName.String;

                // Skip patch mod if it's somehow in here
                if (modName.Equals(patchMod.ModKey.FileName.String, StringComparison.OrdinalIgnoreCase)) continue;
                if (!OfficialFiles.Contains(modName)) modsLoaded++;

                // Read all of this plugin's OMODs first: a plugin that can't be read is left out whole, never half, and named.
                List<IAObjectModificationGetter> modOmods;
                try {
                    modOmods = modListing.Mod.ObjectModifications.ToList();
                } catch (Exception ex) {
                    string reason = ex.Message;
                    int lineEnd = reason.IndexOfAny(new[] { '\r', '\n' });
                    if (lineEnd >= 0) reason = reason[..lineEnd];
                    Program.CPrint($"  -> [Warning] {modName}: its OMODs could not be read ({reason}). Its changes are left out of the merge.");
                    continue;
                }

                foreach (var omod in modOmods) {
                    if (!omodContexts.TryGetValue(omod.FormKey, out var list)) {
                        list = new List<(string, IAObjectModificationGetter)>();
                        omodContexts[omod.FormKey] = list;
                    }
                    list.Add((modName, omod));
                }
            }

            if (modsLoaded == 0)
            {
                Program.CPrint("  -> [Notice] No mods found in the load order; is plugins.txt readable?");
                return;
            }

            int patchedCount = 0;

            foreach (var versions in omodContexts.Values) {
                // The base: the last official version, or else the plugin that first defines the OMOD
                int baseIndex = versions.FindLastIndex(v => OfficialFiles.Contains(v.ModName));
                if (baseIndex < 0) baseIndex = 0;
                var baseOmod = versions[baseIndex].Omod;
                var later = versions.Skip(baseIndex + 1).Where(v => !OfficialFiles.Contains(v.ModName)).Select(v => v.Omod).ToList();

                // Only a conflict when two or more plugins change it after the base
                if (later.Count < 2) continue;
                var winner = later[^1];

                // --- Includes (every OMOD type) ---
                var mergedIncludes = MergeList(
                    baseOmod.Includes ?? Array.Empty<IObjectModIncludeGetter>(),
                    later.Select(o => o.Includes ?? (IReadOnlyList<IObjectModIncludeGetter>)Array.Empty<IObjectModIncludeGetter>()).ToList(),
                    (a, b) => Equals(a, b),
                    inc => inc.Mod.FormKey.ToString());
                bool includesChanged = !SameList(mergedIncludes, winner.Includes ?? Array.Empty<IObjectModIncludeGetter>(), (a, b) => Equals(a, b));

                // --- Loose mod (LNAM): the last plugin that changed it from the base ---
                FormKey looseMod = winner.LooseMod.FormKey;
                foreach (var o in later)
                    if (o.LooseMod.FormKey != baseOmod.LooseMod.FormKey) looseMod = o.LooseMod.FormKey;
                bool looseModChanged = looseMod != winner.LooseMod.FormKey;

                // --- Properties (weapon and armor OMODs) ---
                List<IAObjectModPropertyGetter<Weapon.Property>>? mergedWeapProps = null;
                List<IAObjectModPropertyGetter<Armor.Property>>? mergedArmorProps = null;
                bool propsChanged = false;
                if (winner is IWeaponModificationGetter winWeap && baseOmod is IWeaponModificationGetter baseWeap && later.All(o => o is IWeaponModificationGetter))
                {
                    mergedWeapProps = MergeProperties(baseWeap.Properties, later.Select(o => ((IWeaponModificationGetter)o).Properties).ToList());
                    propsChanged = !SameList(mergedWeapProps, winWeap.Properties ?? Array.Empty<IAObjectModPropertyGetter<Weapon.Property>>(), (a, b) => Equals(a, b));
                }
                else if (winner is IArmorModificationGetter winArmor && baseOmod is IArmorModificationGetter baseArmor && later.All(o => o is IArmorModificationGetter))
                {
                    mergedArmorProps = MergeProperties(baseArmor.Properties, later.Select(o => ((IArmorModificationGetter)o).Properties).ToList());
                    propsChanged = !SameList(mergedArmorProps, winArmor.Properties ?? Array.Empty<IAObjectModPropertyGetter<Armor.Property>>(), (a, b) => Equals(a, b));
                }

                // --- Keyword lists (every OMOD type): each plugin's own additions and removals against the base ---
                // Target keywords aren't added up: an item must have all of them, so two plugins' keywords on one part would fit neither's gun (1.0.2)
                var mergedTargetKeywords = LastChanged(Keys(baseOmod.TargetOmodKeywords), later.Select(o => Keys(o.TargetOmodKeywords)), (a, b) => a.SequenceEqual(b));
                bool targetKeywordsChanged = !mergedTargetKeywords.SequenceEqual(Keys(winner.TargetOmodKeywords));
                var mergedAttachSlots = MergeKeys(baseOmod.AttachParentSlots, later.Select(o => o.AttachParentSlots));
                bool attachSlotsChanged = !mergedAttachSlots.SequenceEqual(Keys(winner.AttachParentSlots));
                var mergedFilterKeywords = MergeKeys(baseOmod.FilterKeywords, later.Select(o => o.FilterKeywords));
                bool filterKeywordsChanged = !mergedFilterKeywords.SequenceEqual(Keys(winner.FilterKeywords));
                // The keywords under Base Form Components (the keyword component); other components stay the winner's
                var mergedComponentKeywords = MergeKeys(ComponentKeywords(baseOmod), later.Select(ComponentKeywords));
                bool componentKeywordsChanged = !mergedComponentKeywords.SequenceEqual(Keys(ComponentKeywords(winner)));

                // --- Single values: the last plugin that changed it from the base (the same rule as the loose mod) ---
                FormKey attachPoint = LastChanged(baseOmod.AttachPoint.FormKey, later.Select(o => o.AttachPoint.FormKey), (a, b) => a == b);
                bool attachPointChanged = attachPoint != winner.AttachPoint.FormKey;
                byte? priority = LastChanged(baseOmod.Priority, later.Select(o => o.Priority), (a, b) => a == b);
                bool priorityChanged = priority != winner.Priority;
                byte maxRank = LastChanged(baseOmod.MaxRank, later.Select(o => o.MaxRank), (a, b) => a == b);
                bool maxRankChanged = maxRank != winner.MaxRank;
                byte levelTierOffset = LastChanged(baseOmod.LevelTierScaledOffset, later.Select(o => o.LevelTierScaledOffset), (a, b) => a == b);
                bool levelTierOffsetChanged = levelTierOffset != winner.LevelTierScaledOffset;
                var majorFlags = LastChanged(baseOmod.MajorFlags, later.Select(o => o.MajorFlags), (a, b) => a == b);
                bool majorFlagsChanged = majorFlags != winner.MajorFlags;
                string filter = LastChanged(baseOmod.Filter ?? "", later.Select(o => o.Filter ?? ""), (a, b) => a == b);
                bool filterChanged = filter != (winner.Filter ?? "");
                // Name and description are compared by their text, so a plugin that only stores the same text another way changes nothing
                string name = LastChanged(Text(baseOmod.Name), later.Select(o => Text(o.Name)), (a, b) => a == b);
                bool nameChanged = name != Text(winner.Name);
                string description = LastChanged(Text(baseOmod.Description), later.Select(o => Text(o.Description)), (a, b) => a == b);
                bool descriptionChanged = description != Text(winner.Description);
                var model = LastChanged(baseOmod.Model, later.Select(o => o.Model), (a, b) => Equals(a, b));
                bool modelChanged = !Equals(model, winner.Model);

                var merged = new List<string>();
                if (propsChanged) merged.Add("Properties");
                if (includesChanged) merged.Add("Includes");
                if (looseModChanged) merged.Add("Loose Mod");
                if (targetKeywordsChanged) merged.Add("Target OMOD Keywords");
                if (attachSlotsChanged) merged.Add("Attach Parent Slots");
                if (filterKeywordsChanged) merged.Add("Filter Keywords");
                if (componentKeywordsChanged) merged.Add("Component Keywords");
                if (attachPointChanged) merged.Add("Attach Point");
                if (priorityChanged) merged.Add("Priority");
                if (maxRankChanged) merged.Add("Max Rank");
                if (levelTierOffsetChanged) merged.Add("Level Tier Scaled Offset");
                if (majorFlagsChanged) merged.Add("Record Flags");
                if (filterChanged) merged.Add("Filter");
                if (nameChanged) merged.Add("Name");
                if (descriptionChanged) merged.Add("Description");
                if (modelChanged) merged.Add("Model");

                if (merged.Count == 0) continue; // the winner already has everything

                var patchedOmod = patchMod.ObjectModifications.GetOrAddAsOverride(winner);

                // An emptied list is left out of the record (null), as in a record that never had it
                if (targetKeywordsChanged) patchedOmod.TargetOmodKeywords = mergedTargetKeywords.Count == 0 ? null : ToLinks(mergedTargetKeywords);
                if (attachSlotsChanged) { patchedOmod.AttachParentSlots.Clear(); patchedOmod.AttachParentSlots.AddRange(ToLinks(mergedAttachSlots)); }
                if (filterKeywordsChanged) patchedOmod.FilterKeywords = mergedFilterKeywords.Count == 0 ? null : ToLinks(mergedFilterKeywords);
                if (componentKeywordsChanged)
                {
                    var keywordComponent = patchedOmod.Components.OfType<KeywordFormComponent>().FirstOrDefault();
                    if (keywordComponent == null && mergedComponentKeywords.Count > 0)
                    {
                        keywordComponent = new KeywordFormComponent();
                        patchedOmod.Components.Add(keywordComponent);
                    }
                    if (keywordComponent != null)
                        keywordComponent.Keywords = mergedComponentKeywords.Count == 0 ? null : ToLinks(mergedComponentKeywords);
                }
                if (attachPointChanged) patchedOmod.AttachPoint.SetTo(attachPoint);
                if (priorityChanged) patchedOmod.Priority = priority;
                if (maxRankChanged) patchedOmod.MaxRank = maxRank;
                if (levelTierOffsetChanged) patchedOmod.LevelTierScaledOffset = levelTierOffset;
                if (majorFlagsChanged) patchedOmod.MajorFlags = majorFlags;
                if (filterChanged) patchedOmod.Filter = filter.Length == 0 ? null : filter;
                if (nameChanged) patchedOmod.Name = name;
                if (descriptionChanged) patchedOmod.Description = description;
                if (modelChanged) patchedOmod.Model = model?.DeepCopy();

                if (includesChanged)
                {
                    patchedOmod.Includes.Clear();
                    foreach (var inc in mergedIncludes) patchedOmod.Includes.Add(inc.DeepCopy());
                }
                if (looseModChanged) patchedOmod.LooseMod.SetTo(looseMod);
                if (propsChanged && patchedOmod is WeaponModification patchedWeap && mergedWeapProps != null)
                {
                    patchedWeap.Properties.Clear();
                    foreach (var p in mergedWeapProps) patchedWeap.Properties.Add(p.DeepCopy());
                }
                else if (propsChanged && patchedOmod is ArmorModification patchedArmor && mergedArmorProps != null)
                {
                    patchedArmor.Properties.Clear();
                    foreach (var p in mergedArmorProps) patchedArmor.Properties.Add(p.DeepCopy());
                }
                patchedCount++;
                Program.CPrint($"     Merged {winner.EditorID ?? "[no EditorID]"} ({winner.FormKey.ID:X6}:{winner.FormKey.ModKey.FileName}): {string.Join(", ", merged)}");
            }

            Program.CPrint($"  -> [Success] Resolved {patchedCount} OMOD conflicts across the load order.");
        }

        private static List<FormKey> Keys(IReadOnlyList<IFormLinkGetter<IKeywordGetter>>? links) =>
            links == null ? new List<FormKey>() : links.Select(l => l.FormKey).ToList();

        private static ExtendedList<IFormLinkGetter<IKeywordGetter>> ToLinks(List<FormKey> keys)
        {
            var links = new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
            foreach (var key in keys) links.Add(key.ToLink<IKeywordGetter>());
            return links;
        }

        // A keyword list merged like the properties: every plugin's additions and removals against the base, on the winner's list.
        // Each keyword is its own slot, so two plugins adding different keywords never clash.
        private static List<FormKey> MergeKeys(IReadOnlyList<IFormLinkGetter<IKeywordGetter>>? baseLinks, IEnumerable<IReadOnlyList<IFormLinkGetter<IKeywordGetter>>?> versions) =>
            MergeList(Keys(baseLinks), versions.Select(v => (IReadOnlyList<FormKey>)Keys(v)).ToList(), (a, b) => a == b, key => key.ToString());

        private static IReadOnlyList<IFormLinkGetter<IKeywordGetter>>? ComponentKeywords(IAObjectModificationGetter omod) =>
            omod.Components?.OfType<IKeywordFormComponentGetter>().FirstOrDefault()?.Keywords;

        private static string Text(ITranslatedStringGetter? text) => text?.String ?? "";

        // A single value: the last plugin that changed it from the base wins. The winner comes last, so its own change wins;
        // when nobody changed it, it stays the winner's (which then equals the base).
        private static T LastChanged<T>(T baseValue, IEnumerable<T> versions, Func<T, T, bool> same)
        {
            T result = baseValue;
            foreach (var version in versions)
                if (!same(version, baseValue)) result = version;
            return result;
        }

        private static List<IAObjectModPropertyGetter<T>> MergeProperties<T>(IReadOnlyList<IAObjectModPropertyGetter<T>>? baseProps, IEnumerable<IReadOnlyList<IAObjectModPropertyGetter<T>>?> versions)
            where T : struct, Enum
        {
            var empty = Array.Empty<IAObjectModPropertyGetter<T>>();
            return MergeList(baseProps ?? empty, versions.Select(v => v ?? empty).ToList(), (a, b) => Equals(a, b), PropertySlot);
        }

        // What a property changes, without its value: two plugins that both change it conflict, and the later one wins.
        // Keyword and damage-type properties include the record, so adding keyword A and keyword B never conflict.
        public static string PropertySlot<T>(IAObjectModPropertyGetter<T> p) where T : struct, Enum => p switch
        {
            IObjectModFormLinkIntPropertyGetter<T> fl => $"formlink|{p.Property}|{fl.FunctionType}|{fl.Record.FormKey}",
            IObjectModFormLinkFloatPropertyGetter<T> ff => $"formlinkfloat|{p.Property}|{ff.FunctionType}|{ff.Record.FormKey}",
            IObjectModFloatPropertyGetter<T> f => $"float|{p.Property}|{f.FunctionType}",
            IObjectModIntPropertyGetter<T> i => $"int|{p.Property}|{i.FunctionType}",
            IObjectModBoolPropertyGetter<T> b => $"bool|{p.Property}|{b.FunctionType}",
            IObjectModEnumPropertyGetter<T> e => $"enum|{p.Property}|{e.FunctionType}",
            IObjectModStringPropertyGetter<T> s => $"string|{p.Property}|{s.FunctionType}",
            _ => $"other|{p.Property}"
        };

        // The three-way merge itself. Starts from the winner (the last version) and, for each version in load order,
        // applies what it removed from the base and what it added. An addition that changes the same slot as an entry
        // another plugin put there replaces it (later wins); the winner comes last, so its own changes win.
        // An entry that is unchanged from the base is never replaced: a plugin that keeps the original and adds a second
        // entry of the same kind gets both.
        public static List<TItem> MergeList<TItem>(IReadOnlyList<TItem> baseList, IReadOnlyList<IReadOnlyList<TItem>> versions,
            Func<TItem, TItem, bool> same, Func<TItem, string> slot)
        {
            var result = versions.Count > 0 ? versions[^1].ToList() : baseList.ToList();
            foreach (var version in versions)
            {
                foreach (var removed in baseList.Where(b => !version.Any(x => same(x, b))))
                    result.RemoveAll(x => same(x, removed));

                var addedThisPass = new List<TItem>();
                foreach (var added in version.Where(x => !baseList.Any(b => same(b, x))))
                {
                    if (result.Any(x => same(x, added))) continue;
                    string addedSlot = slot(added);
                    int clash = result.FindIndex(x => slot(x) == addedSlot && !addedThisPass.Any(a => same(a, x)) && !baseList.Any(b => same(b, x)));
                    if (clash >= 0) result[clash] = added;
                    else result.Add(added);
                    addedThisPass.Add(added);
                }
            }
            return result;
        }

        private static bool SameList<TItem>(IReadOnlyList<TItem> a, IReadOnlyList<TItem> b, Func<TItem, TItem, bool> same) =>
            a.Count == b.Count && a.Zip(b).All(p => same(p.First, p.Second));
    }
}

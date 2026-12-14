using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace StarfieldMutagenMultiTool.Patchers
{
    // Decides, for each weapon and armor a target mod adds, whether our DarkStar base-item recipe may exist and what it must check,
    // so the recipe never skips the way the mod's creator meant the item to be obtained (user decision 2026-10-25):
    //   1  the mod has its own recipe          -> our base recipe gets that recipe's conditions
    //   1b a same-name twin has such a recipe  -> the twin's conditions (loot copy vs crafted copy, e.g. Vigilance's Nightingale)
    //   2a every way to get it again runs through leveled-list entries with their own unlock -> those conditions
    //                                          (Two-Shot's Tracker's Alliance reward lists: GetQuestCompleted(bounty), 2026-10-25)
    //   2  a quest gives it AND the mod makes it available again (vendor, respawning container, an NPC that comes back, injected list)
    //                                          -> gated on that quest: GetStageDone(quest, stage), else GetQuestCompleted(quest)
    //   3  every source is one-time (placed, non-respawning container, unique NPC, quest only) -> no base recipe at all
    //   4  no source at all                    -> base recipe as before (otherwise the item could never be obtained)
    //   5  repeatable sources only, no quest   -> base recipe as before
    // Reads the target plugin only ("in-file" rule). Mk.II/Mk.III recipes are untouched: they consume the original.
    public static class CreatorGates
    {
        public enum Kind { None, SourceRecipe, Twin, EntryGate, QuestGate, OneTime, NoSource }

        public sealed class Verdict
        {
            public Kind Kind;
            public List<Condition> Gate = new(); // appended to our base recipe, already OR-grouped and ending in AND
            public List<Condition> Unlock = new(); // one-time items only: the quest(s) that hand it out, same form as Gate (codex gates read it)
            public string UnlockDetail = "";
            public string Detail = "";
            public string Note = "";             // why a list-entry unlock couldn't be used (printed by the generator)
        }

        static readonly FormKey PlayerRef = new(ModKey.FromNameAndExtension("Starfield.esm"), 0x000014);

        const int MaxDepth = 6;

        // Leveled-list injector scripts add a list to another list at runtime (the same rule SFSearch's Sources uses).
        static readonly Regex InjectorScript = new("AddItemToLeveledList|LLInjector|Inject", RegexOptions.IgnoreCase);

        sealed class Source
        {
            public bool Repeatable;
            public FormKey? Quest;
            public ushort? Stage;
            public string What = "";
        }

        // Every record of the target. One record group Mutagen 0.55 can't read ends a whole-plugin read (kgcdoom.esm's SurfaceBlocks,
        // 2026-10-26: their editor metadata holds an empty value). Then read one record type at a time and skip the ones that fail;
        // SurfaceBlocks hold no items, recipes, scripts or vendor lists. A plugin that reads in one go is read exactly as before.
        internal static List<IMajorRecordGetter> ReadAllRecords(IStarfieldModGetter target)
        {
            try { return target.EnumerateMajorRecords().ToList(); }
            catch (Exception) { }

            var all = new List<IMajorRecordGetter>();
            var seen = new HashSet<FormKey>();
            var skipped = new List<string>();
            foreach (var t in RecordTypes.Value)
            {
                try
                {
                    foreach (var r in target.EnumerateMajorRecords(t).ToList())
                        if (seen.Add(r.FormKey)) all.Add(r);
                }
                catch (Exception) { skipped.Add(t.Name.Substring(1, t.Name.Length - "IGetter".Length)); }
            }
            Program.CPrint($"  -> [Notice] Skipped {string.Join(", ", skipped)} records in {target.ModKey.FileName} (Mutagen can't read them); they don't affect recipe gates.");
            return all;
        }

        // The getter interface of every Starfield record type, in name order.
        static readonly Lazy<List<Type>> RecordTypes = new(() => typeof(StarfieldMod).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && typeof(IStarfieldMajorRecord).IsAssignableFrom(t))
            .Select(t => t.GetInterface("I" + t.Name + "Getter"))
            .Where(t => t != null).Select(t => t!)
            .OrderBy(t => t.Name, StringComparer.Ordinal).ToList());

        // allRecords: the target's records when the caller already read them (DSTGO reads them once per run for this and NPC leveling)
        public static Dictionary<FormKey, Verdict> Build(IStarfieldModGetter target, List<IMajorRecordGetter>? allRecords = null)
        {
            var mk = target.ModKey;
            allRecords ??= ReadAllRecords(target);
            var edids = new Dictionary<FormKey, string>();
            foreach (var r in allRecords) if (r.EditorID != null) edids[r.FormKey] = r.EditorID;
            string Edid(FormKey fk) => edids.TryGetValue(fk, out var e) ? e : fk.ToString();
            bool VendorNamed(FormKey fk) => Edid(fk).Contains("Vendor", StringComparison.OrdinalIgnoreCase);

            // ---- Records that only pass an item along: leveled lists, form lists, outfits (child -> parents).
            // A leveled-list entry can carry its own conditions (the Tracker's Alliance reward lists unlock each entry with
            // GetQuestCompleted); they ride along on the link so the walk knows what a route requires.
            var parents = new Dictionary<FormKey, List<(FormKey Parent, IReadOnlyList<IConditionGetter> Conds)>>();
            void Parent(FormKey child, FormKey parent, IReadOnlyList<IConditionGetter>? conds = null)
            {
                if (!parents.TryGetValue(child, out var l)) parents[child] = l = new();
                if (!l.Any(x => x.Parent == parent)) l.Add((parent, conds ?? Array.Empty<IConditionGetter>()));
            }
            foreach (var l in target.LeveledItems)
                foreach (var e in l.Entries ?? Enumerable.Empty<ILeveledItemEntryGetter>())
                    if (!e.Reference.IsNull) Parent(e.Reference.FormKey, l.FormKey, e.Conditions);
            foreach (var f in target.FormLists) foreach (var link in f.EnumerateFormLinks()) Parent(link.FormKey, f.FormKey);
            foreach (var o in target.Outfits) foreach (var link in o.EnumerateFormLinks()) Parent(link.FormKey, o.FormKey);

            // ---- Places the player meets an item (or a list/outfit holding it).
            var sources = new Dictionary<FormKey, List<Source>>();
            void Add(FormKey fk, Source s)
            {
                if (!sources.TryGetValue(fk, out var l)) sources[fk] = l = new List<Source>();
                l.Add(s);
            }

            foreach (var c in target.Containers)
            {
                bool rep = c.Flags.HasFlag(Container.Flag.Respawns) || VendorNamed(c.FormKey);
                foreach (var e in c.Items ?? Enumerable.Empty<IContainerEntryGetter>())
                    Add(e.Item.Item.FormKey, new Source { Repeatable = rep, What = $"container {Edid(c.FormKey)}" });
            }

            // An NPC comes back only when it respawns, spawns from a leveled NPC list, or is placed more than once. A mannequin or a boss
            // placed once is one-time even without the Unique flag (Vigilance shows its uniques on mannequins).
            var placedNpcs = new Dictionary<FormKey, int>();
            foreach (var p in target.EnumerateMajorRecords<IPlacedNpcGetter>())
                if (!p.Base.IsNull) placedNpcs[p.Base.FormKey] = placedNpcs.TryGetValue(p.Base.FormKey, out int k) ? k + 1 : 1;
            var leveledNpcMembers = new HashSet<FormKey>(target.LeveledNpcs.SelectMany(l => l.EnumerateFormLinks().Select(x => x.FormKey)));

            foreach (var n in target.Npcs)
            {
                bool rep = !n.Flags.HasFlag(Npc.Flag.Unique)
                    && (n.Flags.HasFlag(Npc.Flag.Respawn) || leveledNpcMembers.Contains(n.FormKey) || (placedNpcs.TryGetValue(n.FormKey, out int placed) && placed > 1));
                string what = $"{(rep ? "NPC" : "one-time NPC")} {Edid(n.FormKey)}";
                foreach (var e in n.Items ?? Enumerable.Empty<IContainerEntryGetter>()) Add(e.Item.Item.FormKey, new Source { Repeatable = rep, What = what });
                foreach (var o in new[] { n.DefaultOutfit, n.SpaceOutfit }) if (!o.IsNull) Add(o.FormKey, new Source { Repeatable = rep, What = what });
                if (!n.DeathItem.IsNull) Add(n.DeathItem.FormKey, new Source { Repeatable = rep, What = what });
            }

            foreach (var p in target.EnumerateMajorRecords<IPlacedObjectGetter>())
                if (!p.Base.IsNull) Add(p.Base.FormKey, new Source { Repeatable = false, What = "placed in the world" });

            // Scripts on anything but quests (activators, terminals, books, placed references...): an item a script holds is handed out
            // once (Vigilance's Haunted helmet comes from a trigger). Injector scripts make their lists repeatable instead.
            foreach (var r in allRecords)
            {
                if (r is IQuestGetter || r is not IScriptedGetter scripted || scripted.VirtualMachineAdapter == null) continue;
                foreach (var script in scripted.VirtualMachineAdapter.Scripts)
                {
                    bool injector = InjectorScript.IsMatch(script.Name);
                    foreach (var fk in script.EnumerateFormLinks().Select(l => l.FormKey).Distinct())
                    {
                        if (fk == r.FormKey) continue;
                        if (injector) { if (fk.ModKey == mk) Add(fk, new Source { Repeatable = true, What = $"script {script.Name} on {Edid(r.FormKey)} adds it to a list" }); }
                        else Add(fk, new Source { Repeatable = false, What = $"script {script.Name} on {Edid(r.FormKey)}" });
                    }
                }
            }

            // A vendor-named list is vendor stock (the walk reaches it through its entries, conditions included).
            foreach (var l in target.LeveledItems.Where(l => VendorNamed(l.FormKey)))
                Add(l.FormKey, new Source { Repeatable = true, What = $"vendor list {Edid(l.FormKey)}" });

            foreach (var q in target.Quests)
            {
                foreach (var stage in q.Stages)
                    foreach (var log in stage.LogEntries)
                        foreach (var done in log.StageCompleteDatas)
                            foreach (var reward in done.RewardDatas)
                                foreach (var r in reward.Rewards)
                                    if (!r.Item.IsNull) Add(r.Item.FormKey, new Source { Quest = q.FormKey, Stage = stage.Index, What = $"{Edid(q.FormKey)} stage {stage.Index} reward" });

                foreach (var alias in q.Aliases?.OfType<IQuestReferenceAliasGetter>() ?? Enumerable.Empty<IQuestReferenceAliasGetter>())
                {
                    if (alias.CreateReferenceToObject is { } create && !create.Object.IsNull)
                        Add(create.Object.FormKey, new Source { Quest = q.FormKey, What = $"{Edid(q.FormKey)} alias {alias.Name}" });
                    foreach (var e in alias.Items ?? Enumerable.Empty<IContainerEntryGetter>())
                        Add(e.Item.Item.FormKey, new Source { Quest = q.FormKey, What = $"{Edid(q.FormKey)} alias {alias.Name}" });
                }

                var vmad = q.VirtualMachineAdapter;
                if (vmad == null) continue;
                var scripts = vmad.Scripts.AsEnumerable();
                if (vmad.Script != null) scripts = scripts.Append(vmad.Script);
                scripts = scripts.Concat(vmad.Aliases.SelectMany(a => a.Scripts));
                foreach (var script in scripts)
                {
                    var links = script.EnumerateFormLinks().Select(l => l.FormKey).Distinct().ToList();
                    if (InjectorScript.IsMatch(script.Name))
                    {
                        // The lists it injects are loot or vendor stock from now on: a repeatable source.
                        foreach (var fk in links.Where(fk => fk.ModKey == mk))
                            Add(fk, new Source { Repeatable = true, What = $"{Edid(q.FormKey)} script {script.Name} adds it to a list" });
                        continue;
                    }
                    foreach (var fk in links)
                        Add(fk, new Source { Quest = q.FormKey, What = $"{Edid(q.FormKey)} script {script.Name}" });
                }
            }

            // ---- The mod's own recipes (first recipe per item wins; differing ones are noted).
            var recipes = new Dictionary<FormKey, IConstructibleObjectGetter>();
            var recipeNotes = new Dictionary<FormKey, string>();
            foreach (var c in target.ConstructibleObjects)
            {
                if (c.CreatedObject.IsNull) continue;
                var fk = c.CreatedObject.FormKey;
                if (!recipes.TryGetValue(fk, out var first)) recipes[fk] = c;
                else if (!SameConditions(first, c)) recipeNotes[fk] = $"{Edid(c.FormKey)} has other conditions than {Edid(first.FormKey)}; the first is used";
            }

            // ---- One verdict per item.
            var items = target.Weapons.Where(w => w.FormKey.ModKey == mk).Select(w => (w.FormKey, Name: w.Name?.String ?? "", Sig: "WEAP"))
                .Concat(target.Armors.Where(a => a.FormKey.ModKey == mk).Select(a => (a.FormKey, Name: a.Name?.String ?? "", Sig: "ARMO"))).ToList();
            var result = new Dictionary<FormKey, Verdict>();
            var sourceGates = new Dictionary<FormKey, List<Condition>>();
            foreach (var (fk, _, _) in items)
                if (recipes.TryGetValue(fk, out var rec)) sourceGates[fk] = GateFrom(rec);

            foreach (var (fk, name, sig) in items)
            {
                var v = new Verdict();
                result[fk] = v;

                if (sourceGates.TryGetValue(fk, out var own) && own.Count > 0)
                {
                    v.Kind = Kind.SourceRecipe; v.Gate = own;
                    v.Detail = $"conditions of {Edid(recipes[fk].FormKey)}" + (recipeNotes.TryGetValue(fk, out var note) ? $" ({note})" : "");
                    continue;
                }
                if (!recipes.ContainsKey(fk) && name.Length > 0)
                {
                    var twin = items.FirstOrDefault(i => i.FormKey != fk && i.Sig == sig && i.Name == name && sourceGates.TryGetValue(i.FormKey, out var g) && g.Count > 0);
                    if (twin.Name != null && sourceGates.TryGetValue(twin.FormKey, out var twinGate))
                    {
                        v.Kind = Kind.Twin; v.Gate = twinGate.Select(c => c.DeepCopy()).ToList();
                        v.Detail = $"same gate as its crafted twin {Edid(twin.FormKey)}";
                        continue;
                    }
                }
                if (recipes.ContainsKey(fk)) continue; // the mod crafts it freely: nothing to protect

                var routes = Walk(fk, parents, sources);
                var found = routes.Select(r => r.Source).ToList();
                if (found.Count == 0) { v.Kind = Kind.NoSource; v.Detail = "no source in the mod"; continue; }

                bool repeatable = found.Any(s => s.Repeatable);

                // Every way to get it again runs through list entries with their own unlock (Two-Shot's reward lists:
                // GetQuestCompleted): the creator's exact condition becomes our gate, quest or no quest.
                var repeatRoutes = routes.Where(r => r.Source.Repeatable).ToList();
                if (repeatRoutes.Count > 0 && repeatRoutes.All(r => r.Conds.Count > 0))
                {
                    var set = repeatRoutes[0].Conds;
                    if (!repeatRoutes.All(r => SameList(r.Conds, set)))
                        v.Note = "its vendor/loot routes have different list-entry conditions";
                    else if (set.FirstOrDefault(c => !Copyable(c)) is { } bad)
                        v.Note = $"list-entry condition {bad.Data.Function} depends on who gets the item, not the player";
                    else
                    {
                        v.Kind = Kind.EntryGate;
                        v.Gate = GateFrom(set);
                        v.Detail = "vendor list unlock: " + string.Join(" + ", set.Select(c => $"{c.Data.Function}({FirstLinkName(c, Edid)})"));
                        continue;
                    }
                }

                var quests = found.Where(s => s.Quest != null).ToList();
                if (quests.Count > 0 && repeatable)
                {
                    v.Kind = Kind.QuestGate;
                    (v.Gate, v.Detail) = QuestConditions(quests, Edid);
                    continue;
                }
                if (!repeatable)
                {
                    v.Kind = Kind.OneTime;
                    v.Detail = "one-time: " + string.Join("; ", found.Select(s => s.What).Distinct().Take(3));
                    if (quests.Count > 0) (v.Unlock, v.UnlockDetail) = QuestConditions(quests, Edid); // no base recipe; the codex gate uses it
                }
            }
            return result;
        }

        // GetStageDone(quest, stage) for stage rewards, else GetQuestCompleted(quest); several quests make one OR group.
        static (List<Condition> Gate, string Detail) QuestConditions(List<Source> quests, Func<FormKey, string> edid)
        {
            List<Condition> gate;
            string detail;
            var stages = quests.Where(s => s.Stage != null).Select(s => (Quest: s.Quest!.Value, Stage: s.Stage!.Value)).Distinct().ToList();
            if (stages.Count > 0)
            {
                gate = stages.Select(s => StageDone(s.Quest, s.Stage)).ToList<Condition>();
                detail = string.Join(" or ", stages.Select(s => $"{edid(s.Quest)} stage {s.Stage} done"));
            }
            else
            {
                var qs = quests.Select(s => s.Quest!.Value).Distinct().ToList();
                gate = qs.Select(QuestCompleted).ToList<Condition>();
                detail = string.Join(" or ", qs.Select(q => $"{edid(q)} completed"));
            }
            OrGroup(gate);
            return (gate, detail);
        }

        // Breadth-first up through leveled lists, form lists and outfits; collects every source on the way, with the list-entry
        // conditions met along the route to it.
        static List<(Source Source, List<IConditionGetter> Conds)> Walk(FormKey item,
            Dictionary<FormKey, List<(FormKey Parent, IReadOnlyList<IConditionGetter> Conds)>> parents, Dictionary<FormKey, List<Source>> sources)
        {
            var found = new List<(Source, List<IConditionGetter>)>();
            var seen = new HashSet<FormKey> { item };
            var queue = new Queue<(FormKey Fk, int Depth, List<IConditionGetter> Conds)>();
            queue.Enqueue((item, 0, new List<IConditionGetter>()));
            while (queue.Count > 0)
            {
                var (fk, depth, conds) = queue.Dequeue();
                if (sources.TryGetValue(fk, out var s)) found.AddRange(s.Select(x => (x, conds)));
                if (depth >= MaxDepth || !parents.TryGetValue(fk, out var ps)) continue;
                foreach (var (p, edge) in ps) if (seen.Add(p)) queue.Enqueue((p, depth + 1, conds.Concat(edge).ToList()));
            }
            return found;
        }

        // A list entry's condition runs against whoever receives the item (a vendor chest, an NPC); ours runs against the player.
        // Only conditions that mean the same either way are copied.
        static bool Copyable(IConditionGetter c) =>
            c.Data.Function is Condition.Function.GetQuestCompleted or Condition.Function.GetStageDone or Condition.Function.GetGlobalValue
            || (c.Data.RunOnType == Condition.RunOnType.Reference && c.Data.Reference.FormKey == PlayerRef);

        static bool SameList(IReadOnlyList<IConditionGetter> a, IReadOnlyList<IConditionGetter> b) =>
            a.Count == b.Count && a.Zip(b).All(p => p.First.Equals(p.Second));

        static string FirstLinkName(IConditionGetter c, Func<FormKey, string> edid) =>
            c.Data.EnumerateFormLinks().Select(l => l.FormKey).FirstOrDefault(fk => !fk.IsNull) is { IsNull: false } fk ? edid(fk) : "";

        static List<Condition> GateFrom(IConstructibleObjectGetter recipe) => GateFrom(recipe.Conditions);

        // Conditions to copy, minus a GetLevel that stands alone (ours replaces it). Ends in AND.
        static List<Condition> GateFrom(IReadOnlyList<IConditionGetter> conds)
        {
            var gate = new List<Condition>();
            for (int i = 0; i < conds.Count; i++)
            {
                bool level = conds[i] is IConditionFloatGetter cf && cf.Data is IGetLevelConditionDataGetter;
                bool inOrGroup = conds[i].Flags.HasFlag(Condition.Flag.OR) || (i > 0 && conds[i - 1].Flags.HasFlag(Condition.Flag.OR));
                if (level && !inOrGroup) continue;
                gate.Add(conds[i].DeepCopy());
            }
            if (gate.Count > 0) gate[^1].Flags &= ~Condition.Flag.OR;
            return gate;
        }

        static bool SameConditions(IConstructibleObjectGetter a, IConstructibleObjectGetter b) => SameList(a.Conditions, b.Conditions);

        // Every condition but the last gets the OR flag: one group, ANDed with whatever follows.
        static void OrGroup(List<Condition> group)
        {
            for (int i = 0; i < group.Count; i++)
            {
                if (i < group.Count - 1) group[i].Flags |= Condition.Flag.OR;
                else group[i].Flags &= ~Condition.Flag.OR;
            }
        }

        static ConditionFloat StageDone(FormKey quest, ushort stage)
        {
            var data = new GetStageDoneConditionData { RunOnType = Condition.RunOnType.Subject, SecondParameter = stage };
            data.FirstParameter.SetTo(quest);
            return new ConditionFloat { Data = data, CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1f };
        }

        static ConditionFloat QuestCompleted(FormKey quest)
        {
            var data = new GetQuestCompletedConditionData { RunOnType = Condition.RunOnType.Subject };
            data.FirstParameter.SetTo(quest);
            return new ConditionFloat { Data = data, CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1f };
        }
    }
}

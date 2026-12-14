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
    // The mod's enemies under DarkStar's Challenge switch, built the way the 9 official patches with enemies build them
    // (spec: notes/tgo/npc_leveling_blueprint.md; user decisions 2026-11-01: the patches' rule, k = 0.27 for every enemy,
    // hostile uniques x1.25, always on).
    // Per rung of the mod's own level ladders: a _DS copy (Challenge 1), a _PM copy (Challenge 2), a 3-entry Challenge list and
    // a shell NPC templated on that list; the ladder entry is pointed at the shell. Fixed-level hostile uniques are scaled directly.
    public static partial class DarkstarPatchGenerator
    {
        // Properties, not fields: see the note at the top of DarkStarLegendaryCodex.cs.
        private static FormKey ChallengeOption => D(0x003042); // go_DarkStar_General_Challenge (0 off, 1 DarkStar, 2 Punish-Me)
        private static FormKey AutopilotRace => S(0x025739);   // ship pilots: scaled directly by ScalePilots, never wrapped in a kit
        private static FormKey ElitePiloting => D(0x0082B0);   // cs_DarkStar_Elite_Piloting: darkstar.esm gives it to all 448 pilots it scales
        private static FormKey EliteLegendary => D(0x00826E);  // cs_DarkStar_Elite_Legendary: darkstar.esm's style for companions, elite crew
                                                               // (robot Vasco included) and the Constellation allies it scales

        // Level multipliers are worked in thousandths, as the file stores them (integer maths: 1.15 x 10 is 11.4999.. in floating point).
        private const int FamilyOffset = 270;               // k = 0.27 (official value for humanoid enemies)
        private const int RobotOffset = 210;                // k = 0.21 for robots: darkstar.esm's Model A / Model S robots (6 -> 0.27)
                                                            // and Watchtower's mechs in its official patch (user decision 2026-11-20)
        private static FormKey ActorTypeRobot => S(0x2702C9); // on the race (ModelARace, ModelSRace, Watchtower's kgcShip_RACE_Mech) or the NPC
        private const int TurretSlope = 9;                  // turrets: 0.009 L + 0.189, the official Fallen Hero and Terran Armada turret rungs
        private const int TurretBase = 189;                 // exactly (darkstar.esm's own turrets round the same line to 2 decimals;
                                                            // user decision 2026-11-20). PM = the same line at the PM floor.
        private static FormKey ActorTypeTurret => S(0x3C3672); // on BallisticTurretRace and LaserTurretRace
        private const int BossMult = 1250;                  // hostile uniques: x1.25 (the official patches' boss tier)
        private const int AllyMult = 900;                   // friendly allies: x0.9, as darkstar.esm scales Constellation's Noel, Matteo
                                                            // and Vladimir (level 6 -> 0.9, floor 6; user decision 2026-11-19)
        private const int PilotOffset = 290;                // pilots: L/100 + 0.29 (darkstar.esm's base tier and every official patch;
                                                            // notes/tgo/pilot_census.md, user decision 2026-11-02)
        private const Npc.TemplateActorType AllTemplateFlags = (Npc.TemplateActorType)0x7FFF; // all 15 slots, as the official shells

        private static void BuildNpcLeveling(RunContext ctx, IStarfieldModGetter darkstarMod)
        {
            var target = ctx.TargetMod;
            var dsShells = DarkStarShells(darkstarMod);
            var inAnyList = new HashSet<FormKey>(target.LeveledNpcs.SelectMany(NpcEntries).Select(e => e.Reference.FormKey));
            var kitShells = new Dictionary<FormKey, FormKey>(); // the same enemy on two ladders gets one kit
            var usage = ModUsage(ctx.TargetRecords);            // what the mod actually uses: no overrides for records it never loads

            foreach (var list in target.LeveledNpcs)
            {
                if (list.FormKey.ModKey != target.ModKey) continue; // the mod's own lists only (Riku's FaceAndGender override stays)
                var entries = NpcEntries(list).ToList();
                if (!IsLadder(ctx, entries)) continue;

                LeveledNpc? ladder = null;
                int wrapped = 0;
                for (int i = 0; i < entries.Count; i++)
                {
                    FormKey original = entries[i].Reference.FormKey;
                    if (!kitShells.TryGetValue(original, out FormKey shell))
                    {
                        if (original.ModKey != target.ModKey)
                        {
                            // A vanilla enemy on the mod's ladder: use darkstar.esm's own kit, never a second one.
                            if (!dsShells.TryGetValue(original, out shell)) { ctx.NpcLog.Add($"     rung kept: {list.EditorID} level {entries[i].Level}, {original} (another plugin's NPC, no DarkStar kit)"); continue; }
                        }
                        else
                        {
                            var npc = target.Npcs.TryGetValue(original, out var n) ? n : null;
                            string? why = npc == null ? "not found" : npc.Level is not INpcLevelGetter ? "already scales with the player" : StatsFromTemplate(npc) ? "level comes from its template"
                                : npc.Race.FormKey == AutopilotRace ? "ship pilot, scaled as a pilot" : null;
                            if (why != null) { ctx.NpcLog.Add($"     rung kept: {list.EditorID} level {entries[i].Level}, {npc?.EditorID ?? original.ToString()} ({why})"); continue; }
                            shell = BuildKit(ctx, npc!);
                            kitShells[original] = shell;
                            ctx.NpcRungs++;
                        }
                    }
                    ladder ??= ctx.PatchMod.LeveledNpcs.GetOrAddAsOverride(list);
                    ladder.Entries![i].Reference.SetTo(shell);
                    wrapped++;
                }
                if (wrapped == 0) continue;
                ctx.NpcLadders++;
                ctx.NpcLog.Add($"     ladder: {list.EditorID} ({wrapped} of {entries.Count} rungs under the Challenge switch)");
            }

            ScaleNamedNpcs(ctx, inAnyList, usage);
            ScalePilots(ctx, usage);
        }

        private sealed class Usage
        {
            public HashSet<FormKey> Used = new();        // linked from any record of the mod except ships (and not from itself)
            public HashSet<FormKey> FlownPilots = new(); // pilots of the mod's used ships, plus the templates those pilots copy from
        }

        // One pass over every record of the target (CreatorGates' safe read). Ships are left out of Used, so a pilot counts as used
        // only through a ship that is itself used (placed, in a spawn list, a quest alias...) or through some other record.
        // Found 2026-11-02: Terran Armada's TheDen pilot copy and ShieldAMPTest pilot are flown by no used ship.
        private static Usage ModUsage(List<IMajorRecordGetter> targetRecords)
        {
            var u = new Usage();
            var ships = new List<IGenericBaseFormGetter>();
            foreach (var rec in targetRecords)
            {
                if (rec is IGenericBaseFormGetter ship) { ships.Add(ship); continue; }
                foreach (var link in rec.EnumerateFormLinks())
                    if (link.FormKey != rec.FormKey) u.Used.Add(link.FormKey);
            }
            var pending = new Queue<FormKey>();
            foreach (var ship in ships)
            {
                if (!u.Used.Contains(ship.FormKey)) continue;
                foreach (var c in ship.Components.OfType<ISpaceshipAIActorComponentGetter>())
                    if (!c.SpaceshipAIActor.IsNull && u.FlownPilots.Add(c.SpaceshipAIActor.FormKey)) pending.Enqueue(c.SpaceshipAIActor.FormKey);
            }
            // A pilot that flies nothing itself still counts when a flown pilot copies from it (Watchtower's Template_ pilots give
            // their level to the Enc_ pilots on its ships, 2026-11-19).
            var npcs = targetRecords.OfType<INpcGetter>().ToDictionary(n => n.FormKey);
            while (pending.Count > 0)
            {
                if (!npcs.TryGetValue(pending.Dequeue(), out var pilot)) continue;
                var templates = new List<FormKey> { pilot.DefaultTemplate.FormKey };
                if (pilot.TemplateActors != null) templates.AddRange(pilot.TemplateActors.EnumerateFormLinks().Select(l => l.FormKey));
                foreach (var t in templates)
                    if (!t.IsNull && u.FlownPilots.Add(t)) pending.Enqueue(t);
            }
            return u;
        }

        // Ship pilots (AutopilotRace): player level x (L/100 + 0.29), never below L, with Elite piloting, as darkstar.esm does to
        // its own pilots. Skipped: pilots whose level comes from a template (they follow it), stations, wreck / test copies, and
        // pilot-race NPCs no used ship flies (Watchtower's intercom voices and Reanimator Caster are quest NPCs, 2026-11-19).
        private static void ScalePilots(RunContext ctx, Usage usage)
        {
            var target = ctx.TargetMod;
            foreach (var npc in target.Npcs)
            {
                if (npc.FormKey.ModKey != target.ModKey || npc.Race.FormKey != AutopilotRace) continue;
                string edid = npc.EditorID ?? npc.FormKey.ToString();
                string? why = npc.Level is not INpcLevelGetter ? "already scales with the player"
                    : StatsFromTemplate(npc) ? "level comes from its template"
                    // Can't be hurt: darkstar.esm scales none of its 32 invulnerable or ghost vanilla pilots, aggressive ones included
                    // (2026-11-20, user: "don't scale anything that doesn't require it").
                    : npc.Flags.HasFlag(Npc.Flag.Invulnerable) || npc.Flags.HasFlag(Npc.Flag.IsGhost) ? "can't be hurt (invulnerable or ghost)"
                    : edid.Contains("station", StringComparison.OrdinalIgnoreCase) ? "station"
                    : edid.Contains("Destroyed", StringComparison.Ordinal) ? "destroyed copy"
                    : edid.Contains("TEST", StringComparison.Ordinal) ? "test copy"
                    : !usage.FlownPilots.Contains(npc.FormKey) ? "no used ship flies it" : null;
                if (why != null) { ctx.NpcLog.Add($"     pilot skipped: {edid} ({why})"); continue; }

                int level = ((INpcLevelGetter)npc.Level).Level;
                int mult = level * 10 + PilotOffset;
                var o = ctx.PatchMod.Npcs.GetOrAddAsOverride(npc);
                SetPlayerScaling(o, mult, level);
                o.CombatStyle.SetTo(ElitePiloting);
                ctx.NpcPilots++;
                ctx.NpcLog.Add($"     pilot: {edid} level {level} -> x{mult / 1000.0:0.00} player level, Elite piloting");
            }
        }

        // One rung: E's two Challenge copies, the list that picks between E / _DS / _PM, and the shell the ladder will point at.
        // A robot carries ActorTypeRobot on its race or its own record; a turret carries ActorTypeTurret the same way.
        private static bool HasActorType(RunContext ctx, INpcGetter npc, FormKey actorType) =>
            npc.Keywords?.Any(k => k.FormKey == actorType) == true
            || (ctx.LinkCache.TryResolve<IRaceGetter>(npc.Race.FormKey, out var race) && race.Keywords?.Any(k => k.FormKey == actorType) == true);

        private static FormKey BuildKit(RunContext ctx, INpcGetter original)
        {
            int level = ((INpcLevelGetter)original.Level).Level;
            int pmFloor = (int)Math.Round(1.15m * level);    // round(1.15 L), exact, halves to even (11.5 -> 12, 34.5 -> 34,
                                                             // 57.5 -> 58, 80.5 -> 80), as every official patch does
            int dsMult, pmMult;
            if (HasActorType(ctx, original, ActorTypeTurret))
            {
                dsMult = TurretSlope * level + TurretBase;   // 0.009 L + 0.189
                pmMult = TurretSlope * pmFloor + TurretBase; // the same line, fed with the PM floor
            }
            else
            {
                dsMult = level * 10 + (HasActorType(ctx, original, ActorTypeRobot) ? RobotOffset : FamilyOffset); // L/100 + k
                pmMult = dsMult + (pmFloor - level) * 10;    // the DS line, fed with the PM floor
            }
            string edid = original.EditorID ?? original.FormKey.ID.ToString("X6");

            var ds = ctx.PatchMod.Npcs.DuplicateInAsNewRecord(original);
            ds.EditorID = UniqueId(ctx, $"{ctx.ModTag}_ds-tgo_{edid}_DS");
            SetPlayerScaling(ds, dsMult, level);

            var pm = ctx.PatchMod.Npcs.DuplicateInAsNewRecord(original);
            pm.EditorID = UniqueId(ctx, $"{ctx.ModTag}_ds-tgo_{edid}_PM");
            SetPlayerScaling(pm, pmMult, pmFloor);

            var list = ctx.PatchMod.LeveledNpcs.AddNew(UniqueId(ctx, $"{ctx.ModTag}_ds-tgo_{KitName(edid, "LChar")}"));
            list.Flags = LeveledNpc.Flag.CalculateFromAllLevelsLessThanOrEqualPlayer | LeveledNpc.Flag.AllowShiftUp;
            list.ChanceNone = 0;
            list.Entries = new ExtendedList<LeveledNpcEntry>
            {
                ChallengeEntry(original.FormKey, CompareOperator.LessThan, 1),
                ChallengeEntry(ds.FormKey, CompareOperator.EqualTo, 1),
                ChallengeEntry(pm.FormKey, CompareOperator.GreaterThanOrEqualTo, 2),
            };

            var shell = ctx.PatchMod.Npcs.DuplicateInAsNewRecord(original);
            shell.EditorID = UniqueId(ctx, $"{ctx.ModTag}_ds-tgo_{KitName(edid, "Lvl")}");
            shell.UseTemplateActors = AllTemplateFlags;
            shell.DefaultTemplate.SetTo(list.FormKey);
            shell.TemplateActors = AllTemplateSlots(list.FormKey);
            return shell.FormKey;
        }

        // Named NPCs: the mod's fixed-level hostile uniques that are on no list and template nobody, x1.25.
        // (User decision 2026-11-01: a x1.15 tier for every other fixed-level NPC caught corpses, crowd actors and test NPCs.)
        // Friendly allies (2026-11-19, the darkstar.esm way): Unique + Essential, not aggressive, helps allies in a fight, x0.9 with
        // cs_DarkStar_Elite_Legendary, as darkstar.esm treats Constellation's fighting members. Watchtower's patch used x0.27, floor 0.
        // An NPC whose every placed copy is Starts Dead is a corpse (Headhunter's 00z_LvlHeadhunter_Male_Corpse) and is skipped;
        // one never placed (quest-spawned bosses) or with any live copy is scaled.
        private static void ScaleNamedNpcs(RunContext ctx, HashSet<FormKey> inAnyList, Usage usage)
        {
            var target = ctx.TargetMod;
            var templates = new HashSet<FormKey>();
            foreach (var n in target.Npcs)
            {
                templates.Add(n.DefaultTemplate.FormKey);
                if (n.TemplateActors != null) foreach (var link in n.TemplateActors.EnumerateFormLinks()) templates.Add(link.FormKey);
            }

            var placed = new Dictionary<FormKey, (int All, int Dead)>(); // same pass as CreatorGates' placement count
            foreach (var p in target.EnumerateMajorRecords<IPlacedNpcGetter>())
            {
                if (p.Base.IsNull) continue;
                placed.TryGetValue(p.Base.FormKey, out var c);
                placed[p.Base.FormKey] = (c.All + 1, c.Dead + (p.MajorFlags.HasFlag(PlacedNpc.MajorFlag.StartsDead) ? 1 : 0));
            }

            foreach (var npc in target.Npcs)
            {
                if (npc.FormKey.ModKey != target.ModKey || inAnyList.Contains(npc.FormKey) || templates.Contains(npc.FormKey)) continue;
                if (npc.Level is not INpcLevelGetter fixedLevel || StatsFromTemplate(npc) || npc.Race.FormKey == AutopilotRace) continue;
                bool unique = npc.Flags.HasFlag(Npc.Flag.Unique);
                bool boss = unique && npc.Aggression >= Npc.AggressionType.Aggressive;
                bool ally = unique && npc.Flags.HasFlag(Npc.Flag.Essential) && npc.Aggression < Npc.AggressionType.Aggressive
                    && npc.Assistance != Npc.AssistanceType.HelpsNobody;
                if (!boss && !ally) continue;
                if (placed.TryGetValue(npc.FormKey, out var copies) && copies.Dead == copies.All)
                {
                    ctx.NpcLog.Add($"     named skipped: {npc.EditorID} (only placed as a corpse)");
                    continue;
                }
                if (!usage.Used.Contains(npc.FormKey))
                {
                    ctx.NpcLog.Add($"     named skipped: {npc.EditorID} (nothing in the mod uses it)");
                    continue;
                }
                var o = ctx.PatchMod.Npcs.GetOrAddAsOverride(npc);
                SetPlayerScaling(o, boss ? BossMult : AllyMult, fixedLevel.Level);
                if (ally) o.CombatStyle.SetTo(EliteLegendary);
                ctx.NamedNpcs++;
                ctx.NpcLog.Add(boss
                    ? $"     named: {npc.EditorID} \"{npc.Name?.String}\" level {fixedLevel.Level} -> x{BossMult / 1000.0:0.00} player level (hostile unique)"
                    : $"     named: {npc.EditorID} \"{npc.Name?.String}\" level {fixedLevel.Level} -> x{AllyMult / 1000.0:0.00} player level, Elite Legendary (friendly ally)");
            }
        }

        // A ladder: 2+ entries, every one an NPC, each at its own list level. FaceAndGender lists (all at level 1),
        // one-entry lists and lists of lists fail it (checked on 7 mods: exactly the lists the official patches wrap).
        private static bool IsLadder(RunContext ctx, List<ILeveledNpcEntryGetter> entries) =>
            entries.Count >= 2
            && entries.Select(e => e.Level).Distinct().Count() == entries.Count
            && entries.All(e => ctx.LinkCache.TryResolve<INpcGetter>(e.Reference.FormKey, out _));

        private static bool StatsFromTemplate(INpcGetter npc) =>
            npc.UseTemplateActors.HasFlag(Npc.TemplateActorType.Stats)
            && (!npc.DefaultTemplate.IsNull || npc.TemplateActors?.StatsTemplate.IsNull == false);

        // Player level x mult (thousandths), never below floor, no cap. The file stores LevelMult x 1000 as a whole number; Mutagen's
        // public source cuts it off, our 0.55.0-fixes.2 build rounds it (a half step turned 0.500 into 0.501). A quarter step above
        // the wanted value comes out exact either way (0.69 as a plain float could be written 0.689).
        private static void SetPlayerScaling(Npc npc, int multThousandths, int floor)
        {
            npc.Level = new PcLevelMult { LevelMult = (multThousandths + 0.25f) / 1000f };
            npc.CalcMinLevel = (short)floor;
            npc.CalcMaxLevel = 0;
            npc.Flags |= Npc.Flag.AutoCalcStats;
        }

        private static LeveledNpcEntry ChallengeEntry(FormKey npc, CompareOperator op, float value)
        {
            var entry = new LeveledNpcEntry { Level = 1, Count = 1 };
            entry.Reference.SetTo(npc);
            var data = new GetGameplayOptionCurrentValueConditionData { RunOnType = Condition.RunOnType.Reference, Reference = new FormLink<IPlacedObjectGetter>(PlayerRef) };
            data.FirstParameter.SetTo(ChallengeOption);
            entry.Conditions.Add(new ConditionFloat { Data = data, CompareOperator = op, ComparisonValue = value });
            return entry;
        }

        private static TemplateActors AllTemplateSlots(FormKey list)
        {
            var t = new TemplateActors();
            foreach (var link in new IFormLink<INpcTemplateTargetGetter>[]
            {
                t.TraitTemplate, t.StatsTemplate, t.FactionsTemplate, t.SpellListTemplate, t.AiDataTemplate, t.AiPackagesTemplate,
                t.ModelOrAnimationTemplate, t.BaseDataTemplate, t.InventoryTemplate, t.ScriptTemplate, t.DefPackListTemplate,
                t.AttackDataTemplate, t.KeywordsTemplate, t.ReactionRadiusTemplate, t.CombatStyleTemplate
            })
                link.SetTo(list);
            return t;
        }

        // The official shape: EncCultist03 -> LCharCultist03 / LvlCultist03; a name without "Enc" gets the word in front.
        private static string KitName(string edid, string word)
        {
            int i = edid.IndexOf("Enc", StringComparison.Ordinal);
            return i >= 0 ? edid.Substring(0, i) + word + edid.Substring(i + 3) : $"{word}_{edid}";
        }

        // darkstar.esm's own kits: the original vanilla NPC (the "< 1" entry of a Challenge list) -> the shell templated on that list.
        private static Dictionary<FormKey, FormKey> DarkStarShells(IStarfieldModGetter darkstarMod)
        {
            var originalByList = new Dictionary<FormKey, FormKey>();
            foreach (var list in darkstarMod.LeveledNpcs)
            {
                if (list.FormKey.ModKey != darkstarMod.ModKey) continue;
                var off = NpcEntries(list).FirstOrDefault(e => e.Conditions.Any(c => c is IConditionFloatGetter cf
                    && cf.CompareOperator == CompareOperator.LessThan && cf.Data is IGetGameplayOptionCurrentValueConditionDataGetter));
                if (off != null) originalByList[list.FormKey] = off.Reference.FormKey;
            }
            var shells = new Dictionary<FormKey, FormKey>();
            foreach (var npc in darkstarMod.Npcs)
                if (npc.FormKey.ModKey == darkstarMod.ModKey && originalByList.TryGetValue(npc.DefaultTemplate.FormKey, out var original))
                    shells.TryAdd(original, npc.FormKey);
            return shells;
        }

        private static IEnumerable<ILeveledNpcEntryGetter> NpcEntries(ILeveledNpcGetter list) => list.Entries ?? Enumerable.Empty<ILeveledNpcEntryGetter>();
    }
}

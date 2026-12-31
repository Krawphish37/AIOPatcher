using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Starfield;
using Noggog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StarfieldMutagenMultiTool.Patchers;

namespace StarfieldMutagenMultiTool
{
    // DarkStar: Total Gameplay Overhaul (darkstar.esm, tag dstgo) patch generator.
    // Builds Mk.II/Mk.III weapons and Mk.II armor for a third-party mod exactly the way darkstar.esm 2.1.0 builds its own
    // versions of vanilla items: records, settings, EditorIDs, names and descriptions.
    // Spec: notes/tgo/weapon_blueprint.md, armor_blueprint.md, ecosystem_blueprint.md (full censuses of darkstar.esm).
    // Deliberate exceptions (user decisions 2026-10-20): Mk.III ammo isolation, donor rows in the swap map, and the
    // base-weapon holster choice (handled by MagneticHolstersPatcher).
    // TGO is NOT DarkStar Manufacturing: several FormIDs mean a different tier in DSM, so never share tables with DsmPatchGenerator.
    public static partial class DarkstarPatchGenerator
    {
        private static readonly ModKey Ds = ModKey.FromNameAndExtension("darkstar.esm");
        private static readonly ModKey Sf = ModKey.FromNameAndExtension("Starfield.esm");
        private static FormKey D(uint id) => new FormKey(Ds, id);
        private static FormKey S(uint id) => new FormKey(Sf, id);

        // ---- Shared ----
        private static readonly FormKey ForceQuality01 = D(0x00198D);     // if_Crafting_ForceQuality01
        private static readonly FormKey DarkStarMythicKw = D(0x008102);   // if_DarkStar_Mythic
        private static readonly FormKey QuantumHarness = D(0x0001B2);     // ResMfg_Tier03_DarkStar_QuantumHarness
        private static readonly FormKey WeaponParticleCore = D(0x000946); // ResMfg_Tier03_DarkStar_WeaponParticleCore
        private static readonly FormKey Qual7 = D(0x001E1D);              // cf_COBJ_Ds_RSPJ_Qual7
        private static readonly FormKey Qual8 = D(0x001E1E);              // cf_COBJ_Ds_RSPJ_Qual8
        private static readonly FormKey PoisonRoot = S(0x2F95DE);         // BiomeTypeTreePoisonRoot (DarkStar's "no vanilla legendary roll" marker)
        private static readonly FormKey PlayerRef = S(0x000014);
        private static readonly FormKey RecipeChem = S(0x10215A);         // RecipeChem: DarkStar's filter on every base and Mk recipe
        private static readonly FormKey DontShowInUi = S(0x374EFA);
        private static readonly FormKey DtEnergy = S(0x060A81);
        private static readonly FormKey DtEm = S(0x023190);
        private static readonly FormKey DtPiercing = S(0x208DCD);         // Stim_dt_piercing
        private static readonly FormKey LegendaryAv = S(0x000310);        // actor value added by every armor Q9
        private const string DatumScript = "DarkStar:TGO:EquipmentDatum";

        // ---- Weapons ----
        private static readonly FormKey WbWeaponCrafting = D(0x00019C);     // wb_DarkStar_WeaponCrafting
        private static readonly FormKey WbWeaponEnhancement = D(0x00019D);  // wb_DarkStar_WeaponEnhancement
        private static readonly FormKey WbWeaponVileCrafting = D(0x000066); // wb_DarkStar_WeaponVileCrafting
        private static readonly FormKey WbVanillaWeapon = S(0x2CE1C0);      // WorkbenchWeaponKeyword
        private static readonly FormKey VipInternals1 = D(0x0083E8);        // cf_COBJ_VIP-or-Wep_RSPJ_Internals1 (base guns)
        private static readonly FormKey VipBlades1 = D(0x0083E9);           // cf_COBJ_VIP-or-Wep_RSPJ_Blades1 (base melee)
        private static readonly FormKey EnhWeaponCraft = D(0x001DF5);       // cf_COBJ_VIP-or-Ds_RSPJ_EnhWeaponCraft
        private static readonly FormKey VileWeaponMfg1 = D(0x001DF6);       // cf_COBJ_VIP-or-Ds_RSPJ_VileWeaponMfg1
        private static readonly FormKey RecipeGunModQuality = D(0x00097B);
        private static readonly FormKey RecipeMeleeModQuality = D(0x00097E);
        private static readonly FormKey InnrGun = D(0x0016FD);              // dn_DarkStarGun
        private static readonly FormKey InnrMelee = D(0x0016FE);            // dn_DarkStarMelee
        private static readonly FormKey ApWeaponQuality = D(0x0001A6);      // ap_DarkStar_weapon_Quality
        private static readonly FormKey ApWeaponReticle = D(0x001707);      // ap_DarkStar_Weapon_Reticle
        private static readonly FormKey ApVoid = D(0x0096BB);               // ap_DarkStar_VoidAttunement
        private static readonly FormKey ApLegendary1 = D(0x000847), ApLegendary2 = D(0x000853), ApLegendary3 = D(0x000854); // ap_DarkStar_Legendary_rank_1/2/3
        private static readonly FormKey MaWeaponReticle = D(0x0009AB);      // ma_DarkStar_Weapon_Reticle
        private static readonly FormKey MaVoid = D(0x0096BE);               // ma_DarkStar_VoidAttunement
        private static readonly FormKey KwBallistic = S(0x092A86), KwLaser = S(0x092A84), KwParticleBeam = S(0x27BAFE);
        private static readonly FormKey KwShotgun = S(0x226454);            // WeaponTypeShotgun
        private static readonly FormKey KwExplosive = S(0x04C922);          // WeaponTypeExplosive (launchers)
        private static readonly FormKey ProjParticlePistol = S(0x0C4927);   // ParticleProjectilePistol
        private static readonly FormKey ProjParticleShotgun = S(0x0C1D58);  // ParticleProjectile_BigBang
        private static readonly FormKey ProjParticleRifle = S(0x0C1D59);    // ParticleProjectileRifle

        // Mk.III core and projectile parts by damage type (weapon blueprint 3.2). Each core adds the damage type the weapon lacks.
        private static readonly FormKey MaParticleCoreAmp = D(0x008CB4), ApParticleCoreAmp = D(0x000060);   // ballistic guns + launchers
        private static readonly FormKey MaBallisticCoreAmp = D(0x008D19), ApBallisticCoreAmp = D(0x002BB1); // lasers
        private static readonly FormKey MaFocusCore = D(0x008CAE), ApFocusCore = D(0x002BB3);               // particle guns
        private static readonly FormKey MaBladeResonator = D(0x00840E), ApBladeResonator = D(0x00840D);     // melee
        private static readonly FormKey MaProjectile = D(0x003A8F), ApProjectile = D(0x008CB8);             // ma/ap_DarkStar_ProjectileOverride/Attach
        private static readonly FormKey MaProjectileShotgun = D(0x008CB9), ApProjectileShotgun = D(0x003A59);

        private static readonly HashSet<FormKey> VanillaLegendarySlots = new() { S(0x1E32C8), S(0x329ABC), S(0x329ABD) }; // ap_Legendary_rank_1/2/3
        private static readonly HashSet<FormKey> SightSlots = new() { S(0x01C187), S(0x05B990) };                         // ap_gun_IronSight, ap_gun_LightLaser
        private static readonly FormKey GunRank4Slot = S(0x3197E8), GunStatSlot = S(0x3197C9), MeleeRank4Slot = S(0x3198F2), MeleeStatSlot = S(0x3197C8);
        private static readonly FormKey GunLeg4None = S(0x319814), GunStatNone = S(0x3197CB), MeleeLeg4None = S(0x3198F3), MeleeStatNone = S(0x3197CA);
        private static readonly FormKey SkinNull = S(0x157D47);             // mod_AVM_Weapon_Skin_Null
        private static readonly FormKey[] WeaponBlanks = { D(0x0017B5), D(0x0017B7), D(0x0017B8) }; // lmod_Legendary_Wep_1/2/3__Blank

        // Vanilla reticle keyword (removed from the Mk) -> the DarkStar reticle OMOD that replaces it.
        private static readonly Dictionary<FormKey, FormKey> ReticleOmodByVanillaKeyword = new()
        {
            { S(0x0245A3), D(0x001711) }, // ReticleTypeUnarmed -> amod_DarkStar_Weap_Generic_Reticle_Unarmed
            { S(0x02459D), D(0x00170D) }, // ReticleTypePistol  -> amod_DarkStar_Weap_Generic_Reticle_Pistol
            { S(0x02459E), D(0x00170E) }, // ReticleTypeRifle   -> amod_DarkStar_Weap_Generic_Reticle_Rifle
            { S(0x02459F), D(0x00170F) }, // ReticleTypeShotgun -> amod_DarkStar_Weap_Generic_Reticle_Shotgun
            { S(0x0245A0), D(0x00170C) }, // ReticleTypeLaser   -> amod_DarkStar_Weap_Generic_Reticle_Laser
            { S(0x0245A1), D(0x001710) }, // ReticleTypeTool    -> amod_DarkStar_Weap_Generic_Reticle_Tool
            { S(0x01BECA), D(0x001710) }, // HUDCrosshairType1  -> amod_DarkStar_Weap_Generic_Reticle_Tool
        };
        private static readonly FormKey ReticleUnarmed = D(0x001711), ReticleRifle = D(0x00170E), ReticlePistol = D(0x00170D),
            ReticleShotgun = D(0x00170F), ReticleLaser = D(0x00170C);

        // Weapon quality tier keywords Q1..Q9 (TGO IDs; 0001A2 / 0001AA mean other tiers in DSM).
        private static readonly FormKey[] GunTierTags =
        {
            FormKey.Null, S(0x06288F), S(0x062891), S(0x06288D), S(0x3198FB), S(0x3198FA), // dn_Weapon_Quality_2..6
            D(0x0009EA), D(0x0001A2), D(0x007FCC)                                           // dn_Weapon_Quality_7/8/9
        };
        private static readonly FormKey[] MeleeTierTags =
        {
            FormKey.Null, S(0x2C0ECE), S(0x2C0D79), S(0x2C0D77), S(0x3198F9), S(0x3198F8), // dn_MeleeWeapon_Quality_2..6
            D(0x0001AB), D(0x0001AA), D(0x007FCB)                                           // dn_MeleeWeapon_Quality_7/8/9
        };
        private static readonly string[] WeaponTierNames = { "Standard", "Calibrated", "Refined", "Advanced", "Superior", "Exceptional", "Unrivaled", "Relic", "Mythic" };

        // Quality damage curve (weapon blueprint 5.4): Q6 = A x (Mk.II strength)^B per class, Q2..Q5 = fractions of Q6,
        // Q7..Q9 = previous + factor x previous step. These are DarkStar's own numbers (DSM copied them 640/640 from darkstar.esm).
        private static readonly Dictionary<string, (float A, float B, float Floor, float Ceiling)> Q6Curve = new()
        {
            { "Pistol",         (63.3962f, 0.4591f, 2.07f,  7.6f)   },
            { "Rifle",          (28.3093f, 0.6369f, 1.62f,  7.25f)  },
            { "Shotgun",        (9.4776f,  0.8606f, 2.922f, 5.6f)   },
            { "Heavy",          (43.6428f, 0.5484f, 2.1f,   6.852f) },
            { "Sniper",         (36.8944f, 0.5787f, 1.818f, 2.25f)  },
            { "Melee_Knife",    (53.1417f, 0.4537f, 2.09f,  7.587f) },
            { "Melee_Sword",    (52.7574f, 0.4537f, 2.09f,  7.587f) },
            { "Melee_Standard", (52.6977f, 0.4537f, 2.09f,  7.587f) },
        };
        private static readonly float[] LowTierFractions = { 0.15f, 0.32f, 0.52f, 0.75f };     // Q2..Q5 / Q6
        private static readonly float[] HighTierStepFactors = { 1.025f, 1.03f, 1.035f };       // Q7, Q8, Q9
        private static readonly float[] LauncherFlatDamage = { 15f, 30f, 45f, 60f, 75f, 100f, 135f, 190f }; // Q2..Q9, Add

        // Value MultAndAdd Q2..Q9 per class (Q8/Q9 follow DarkStar's Q8 = Q7 + 2 x step, Q9 = Q8 + 5/3 x step; melee = DarkStar's melee ladder).
        private static readonly Dictionary<string, float[]> ValueScale = new()
        {
            { "Pistol",  new[] { 0.839f, 2.089f, 3.461f, 4.691f, 6.100f, 7.787f, 10.662f, 15.015f } },
            { "Rifle",   new[] { 0.513f, 1.073f, 1.634f, 2.254f, 2.924f, 3.849f, 5.700f, 8.785f } },
            { "Shotgun", new[] { 0.530f, 1.080f, 1.615f, 2.200f, 2.945f, 3.877f, 5.742f, 8.851f } },
            { "Heavy",   new[] { 0.345f, 0.725f, 1.325f, 1.825f, 2.375f, 3.200f, 4.850f, 7.600f } },
            { "Sniper",  new[] { 0.512f, 1.250f, 1.850f, 2.500f, 3.150f, 4.100f, 6.000f, 9.167f } },
            { "Melee",   new[] { 0.500f, 0.750f, 1.375f, 2.375f, 3.375f, 4.6875f, 7.3125f, 11.6875f } },
        };

        // Vanilla ammo -> (DarkStar Volatile ammo, default Vile ammo list).
        private static readonly Dictionary<FormKey, (FormKey Volatile, FormKey DefaultVileList)> VolatileAmmoByBaseAmmo = new()
        {
            { S(0x2B5598), (D(0x0003D9), D(0x0003FD)) }, // Ammo45Caliber
            { S(0x0547A1), (D(0x0003DA), D(0x00040C)) }, // AmmoShotgun
            { S(0x2B558D), (D(0x0003DB), D(0x0003EF)) }, // Ammo762mm
            { S(0x2B5590), (D(0x0003DC), D(0x0003EC)) }, // Ammo65mm
            { S(0x2B5599), (D(0x0003DD), D(0x00040D)) }, // Ammo43Ultramag
            { S(0x2B4AFC), (D(0x0003DE), D(0x0003F6)) }, // AmmoShotshellCLL
            { S(0x2B558F), (D(0x0003DF), D(0x0003ED)) }, // AmmoMIArray65
            { S(0x2B559A), (D(0x0003E0), D(0x0003FA)) }, // AmmoMIArray43
            { S(0x2B5597), (D(0x0003E1), D(0x0003EB)) }, // Ammo50Caliber
            { S(0x2B5594), (D(0x0003E2), D(0x000405)) }, // AmmoRivet
            { S(0x2B5596), (D(0x0003E3), D(0x0003FC)) }, // AmmoMIArray50
            { S(0x2B558E), (D(0x0003E4), D(0x0003F5)) }, // Ammo75mmWhitehot
            { S(0x2B559C), (D(0x0003E5), D(0x0003FB)) }, // Ammo27Caliber
            { S(0x2B5592), (D(0x0003E6), D(0x000403)) }, // Ammo40mmXPL
            { S(0x2B4AFB), (D(0x0003E7), D(0x0003FF)) }, // AmmoShotshell
            { S(0x2B5595), (D(0x0003E8), D(0x000413)) }, // Ammo11mm
            { S(0x04AD3E), (D(0x0003E9), D(0x0003EE)) }, // Ammo777mm
            { S(0x2B559B), (D(0x0003EA), D(0x000402)) }, // Ammo9x39mm
        };

        // Vanilla weapon ammo list -> that weapon's own Vile list (darkstar.esm gives every Mk.III its weapon's Vile list).
        private static readonly Dictionary<FormKey, FormKey> VileListByVanillaList = new()
        {
            { S(0x2B4B13), D(0x0003EB) }, { S(0x2B4B0D), D(0x0003EC) }, { S(0x2B4B0C), D(0x0003ED) }, { S(0x00E841), D(0x0003EE) },
            { S(0x2B4B1B), D(0x0003EF) }, { S(0x00E845), D(0x0003F1) }, { S(0x12F0CE), D(0x0003F2) }, { S(0x2B4B08), D(0x0003F3) },
            { S(0x2B4B09), D(0x0003F4) }, { S(0x2B4B00), D(0x0003F5) }, { S(0x2B4B17), D(0x0003F6) }, { S(0x2B4B03), D(0x0003F7) },
            { S(0x00E846), D(0x0003F8) }, { S(0x2B4B20), D(0x0003F9) }, { S(0x2B4B0A), D(0x0003FA) }, { S(0x2B4AFF), D(0x0003FB) },
            { S(0x2B4B0B), D(0x0003FC) }, { S(0x2B4B0E), D(0x0003FD) }, { S(0x26D973), D(0x0003FF) }, { S(0x00E8E9), D(0x000400) },
            { S(0x00E8E8), D(0x000401) }, { S(0x2B4B12), D(0x000402) }, { S(0x26D974), D(0x000403) }, { S(0x2B4B1A), D(0x000405) },
            { S(0x2B4B07), D(0x000409) }, { S(0x2B4B1F), D(0x00040A) }, { S(0x00E843), D(0x00040B) }, { S(0x2B4B01), D(0x00040C) },
            { S(0x2B4AFD), D(0x00040D) }, { S(0x00E844), D(0x00040E) }, { S(0x2B4B16), D(0x00040F) }, { S(0x2B4B15), D(0x000412) },
            { S(0x2EF724), D(0x000413) },
        };

        // Donor weapons for the swap map (decision D8): vanilla weapons of the same caliber, by weapon group.
        // Used only when the mod's weapon is in none of its own leveled lists, so no NPC would ever carry it.
        private static readonly Dictionary<FormKey, (FormKey Weapon, WeaponGroup Group)[]> DonorsByAmmo = new()
        {
            { S(0x2B5598), new[] { (S(0x24561C), WeaponGroup.Pistol) } },                                              // .45: XM-2311
            { S(0x0547A1), new[] { (S(0x278F74), WeaponGroup.Shotgun) } },                                             // 12g: Old Earth Shotgun
            { S(0x2B558D), new[] { (S(0x26ED2A), WeaponGroup.Rifle) } },                                               // 7.62: Old Earth Assault Rifle
            { S(0x2B5590), new[] { (S(0x2984DF), WeaponGroup.Rifle), (S(0x21FEB4), WeaponGroup.Pistol) } },            // 6.5: Maelstrom, Kraken
            { S(0x2B5599), new[] { (S(0x26D96D), WeaponGroup.Pistol) } },                                              // .43 Ultramag: Urban Eagle
            { S(0x2B4AFC), new[] { (S(0x0547A3), WeaponGroup.Shotgun) } },                                             // 15x25 CLL: Breach
            { S(0x2B558F), new[] { (S(0x023606), WeaponGroup.Rifle) } },                                               // .65 MI: MagPulse
            { S(0x2B559A), new[] { (S(0x02EB42), WeaponGroup.Pistol) } },                                              // .43 MI: MagShot
            { S(0x2B5597), new[] { (S(0x0546CC), WeaponGroup.Rifle) } },                                               // .50: Hard Target
            { S(0x2B5594), new[] { (S(0x26D964), WeaponGroup.Heavy) } },                                               // rivet: Auto-Rivet
            { S(0x2B5596), new[] { (S(0x02EB3C), WeaponGroup.Rifle), (S(0x26035E), WeaponGroup.Heavy) } },             // .50 MI: MagShear, Magstorm
            { S(0x2B558E), new[] { (S(0x000FD6), WeaponGroup.Pistol) } },                                              // 7.5 Whitehot: Razorback
            { S(0x2B559C), new[] { (S(0x26D95D), WeaponGroup.Pistol) } },                                              // .27: Sidestar
            { S(0x2B5592), new[] { (S(0x26D970), WeaponGroup.Heavy) } },                                               // 40mm: Negotiator
            { S(0x2B4AFB), new[] { (S(0x26D960), WeaponGroup.Shotgun) } },                                             // caseless shell: Shotty
            { S(0x2B5595), new[] { (S(0x2BF65B), WeaponGroup.Rifle) } },                                               // 11mm: AA-99
            { S(0x04AD3E), new[] { (S(0x04716C), WeaponGroup.Rifle), (S(0x0476C4), WeaponGroup.Pistol), (S(0x0546CD), WeaponGroup.Heavy) } }, // 7.77: Beowulf, Eon, Microgun
            { S(0x2B559B), new[] { (S(0x21BBCD), WeaponGroup.Rifle) } },                                               // 9x39: Old Earth Hunting Rifle
            { S(0x00E8EC), new[] { (S(0x01BC4F), WeaponGroup.Rifle), (S(0x26D965), WeaponGroup.Heavy) } },             // laser cell: Equinox, Arc Welder
            { S(0x2BAE3F), new[] { (S(0x26D961), WeaponGroup.Pistol) } },                                              // small laser cell: Solstice
            { S(0x2B558A), new[] { (S(0x26D8A4), WeaponGroup.Pistol) } },                                              // light fuse: Va'ruun Starshard
            { S(0x2B558B), new[] { (S(0x26D8A0), WeaponGroup.Rifle), (S(0x26D963), WeaponGroup.Shotgun) } },           // heavy fuse: Va'ruun Inflictor, Big Bang
        };

        // Base-weapon recipe materials (weapon blueprint 7.1).
        private static readonly FormKey ResIron = S(0x0057C7), ResAluminum = S(0x0057D6), ResLubricant = S(0x0777F9), ResPolymer = S(0x077826),
            ResAdhesive = S(0x077828), ResFiber = S(0x077821), ResNanotubes = S(0x245778);
        private static readonly (FormKey, uint)[] MatPistol = { (ResIron, 1), (ResAluminum, 1), (ResLubricant, 1), (ResPolymer, 1), (ResAdhesive, 1) };
        private static readonly (FormKey, uint)[] MatLongGun = { (ResIron, 2), (ResAluminum, 2), (ResLubricant, 1), (ResPolymer, 2), (ResAdhesive, 1) };
        private static readonly (FormKey, uint)[] MatEnergy = { (ResIron, 2), (ResAluminum, 2), (ResLubricant, 1), (ResPolymer, 2), (ResAdhesive, 1), (ResNanotubes, 1) };
        private static readonly (FormKey, uint)[] MatHeavy = { (ResIron, 4), (ResAluminum, 3), (ResLubricant, 1), (ResPolymer, 3), (ResAdhesive, 2) };
        private static readonly (FormKey, uint)[] MatHeavyEnergy = { (ResIron, 4), (ResAluminum, 3), (ResLubricant, 1), (ResPolymer, 3), (ResAdhesive, 2), (ResNanotubes, 1) };
        private static readonly (FormKey, uint)[] MatMelee = { (ResIron, 2), (ResFiber, 1), (ResAdhesive, 1) };

        // CombatStyle per class (never read by DarkStar's scripts, but kept aligned).
        private static readonly FormKey CsAssault = D(0x008262), CsCharger = D(0x008263), CsHeavy = D(0x008264), CsMelee = D(0x008265), CsSniper = D(0x008268);

        // ---- Armor ----
        private static readonly FormKey WbArmorCrafting = D(0x00019A);      // wb_DarkStar_ArmorCrafting
        private static readonly FormKey WbArmorEnhancement = D(0x00019B);   // wb_DarkStar_ArmorEnhancement
        private static readonly FormKey WbApparelCrafting = D(0x000063);    // wb_DarkStar_ApparelCrafting
        private static readonly FormKey WbApparelEnhancement = D(0x000199); // wb_DarkStar_ApparelEnhancement
        private static readonly FormKey WbVanillaArmor = S(0x0657FF);       // WorkbenchArmorKeyword
        private static readonly FormKey SpacesuitDesign1 = D(0x0083E7);     // cf_COBJ_VIP-or-Perk_SSDesign1 (base suit/helmet/pack recipes)
        private static readonly FormKey InnrArmor = D(0x0016F6);            // dn_DarkStarArmor
        private static readonly FormKey MaDsHelmet = D(0x000507);           // ma_DarkStar_Helmet
        private static readonly FormKey MaArmorLining = S(0x07FACA);        // ma_armor_lining (suits)
        private static readonly FormKey ApArmorQuality = S(0x11E2C1), ApArmorLining = S(0x022821), ApArmorRank4 = S(0x3197E8), ApArmorStatUpgrade = S(0x3197EB),
            ApArmorSkin = S(0x157D41), ApBoostpack = S(0x3E612D);
        private static readonly FormKey ApSuitSpecial = D(0x000E98), ApHelmetSpecial = D(0x000E96), ApPackSpecial = D(0x000E97), ApPackNonBoostSpecial = D(0x000E99);
        private static readonly FormKey SuitSpecialOmod = D(0x000E9D), HelmetSpecialOmod = D(0x000E9C), PackSpecialOmod = D(0x000E9B), PackNonBoostOmod = D(0x000E9A);
        private static readonly FormKey VanillaBoostpackRandom = S(0x3E94BD), DsBoostpackRandom = D(0x0008D9);
        private static readonly FormKey ArmorLeg4None = S(0x3198F0), ArmorStatNone = S(0x3197D7);
        private static readonly FormKey[] ArmorBlanks = { D(0x0017B9), D(0x0017BA), D(0x0017BB) };          // lmod_Legendary_Armor_01/02/03__Blank
        private static readonly FormKey[] AccessoryBlanks = { D(0x009C50), D(0x009C51), D(0x009C52) };      // lmod_Legendary_Accessory_01/02/03__Blank
        private static readonly FormKey[] AccessorySlots = { D(0x0096CA), D(0x0096CB), D(0x0096CC) };       // ap_DarkStar_Accessory_Legendary_rank_1/2/3

        private static readonly FormKey[] ArmorTierTags =
        {
            S(0x3A0B37), S(0x3A0B38), S(0x3A0B39), S(0x3A0B3A), S(0x03EFA1), // dn_Armor_HasQuality_1..5
            D(0x000848), D(0x0009E2), D(0x000187), D(0x007FC9)              // dn_Armor_HasQuality_6..9 (TGO IDs)
        };
        private static readonly string[] ArmorTierNames = { "Basic", "Calibrated", "Refined", "Advanced", "Superior", "Exceptional", "Unrivaled", "Relic", "Mythic" };

        // Fixed quality values Q1..Q9 (armor blueprint 4.2, 4.3): Rating Add, EM/Energy resistance Add, Value MultAndAdd.
        private static readonly (float Rating, float Resist, float Value)[] SuitQuality =
            { (0, 0, 0), (16, 16, 0.25f), (32, 32, 0.5f), (48, 48, 0.75f), (60, 60, 0.825f), (72, 72, 0.9f), (80, 80, 1f), (125, 100, 2f), (155, 130, 5f) };
        private static readonly (float Rating, float Resist, float Value)[] HelmetPackQuality =
            { (0, 0, 0), (12, 8, 0.25f), (20, 16, 0.5f), (28, 24, 0.75f), (36, 32, 1f), (44, 40, 1.25f), (52, 48, 1.5f), (64, 60, 1.75f), (88, 80, 3f) };

        private enum ArmorCat { Suit, Helmet, Pack, Apparel, Headwear, Neuroamp, Accessory }

        // Shared clothing quality sets: class keyword, TiersAny, Q1..Q8 files, Q9 (Mythic), datum levels Q1..Q8.
        private static readonly Dictionary<ArmorCat, (FormKey Keyword, FormKey TiersAny, FormKey[] Files, FormKey Mythic, int[] Levels)> SharedSets = new()
        {
            { ArmorCat.Apparel, (D(0x0001A7), D(0x000E16),
                new[] { D(0x00018D), D(0x00018E), D(0x00018F), D(0x000190), D(0x0001A3), D(0x00084D), D(0x0009DD), D(0x000893) }, D(0x007FDB),
                new[] { 0, 20, 30, 40, 50, 60, 75, 105 }) },
            { ArmorCat.Headwear, (D(0x0009BD), D(0x000E18),
                new[] { D(0x0009BF), D(0x0009C0), D(0x0009C1), D(0x0009C2), D(0x0009C3), D(0x000850), D(0x0009D9), D(0x00089E) }, D(0x007FDD),
                new[] { 0, 10, 20, 30, 40, 50, 65, 95 }) },
            { ArmorCat.Neuroamp, (D(0x0009C9), D(0x000E17),
                new[] { D(0x0009C4), D(0x0009C5), D(0x0009C6), D(0x0009C7), D(0x0009C8), D(0x00084E), D(0x0009E4), D(0x0008B0) }, D(0x007FDC),
                new[] { 0, 15, 25, 35, 45, 55, 70, 100 }) },
            { ArmorCat.Accessory, (D(0x0096CD), D(0x008894),
                new[] { D(0x0096E0), D(0x0096E1), D(0x0096E2), D(0x0096E3), D(0x0096E4), D(0x00084B), D(0x0096E5), D(0x0096E6) }, D(0x007FDA),
                new[] { 0, 5, 15, 25, 35, 45, 60, 90 }) },
        };

        // Clothing Mk.II stat bonus (armor blueprint 2.3): ArmorRating, EM resistance, Energy resistance.
        private static readonly Dictionary<ArmorCat, (int Ar, uint Em, uint Energy)> ClothingBonus = new()
        {
            { ArmorCat.Apparel, (55, 32, 32) }, { ArmorCat.Headwear, (15, 8, 6) }, { ArmorCat.Neuroamp, (5, 15, 10) },
        };

        // Vanilla lining -> DarkStar's twin (same vanilla keyword, DarkStar target keyword). Same FormIDs as darkstar.esm uses.
        private static readonly Dictionary<FormKey, FormKey> LiningTwins = new()
        {
            { S(0x13DDE1), D(0x001842) }, { S(0x13DDE2), D(0x001843) }, { S(0x13DDE3), D(0x001844) }, { S(0x13DDF5), D(0x001845) }, // Analytical, Commanding, Disciplined, Influential01
            { S(0x13DDF6), D(0x001846) }, { S(0x0FFDBC), D(0x001847) }, { S(0x13DDF7), D(0x001848) }, { S(0x13DDF9), D(0x001849) }, // Influential02, SanctumsBlessing, Relaxed, Renegade
            { S(0x13DDFB), D(0x00184A) }, { S(0x13DDFC), D(0x00184B) }, { S(0x13DDFD), D(0x00184C) }, { S(0x2EC4B9), D(0x00184D) }, // Resilient, Resourceful, Restorative, StealthLining
            { S(0x13DDFE), D(0x00184E) }, { S(0x0FF7F9), D(0x00184F) }, { S(0x13DE00), D(0x001850) },                              // Tailored, WeaponDesigner, Versatile
            { S(0x10052B), D(0x001851) }, { S(0x10052D), D(0x001852) }, { S(0x10052F), D(0x001853) },                              // NeuroBoost01..03
            { S(0x100531), D(0x001854) }, { S(0x100533), D(0x001855) }, { S(0x100535), D(0x001856) },                              // NeuroCom01..03
            { S(0x100537), D(0x001857) }, { S(0x100539), D(0x001858) }, { S(0x10053B), D(0x001859) },                              // NeuroTac01..03
        };

        // Base / Mk.II recipe level from the armor-rating band (armor blueprint 7.1): (lowest AR of the band, level).
        private static readonly (int Ar, int Level)[] SuitLevelBands = { (64, 2), (69, 4), (74, 6), (80, 8), (96, 14), (101, 16), (128, 26) };
        private static readonly (int Ar, int Level)[] HelmetLevelBands = { (32, 2), (34, 4), (37, 6), (40, 8), (48, 14), (51, 16), (64, 26) };
        private static readonly (int Ar, int Level)[] PackLevelBands = { (32, 2), (34, 4), (37, 6), (40, 8), (48, 14), (64, 26) };

        private static readonly FormKey ResTitanium = S(0x0057C6), ResCopper = S(0x0057CF), ResCosmetic = S(0x0777F8), ResSealant = S(0x07782D),
            ResPolytextile = S(0x24577F), ResPigment = S(0x29F401), ResHelium3 = S(0x0057F5), ResZeroWire = S(0x24576E), ResSupercooledMagnet = S(0x245774), ResGold = S(0x0057D2);
        private static readonly Dictionary<ArmorCat, (FormKey, uint)[]> ArmorMaterials = new()
        {
            { ArmorCat.Suit, new[] { (ResTitanium, 2u), (ResCopper, 2u), (ResCosmetic, 2u), (ResFiber, 1u), (ResPolymer, 1u), (ResAdhesive, 3u), (ResSealant, 3u), (ResPolytextile, 3u), (ResPigment, 2u) } },
            { ArmorCat.Helmet, new[] { (ResCopper, 1u), (ResAluminum, 1u), (ResCosmetic, 1u), (ResFiber, 1u), (ResPolymer, 2u), (ResAdhesive, 2u), (ResSealant, 2u), (ResPolytextile, 1u), (ResPigment, 1u) } },
            { ArmorCat.Pack, new[] { (ResAluminum, 1u), (ResHelium3, 1u), (ResCosmetic, 1u), (ResFiber, 1u), (ResAdhesive, 2u), (ResSealant, 1u), (ResZeroWire, 3u), (ResSupercooledMagnet, 2u), (ResPolytextile, 1u), (ResPigment, 1u) } },
            { ArmorCat.Apparel, new[] { (ResCosmetic, 1u), (ResFiber, 2u), (ResPolytextile, 1u), (ResPigment, 1u) } },
            { ArmorCat.Accessory, new[] { (ResCosmetic, 1u), (ResFiber, 2u), (ResPolytextile, 1u), (ResPigment, 1u) } },
            { ArmorCat.Headwear, new[] { (ResFiber, 1u), (ResPigment, 1u) } },
            { ArmorCat.Neuroamp, new[] { (ResGold, 1u), (ResZeroWire, 1u), (ResNanotubes, 1u) } },
        };

        // Mk.II recipe research gate per class (run on Subject). Accessories use the apparel gate (no accessory gate exists).
        private static readonly Dictionary<ArmorCat, FormKey> ArmorMk2Gate = new()
        {
            { ArmorCat.Suit, D(0x001DF2) }, { ArmorCat.Helmet, D(0x001DEF) }, { ArmorCat.Pack, D(0x001DF1) },
            { ArmorCat.Apparel, D(0x001DF0) }, { ArmorCat.Accessory, D(0x001DF0) }, { ArmorCat.Headwear, D(0x001DED) }, { ArmorCat.Neuroamp, D(0x001DF4) },
        };

        // ---- Per-run state ----
        private sealed class WeaponRow
        {
            public FormKey Base, Mk2, Mk3, Datum2, Datum3, CombatStyle;
        }

        private sealed class RunContext
        {
            public IStarfieldModGetter TargetMod = null!;
            public StarfieldMod PatchMod = null!;
            public ILinkCache<IStarfieldMod, IStarfieldModGetter> LinkCache = null!;
            public float Multiplier;
            public string ModTag = "";
            public Dictionary<string, FormKey> LegendaryTwins = new(StringComparer.OrdinalIgnoreCase);
            public HashSet<FormKey> InjectedByTargetLists = new();
            public HashSet<string> UsedEditorIds = new(StringComparer.OrdinalIgnoreCase);
            public ModVolatileAmmo VolatileAmmo = null!;
            public Mk3AmmoIsolation Isolation = null!; // shared with DSM (Mk3AmmoIsolation.cs); built once per run
            public List<IMajorRecordGetter> TargetRecords = new(); // every record of the target, read once (creator gates + NPC leveling)
            public List<WeaponRow> WeaponRows = new();
            public List<(FormKey Base, FormKey Mk2, FormKey Datum)> ArmorRows = new(), ApparelRows = new();
            public List<FormKey> AllEquipment = new();
            public Dictionary<FormKey, CreatorGates.Verdict> CreatorGates = new(); // what each base-item recipe must check (or skip)
            public List<string> CreatorGateLog = new();
            public List<string> CodexLog = new(); // DarkStarLegendaryCodex.cs: codices made, legendaries skipped
            public List<string> NpcLog = new();   // DarkStarNpcLeveling.cs: ladders wrapped, rungs kept, named NPCs scaled
            public int Weapons, Mk3s, Armors, Omods, Cobjs, Datums, DonorRows, Codices, NpcLadders, NpcRungs, NamedNpcs, NpcPilots;
        }

        public static void GeneratePatch(AllInOneState state)
        {
            var ctx = new RunContext
            {
                TargetMod = state.TargetMod!,
                PatchMod = state.PatchMod!,
                LinkCache = state.Environment!.LinkCache,
                Multiplier = state.MythicMultiplier > 0 ? state.MythicMultiplier : 1.0f,
                ModTag = SafeTag(Path.GetFileNameWithoutExtension(state.TargetInputName ?? state.TargetMod!.ModKey.FileName))
            };
            IStarfieldModGetter darkstarMod = state.DarkstarMod!;

            if (!Console.IsOutputRedirected) Console.Clear();
            Console.WriteLine("=============================================");
            Console.WriteLine("           DSTGO PATCH GENERATOR             ");
            Console.WriteLine("=============================================");
            Console.WriteLine("\nGenerating DarkStar - Total Gameplay Overhaul 2.1 (DSTGO) patches...");

            // A target read straight from disk (not enabled in plugins.txt) is not in the environment's link cache, so its own
            // OMODs (quality TiersAny, legendaries) would be invisible. Add it, so the patch is the same whether the mod is enabled or not.
            var env = state.Environment!;
            if (!env.LoadOrder.ListedOrder.Any(l => l.ModKey == ctx.TargetMod.ModKey))
            {
                var mods = env.LoadOrder.ListedOrder.Where(l => l.Mod != null).Select(l => (IStarfieldModGetter)l.Mod!).Append(ctx.TargetMod);
                if (!mods.Any(m => m.ModKey == darkstarMod.ModKey)) mods = mods.Append(darkstarMod);
                ctx.LinkCache = mods.ToImmutableLinkCache();
            }
            ctx.Isolation = new Mk3AmmoIsolation(ctx.TargetMod, ctx.PatchMod, ctx.LinkCache, "mod_DarkStar_Mk3_", "co_DarkStar_Mk3_", "DarkStar_Mk3_", id => UniqueId(ctx, id));
            ctx.VolatileAmmo = new ModVolatileAmmo(darkstarMod, ctx.PatchMod, ctx.LinkCache, dsm: false, id => UniqueId(ctx, id));
            state.Mk3Isolation = ctx.Isolation;
            state.FinishMk3 = () => ModVolatileAmmo.FinishAll(ctx.VolatileAmmo, ctx.Isolation);

            // Vanilla items darkstar.esm already upgrades: when the mod overrides one, don't make a second Mk version of it.
            var dsUpgradedBases = new HashSet<FormKey>();
            foreach (var cobj in darkstarMod.ConstructibleObjects)
            {
                var wb = cobj.WorkbenchKeyword.FormKey;
                if (wb != WbWeaponEnhancement && wb != WbArmorEnhancement && wb != WbApparelEnhancement) continue;
                foreach (var comp in cobj.ConstructibleComponents ?? Enumerable.Empty<IConstructibleObjectComponentGetter>())
                    dsUpgradedBases.Add(comp.Component.FormKey);
            }
            bool AlreadyUpgraded(IMajorRecordGetter rec) => rec.FormKey.ModKey != ctx.TargetMod.ModKey && dsUpgradedBases.Contains(rec.FormKey);

            // DarkStar's own legendary OMODs, by the vanilla EditorID they replace (mod_Legendary_X -> lmod_Legendary_X).
            foreach (var omod in darkstarMod.ObjectModifications)
            {
                string? e = omod.EditorID;
                if (e != null && e.StartsWith("lmod_Legendary_", StringComparison.OrdinalIgnoreCase) && !e.EndsWith("_Blank", StringComparison.OrdinalIgnoreCase))
                    ctx.LegendaryTwins[e.Substring(1)] = omod.FormKey;
            }

            // Items the target mod puts into leveled lists itself ("injects"): they need no donor row.
            foreach (var lvli in ctx.TargetMod.LeveledItems)
                foreach (var link in lvli.EnumerateFormLinks())
                    ctx.InjectedByTargetLists.Add(link.FormKey);

            // How the mod's creator meant each item to be obtained: decides what our base-item recipes check, or whether they exist.
            ctx.TargetRecords = CreatorGates.ReadAllRecords(ctx.TargetMod); // read once: creator gates and NPC leveling both need it
            ctx.CreatorGates = CreatorGates.Build(ctx.TargetMod, ctx.TargetRecords);

            // The mod's own legendaries: codices with DarkStar's full set of records, gated like the items that carry them (so after
            // CreatorGates). Runs before the items are built, so their templates swap the mod's legendary for its DarkStar-slot copy.
            BuildLegendaryCodices(ctx, darkstarMod);

            Console.WriteLine("Cloning Weapons (Mk.II & Mk.III) and generating Ecosystem Data (OMODs, Datums, FLSTs)...");
            foreach (var weapon in ctx.TargetMod.Weapons)
            {
                if (!UniversalItemFilter.IsValidWeapon(weapon, ctx.LinkCache) || AlreadyUpgraded(weapon)) continue;
                if (UniversalItemFilter.WithType(weapon) is { } typed) BuildWeapon(typed, ctx);
            }

            Console.WriteLine("Cloning Armors (Mk.II) and generating Ecosystem Data (OMODs, Datums, FLSTs)...");
            foreach (var armor in ctx.TargetMod.Armors)
            {
                if (!UniversalItemFilter.IsValidArmor(armor) || AlreadyUpgraded(armor)) continue;
                ArmorCat cat = UniversalItemFilter.GetArmorArchetype(armor) switch
                {
                    ArmorArchetype.Spacesuit => ArmorCat.Suit,
                    ArmorArchetype.Helmet => ArmorCat.Helmet,
                    ArmorArchetype.Pack => ArmorCat.Pack,
                    ArmorArchetype.Apparel => ArmorCat.Apparel,
                    ArmorArchetype.Headwear => ArmorCat.Headwear,
                    ArmorArchetype.Neuroamp => ArmorCat.Neuroamp,
                    _ => ArmorCat.Accessory
                };
                BuildArmor(armor, cat, ctx);
            }

            BuildFormLists(ctx);

            // The mod's enemies under DarkStar's Challenge switch, as the official patches do it (level ladders + named NPCs).
            BuildNpcLeveling(ctx, darkstarMod);

            Console.WriteLine($"  -> Synthesized {ctx.Weapons} Mk.II and {ctx.Mk3s} Mk.III weapons, {ctx.Armors} Mk.II armor pieces.");
            Console.WriteLine($"  -> Synthesized {ctx.Omods} OMODs, {ctx.Cobjs} recipes and {ctx.Datums} EquipDatums.");
            if (ctx.DonorRows > 0) Console.WriteLine($"  -> Added {ctx.DonorRows} donor rows (vanilla weapons of the same caliber) for weapons no leveled list carries.");
            Console.WriteLine($"  -> Synthesized {ctx.PatchMod.FormLists.Count} Ecosystem FormID Lists.");
            if (ctx.CreatorGateLog.Count > 0)
            {
                int gated = ctx.CreatorGateLog.Count(l => l.StartsWith("     gated"));
                int skipped = ctx.CreatorGateLog.Count(l => l.StartsWith("     no base recipe"));
                Console.WriteLine($"  -> Creator gates: {gated} base recipes gated by the mod's own unlock, {skipped} one-time items without a base recipe.");
                foreach (var line in ctx.CreatorGateLog) Console.WriteLine(line);
            }
            if (ctx.CodexLog.Count > 0)
            {
                Console.WriteLine($"  -> Legendary codices: {ctx.Codices} made for the mod's own legendaries.");
                foreach (var line in ctx.CodexLog) Console.WriteLine(line);
            }
            if (ctx.NpcLog.Count > 0)
            {
                Console.WriteLine($"  -> Leveled enemies: {ctx.NpcLadders} level ladders under DarkStar's Challenge switch ({ctx.NpcRungs} enemies with DarkStar and Punish-Me copies), {ctx.NamedNpcs} named NPCs and {ctx.NpcPilots} ship pilots scaled with the player.");
                foreach (var line in ctx.NpcLog) Console.WriteLine(line);
            }
            Console.WriteLine("\nDONE! DSTGO modifications prepared.");
        }

        // =====================================================================
        // WEAPONS
        // =====================================================================

        private enum Mk3Kind { None, Ballistic, Laser, Particle, Melee }

        private static void BuildWeapon(IWeaponGetter baseWeapon, RunContext ctx)
        {
            var patchMod = ctx.PatchMod;
            var linkCache = ctx.LinkCache;
            string x = SafeTag(baseWeapon.EditorID ?? $"Weapon_{baseWeapon.FormKey.ID:X6}");
            string name = SanitizeString(baseWeapon.Name?.String ?? x);
            var group = UniversalItemFilter.GetWeaponGroup(baseWeapon);
            bool isMelee = group == WeaponGroup.Melee;
            string rangedOrMelee = isMelee ? "Melee" : "Ranged";
            var wType = UniversalItemFilter.GetWeaponType(baseWeapon);
            bool isLauncher = baseWeapon.HasKeyword(KwExplosive) || UniversalItemFilter.GetWeaponClass(baseWeapon, linkCache) == WeaponClass.Launcher;
            string archetype = WeaponDpsEstimator.GetQualityArchetype(baseWeapon, linkCache);
            // Real shotguns: the Big Bang particle bullet and the shotgun projectile parts on the Mk.III.
            bool isShotgunGun = archetype == "Shotgun" || baseWeapon.HasKeyword(KwShotgun);
            // Shotgun-reticle guns (ReticleTypeShotgun, e.g. the Microgun) also get the shotgun reticle mod.
            bool isShotgun = isShotgunGun || baseWeapon.HasKeyword(S(0x02459F));
            // EM weapons get no Mk.III (darkstar.esm: Novablast; official: Stun Prod). Some EM weapons have no EM keyword, so
            // also count a weapon without physical damage whose biggest damage type is EM.
            var baseMain = MainDamageType(baseWeapon);
            bool isEm = wType == WeaponType.EM || (baseWeapon.AttackDamage <= 0 && baseMain.Type == DtEm);
            Mk3Kind kind = isEm ? Mk3Kind.None
                : isMelee ? Mk3Kind.Melee
                : wType == WeaponType.Laser ? Mk3Kind.Laser
                : wType == WeaponType.Particle ? Mk3Kind.Particle
                : Mk3Kind.Ballistic; // ballistic guns and launchers
            int anchor = FindLevelAnchor(baseWeapon, linkCache);
            FormKey reticle = PickReticleOmod(baseWeapon, isMelee, group, isShotgun, wType);

            // ---------------- Mk.II ----------------
            var kwMk2 = NewModAssociationKeyword(patchMod, UniqueId(ctx, $"ma_{x}_Quality_MkII"));
            var mk2 = patchMod.Weapons.DuplicateInAsNewRecord(baseWeapon);
            mk2.EditorID = UniqueId(ctx, $"DarkStar_Mk2_{x}");
            ApplyCommonWeaponEdits(mk2, $"{name} Mk.II", isMelee, kwMk2.FormKey);
            AmmoLists.Correct(mk2, false, ctx.TargetMod, linkCache, ctx.VolatileAmmo);
            ApplyWeaponAppr(mk2, isMelee);
            mk2.BaseValue = (uint)MathF.Round(baseWeapon.BaseValue * 1.25f, MidpointRounding.AwayFromZero);
            if (isMelee)
            {
                if (baseWeapon.AttackDamage > 0) mk2.AttackDamage = MathF.Round(baseWeapon.AttackDamage * 2.5f, MidpointRounding.AwayFromZero);
                else RaiseMainDamageType(mk2, baseMain, v => (uint)MathF.Round(v * 2.5f, MidpointRounding.AwayFromZero)); // e.g. a stun baton (EM only)
                mk2.BaseSpeed = 1.5f;
            }
            else
            {
                // darkstar.esm gun Mk.II damage: +2 on most guns (hand-raised more on some pistols), launchers x2;
                // guns without physical damage (lasers) get the +2 on their energy damage instead.
                if (isLauncher) mk2.AttackDamage = baseWeapon.AttackDamage * 2f;
                else if (baseWeapon.AttackDamage > 0) mk2.AttackDamage = baseWeapon.AttackDamage + 2f;
                else RaiseMainDamageType(mk2, baseMain, v => v + 2);
                if (baseWeapon.AmmoCapacity > 0) mk2.AmmoCapacity = (uint)MathF.Round(baseWeapon.AmmoCapacity * 1.5f, MidpointRounding.AwayFromZero);
                if (baseWeapon.ReloadSpeed > 0) mk2.ReloadSpeed = MathF.Round(baseWeapon.ReloadSpeed + 0.1f, 3);
            }

            // Quality numbers are worked out once from the Mk.II and shared by the Mk.III (darkstar.esm: 52/52).
            float[] mult = BuildMultiplierLadder(WeaponQ6(mk2, linkCache, ctx.Multiplier));
            int[] mk2Levels = WeaponTierLevels(anchor, mk3: false, ballisticQ1: false);
            var mk2Set = BuildWeaponQualitySet(ctx, x, "Mk2", "Mk.II", kwMk2.FormKey, mult, archetype, isLauncher, isMelee, isMk3: false);
            var mk2Any = BuildWeaponTiersAny(ctx, x, "Mk2", "Mk.II", mk2Set, mk2Levels);
            RebuildWeaponTemplates(mk2, mk2Any.FormKey, mk2Set[0].FormKey, mk2Set[8].FormKey, reticle, isMelee, ctx);
            var datum2 = BuildDatum(ctx, $"EquipDatum_DarkStar_Mk2_Weapon_{x}", mk2.FormKey, mk2Set.Select(o => o.FormKey).ToArray(), mk2Levels);

            if (BaseRecipeAllowed(ctx, baseWeapon))
            {
                var baseCobj = NewRecipe(ctx, $"co_{ctx.ModTag}_Weap_{rangedOrMelee}_{x}", "", baseWeapon.FormKey, WbWeaponCrafting, anchor + 15);
                baseCobj.Conditions.Insert(0, ConditionFormCond(isMelee ? VipBlades1 : VipInternals1, Condition.RunOnType.Subject)); // base recipes: condition form first, then GetLevel
                AddCreatorGate(ctx, baseCobj, baseWeapon);
                AddComponents(baseCobj, WeaponMaterials(isMelee, isLauncher, wType == WeaponType.Laser || wType == WeaponType.Particle || wType == WeaponType.EM, archetype));
                baseCobj.RecipeFilters!.Add(RecipeChem.ToLink<IKeywordGetter>());
            }

            var mk2Cobj = NewRecipe(ctx, $"co_DarkStar_Weap_{rangedOrMelee}_{x}_MkII", $"{name} Mk.II - WARNING: Will consume original", mk2.FormKey, WbWeaponEnhancement, Math.Max(1, anchor - 10));
            mk2Cobj.Conditions.Add(ConditionFormCond(EnhWeaponCraft, Condition.RunOnType.Subject));
            AddComponents(mk2Cobj, new[] { (baseWeapon.FormKey, 1u) });
            mk2Cobj.RecipeFilters!.Add(RecipeChem.ToLink<IKeywordGetter>());
            mk2Cobj.InstantiationFilterKeyword.SetTo(ForceQuality01);

            BuildWeaponQualityRecipes(ctx, x, "MkII", mk2Set, mk2Levels, isMelee);

            var row = new WeaponRow
            {
                Base = baseWeapon.FormKey, Mk2 = mk2.FormKey, Datum2 = datum2.FormKey,
                CombatStyle = isMelee ? CsMelee : archetype switch { "Heavy" => CsHeavy, "Sniper" => CsSniper, "Shotgun" => CsCharger, _ => CsAssault }
            };
            ctx.Weapons++;

            // ---------------- Mk.III (every weapon except EM) ----------------
            if (kind != Mk3Kind.None)
            {
                var kwMk3 = NewModAssociationKeyword(patchMod, UniqueId(ctx, $"ma_{x}_Quality_MkIII"));
                var mk3 = patchMod.Weapons.DuplicateInAsNewRecord(baseWeapon);
                mk3.EditorID = UniqueId(ctx, $"DarkStar_Mk3_{x}");
                ApplyCommonWeaponEdits(mk3, $"{name} Mk.III", isMelee, kwMk3.FormKey);
                AmmoLists.Correct(mk3, true, ctx.TargetMod, linkCache, ctx.VolatileAmmo);
                ApplyWeaponAppr(mk3, isMelee);
                ApplyMk3Parts(mk3, kind, isLauncher, isShotgunGun);

                bool ballisticLike = kind == Mk3Kind.Ballistic;
                mk3.BaseValue = ballisticLike ? (uint)MathF.Round(baseWeapon.BaseValue * 1.5625f, MidpointRounding.AwayFromZero) : mk2.BaseValue;
                if (isMelee)
                {
                    mk3.AttackDamage = 2f * mk2.AttackDamage;
                    mk3.BaseSpeed = 1.5f;
                }
                else
                {
                    // Mk.III = the Mk.II step once more (2 x Mk.II - base); launchers double again (Bridger 80 -> 160, Negotiator 100 -> 200).
                    mk3.AttackDamage = isLauncher ? 2f * mk2.AttackDamage : Math.Max(0f, 2f * mk2.AttackDamage - baseWeapon.AttackDamage);
                    if (baseWeapon.AttackDamage <= 0 && baseMain.Type != FormKey.Null)
                    {
                        uint mk2Main = MainDamageValue(mk2, baseMain.Type);
                        RaiseMainDamageType(mk3, baseMain, v => (uint)Math.Max(0, 2 * (int)mk2Main - (int)v));
                    }
                    if (baseWeapon.AmmoCapacity > 0) mk3.AmmoCapacity = (uint)Math.Max(1, 2 * (int)mk2.AmmoCapacity - (int)baseWeapon.AmmoCapacity);
                    if (baseWeapon.ReloadSpeed > 0) mk3.ReloadSpeed = MathF.Round(baseWeapon.ReloadSpeed + 0.2f, 3);
                }
                if (kind == Mk3Kind.Ballistic || kind == Mk3Kind.Melee)
                {
                    // The Mk.III adds energy damage: half its physical damage, rounded down.
                    AddOrRaiseDamageType(mk3, DtEnergy, (uint)Math.Floor(mk3.AttackDamage * 0.5f));
                }
                else if (kind == Mk3Kind.Laser)
                {
                    // Lasers get physical damage: half their energy damage, plus the piercing stim type.
                    uint energy = mk3.DamageTypes?.Where(d => d.DamageType.FormKey == DtEnergy).Select(d => d.Value).DefaultIfEmpty(0u).Max() ?? 0u;
                    mk3.AttackDamage = Math.Max(mk3.AttackDamage, MathF.Floor(energy * 0.5f));
                    if (mk3.AttackDamage > 0) AddOrRaiseDamageType(mk3, DtPiercing, 1u);
                }

                bool ownVolatile = false;
                if (ballisticLike && !baseWeapon.AmmoType.IsNull && VolatileAmmoByBaseAmmo.TryGetValue(baseWeapon.AmmoType.FormKey, out var vol))
                {
                    mk3.AmmoType.SetTo(vol.Volatile);
                    FormKey vileList = vol.DefaultVileList;
                    // The weapon's own Vile list, when it really hands out this ammo (darkstar.esm's Pacifier one doesn't)
                    if (mk3.AmmoList is { IsNull: false } && VileListByVanillaList.TryGetValue(mk3.AmmoList.FormKey, out var exact) && AmmoLists.HandsOutOnly(exact, vol.Volatile, linkCache)) vileList = exact;
                    if (mk3.AmmoList == null) mk3.AmmoList = new FormLinkNullable<ILeveledItemGetter>();
                    mk3.AmmoList.SetTo(vileList);
                }
                else if (ballisticLike) ownVolatile = ctx.VolatileAmmo.Want(mk3); // a mod's own caliber gets a Volatile version of its own
                if (ballisticLike && !isLauncher && !HasModOwnProjectile(baseWeapon))
                {
                    // Particle projectile by type on every ballistic Mk.III (darkstar.esm: 15 rifle, 14 pistol, 6 shotgun).
                    // darkstar.esm also puts it on its 2 launchers; we don't (our rule, bug report #38): it has no explosion,
                    // so launchers keep the base weapon's own rocket while still loading Volatile ammo.
                    // A projectile the mod author made stays too (decision D14, from Rayzel and the official patches);
                    // the Volatile ammo above still applies.
                    if (mk3.OverrideProjectile == null) mk3.OverrideProjectile = new FormLinkNullable<IProjectileGetter>();
                    if (isShotgunGun) mk3.OverrideProjectile.SetTo(ProjParticleShotgun);
                    else if (group == WeaponGroup.Pistol) mk3.OverrideProjectile.SetTo(ProjParticlePistol);
                    else mk3.OverrideProjectile.SetTo(ProjParticleRifle);
                }

                int[] mk3Levels = WeaponTierLevels(anchor, mk3: true, ballisticQ1: ballisticLike);
                var mk3Set = BuildWeaponQualitySet(ctx, x, "Mk3", "Mk.III", kwMk3.FormKey, mult, archetype, isLauncher, isMelee, isMk3: true);
                var mk3Any = BuildWeaponTiersAny(ctx, x, "Mk3", "Mk.III", mk3Set, mk3Levels);
                RebuildWeaponTemplates(mk3, mk3Any.FormKey, mk3Set[0].FormKey, mk3Set[8].FormKey, reticle, isMelee, ctx);
                var (isoOmods, isoCobjs) = ctx.Isolation.Isolate(baseWeapon, mk3, ownVolatile); // our rule (decision D5), not darkstar.esm's
                ctx.Omods += isoOmods;
                ctx.Cobjs += isoCobjs;
                var datum3 = BuildDatum(ctx, $"EquipDatum_DarkStar_Mk3_Weapon_{x}", mk3.FormKey, mk3Set.Select(o => o.FormKey).ToArray(), mk3Levels);

                var mk3Cobj = NewRecipe(ctx, $"co_DarkStar_Weap_{rangedOrMelee}_{x}_MkIII", $"{name} Mk.III - WARNING: Will consume Mk.II item", mk3.FormKey, WbWeaponVileCrafting, Math.Max(1, anchor - 5));
                mk3Cobj.Conditions.Add(ConditionFormCond(VileWeaponMfg1, Condition.RunOnType.Subject));
                AddComponents(mk3Cobj, new[] { (mk2.FormKey, 1u), (WeaponParticleCore, 1u) });
                mk3Cobj.RecipeFilters!.Add(RecipeChem.ToLink<IKeywordGetter>());
                mk3Cobj.InstantiationFilterKeyword.SetTo(ForceQuality01);

                BuildWeaponQualityRecipes(ctx, x, "MkIII", mk3Set, mk3Levels, isMelee);

                row.Mk3 = mk3.FormKey;
                row.Datum3 = datum3.FormKey;
                ctx.Mk3s++;
            }
            else
            {
                // EM: no Mk.III. The row keeps its place by repeating the Mk.II, so every later row stays aligned.
                row.Mk3 = row.Mk2;
                row.Datum3 = row.Datum2;
            }

            ctx.WeaponRows.Add(row);
            ctx.AllEquipment.Add(baseWeapon.FormKey);
            ctx.AllEquipment.Add(row.Mk2);
            if (row.Mk3 != row.Mk2) ctx.AllEquipment.Add(row.Mk3);

            // Donor row (decision D8): a weapon no leveled list of its own mod carries reaches NPCs through a same-caliber vanilla gun.
            if (!isMelee && !ctx.InjectedByTargetLists.Contains(baseWeapon.FormKey) && !baseWeapon.AmmoType.IsNull &&
                DonorsByAmmo.TryGetValue(baseWeapon.AmmoType.FormKey, out var donors))
            {
                // Each donor once: the scripts take the first row for a base, so a second row with the same donor would never be used.
                var free = donors.Where(d => !ctx.WeaponRows.Any(r => r.Base == d.Weapon)).ToList();
                var donor = free.FirstOrDefault(d => d.Group == group);
                if (donor.Weapon.IsNull && free.Count > 0) donor = free[0];
                if (!donor.Weapon.IsNull)
                {
                    ctx.WeaponRows.Add(new WeaponRow { Base = donor.Weapon, Mk2 = row.Mk2, Mk3 = row.Mk3, Datum2 = row.Datum2, Datum3 = row.Datum3, CombatStyle = row.CombatStyle });
                    ctx.DonorRows++;
                }
            }
        }

        private static void ApplyCommonWeaponEdits(Weapon weap, string name, bool isMelee, FormKey ownQualityKeyword)
        {
            weap.Name = name;
            weap.Description = "";
            if (weap.InstanceNaming == null) weap.InstanceNaming = new FormLinkNullable<IInstanceNamingRulesGetter>();
            weap.InstanceNaming.SetTo(isMelee ? InnrMelee : InnrGun);
            weap.ReticleType = Weapon.ReticleTypeEnum.None;

            if (weap.Components != null)
                for (int i = weap.Components.Count - 1; i >= 0; i--)
                    if (weap.Components[i] is QualityUpgradeComponent) weap.Components.RemoveAt(i);

            weap.Keywords ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
            weap.Keywords.RemoveAll(k => ReticleOmodByVanillaKeyword.ContainsKey(k.FormKey));
            foreach (var kw in new[] { ownQualityKeyword, MaWeaponReticle, MaVoid, PoisonRoot })
                if (!weap.Keywords.Any(k => k.FormKey == kw)) weap.Keywords.Add(kw.ToLink<IKeywordGetter>());
        }

        // darkstar.esm: vanilla legendary 1-3 and the iron/laser sight slots go; DarkStar's quality, reticle, legendary and
        // Void slots come in. The rank-4 slot matches the weapon type: darkstar.esm gives melee the ranged one, but the
        // official patches keep the melee one (9/11), and we follow them (user, 2026-10-20).
        private static void ApplyWeaponAppr(Weapon weap, bool isMelee)
        {
            var rank4 = isMelee ? MeleeRank4Slot : GunRank4Slot;
            var wrongRank4 = isMelee ? GunRank4Slot : MeleeRank4Slot;
            weap.AttachParentSlots ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
            weap.AttachParentSlots.RemoveAll(s => VanillaLegendarySlots.Contains(s.FormKey) || SightSlots.Contains(s.FormKey) || s.FormKey == wrongRank4);
            foreach (var fk in new[] { ApWeaponQuality, ApWeaponReticle, rank4, ApLegendary1, ApLegendary2, ApLegendary3, ApVoid })
                if (!weap.AttachParentSlots.Any(s => s.FormKey == fk)) weap.AttachParentSlots.Add(fk.ToLink<IKeywordGetter>());
        }

        private static void ApplyMk3Parts(Weapon mk3, Mk3Kind kind, bool isLauncher, bool isShotgun)
        {
            var kws = new List<FormKey> { KwBallistic, KwLaser, KwParticleBeam };
            var slots = new List<FormKey> { kind == Mk3Kind.Melee ? MeleeStatSlot : GunStatSlot }; // stat slot by weapon type, like the official patches (10/11)
            switch (kind)
            {
                case Mk3Kind.Ballistic:
                    kws.Add(MaParticleCoreAmp); slots.Add(ApParticleCoreAmp);
                    // Launchers get the slot but no projectile keyword (like particle guns), so no beam mod can replace the rocket.
                    if (!isLauncher) kws.Add(isShotgun ? MaProjectileShotgun : MaProjectile);
                    slots.Add(isShotgun ? ApProjectileShotgun : ApProjectile);
                    break;
                case Mk3Kind.Laser: kws.Add(MaBallisticCoreAmp); slots.Add(ApBallisticCoreAmp); break;
                case Mk3Kind.Particle: // particle guns get a projectile slot but no projectile keyword (darkstar.esm 4/4), so they keep their beam
                    kws.Add(MaFocusCore); slots.Add(ApFocusCore);
                    slots.Add(isShotgun ? ApProjectileShotgun : ApProjectile);
                    break;
                case Mk3Kind.Melee: kws.Add(MaBladeResonator); slots.Add(ApBladeResonator); break;
            }
            foreach (var kw in kws)
                if (!mk3.Keywords!.Any(k => k.FormKey == kw)) mk3.Keywords!.Add(kw.ToLink<IKeywordGetter>());
            foreach (var s in slots)
                if (!mk3.AttachParentSlots!.Any(k => k.FormKey == s)) mk3.AttachParentSlots!.Add(s.ToLink<IKeywordGetter>());
        }

        // The base weapon's biggest extra damage type (energy, EM, ...), used when it has no physical damage.
        private static (FormKey Type, uint Value) MainDamageType(IWeaponGetter weap)
        {
            var main = weap.DamageTypes?.Where(d => d.DamageType.FormKey != DtPiercing).OrderByDescending(d => d.Value).FirstOrDefault();
            return main == null ? (FormKey.Null, 0u) : (main.DamageType.FormKey, main.Value);
        }

        private static uint MainDamageValue(IWeaponGetter weap, FormKey type) =>
            weap.DamageTypes?.Where(d => d.DamageType.FormKey == type).Select(d => d.Value).DefaultIfEmpty(0u).Max() ?? 0u;

        // Sets the copy's entry for the base's main damage type to f(base value).
        private static void RaiseMainDamageType(Weapon weap, (FormKey Type, uint Value) baseMain, Func<uint, uint> f)
        {
            if (baseMain.Type == FormKey.Null) return;
            var entry = weap.DamageTypes?.FirstOrDefault(d => d.DamageType.FormKey == baseMain.Type);
            if (entry != null) entry.Value = f(baseMain.Value);
        }

        // Decision D14: the base weapon's projectile comes from a mod, not from one of Bethesda's plugins.
        private static bool HasModOwnProjectile(IWeaponGetter weap)
        {
            if (weap.OverrideProjectile == null || weap.OverrideProjectile.IsNull) return false;
            return !IsBethesdaPlugin(weap.OverrideProjectile.FormKey.ModKey);
        }

        // Bethesda's own plugins, from the starfield-official-masters skill: base game, editions, DLC, updates
        // and Bethesda's Verified Creations. kgcdoom.esm (At Hell's Gate) isn't Bethesda-made, so it counts as a mod.
        internal static bool IsBethesdaPlugin(ModKey mod)
        {
            string n = mod.FileName.String;
            return n.Equals("Starfield.esm", StringComparison.OrdinalIgnoreCase)
                || n.Equals("Constellation.esm", StringComparison.OrdinalIgnoreCase)
                || n.Equals("OldMars.esm", StringComparison.OrdinalIgnoreCase)
                || n.Equals("ShatteredSpace.esm", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("BlueprintShips-", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("SFBGS", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("sfta", StringComparison.OrdinalIgnoreCase);
        }

        private static void AddOrRaiseDamageType(Weapon weap, FormKey damageType, uint value)
        {
            if (value == 0) return;
            weap.DamageTypes ??= new ExtendedList<WeaponDamageType>();
            var existing = weap.DamageTypes.FirstOrDefault(d => d.DamageType.FormKey == damageType);
            if (existing != null) { existing.Value = Math.Max(existing.Value, value); return; }
            var dt = new WeaponDamageType { Value = value };
            dt.DamageType.SetTo(damageType);
            weap.DamageTypes.Add(dt);
        }

        // darkstar.esm keeps every vanilla template: the Default ("Fallback") is edited, Crafted is inserted at slot 2 (which
        // shifts every AddonIndex >= 1 by one), the variants keep their place with vanilla legendaries swapped for DarkStar's,
        // and Mythic is appended last (weapon blueprint 2.8).
        private static void RebuildWeaponTemplates(Weapon weap, FormKey tiersAny, FormKey q1, FormKey q9, FormKey reticle, bool isMelee, RunContext ctx)
        {
            weap.ObjectTemplates ??= new ExtendedList<ObjectTemplate<Weapon.Property>>();
            var templates = weap.ObjectTemplates;
            if (templates.Count == 0)
            {
                templates.Add(new ObjectTemplate<Weapon.Property>
                {
                    Name = "Fallback", IsEditorOnly = true, Default = true, AddonIndex = -1,
                    Includes = new ExtendedList<ObjectTemplateInclude>(),
                    Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>>()
                });
            }

            // The Default template: darkstar.esm puts the reticle OMOD and its own TiersAny where the vanilla quality include was.
            var def = templates.FirstOrDefault(t => t.Default) ?? templates[0];
            int qualityPos = -1;
            for (int i = 0; i < def.Includes.Count && qualityPos < 0; i++)
                if (IsVanillaQualityOmod(def.Includes[i].Mod.FormKey, ctx)) qualityPos = i;

            // Every template: vanilla quality OMODs out, vanilla legendaries swapped for DarkStar's twins.
            foreach (var t in templates)
            {
                for (int i = t.Includes.Count - 1; i >= 0; i--)
                {
                    var inc = t.Includes[i];
                    if (IsVanillaQualityOmod(inc.Mod.FormKey, ctx)) { t.Includes.RemoveAt(i); continue; }
                    if (ctx.LinkCache.TryResolve<IAObjectModificationGetter>(inc.Mod.FormKey, out var omod) && omod.EditorID != null &&
                        ctx.LegendaryTwins.TryGetValue(omod.EditorID, out var twin)) inc.Mod.SetTo(twin);
                }
            }

            // The rank-4 and stat "None" mods of the weapon's own slot family; the other family's go.
            var wrongFamily = isMelee ? new[] { GunLeg4None, GunStatNone } : new[] { MeleeLeg4None, MeleeStatNone };
            def.Includes.RemoveAll(inc => wrongFamily.Contains(inc.Mod.FormKey));
            if (string.IsNullOrWhiteSpace(def.Name) || def.Name == "-") def.Name = "Fallback"; // darkstar.esm: "Fallback" (105) or the base's "Default" (2)
            def.Default = true;      // darkstar.esm: always flagged Default and Editor Only (454/454);
            def.IsEditorOnly = true; // a named template without Editor Only would replace the item's name in game
            int pos = Math.Clamp(qualityPos < 0 ? def.Includes.Count : qualityPos, 0, def.Includes.Count);
            foreach (var fk in new[] { reticle, tiersAny })
            {
                if (def.Includes.Any(inc => inc.Mod.FormKey == fk)) continue;
                def.Includes.Insert(pos++, NewInclude(fk));
            }
            var tail = isMelee ? new List<FormKey> { MeleeStatNone, MeleeLeg4None } : new List<FormKey> { GunStatNone, GunLeg4None };
            for (int r = 1; r <= 3; r++)
                if (!HasLegendaryOfRank(def, r, weaponFamily: true, ctx)) tail.Add(WeaponBlanks[r - 1]);
            foreach (var fk in tail)
                if (!def.Includes.Any(inc => inc.Mod.FormKey == fk)) def.Includes.Add(NewInclude(fk));

            // Mythic copies the parts of the highest-level generic variant (no restriction keywords), like DarkStar's kitted Mythics.
            var generic = templates.Where(t => !t.Default && (t.Keywords == null || t.Keywords.Count == 0) && t.Includes.Count > 0)
                .OrderByDescending(t => t.LevelMin).FirstOrDefault();

            // Insert Crafted right after the Default: every template that pointed at a slot after the Default moves up by one
            // (AddonIndex is the position of the template it builds on; with the Default first this is darkstar.esm's ">= 1 gets +1").
            int defIndex = templates.IndexOf(def);
            foreach (var t in templates)
                if (t.AddonIndex > defIndex) t.AddonIndex = (short)(t.AddonIndex + 1);
            templates.Insert(defIndex + 1, new ObjectTemplate<Weapon.Property>
            {
                Name = "Crafted", IsEditorOnly = true, Default = false, AddonIndex = (short)defIndex,
                Includes = new ExtendedList<ObjectTemplateInclude> { NewInclude(q1) },
                Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { ForceQuality01.ToLink<IKeywordGetter>() }
            });

            var mythicIncludes = new ExtendedList<ObjectTemplateInclude> { NewInclude(q9), NewInclude(SkinNull), NewInclude(reticle) };
            if (generic != null)
                foreach (var inc in generic.Includes)
                    if (!mythicIncludes.Any(m => m.Mod.FormKey == inc.Mod.FormKey))
                        mythicIncludes.Add(NewInclude(inc.Mod.FormKey));
            templates.Add(new ObjectTemplate<Weapon.Property>
            {
                Name = "Mythic", IsEditorOnly = true, Default = false, AddonIndex = (short)defIndex,
                Includes = mythicIncludes,
                Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { DarkStarMythicKw.ToLink<IKeywordGetter>() }
            });
        }

        // A quality OMOD that is not DarkStar's own (vanilla or the mod's: mod_Weapon_Quality_*, *_Quality_TiersAny).
        private static bool IsVanillaQualityOmod(FormKey omod, RunContext ctx) =>
            omod.ModKey != Ds && ctx.LinkCache.TryResolve<IAObjectModificationGetter>(omod, out var rec) && IsQualityEditorId(rec.EditorID);

        private static bool IsQualityEditorId(string? edid) =>
            edid != null && System.Text.RegularExpressions.Regex.IsMatch(edid, @"Quality_(\d|Tiers)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // Whether the template already fills DarkStar legendary slot `rank` (so it needs no blank there). By attach point, which
        // also covers our codex copies; a legendary still on a vanilla slot can't attach to a Mk item, so it doesn't count.
        private static bool HasLegendaryOfRank<T>(ObjectTemplate<T> template, int rank, bool weaponFamily, RunContext ctx) where T : struct, Enum
        {
            var slot = rank == 1 ? ApLegendary1 : rank == 2 ? ApLegendary2 : ApLegendary3;
            var blank = (weaponFamily ? WeaponBlanks : ArmorBlanks)[rank - 1];
            foreach (var inc in template.Includes)
            {
                if (inc.Mod.FormKey == blank) continue;
                // Our codex copies live in the patch itself, which the link cache doesn't hold.
                IAObjectModificationGetter? omod = ctx.PatchMod.ObjectModifications.TryGetValue(inc.Mod.FormKey, out var own) ? own
                    : ctx.LinkCache.TryResolve<IAObjectModificationGetter>(inc.Mod.FormKey, out var other) ? other : null;
                if (omod?.AttachPoint.FormKey == slot) return true;
            }
            return false;
        }

        private static ObjectTemplateInclude NewInclude(FormKey omod) =>
            new ObjectTemplateInclude { Mod = new FormLink<IAObjectModificationGetter>(omod), DontUseAll = true };

        private static List<WeaponModification> BuildWeaponQualitySet(RunContext ctx, string x, string mkTag, string mkLabel, FormKey targetKeyword,
            float[] mult, string archetype, bool isLauncher, bool isMelee, bool isMk3)
        {
            float[] valueScale = ValueScale.TryGetValue(isMelee ? "Melee" : archetype, out var vs) ? vs : ValueScale["Rifle"];
            var tags = isMelee ? MeleeTierTags : GunTierTags;
            var set = new List<WeaponModification>();
            for (int q = 1; q <= 9; q++)
            {
                var omod = new WeaponModification(ctx.PatchMod.GetNextFormKey(), StarfieldRelease.Starfield)
                {
                    EditorID = UniqueId(ctx, $"mod_DarkStar_{mkTag}_Weapon_{x}_Quality_{q}"),
                    Name = $"{mkLabel} {WeaponTierNames[q - 1]}",
                    Description = $"{mkLabel} {WeaponTierNames[q - 1]}",
                    Model = new Model { LightLayer = Light.LightLayer.Default }
                };
                omod.AttachPoint.SetTo(ApWeaponQuality);
                omod.TargetOmodKeywords ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
                omod.TargetOmodKeywords.Add(targetKeyword.ToLink<IKeywordGetter>());

                if (q >= 2) // Q1 has no properties at all (darkstar.esm 106/106)
                {
                    // darkstar.esm order: Weight (Q8/Q9), AttackDamage, Value, dtEM, dtEnergy, tier keyword.
                    if (q >= 8)
                        omod.Properties.Add(new ObjectModFloatProperty<Weapon.Property> { Property = Weapon.Property.Weight, FunctionType = ObjectModProperty.FloatFunctionType.Set, Value = 0f });
                    var fn = isLauncher ? ObjectModProperty.FloatFunctionType.Add : ObjectModProperty.FloatFunctionType.MultAndAdd;
                    float amount = isLauncher ? LauncherFlatDamage[q - 2] : mult[q - 1];
                    omod.Properties.Add(new ObjectModFloatProperty<Weapon.Property> { Property = Weapon.Property.AttackDamage, FunctionType = fn, Value = amount });
                    omod.Properties.Add(new ObjectModFloatProperty<Weapon.Property> { Property = Weapon.Property.Value, FunctionType = ObjectModProperty.FloatFunctionType.MultAndAdd, Value = valueScale[q - 2] });
                    // Launchers: the Mk.II scales physical damage only; the Mk.III also gets the same flat energy (Negotiator Mk.III).
                    var damageTypes = isLauncher ? (isMk3 ? new[] { DtEnergy } : Array.Empty<FormKey>()) : new[] { DtEm, DtEnergy };
                    foreach (var dtKey in damageTypes)
                    {
                        var p = new ObjectModFormLinkFloatProperty<Weapon.Property> { Property = Weapon.Property.DamageTypeValue, FunctionType = fn, Value = amount };
                        p.Record.SetTo(dtKey);
                        omod.Properties.Add(p);
                    }
                    var tag = new ObjectModFormLinkIntProperty<Weapon.Property> { Property = Weapon.Property.Keyword, FunctionType = ObjectModProperty.FormLinkFunctionType.Add, Value = 0 };
                    tag.Record.SetTo(tags[q - 1]);
                    omod.Properties.Add(tag);
                }

                ctx.PatchMod.ObjectModifications.Add(omod);
                set.Add(omod);
                ctx.Omods++;
            }
            return set;
        }

        private static WeaponModification BuildWeaponTiersAny(RunContext ctx, string x, string mkTag, string mkLabel, List<WeaponModification> set, int[] levels)
        {
            var any = new WeaponModification(ctx.PatchMod.GetNextFormKey(), StarfieldRelease.Starfield)
            {
                EditorID = UniqueId(ctx, $"mod_DarkStar_{mkTag}_Weapon_{x}_Quality_TiersAny"),
                Name = $"{mkLabel} Tiers Any",
                Description = $"{mkLabel} Quality Tiers Any",
                Model = new Model { LightLayer = Light.LightLayer.Default },
                MajorRecordFlagsRaw = 128
            };
            var hide = new ObjectModFormLinkIntProperty<Weapon.Property> { Property = Weapon.Property.Keyword, FunctionType = ObjectModProperty.FormLinkFunctionType.Add, Value = 0 };
            hide.Record.SetTo(DontShowInUi);
            any.Properties.Add(hide);
            for (int q = 1; q <= 8; q++) // Q9 (Mythic) is never in a TiersAny
                any.Includes.Add(new ObjectModInclude { Mod = new FormLink<IAObjectModificationGetter>(set[q - 1].FormKey), MinimumLevel = ClampLevel(levels[q - 1]), DoNotUseAll = true });
            ctx.PatchMod.ObjectModifications.Add(any);
            ctx.Omods++;
            return any;
        }

        private static void BuildWeaponQualityRecipes(RunContext ctx, string x, string mkTag, List<WeaponModification> set, int[] levels, bool isMelee)
        {
            for (int q = 1; q <= 9; q++)
            {
                int level = q == 1 ? 1 : q == 9 ? 2000 : levels[q - 1];
                var cobj = NewRecipe(ctx, $"co_qmod_Weap_{x}_{mkTag}_Quality_{q}", set[q - 1].Name?.String ?? "", set[q - 1].FormKey, WbVanillaWeapon, level);
                cobj.Name = cobj.Description?.String; // every quality recipe in darkstar.esm and DSM has FULL = its DESC
                cobj.MenuSortOrder = q;
                cobj.RecipeFilters!.Add((isMelee ? RecipeMeleeModQuality : RecipeGunModQuality).ToLink<IKeywordGetter>());
                AddQualityCostAndGates(cobj, q);
            }
        }

        // Q2..Q5 = fractions of Q6; Q7..Q9 = previous + factor x previous step (exact on all 53 darkstar.esm weapons). Index = tier - 1.
        private static float[] BuildMultiplierLadder(float q6)
        {
            var m = new float[9];
            for (int i = 0; i < 4; i++) m[i + 1] = LowTierFractions[i] * q6;
            m[5] = q6;
            for (int i = 0; i < 3; i++) m[6 + i] = m[5 + i] + HighTierStepFactors[i] * (m[5 + i] - m[4 + i]);
            for (int i = 1; i < 9; i++) m[i] = MathF.Round(m[i], 4);
            return m;
        }

        private static float WeaponQ6(IWeaponGetter mk2, ILinkCache linkCache, float multiplier)
        {
            string key = WeaponDpsEstimator.GetCurveKey(mk2, linkCache);
            var c = Q6Curve.TryGetValue(key, out var cc) ? cc : Q6Curve[key.StartsWith("Melee") ? "Melee_Standard" : "Rifle"];
            float metric = WeaponDpsEstimator.QualityMetric(mk2, linkCache);
            return WeaponDpsEstimator.QualityQ6(metric, c.A, c.B, multiplier, c.Floor, c.Ceiling);
        }

        // TiersAny / datum / quality recipe levels Q1..Q8. Mk.II: 0, L, L+10, L+20, L+30, L+40, L+55, L+85.
        // Mk.III: Mk.II + 5, with Q1 = L - 5 on ballistic guns and launchers, else 0.
        private static int[] WeaponTierLevels(int anchor, bool mk3, bool ballisticQ1)
        {
            int[] steps = { 0, 10, 20, 30, 40, 55, 85 };
            var levels = new int[8];
            levels[0] = mk3 && ballisticQ1 ? Math.Max(0, anchor - 5) : 0;
            for (int q = 2; q <= 8; q++) levels[q - 1] = anchor + steps[q - 2] + (mk3 ? 5 : 0);
            return levels;
        }

        // L = the Quality_2 level of the base weapon's own quality TiersAny + 5; 20 when it has none.
        private static int FindLevelAnchor(IWeaponGetter weapon, ILinkCache linkCache)
        {
            var templates = weapon.ObjectTemplates;
            if (templates == null) return 20;
            foreach (var t in templates.OrderByDescending(t => t.Default))
            {
                foreach (var inc in t.Includes)
                {
                    if (!linkCache.TryResolve<IAObjectModificationGetter>(inc.Mod.FormKey, out var omod)) continue;
                    if (!(omod.EditorID?.Contains("TiersAny", StringComparison.OrdinalIgnoreCase) ?? false)) continue;
                    var lvls = omod.Includes.Select(i => (int)i.MinimumLevel).OrderBy(l => l).ToList();
                    if (lvls.Count >= 2) return lvls[1] + 5;
                }
            }
            return 20;
        }

        private static FormKey PickReticleOmod(IWeaponGetter weapon, bool isMelee, WeaponGroup group, bool isShotgun, WeaponType wType)
        {
            if (isMelee) return ReticleUnarmed;
            foreach (var kw in weapon.Keywords ?? Enumerable.Empty<IFormLinkGetter<IKeywordGetter>>())
                if (ReticleOmodByVanillaKeyword.TryGetValue(kw.FormKey, out var omod)) return omod;
            if (isShotgun) return ReticleShotgun;
            if (group == WeaponGroup.Pistol) return ReticlePistol;
            if (wType == WeaponType.Laser || wType == WeaponType.Particle || wType == WeaponType.EM) return ReticleLaser;
            return ReticleRifle;
        }

        private static (FormKey, uint)[] WeaponMaterials(bool isMelee, bool isLauncher, bool isEnergy, string archetype)
        {
            if (isMelee) return MatMelee;
            if (archetype == "Heavy" && !isLauncher) return isEnergy ? MatHeavyEnergy : MatHeavy;
            if (archetype == "Pistol") return isEnergy ? MatEnergy : MatPistol; // energy pistols: the rifle set + nanotubes (Solstice, Starshard)
            return isEnergy ? MatEnergy : MatLongGun;
        }

        // =====================================================================
        // ARMOR
        // =====================================================================

        private static void BuildArmor(IArmorGetter baseArmor, ArmorCat cat, RunContext ctx)
        {
            var patchMod = ctx.PatchMod;
            string edid = SafeTag(baseArmor.EditorID ?? $"Armor_{baseArmor.FormKey.ID:X6}");
            bool statArmor = cat == ArmorCat.Suit || cat == ArmorCat.Helmet || cat == ArmorCat.Pack;
            string slot = cat switch
            {
                ArmorCat.Suit => "Spacesuit", ArmorCat.Helmet => "Helmet", ArmorCat.Pack => "Pack", ArmorCat.Apparel => "Apparel",
                ArmorCat.Headwear => "Headwear", ArmorCat.Neuroamp => "Cyberware_Neuroamp", _ => "Accessory"
            };
            string slotNoun = cat switch { ArmorCat.Suit => "Spacesuit", ArmorCat.Helmet => "Helmet", _ => "Backpack" };
            string set = ArmorSetName(edid, cat);
            string setTight = set.Replace("_", "");
            string baseName = SanitizeString(baseArmor.Name?.String ?? edid);
            string mk2Name = cat == ArmorCat.Pack && !baseName.Contains("Pack", StringComparison.OrdinalIgnoreCase) ? $"{baseName} Pack Mk.II" : $"{baseName} Mk.II";
            int level = statArmor ? ArmorLevel(cat, baseArmor.ArmorRating) : 1;

            // ---------------- Mk.II record ----------------
            var mk2 = patchMod.Armors.DuplicateInAsNewRecord(baseArmor);
            mk2.EditorID = UniqueId(ctx, $"DarkStar_Mk2_{slot}_{set}");
            mk2.Name = mk2Name;
            mk2.Description = "";
            if (mk2.InstanceNaming == null) mk2.InstanceNaming = new FormLinkNullable<IInstanceNamingRulesGetter>();
            mk2.InstanceNaming.SetTo(InnrArmor);
            if (mk2.Components != null) // darkstar.esm drops the vanilla QualityMods component (suits 49/51, helmets 44/44, packs 41/41)
                for (int i = mk2.Components.Count - 1; i >= 0; i--)
                    if (mk2.Components[i] is QualityUpgradeComponent) mk2.Components.RemoveAt(i);
            // ObjectBounds stay the base item's, copied by DuplicateInAsNewRecord (our rule; darkstar.esm zeroes them on most suits, packs and apparel).
            if (cat == ArmorCat.Helmet) mk2.ArmorRating = (ushort)Math.Min(ushort.MaxValue, baseArmor.ArmorRating + 2);
            if (ClothingBonus.TryGetValue(cat, out var bonus))
            {
                mk2.ArmorRating = (ushort)Math.Min(ushort.MaxValue, baseArmor.ArmorRating + bonus.Ar);
                AddResistance(mk2, DtEm, bonus.Em);
                AddResistance(mk2, DtEnergy, bonus.Energy);
            }

            mk2.Keywords ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
            mk2.Keywords.RemoveAll(k => k.FormKey == ApArmorLining); // a vanilla slip: the lining slot in the keyword list
            var addKeywords = new List<FormKey> { PoisonRoot };
            Keyword? setKeyword = null;
            if (statArmor)
            {
                setKeyword = NewModAssociationKeyword(patchMod, UniqueId(ctx, $"ma_{slot}{setTight}Enhanced_Quality"));
                addKeywords.Add(setKeyword.FormKey);
                if (cat == ArmorCat.Suit) addKeywords.Add(MaArmorLining);
                if (cat == ArmorCat.Helmet) addKeywords.Add(MaDsHelmet);
            }
            else addKeywords.Add(SharedSets[cat].Keyword);
            foreach (var kw in addKeywords)
                if (!mk2.Keywords.Any(k => k.FormKey == kw)) mk2.Keywords.Add(kw.ToLink<IKeywordGetter>());

            ApplyArmorAppr(mk2, cat);

            // ---------------- Quality ----------------
            int[] ladder = ArmorQualityLadder(cat, level);
            FormKey[] files;
            FormKey tiersAny;
            List<ArmorModification>? ownSet = null;
            if (statArmor)
            {
                ownSet = BuildArmorQualitySet(ctx, slot, slotNoun, set, setKeyword!.FormKey, cat == ArmorCat.Suit ? SuitQuality : HelmetPackQuality);
                string anyName = cat switch { ArmorCat.Suit => "Mk.II Spacesuit Quality Any", ArmorCat.Pack => "Mk.II Pack Quality Any", _ => "Mk.II Helmet Tiers Any" };
                var any = new ArmorModification(patchMod.GetNextFormKey(), StarfieldRelease.Starfield)
                {
                    EditorID = UniqueId(ctx, $"mod_DarkStar_Mk2_{slot}_{set}_Quality_TiersAny"),
                    Name = anyName, Description = anyName,
                    Model = new Model { LightLayer = Light.LightLayer.Default },
                    MajorRecordFlagsRaw = 128
                };
                for (int q = 1; q <= 8; q++)
                    any.Includes.Add(new ObjectModInclude { Mod = new FormLink<IAObjectModificationGetter>(ownSet[q - 1].FormKey), MinimumLevel = ClampLevel(ladder[q - 1]), DoNotUseAll = true });
                patchMod.ObjectModifications.Add(any);
                ctx.Omods++;
                files = ownSet.Select(o => o.FormKey).ToArray();
                tiersAny = any.FormKey;
            }
            else
            {
                var shared = SharedSets[cat];
                files = shared.Files.Concat(new[] { shared.Mythic }).ToArray();
                tiersAny = shared.TiersAny;
            }

            RebuildArmorTemplates(mk2, cat, files[0], tiersAny, ctx);
            var datum = BuildDatum(ctx, $"EquipDatum_DarkStar_Mk2_{slot}_{set}", mk2.FormKey, files, statArmor ? ladder : SharedSets[cat].Levels);

            // ---------------- Recipes ----------------
            string baseCore = TrimNeuroampWord(StripArmorPrefixes(edid), cat);
            bool baseRecipeShowsName = cat != ArmorCat.Suit && cat != ArmorCat.Pack;
            if (BaseRecipeAllowed(ctx, baseArmor))
            {
                var baseCobj = NewRecipe(ctx, $"co_{ctx.ModTag}_{slot}_{baseCore}", baseRecipeShowsName ? baseName : "", baseArmor.FormKey, statArmor ? WbArmorCrafting : WbApparelCrafting, level);
                if (statArmor) baseCobj.Conditions.Insert(0, ConditionFormCond(SpacesuitDesign1, Condition.RunOnType.Subject)); // condition form first, then GetLevel
                AddCreatorGate(ctx, baseCobj, baseArmor);
                AddComponents(baseCobj, ArmorMaterials[cat]);
                baseCobj.RecipeFilters!.Add(RecipeChem.ToLink<IKeywordGetter>());
            }

            var mk2Cobj = NewRecipe(ctx, $"co_DarkStar_{slot}_{set}_MkII", $"{mk2Name}\r\n\r\nWARNING: Will consume original", mk2.FormKey, statArmor ? WbArmorEnhancement : WbApparelEnhancement, level);
            mk2Cobj.Conditions.Add(ConditionFormCond(ArmorMk2Gate[cat], Condition.RunOnType.Subject));
            AddComponents(mk2Cobj, new[] { (baseArmor.FormKey, 1u) });
            mk2Cobj.RecipeFilters!.Add(RecipeChem.ToLink<IKeywordGetter>());
            mk2Cobj.InstantiationFilterKeyword.SetTo(ForceQuality01);

            if (ownSet != null)
            {
                for (int q = 1; q <= 8; q++) // darkstar.esm has no armor Q9 recipe
                {
                    var cobj = NewRecipe(ctx, $"co_qmod_{slot}_{setTight}_MkII_Quality_{q}", ownSet[q - 1].Name?.String ?? "", ownSet[q - 1].FormKey, WbVanillaArmor, ladder[q - 1]);
                    cobj.Name = cobj.Description?.String; // every quality recipe in darkstar.esm and DSM has FULL = its DESC
                    cobj.MenuSortOrder = q;
                    AddQualityCostAndGates(cobj, q);
                }
            }

            if (statArmor) ctx.ArmorRows.Add((baseArmor.FormKey, mk2.FormKey, datum.FormKey));
            else ctx.ApparelRows.Add((baseArmor.FormKey, mk2.FormKey, datum.FormKey));
            ctx.AllEquipment.Add(baseArmor.FormKey);
            ctx.AllEquipment.Add(mk2.FormKey);
            ctx.Armors++;
        }

        private static void AddResistance(Armor armor, FormKey damageType, uint add)
        {
            if (add == 0) return;
            armor.Resistances ??= new ExtendedList<DamageTypeValue>();
            var existing = armor.Resistances.FirstOrDefault(r => r.DamageType.FormKey == damageType);
            if (existing != null) { existing.Value += add; return; }
            var dt = new DamageTypeValue { Value = add };
            dt.DamageType.SetTo(damageType);
            armor.Resistances.Add(dt);
        }

        private static List<ArmorModification> BuildArmorQualitySet(RunContext ctx, string slot, string slotNoun, string set, FormKey targetKeyword,
            (float Rating, float Resist, float Value)[] table)
        {
            var list = new List<ArmorModification>();
            for (int q = 1; q <= 9; q++)
            {
                var omod = new ArmorModification(ctx.PatchMod.GetNextFormKey(), StarfieldRelease.Starfield)
                {
                    EditorID = UniqueId(ctx, $"mod_DarkStar_Mk2_{slot}_{set}_Quality_{q}"),
                    Name = $"Mk.II {ArmorTierNames[q - 1]} {slotNoun}",
                    Description = $"Mk.II {ArmorTierNames[q - 1]} {slotNoun}",
                    Model = new Model { LightLayer = Light.LightLayer.Default }
                };
                omod.AttachPoint.SetTo(ApArmorQuality);
                omod.TargetOmodKeywords ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
                omod.TargetOmodKeywords.Add(targetKeyword.ToLink<IKeywordGetter>());

                var t = table[q - 1];
                if (q == 6 || q == 7) omod.Properties.Add(new ObjectModFloatProperty<Armor.Property> { Property = Armor.Property.Weight, FunctionType = ObjectModProperty.FloatFunctionType.MultAndAdd, Value = -0.5f });
                if (q >= 8) omod.Properties.Add(new ObjectModFloatProperty<Armor.Property> { Property = Armor.Property.Weight, FunctionType = ObjectModProperty.FloatFunctionType.Set, Value = 0f });
                if (q >= 2)
                {
                    omod.Properties.Add(new ObjectModFloatProperty<Armor.Property> { Property = Armor.Property.Value, FunctionType = ObjectModProperty.FloatFunctionType.MultAndAdd, Value = t.Value });
                    omod.Properties.Add(new ObjectModFloatProperty<Armor.Property> { Property = Armor.Property.Rating, FunctionType = ObjectModProperty.FloatFunctionType.Add, Value = t.Rating });
                }
                var tag = new ObjectModFormLinkIntProperty<Armor.Property> { Property = Armor.Property.Keyword, FunctionType = ObjectModProperty.FormLinkFunctionType.Add, Value = 0 };
                tag.Record.SetTo(ArmorTierTags[q - 1]);
                omod.Properties.Add(tag);
                if (q >= 2)
                {
                    foreach (var dt in new[] { DtEm, DtEnergy })
                    {
                        var p = new ObjectModFormLinkFloatProperty<Armor.Property> { Property = Armor.Property.DamageTypeValues, FunctionType = ObjectModProperty.FloatFunctionType.Add, Value = t.Resist };
                        p.Record.SetTo(dt);
                        omod.Properties.Add(p);
                    }
                }
                if (q == 9)
                {
                    var av = new ObjectModFormLinkFloatProperty<Armor.Property> { Property = Armor.Property.ActorValue, FunctionType = ObjectModProperty.FloatFunctionType.Add, Value = 0.025f };
                    av.Record.SetTo(LegendaryAv);
                    omod.Properties.Add(av);
                }

                ctx.PatchMod.ObjectModifications.Add(omod);
                list.Add(omod);
                ctx.Omods++;
            }
            return list;
        }

        private static void ApplyArmorAppr(Armor armor, ArmorCat cat)
        {
            armor.AttachParentSlots ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
            armor.AttachParentSlots.RemoveAll(s => VanillaLegendarySlots.Contains(s.FormKey));
            bool hasBoostpack = armor.AttachParentSlots.Any(s => s.FormKey == ApBoostpack);

            var add = new List<FormKey>();
            switch (cat)
            {
                case ArmorCat.Suit: add.AddRange(new[] { ApLegendary1, ApLegendary2, ApLegendary3, ApSuitSpecial, ApArmorLining }); break;
                case ArmorCat.Helmet: add.AddRange(new[] { ApLegendary1, ApLegendary2, ApLegendary3, ApHelmetSpecial, ApArmorLining }); break;
                case ArmorCat.Pack:
                    add.AddRange(new[] { ApLegendary1, ApLegendary2, ApLegendary3, ApPackSpecial });
                    if (!hasBoostpack) add.Add(ApPackNonBoostSpecial);
                    break;
                case ArmorCat.Apparel: add.AddRange(new[] { ApArmorQuality, ApLegendary1, ApLegendary2, ApLegendary3, ApArmorSkin, ApArmorRank4, ApArmorStatUpgrade }); break;
                case ArmorCat.Headwear: add.AddRange(new[] { ApArmorLining, ApArmorQuality, ApLegendary1, ApLegendary2, ApLegendary3, ApArmorSkin, ApArmorRank4, ApArmorStatUpgrade }); break;
                case ArmorCat.Neuroamp: add.AddRange(new[] { ApArmorQuality, ApLegendary1, ApLegendary2, ApLegendary3, ApArmorRank4, ApArmorStatUpgrade }); break;
                case ArmorCat.Accessory: add.AddRange(new[] { ApArmorQuality, ApArmorStatUpgrade }); add.AddRange(AccessorySlots); break;
            }
            if (cat == ArmorCat.Suit || cat == ArmorCat.Helmet || cat == ArmorCat.Pack) add.AddRange(new[] { ApArmorQuality, ApArmorRank4, ApArmorStatUpgrade });
            foreach (var fk in add)
                if (!armor.AttachParentSlots.Any(s => s.FormKey == fk)) armor.AttachParentSlots.Add(fk.ToLink<IKeywordGetter>());
        }

        // Template 1 = the base's first template with darkstar.esm's include edits; template 2 = Crafted (Q1 + IFK). Exactly two.
        private static void RebuildArmorTemplates(Armor armor, ArmorCat cat, FormKey q1, FormKey tiersAny, RunContext ctx)
        {
            armor.ObjectTemplates ??= new ExtendedList<ObjectTemplate<Armor.Property>>();
            var keep = armor.ObjectTemplates.FirstOrDefault();
            if (keep == null)
            {
                keep = new ObjectTemplate<Armor.Property>
                {
                    Name = "Fallback", IsEditorOnly = true, Default = true, AddonIndex = -1,
                    Includes = new ExtendedList<ObjectTemplateInclude>(),
                    Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>>()
                };
            }
            armor.ObjectTemplates.Clear();
            armor.ObjectTemplates.Add(keep);
            keep.Name = "Fallback"; // darkstar.esm names it Fallback on every Mk.II armor (435/435), Default and Editor Only;
            keep.Default = true;    // without Editor Only the name "Fallback" would replace the item's name in game
            keep.IsEditorOnly = true;
            keep.AddonIndex = -1;

            for (int i = keep.Includes.Count - 1; i >= 0; i--)
            {
                var inc = keep.Includes[i];
                if (LiningTwins.TryGetValue(inc.Mod.FormKey, out var twin)) { inc.Mod.SetTo(twin); continue; }
                if (inc.Mod.FormKey == VanillaBoostpackRandom) { inc.Mod.SetTo(DsBoostpackRandom); continue; }
                if (!ctx.LinkCache.TryResolve<IAObjectModificationGetter>(inc.Mod.FormKey, out var omod) || omod.EditorID == null) continue;
                if (omod.FormKey.ModKey != Ds && (omod.EditorID.Contains("Quality", StringComparison.OrdinalIgnoreCase) || omod.EditorID.Contains("_Blank", StringComparison.OrdinalIgnoreCase)))
                {
                    keep.Includes.RemoveAt(i);
                    continue;
                }
                if (ctx.LegendaryTwins.TryGetValue(omod.EditorID, out var lmod)) inc.Mod.SetTo(lmod);
            }

            var add = new List<FormKey> { tiersAny };
            switch (cat)
            {
                case ArmorCat.Suit: add.Add(SuitSpecialOmod); break;
                case ArmorCat.Helmet: add.Add(HelmetSpecialOmod); break;
                case ArmorCat.Pack:
                    add.Add(PackSpecialOmod);
                    if (!(armor.AttachParentSlots?.Any(s => s.FormKey == ApBoostpack) ?? false)) add.Add(PackNonBoostOmod);
                    break;
            }
            add.Add(ArmorLeg4None);
            add.Add(ArmorStatNone);
            var blanks = cat == ArmorCat.Accessory ? AccessoryBlanks : ArmorBlanks;
            for (int r = 1; r <= 3; r++)
                if (cat == ArmorCat.Accessory || !HasLegendaryOfRank(keep, r, weaponFamily: false, ctx)) add.Add(blanks[r - 1]);
            if (cat == ArmorCat.Accessory) add.Remove(ArmorLeg4None); // accessories have no rank-4 slot
            foreach (var fk in add)
                if (!keep.Includes.Any(inc => inc.Mod.FormKey == fk)) keep.Includes.Add(NewInclude(fk));

            armor.ObjectTemplates.Add(new ObjectTemplate<Armor.Property>
            {
                Name = "Crafted", IsEditorOnly = true, Default = false, AddonIndex = 0,
                Includes = new ExtendedList<ObjectTemplateInclude> { NewInclude(q1) },
                Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { ForceQuality01.ToLink<IKeywordGetter>() }
            });
        }

        private static int ArmorLevel(ArmorCat cat, int ar)
        {
            var bands = cat switch { ArmorCat.Suit => SuitLevelBands, ArmorCat.Helmet => HelmetLevelBands, _ => PackLevelBands };
            int level = 1;
            foreach (var band in bands)
                if (ar >= band.Ar) level = band.Level;
            return level;
        }

        // Suit/helmet/pack ladder Q1..Q8: 1, L+10 (8 when L = 1), +6, +6, +6, +6, +15, +30.
        private static int[] ArmorQualityLadder(ArmorCat cat, int level)
        {
            if (level <= 1) return new[] { 1, 8, 14, 20, 26, 32, 47, 77 };
            return new[] { 1, level + 10, level + 16, level + 22, level + 28, level + 34, level + 49, level + 79 };
        }

        // darkstar.esm set names: base EditorID without its Spacesuit_/Clothes_ prefix and, for helmets and packs, without the
        // Helmet/Backpack word (Spacesuit_Ecliptic_Helmet -> Ecliptic, Spacesuit_Explorer_Backpack_01 -> Explorer_01).
        private static string ArmorSetName(string edid, ArmorCat cat)
        {
            string core = TrimNeuroampWord(StripArmorPrefixes(edid), cat);
            string[] drop = cat switch
            {
                ArmorCat.Helmet => new[] { "Helmet" },
                ArmorCat.Pack => new[] { "Backpack", "Pack" },
                _ => Array.Empty<string>()
            };
            if (drop.Length > 0)
            {
                var parts = core.Split('_').Where(p => !drop.Contains(p, StringComparer.OrdinalIgnoreCase)).ToArray();
                if (parts.Length > 0) core = string.Join("_", parts);
            }
            return string.IsNullOrEmpty(core) ? edid : core;
        }

        // The neuroamp slot word is already "Cyberware_Neuroamp", so vanilla's Clothes_Neuroamp_NeuroBoost01 becomes NeuroBoost01
        // (darkstar.esm: DarkStar_Mk2_Cyberware_Neuroamp_NeuroBoost01, not ..._Neuroamp_Neuroamp_...).
        private static string TrimNeuroampWord(string core, ArmorCat cat) =>
            cat == ArmorCat.Neuroamp && core.StartsWith("Neuroamp_", StringComparison.OrdinalIgnoreCase) && core.Length > "Neuroamp_".Length
                ? core.Substring("Neuroamp_".Length) : core;

        private static string StripArmorPrefixes(string edid)
        {
            string core = edid;
            string[] prefixes = { "SpaceSuit_", "Spacesuit_", "Clothes_", "Clothing_", "Apparel_", "Armor_" };
            bool replaced = true;
            while (replaced)
            {
                replaced = false;
                foreach (var p in prefixes)
                    if (core.StartsWith(p, StringComparison.OrdinalIgnoreCase) && core.Length > p.Length) { core = core.Substring(p.Length); replaced = true; }
            }
            return core;
        }

        // =====================================================================
        // DATUMS AND FORMLISTS
        // =====================================================================

        private static MiscItem BuildDatum(RunContext ctx, string edid, FormKey item, FormKey[] files, int[] levels)
        {
            var datum = ctx.PatchMod.MiscItems.AddNew(UniqueId(ctx, edid));
            datum.Name = "Equipment Datum";
            datum.MajorRecordFlagsRaw = 4; // NotPlayable
            datum.Model = new Model { File = "DarkStar\\items\\legendary_module.nif", LightLayer = Light.LightLayer.Default };
            datum.Flags = MiscItem.Flag.NonInstancedKey;

            var vmad = datum.VirtualMachineAdapter = new VirtualMachineAdapter();
            vmad.Version = 6;
            vmad.ObjectFormat = 2;
            var script = new ScriptEntry { Name = DatumScript, Flags = ScriptEntry.Flag.Local };
            script.Properties.Add(new ScriptObjectProperty { Name = "WeaponOrArmor", Object = new FormLink<IStarfieldMajorRecordGetter>(item) });
            for (int q = 1; q <= 8; q++)
            {
                script.Properties.Add(new ScriptObjectProperty { Name = $"Quality{q}File", Object = new FormLink<IStarfieldMajorRecordGetter>(files[q - 1]) });
                script.Properties.Add(new ScriptIntProperty { Name = $"Quality{q}Level", Data = levels[q - 1] });
            }
            if (files.Length > 8) script.Properties.Add(new ScriptObjectProperty { Name = "MythicOmod", Object = new FormLink<IStarfieldMajorRecordGetter>(files[8]) });
            vmad.Scripts.Add(script);
            ctx.Datums++;
            return datum;
        }

        // Lists named like darkstar.esm's own Shattered Space injection (DarkStar_TGO_Scaling_SFBGS003_Injected_Weapon_Base_set),
        // each added (ANAM) to DarkStar's Injectable list. Rows stay aligned: row i of every weapon list is the same weapon.
        private static void BuildFormLists(RunContext ctx)
        {
            string p = $"DarkStar_TGO_Scaling_{ctx.ModTag}_Injected";
            if (ctx.WeaponRows.Count > 0)
            {
                NewList(ctx, $"{p}_Weapon_Base_set", 0x009BFC, ctx.WeaponRows.Select(r => r.Base));
                NewList(ctx, $"{p}_Weapon_Base_MkII_set", 0x009BFD, ctx.WeaponRows.Select(r => r.Mk2));
                NewList(ctx, $"{p}_Weapon_Base_MkII_Datums_set", 0x009C01, ctx.WeaponRows.Select(r => r.Datum2));
                NewList(ctx, $"{p}_Weapon_Base_MkIII_set", 0x009C02, ctx.WeaponRows.Select(r => r.Mk3));
                NewList(ctx, $"{p}_Weapon_Base_MkIII_Datums_set", 0x009C06, ctx.WeaponRows.Select(r => r.Datum3));
                NewList(ctx, $"{p}_Weapon_CombatStyle_set", 0x009C07, ctx.WeaponRows.Select(r => r.CombatStyle));
            }
            if (ctx.ArmorRows.Count > 0)
            {
                NewList(ctx, $"{p}_Armor_Base_set", 0x009BF7, ctx.ArmorRows.Select(r => r.Base));
                NewList(ctx, $"{p}_Armor_MkII_set", 0x009BF8, ctx.ArmorRows.Select(r => r.Mk2));
                NewList(ctx, $"{p}_Armor_MkII_Datums_set", 0x00889D, ctx.ArmorRows.Select(r => r.Datum));
            }
            if (ctx.ApparelRows.Count > 0)
            {
                NewList(ctx, $"{p}_Apparel_Base_set", 0x009BF2, ctx.ApparelRows.Select(r => r.Base));
                NewList(ctx, $"{p}_Apparel_MkII_set", 0x009BF3, ctx.ApparelRows.Select(r => r.Mk2));
                NewList(ctx, $"{p}_Apparel_MkII_Datums_set", 0x00889C, ctx.ApparelRows.Select(r => r.Datum));
            }
            if (ctx.AllEquipment.Count > 0)
                NewList(ctx, $"DarkStar_Equipment_{ctx.ModTag}_Injected_AllEquipment_set", 0x0017E2, ctx.AllEquipment);
        }

        private static void NewList(RunContext ctx, string edid, uint target, IEnumerable<FormKey> items)
        {
            var list = ctx.PatchMod.FormLists.AddNew(UniqueId(ctx, edid));
            list.AddToList = new FormLinkNullable<IFormListGetter>(D(target));
            foreach (var fk in items) list.Items.Add(fk);
        }

        // =====================================================================
        // SHARED HELPERS
        // =====================================================================

        private static Keyword NewModAssociationKeyword(StarfieldMod patchMod, string edid)
        {
            var kw = patchMod.Keywords.AddNew(edid);
            kw.Type = Keyword.TypeEnum.ModAssociation;
            return kw;
        }

        // darkstar.esm recipes: GetLevel on the player first, then the recipe's condition form; LearnMethod DefaultOrConditions.
        private static ConstructibleObject NewRecipe(RunContext ctx, string edid, string description, FormKey created, FormKey bench, int level)
        {
            var cobj = ctx.PatchMod.ConstructibleObjects.AddNew(UniqueId(ctx, edid));
            cobj.Description = description;
            cobj.LearnMethod = ConstructibleObject.LearnMethodEnum.DefaultOrConditions;
            cobj.CreatedObject.SetTo(created);
            cobj.WorkbenchKeyword.SetTo(bench);
            cobj.AmountProduced = 1;
            cobj.ConstructibleComponents = new ExtendedList<ConstructibleObjectComponent>();
            if (cobj.RecipeFilters == null) cobj.RecipeFilters = new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
            cobj.Conditions.Clear();
            cobj.Conditions.Add(LevelCond(level));
            ctx.Cobjs++;
            return cobj;
        }

        // Quality recipe cost: Q1 free, Qn = Quantum Harness x (n - 1), Q9 x 500; Q7 adds Qual7, Q8 and Q9 add Qual8 (on the player).
        private static void AddQualityCostAndGates(ConstructibleObject cobj, int q)
        {
            if (q >= 2) AddComponents(cobj, new[] { (QuantumHarness, q == 9 ? 500u : (uint)(q - 1)) });
            if (q == 7) cobj.Conditions.Add(ConditionFormCond(Qual7, Condition.RunOnType.Reference));
            if (q >= 8) cobj.Conditions.Add(ConditionFormCond(Qual8, Condition.RunOnType.Reference));
        }

        private static void AddComponents(ConstructibleObject cobj, IEnumerable<(FormKey Item, uint Count)> items)
        {
            cobj.ConstructibleComponents ??= new ExtendedList<ConstructibleObjectComponent>();
            foreach (var (item, count) in items)
                cobj.ConstructibleComponents.Add(new ConstructibleObjectComponent { Component = new FormLink<IItemGetter>(item), RequiredCount = count });
        }

        private static ConditionFloat LevelCond(int level) => new ConditionFloat
        {
            Data = new GetLevelConditionData { RunOnType = Condition.RunOnType.Reference, Reference = new FormLink<IPlacedObjectGetter>(PlayerRef) },
            CompareOperator = CompareOperator.GreaterThanOrEqualTo,
            ComparisonValue = Math.Max(1, level)
        };

        // One-time items (placed uniques, quest-only rewards, a unique NPC's gear) get no base recipe: the player gets them the mod's way.
        private static bool BaseRecipeAllowed(RunContext ctx, IMajorRecordGetter item)
        {
            if (!ctx.CreatorGates.TryGetValue(item.FormKey, out var v)) return true;
            if (v.Note.Length > 0) ctx.CreatorGateLog.Add($"     note: {item.EditorID}: list-entry unlock not used, {v.Note}");
            if (v.Kind != CreatorGates.Kind.OneTime) return true;
            ctx.CreatorGateLog.Add($"     no base recipe: {item.EditorID} ({v.Detail})");
            return false;
        }

        // Appends the creator's unlock (the mod's own recipe conditions, or its quest) after DarkStar's own conditions.
        private static void AddCreatorGate(RunContext ctx, ConstructibleObject cobj, IMajorRecordGetter item)
        {
            if (!ctx.CreatorGates.TryGetValue(item.FormKey, out var v)) return;
            if (v.Kind == CreatorGates.Kind.NoSource) ctx.CreatorGateLog.Add($"     base recipe kept (nothing else gives it): {item.EditorID}");
            if (v.Gate.Count == 0) return;
            foreach (var c in v.Gate) cobj.Conditions.Add(c.DeepCopy());
            ctx.CreatorGateLog.Add($"     gated: {item.EditorID} ({v.Detail})");
        }

        // CNDF checks must use IsTrueForConditionForm data (a wrong data class compiles but fails silently in game).
        private static ConditionFloat ConditionFormCond(FormKey conditionForm, Condition.RunOnType runOn)
        {
            var data = new IsTrueForConditionFormConditionData { RunOnType = runOn };
            if (runOn == Condition.RunOnType.Reference) data.Reference = new FormLink<IPlacedObjectGetter>(PlayerRef);
            data.FirstParameter.SetTo(conditionForm);
            return new ConditionFloat { Data = data, CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1f };
        }

        private static byte ClampLevel(int level) => (byte)Math.Clamp(level, 0, 255);

        private static string UniqueId(RunContext ctx, string edid)
        {
            string id = edid;
            for (int n = 2; !ctx.UsedEditorIds.Add(id); n++) id = $"{edid}_{n}";
            return id;
        }

        private static string SafeTag(string input)
        {
            var chars = input.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray();
            string s = new string(chars).Trim('_');
            return s.Length == 0 ? "Mod" : s;
        }

        internal static string SanitizeString(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            return System.Text.RegularExpressions.Regex.Replace(input, @"<ID=[^>]+>", string.Empty).Trim();
        }
    }
}

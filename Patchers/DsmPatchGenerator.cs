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
using System.Text;

namespace StarfieldMutagenMultiTool.Patchers
{
    // DarkStar Manufacturing 3.0.0 (DarkStar_Manufacturing.esm, tag dsm) patch generator.
    // Builds DSM-style Mk.II/Mk.III weapons and Mk.II armor for a third-party mod, the way DSM 3.0.0 builds its own
    // versions of vanilla items. Spec: notes/dsm/weapon_blueprint.md and notes/dsm/armor_blueprint.md.
    // DSM is NOT DarkStar TGO (darkstar.esm). Every FormID below was checked in DarkStar_Manufacturing.esm; several IDs
    // exist in both mods with a different meaning (the tier-shift trap), so never swap them for TGO ones.
    public static class DsmPatchGenerator
    {
        public const string DsmFileName = "DarkStar_Manufacturing.esm";
        private static readonly ModKey Dsm = ModKey.FromNameAndExtension(DsmFileName);
        private static readonly ModKey Sf = ModKey.FromNameAndExtension("Starfield.esm");

        private static FormKey D(uint id) => new FormKey(Dsm, id);
        private static FormKey S(uint id) => new FormKey(Sf, id);

        // ---- Shared DSM records ----
        private static readonly FormKey DarkStarDetected = D(0x0009A8);   // DSM_DarkStarDetected (ActorValueInformation), the coexistence gate
        private static readonly FormKey ForceQuality01 = D(0x00198D);     // if_Crafting_ForceQuality01
        private static readonly FormKey QuantumHarness = D(0x0001B2);     // ResMfg_Tier03_DSM_QuantumHarness
        private static readonly FormKey WeaponParticleCore = D(0x000946); // ResMfg_Tier03_DSM_WeaponParticleCore
        private static readonly FormKey Qual7OrVip = D(0x001E1D);         // cf_DSM_Mfg_Qual7OrVIP
        private static readonly FormKey Qual8OrVip = D(0x001E1E);         // cf_DSM_Mfg_Qual8OrVIP
        private static readonly FormKey DsmItemMarker = S(0x2F95DE);      // BiomeTypeTreePoisonRoot (DSM's "no random legendary" marker)
        private static readonly FormKey PlayerRef = S(0x000014);
        private static readonly FormKey RecipeChem = S(0x10215A);         // RecipeChem, DSM's filter on every base and Mk recipe
        private static readonly FormKey SpecialProjects = S(0x04CE2D);    // Skill_SpecialProjects
        private static readonly FormKey DontShowInUi = S(0x374EFA);
        private static readonly FormKey DtEnergy = S(0x060A81);
        private static readonly FormKey DtEm = S(0x023190);

        // ---- Weapons ----
        private static readonly FormKey WbWeaponCrafting = D(0x00019C);     // wb_DSM_WeaponCrafting
        private static readonly FormKey WbWeaponEnhancement = D(0x00019D);  // wb_DSM_WeaponEnhancement
        private static readonly FormKey WbWeaponVileCrafting = D(0x000066); // wb_DSM_WeaponVileCrafting
        private static readonly FormKey WbVanillaWeapon = S(0x2CE1C0);      // WorkbenchWeaponKeyword
        private static readonly FormKey EnhWeaponCraftOrVip = D(0x001DF5);  // cf_DSM_Mfg_EnhWeaponCraftOrVIP
        private static readonly FormKey VileCraftOrVip = D(0x001DF6);       // cf_DSM_Mfg_VileCraftOrVIP
        private static readonly FormKey ResearchInternals1 = S(0x389F1F);   // Weapon_Research_Internal_01
        private static readonly FormKey ResearchBlades1 = S(0x2FB457);      // Weapon_Research_Blades_01
        private static readonly FormKey RecipeGunModQuality = D(0x00097B);
        private static readonly FormKey RecipeMeleeModQuality = D(0x00097E);
        private static readonly FormKey InnrGun = D(0x0016FD);              // dn_DSMGun
        private static readonly FormKey InnrMelee = D(0x0016FE);            // dn_DSMMelee
        private static readonly FormKey ApWeaponQuality = D(0x0001A6);      // ap_DSM_weapon_Quality
        private static readonly FormKey ApWeaponReticle = D(0x001707);      // ap_DSM_Weapon_Reticle
        private static readonly FormKey ApWeaponPca = D(0x000060);          // ap_DSM_weapon_PCA
        private static readonly FormKey ApLegendary1 = D(0x0009A9);         // ap_DSM_Legendary_rank_1
        private static readonly FormKey ApLegendary2 = D(0x0009AC);         // ap_DSM_Legendary_rank_2
        private static readonly FormKey ApLegendary3 = D(0x001708);         // ap_DSM_Legendary_rank_3
        private static readonly FormKey MaWeaponReticle = D(0x0009AB);      // ma_DSM_Weapon_Reticle
        private static readonly FormKey MaRangedLegendary = D(0x00183E);    // ma_Ranged_Legendary
        private static readonly FormKey MaMeleeLegendary = D(0x00183D);     // ma_Melee_Legendary
        private static readonly FormKey KwParticleBeam = S(0x27BAFE);       // WeaponTypeParticleBeam
        private static readonly FormKey KwBallistic = S(0x092A86);          // WeaponTypeBallistic
        private static readonly FormKey KwShotgun = S(0x226454);            // WeaponTypeShotgun
        private static readonly FormKey KwExplosive = S(0x04C922);          // WeaponTypeExplosive (launchers)
        private static readonly FormKey ProjParticlePistol = S(0x0C4927);   // ParticleProjectilePistol
        private static readonly FormKey ProjParticleShotgun = S(0x0C1D58);  // ParticleProjectile_BigBang
        private static readonly FormKey ProjParticleRifle = S(0x0C1D59);    // ParticleProjectileRifle

        private static readonly HashSet<FormKey> VanillaLegendarySlots = new() { S(0x1E32C8), S(0x329ABC), S(0x329ABD) }; // ap_Legendary_rank_1/2/3
        private static readonly HashSet<FormKey> SightSlots = new() { S(0x01C187), S(0x05B990) };                         // ap_gun_IronSight, ap_gun_LightLaser

        // Vanilla reticle keyword (removed from the Mk) -> the DSM reticle OMOD it predicts (weapon blueprint 6.1).
        private static readonly Dictionary<FormKey, FormKey> ReticleOmodByVanillaKeyword = new()
        {
            { S(0x0245A3), D(0x001711) }, // ReticleTypeUnarmed -> amod_DSM_Weap_Generic_Reticle_Unarmed
            { S(0x02459D), D(0x00170D) }, // ReticleTypePistol  -> amod_DSM_Weap_Generic_Reticle_Pistol
            { S(0x02459E), D(0x00170E) }, // ReticleTypeRifle   -> amod_DSM_Weap_Generic_Reticle_Rifle
            { S(0x02459F), D(0x00170F) }, // ReticleTypeShotgun -> amod_DSM_Weap_Generic_Reticle_Shotgun
            { S(0x0245A0), D(0x00170C) }, // ReticleTypeLaser   -> amod_DSM_Weap_Generic_Reticle_Laser
            { S(0x0245A1), D(0x001710) }, // ReticleTypeTool    -> amod_DSM_Weap_Generic_Reticle_Tool
            { S(0x01BECA), D(0x001710) }, // HUDCrosshairType1  -> amod_DSM_Weap_Generic_Reticle_Tool
        };
        private static readonly FormKey ReticleUnarmed = D(0x001711);
        private static readonly FormKey ReticleRifle = D(0x00170E);

        // Weapon quality name tags. Melee uses the gun tags too, because dn_DSMMelee only reads those at Q2-Q4 (DSM bug fixed).
        private static readonly FormKey[] WeaponTierTags =
        {
            FormKey.Null,
            S(0x06288F), // Q2 dn_Weapon_Quality_2
            S(0x062891), // Q3 dn_Weapon_Quality_3
            S(0x06288D), // Q4 dn_Weapon_Quality_4
            S(0x3198FB), // Q5 dn_Weapon_Quality_5
            S(0x3198FA), // Q6 dn_Weapon_Quality_6
            D(0x0001A2), // Q7 dn_Weapon_Quality_7 (DSM; this ID is Q8 in TGO)
            D(0x001AB0), // Q8 dn_Weapon_Quality_8 (DSM)
        };
        private static readonly string[] WeaponTierNames = { "Standard", "Calibrated", "Refined", "Advanced", "Superior", "Exceptional", "Unrivaled", "Relic" };

        // Q2-Q5 as fractions of Q6 (DSM's curve shape, weapon blueprint 5.4).
        private static readonly float[] LowTierFractions = { 0.15f, 0.32f, 0.52f, 0.75f };

        // Launchers: DSM adds flat damage per tier instead of a multiplier (Q2..Q8).
        private static readonly float[] LauncherFlatDamage = { 15f, 30f, 45f, 60f, 75f, 100f, 135f };

        // Value MultAndAdd per tier Q2..Q8 (the TGO generator's valScale tables; melee equals DSM exactly).
        private static readonly Dictionary<string, float[]> ValueScale = new()
        {
            { "Pistol",  new[] { 0.839f, 2.089f, 3.461f, 4.691f, 6.100f, 7.787f, 10.662f } },
            { "Rifle",   new[] { 0.513f, 1.073f, 1.634f, 2.254f, 2.924f, 3.849f, 5.700f } },
            { "Shotgun", new[] { 0.530f, 1.080f, 1.615f, 2.200f, 2.945f, 3.877f, 5.742f } },
            { "Heavy",   new[] { 0.345f, 0.725f, 1.325f, 1.825f, 2.375f, 3.200f, 4.850f } },
            { "Sniper",  new[] { 0.512f, 1.250f, 1.850f, 2.500f, 3.150f, 4.100f, 6.000f } },
            { "Melee",   new[] { 0.500f, 0.750f, 1.375f, 2.375f, 3.375f, 4.688f, 7.312f } },
        };

        // DarkStar's Q6 curve per curve key: Q6 strength = A x (Mk.II strength)^B, with Q6 kept inside DSM's own range.
        // Strength = sustained DPS for guns, damage per strike for melee (grouped by speed class).
        // Fitted by --dsm-calibrate on DSM's own Mk.II weapons (notes/dsm/quality_curve_fit.md).
        private static readonly Dictionary<string, (float A, float B, float Floor, float Ceiling)> Q6Curve = new()
        {
            { "Pistol",         (63.3962f, 0.4591f, 2.07f,  7.6f)   }, // 13 DSM weapons, r 0.84
            { "Rifle",          (28.3093f, 0.6369f, 1.62f,  7.25f)  }, // 16, r 0.90
            { "Shotgun",        (9.4776f,  0.8606f, 2.922f, 5.6f)   }, // 6, r 0.92
            { "Heavy",          (43.6428f, 0.5484f, 2.1f,   6.852f) }, // 5, r 0.98
            { "Sniper",         (36.8944f, 0.5787f, 1.818f, 2.25f)  }, // only 2: all-guns curve, inside DSM's two snipers' range
            { "Melee_Knife",    (53.1417f, 0.4537f, 2.09f,  7.587f) }, // melee: damage per strike, one shared B, A per speed class
            { "Melee_Sword",    (52.7574f, 0.4537f, 2.09f,  7.587f) },
            { "Melee_Standard", (52.6977f, 0.4537f, 2.09f,  7.587f) },
        };

        // Vanilla ammo -> (DSM Volatile ammo, default DSM Vile ammo list). Same IDs as TGO's table, verified 1:1 in DSM.
        private static readonly Dictionary<FormKey, (FormKey VolatileAmmo, FormKey DefaultVileList)> VolatileAmmoByBaseAmmo = new()
        {
            { S(0x2B5598), (D(0x0003D9), D(0x0003FD)) }, // Ammo45Caliber    -> DSMVolatile45ACP / LLW_Ammo_Vile_M1919
            { S(0x0547A1), (D(0x0003DA), D(0x00040C)) }, // AmmoShotgun      -> DSMVolatileShotgun / LLW_Ammo_Vile_PumpShotgun
            { S(0x2B558D), (D(0x0003DB), D(0x0003EF)) }, // Ammo762mm        -> DSMVolatile762mm / LLW_Ammo_Vile_RussianAssaultRifle
            { S(0x2B5590), (D(0x0003DC), D(0x0003EC)) }, // Ammo65mm         -> DSMVolatile65mm / LLW_Ammo_Vile_Maelstrom
            { S(0x2B5599), (D(0x0003DD), D(0x00040D)) }, // Ammo43Ultramag   -> DSMVolatile43Ultramag / LLW_Ammo_Vile_UrbanEagle
            { S(0x2B4AFC), (D(0x0003DE), D(0x0003F6)) }, // AmmoShotshellCLL -> DSMVolatileShotshellCLL / LLW_Ammo_Vile_Breach
            { S(0x2B558F), (D(0x0003DF), D(0x0003ED)) }, // AmmoMIArray65    -> DSMVolatileMIArray65 / LLW_Ammo_Vile_MagPulse
            { S(0x2B559A), (D(0x0003E0), D(0x0003FA)) }, // AmmoMIArray43    -> DSMVolatileMIArray43 / LLW_Ammo_Vile_MagShot
            { S(0x2B5597), (D(0x0003E1), D(0x0003EB)) }, // Ammo50Caliber    -> DSMVolatile50Caliber / LLW_Ammo_Vile_HardTarget
            { S(0x2B5594), (D(0x0003E2), D(0x000405)) }, // AmmoRivet        -> DSMVolatileRivet / LLW_Ammo_Vile_AutoRivet
            { S(0x2B5596), (D(0x0003E3), D(0x0003FC)) }, // AmmoMIArray50    -> DSMVolatileMIArray50 / LLW_Ammo_Vile_MagShear
            { S(0x2B558E), (D(0x0003E4), D(0x0003F5)) }, // Ammo75mmWhitehot -> DSMVolatile75mm / LLW_Ammo_Vile_Razorback
            { S(0x2B559C), (D(0x0003E5), D(0x0003FB)) }, // Ammo27Caliber    -> DSMVolatile27Caliber / LLW_Ammo_Vile_Sidestar
            { S(0x2B5592), (D(0x0003E6), D(0x000403)) }, // Ammo40mmXPL      -> DSMVolatile40mmXPL / LLW_Ammo_Vile_Rocketlauncher
            { S(0x2B4AFB), (D(0x0003E7), D(0x0003FF)) }, // AmmoShotshell    -> DSMVolatileShotshell / LLW_Ammo_Vile_Shotty
            { S(0x2B5595), (D(0x0003E8), D(0x000413)) }, // Ammo11mm         -> DSMVolatile11mm / LLW_Ammo_Vile_AA99
            { S(0x04AD3E), (D(0x0003E9), D(0x0003EE)) }, // Ammo777mm        -> DSMVolatile777mm / LLW_Ammo_Vile_Beowulf
            { S(0x2B559B), (D(0x0003EA), D(0x000402)) }, // Ammo9x39mm       -> DSMVolatile9x39mm / LLW_Ammo_Vile_RussianHuntingRifle
        };

        // Vanilla weapon ammo list -> its DSM Vile twin.
        private static readonly Dictionary<FormKey, FormKey> VileListByVanillaList = new()
        {
            { S(0x2B4B13), D(0x0003EB) }, // LLW_Ammo_HardTarget
            { S(0x2B4B0D), D(0x0003EC) }, // LLW_Ammo_Maelstrom
            { S(0x2B4B0C), D(0x0003ED) }, // LLW_Ammo_MagPulse
            { S(0x00E841), D(0x0003EE) }, // LLW_Ammo_Beowulf
            { S(0x2B4B1B), D(0x0003EF) }, // LLW_Ammo_RussianAssaultRifle
            { S(0x00E845), D(0x0003F1) }, // LLW_Ammo_Lawgiver
            { S(0x12F0CE), D(0x0003F2) }, // LLW_Ammo_Kraken
            { S(0x2B4B08), D(0x0003F3) }, // LLW_Ammo_MagStorm
            { S(0x2B4B09), D(0x0003F4) }, // LLW_Ammo_MagSniper
            { S(0x2B4B00), D(0x0003F5) }, // LLW_Ammo_Razorback
            { S(0x2B4B17), D(0x0003F6) }, // LLW_Ammo_Breach
            { S(0x2B4B03), D(0x0003F7) }, // LLW_Ammo_Pacifier
            { S(0x00E846), D(0x0003F8) }, // LLW_Ammo_Rattler
            { S(0x2B4B20), D(0x0003F9) }, // LLW_Ammo_Drumbeat
            { S(0x2B4B0A), D(0x0003FA) }, // LLW_Ammo_MagShot
            { S(0x2B4AFF), D(0x0003FB) }, // LLW_Ammo_Sidestar
            { S(0x2B4B0B), D(0x0003FC) }, // LLW_Ammo_MagShear
            { S(0x2B4B0E), D(0x0003FD) }, // LLW_Ammo_M1919
            { S(0x26D973), D(0x0003FF) }, // LLW_Ammo_Shotty
            { S(0x00E8E9), D(0x000400) }, // LLW_Ammo_Tombstone
            { S(0x00E8E8), D(0x000401) }, // LLW_Ammo_Regulator
            { S(0x2B4B12), D(0x000402) }, // LLW_Ammo_RussianHuntingRifle
            { S(0x26D974), D(0x000403) }, // LLW_Ammo_Rocketlauncher
            { S(0x2B4B1A), D(0x000405) }, // LLW_Ammo_AutoRivet
            { S(0x2B4B07), D(0x000409) }, // LLW_Ammo_Microgun
            { S(0x2B4B1F), D(0x00040A) }, // LLW_Ammo_Kodama
            { S(0x00E843), D(0x00040B) }, // LLW_Ammo_Eon
            { S(0x2B4B01), D(0x00040C) }, // LLW_Ammo_PumpShotgun
            { S(0x2B4AFD), D(0x00040D) }, // LLW_Ammo_UrbanEagle
            { S(0x00E844), D(0x00040E) }, // LLW_Ammo_Grendel
            { S(0x2B4B16), D(0x00040F) }, // LLW_Ammo_Bridger
            { S(0x2B4B15), D(0x000412) }, // LLW_Ammo_Coachman
            { S(0x2EF724), D(0x000413) }, // LLW_Ammo_AA99
        };

        // Weapon base-recipe materials (weapon blueprint 7.1). Iron, Aluminum, Lubricant, Polymer, Adhesive, Sterile Nanotubes, Fiber.
        private static readonly FormKey ResIron = S(0x0057C7), ResAluminum = S(0x0057D6), ResLubricant = S(0x0777F9), ResPolymer = S(0x077826),
            ResAdhesive = S(0x077828), ResNanotubes = S(0x245778), ResFiber = S(0x077821);
        private static readonly (FormKey, uint)[] MatPistol = { (ResIron, 1), (ResAluminum, 1), (ResLubricant, 1), (ResPolymer, 1), (ResAdhesive, 1) };
        private static readonly (FormKey, uint)[] MatLongGun = { (ResIron, 2), (ResAluminum, 2), (ResLubricant, 1), (ResPolymer, 2), (ResAdhesive, 1) };
        private static readonly (FormKey, uint)[] MatEnergy = { (ResIron, 2), (ResAluminum, 2), (ResLubricant, 1), (ResPolymer, 2), (ResAdhesive, 1), (ResNanotubes, 1) };
        private static readonly (FormKey, uint)[] MatEnergyPistol = { (ResIron, 1), (ResAluminum, 1), (ResLubricant, 1), (ResPolymer, 1), (ResAdhesive, 1), (ResNanotubes, 1) };
        private static readonly (FormKey, uint)[] MatHeavy = { (ResIron, 4), (ResAluminum, 3), (ResLubricant, 1), (ResPolymer, 3), (ResAdhesive, 2) };
        private static readonly (FormKey, uint)[] MatHeavyEnergy = { (ResIron, 4), (ResAluminum, 3), (ResLubricant, 1), (ResPolymer, 3), (ResAdhesive, 2), (ResNanotubes, 1) };
        private static readonly (FormKey, uint)[] MatMelee = { (ResIron, 2), (ResAdhesive, 1), (ResFiber, 1) };

        // Template "None" mods per slot family.
        private static readonly FormKey GunLeg4None = S(0x319814), GunStatNone = S(0x3197CB), MeleeLeg4None = S(0x3198F3), MeleeStatNone = S(0x3197CA);
        private static readonly FormKey GunRank4Slot = S(0x3197E8), GunStatSlot = S(0x3197C9), MeleeRank4Slot = S(0x3198F2), MeleeStatSlot = S(0x3197C8);

        // ---- Armor ----
        private static readonly FormKey WbArmorCrafting = D(0x00019A);      // wb_DSM_ArmorCrafting
        private static readonly FormKey WbArmorEnhancement = D(0x00019B);   // wb_DSM_ArmorEnhancement
        private static readonly FormKey WbApparelCrafting = D(0x000063);    // wb_DSM_ApparelCrafting
        private static readonly FormKey WbApparelEnhancement = D(0x000199); // wb_DSM_ApparelEnhancement
        private static readonly FormKey WbVanillaArmor = S(0x0657FF);       // WorkbenchArmorKeyword
        private static readonly FormKey SpacesuitDesign = S(0x27CBC3);      // Skill_SpacesuitDesign
        private static readonly FormKey InnrArmor = D(0x0016F6);            // dn_DSMArmor
        private static readonly FormKey MaDsmHelmet = D(0x000507);          // ma_DSM_Helmet (helmet linings target it)
        private static readonly FormKey ApArmorQuality = S(0x11E2C1);
        private static readonly FormKey ApArmorLining = S(0x022821);
        private static readonly FormKey ApArmorRank4 = S(0x3197E8);
        private static readonly FormKey ApArmorStatUpgrade = S(0x3197EB);
        private static readonly FormKey ApBoostpack = S(0x3E612D);
        private static readonly FormKey ApSuitSpecial = D(0x000E98), ApHelmetSpecial = D(0x000E96), ApPackSpecial = D(0x000E97), ApPackNonBoostSpecial = D(0x000E99);
        private static readonly FormKey SuitSpecialOmod = D(0x000E9D);      // amod_DSM_Spacesuit_Special_ReducedSprint
        private static readonly FormKey HelmetSpecialOmod = D(0x000E9C);    // amod_DSM_Helmet_Special_DamageResist
        private static readonly FormKey PackSpecialOmod = D(0x000E9B);      // amod_DSM_Pack_Special_Oxygen
        private static readonly FormKey PackNonBoostOmod = D(0x000E9A);     // amod_DSM_Pack_Special_ExtraCapacity
        private static readonly FormKey VanillaBoostpackRandom = S(0x3E94BD); // modcol_Armor_Boostpack_Random
        private static readonly FormKey DsmBoostpackRandom = D(0x0008D9);     // modcol_DSM_Boostpack_Random
        private static readonly FormKey ArmorLeg4None = S(0x3198F0), ArmorStatNone = S(0x3197D7);

        private static readonly FormKey[] ArmorTierTags =
        {
            S(0x3A0B37), S(0x3A0B38), S(0x3A0B39), S(0x3A0B3A), S(0x03EFA1), // dn_Armor_HasQuality_1..5
            D(0x0009E2), D(0x000187), D(0x001AAD),                         // dn_Armor_HasQuality_6/7/8 (DSM; 0009E2/000187 are Q7/Q8 in TGO)
        };
        private static readonly string[] ArmorTierNames = { "Basic", "Calibrated", "Refined", "Advanced", "Superior", "Exceptional", "Unrivaled", "Relic" };

        // Fixed per-category quality values Q1..Q8 (armor blueprint 4.2/4.3): Rating Add, EM/Energy resist Add, Value MultAndAdd.
        private static readonly (float Rating, float Resist, float Value)[] SuitQuality =
            { (0, 0, 0), (16, 16, 0.25f), (32, 32, 0.5f), (48, 48, 0.75f), (60, 60, 0.825f), (72, 72, 0.9f), (80, 80, 1f), (125, 100, 2f) };
        private static readonly (float Rating, float Resist, float Value)[] HelmetPackQuality =
            { (0, 0, 0), (12, 8, 0.25f), (20, 16, 0.5f), (28, 24, 0.75f), (36, 32, 1f), (44, 40, 1.25f), (52, 48, 1.5f), (64, 60, 1.75f) };

        private enum ArmorCat { Suit, Helmet, Pack, Apparel, Headwear, Neuroamp }

        // Apparel/headwear/neuroamp share DSM's generic quality sets: (category keyword, Q1 OMOD, TiersAny).
        private static readonly Dictionary<ArmorCat, (FormKey Keyword, FormKey Q1, FormKey TiersAny)> GenericSets = new()
        {
            { ArmorCat.Apparel,  (D(0x0001A7), D(0x00018D), D(0x000E16)) }, // ma_DSM_Apparel, mod_DSM_Mk2_Apparel_Quality_1, _TiersAny
            { ArmorCat.Headwear, (D(0x0009BD), D(0x0009BF), D(0x000E18)) }, // ma_DSM_Headwear, mod_DSM_Mk2_Headwear_Quality_1, _TiersAny
            { ArmorCat.Neuroamp, (D(0x0009C9), D(0x0009C4), D(0x000E17)) }, // ma_DSM_Cyberware, mod_DSM_Mk2_Cyberware_Quality_1, _TiersAny
        };

        // Vanilla lining -> DSM twin (same effect plus DSM's target keyword). Checked name by name 2026-10-20.
        private static readonly Dictionary<FormKey, FormKey> LiningTwins = new()
        {
            { S(0x13DDE1), D(0x001842) }, // mod_Clothing_Analytical01 -> amod_DSM_Apparel_Lining_Analytical01
            { S(0x13DDE2), D(0x001843) }, // Commanding01
            { S(0x13DDE3), D(0x001844) }, // Disciplined01
            { S(0x13DDF5), D(0x001845) }, // Influential01
            { S(0x13DDF6), D(0x001846) }, // Influential02
            { S(0x0FFDBC), D(0x001847) }, // MQ206B_SanctumsBlessing01
            { S(0x13DDF7), D(0x001848) }, // Relaxed01
            { S(0x13DDF9), D(0x001849) }, // Renegade01
            { S(0x13DDFB), D(0x00184A) }, // Resilient01
            { S(0x13DDFC), D(0x00184B) }, // Resourceful01
            { S(0x13DDFD), D(0x00184C) }, // Restorative01
            { S(0x2EC4B9), D(0x00184D) }, // RI07_StealthLining01
            { S(0x13DDFE), D(0x00184E) }, // Tailored01
            { S(0x0FF7F9), D(0x00184F) }, // UC06_WeaponDesigner01
            { S(0x13DE00), D(0x001850) }, // Versatile01
            { S(0x10052B), D(0x001851) }, // mod_Neuroamp_NeuroBoost01 -> amod_DSM_Cyberware_Lining_NeuroBoost01
            { S(0x10052D), D(0x001852) }, // NeuroBoost02
            { S(0x10052F), D(0x001853) }, // NeuroBoost03
            { S(0x100531), D(0x001854) }, // NeuroCom01
            { S(0x100533), D(0x001855) }, // NeuroCom02
            { S(0x100535), D(0x001856) }, // NeuroCom03
            { S(0x100537), D(0x001857) }, // NeuroTac01
            { S(0x100539), D(0x001858) }, // NeuroTac02
            { S(0x10053B), D(0x001859) }, // NeuroTac03
        };

        // Base/Mk.II recipe level from the vanilla armor-rating band (armor blueprint 7.1): (lowest AR of the band, level).
        private static readonly (int Ar, int Level)[] SuitLevelBands = { (64, 2), (69, 4), (74, 6), (80, 8), (96, 14), (101, 16), (128, 26) };
        private static readonly (int Ar, int Level)[] HelmetLevelBands = { (32, 2), (34, 4), (37, 6), (40, 8), (48, 14), (51, 16), (64, 26) };
        private static readonly (int Ar, int Level)[] PackLevelBands = { (32, 2), (34, 4), (37, 6), (40, 8), (48, 14), (64, 26) };

        // Armor base-recipe materials (armor blueprint 6.1).
        private static readonly FormKey ResTitanium = S(0x0057C6), ResCopper = S(0x0057CF), ResCosmetic = S(0x0777F8), ResSealant = S(0x07782D),
            ResPolytextile = S(0x24577F), ResPigment = S(0x29F401), ResHelium3 = S(0x0057F5), ResZeroWire = S(0x24576E), ResSupercooledMagnet = S(0x245774), ResGold = S(0x0057D2);
        private static readonly Dictionary<ArmorCat, (FormKey, uint)[]> ArmorMaterials = new()
        {
            { ArmorCat.Suit, new[] { (ResTitanium, 2u), (ResCopper, 2u), (ResCosmetic, 2u), (ResFiber, 1u), (ResPolymer, 1u), (ResAdhesive, 3u), (ResSealant, 3u), (ResPolytextile, 3u), (ResPigment, 2u) } },
            { ArmorCat.Helmet, new[] { (ResCopper, 1u), (ResAluminum, 1u), (ResCosmetic, 1u), (ResFiber, 1u), (ResPolymer, 2u), (ResAdhesive, 2u), (ResSealant, 2u), (ResPolytextile, 1u), (ResPigment, 1u) } },
            { ArmorCat.Pack, new[] { (ResAluminum, 1u), (ResHelium3, 1u), (ResCosmetic, 1u), (ResFiber, 1u), (ResAdhesive, 2u), (ResSealant, 1u), (ResZeroWire, 3u), (ResSupercooledMagnet, 2u), (ResPolytextile, 1u), (ResPigment, 1u) } },
            { ArmorCat.Apparel, new[] { (ResCosmetic, 1u), (ResFiber, 2u), (ResPolytextile, 1u), (ResPigment, 1u) } },
            { ArmorCat.Headwear, new[] { (ResFiber, 1u), (ResPigment, 1u) } },
            { ArmorCat.Neuroamp, new[] { (ResGold, 1u), (ResZeroWire, 1u), (ResNanotubes, 1u) } },
        };

        // Mk.II recipe research gate per armor category (run on Subject).
        private static readonly Dictionary<ArmorCat, FormKey> ArmorMk2Gate = new()
        {
            { ArmorCat.Suit, D(0x001DF2) },     // cf_DSM_Mfg_EnhSpacesuitCraftOrVIP
            { ArmorCat.Helmet, D(0x001DEF) },   // cf_DSM_Mfg_EnhHelmetCraftOrVIP
            { ArmorCat.Pack, D(0x001DF1) },     // cf_DSM_Mfg_EnhPackCraftOrVIP
            { ArmorCat.Apparel, D(0x001DF0) },  // cf_DSM_Mfg_EnhApparelCraftOrVIP
            { ArmorCat.Headwear, D(0x001DED) }, // cf_DSM_Mfg_EnhHeadwearCraftOrVIP
            { ArmorCat.Neuroamp, D(0x001DF4) }, // cf_DSM_Mfg_EnhCyberwareCraftOrVIP
        };

        // Reads DarkStar_Manufacturing.esm from disk when it isn't in the load order. Its ResearchProject conditions use
        // functions Mutagen can't map yet, so that group is skipped (mutagen_architecture mandate 6); DSM mode never needs it.
        public static IStarfieldModGetter LoadDsmFromFile(string path, Mutagen.Bethesda.Plugins.Binary.Parameters.BinaryReadParameters readParams)
        {
            return StarfieldMod.CreateFromBinary(path, StarfieldRelease.Starfield, readParams, importMask: new GroupMask(true) { ResearchProjects = false });
        }

        public static void GeneratePatch(AllInOneState state)
        {
            IStarfieldModGetter targetMod = state.TargetMod!;
            StarfieldMod patchMod = state.PatchMod!;
            IStarfieldModGetter dsmMod = state.DsmMod!;
            ILinkCache<IStarfieldMod, IStarfieldModGetter> linkCache = state.Environment!.LinkCache;
            float multiplier = state.MythicMultiplier > 0 ? state.MythicMultiplier : 1.0f;

            // A target read straight from disk (not enabled in plugins.txt) is not in the environment's link cache, so its own records
            // (quality mods, level setting, projectiles) would be invisible. Add it, as the DSTGO generator does, so the patch is the same
            // whether the mod is enabled or not. Same files, nothing extra is loaded.
            var env = state.Environment!;
            if (!env.LoadOrder.ListedOrder.Any(l => l.ModKey == targetMod.ModKey))
            {
                var mods = env.LoadOrder.ListedOrder.Where(l => l.Mod != null).Select(l => (IStarfieldModGetter)l.Mod!).Append(targetMod);
                if (!mods.Any(m => m.ModKey == dsmMod.ModKey)) mods = mods.Append(dsmMod);
                linkCache = mods.ToImmutableLinkCache();
            }

            // Mk.III ammo isolation, shared with DSTGO (Mk3AmmoIsolation.cs). EditorIDs it makes are kept unique within the patch.
            var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool seeded = false;
            string UniqueId(string edid)
            {
                if (!seeded) { foreach (var r in patchMod.EnumerateMajorRecords()) if (r.EditorID != null) usedIds.Add(r.EditorID); seeded = true; }
                string id = edid;
                for (int n = 2; !usedIds.Add(id); n++) id = $"{edid}_{n}";
                return id;
            }
            // Copied part recipes get the two conditions every DSM recipe starts with (NewRecipe): GetLevel and the DarkStarDetected
            // gate, so they hide with the rest of DSM while darkstar.esm is loaded. Put first (AND): the mod's own OR groups stay as they are.
            // Level 1: no change in play; the part only matters once the Mk.III can be crafted.
            void AddDsmGate(ConstructibleObject cobj)
            {
                cobj.Conditions.Insert(0, GateCond());
                cobj.Conditions.Insert(0, LevelCond(1));
            }
            var isolation = new Mk3AmmoIsolation(targetMod, patchMod, linkCache, "mod_DSM_Mk3_", "co_DSM_Mk3_", "DSM_Mk3_", UniqueId, AddDsmGate);
            var volatileAmmo = new ModVolatileAmmo(dsmMod, patchMod, linkCache, dsm: true, UniqueId);
            state.Mk3Isolation = isolation;
            state.FinishMk3 = () => ModVolatileAmmo.FinishAll(volatileAmmo, isolation);

            Console.WriteLine("\nGenerating DarkStar Manufacturing 3.0 (DSM) patch...");

            // Bases DSM already upgrades itself: when a third-party mod overrides one of those vanilla items, don't make a second Mk.II.
            var dsmUpgradedBases = new HashSet<FormKey>();
            foreach (var cobj in dsmMod.ConstructibleObjects)
            {
                var wb = cobj.WorkbenchKeyword.FormKey;
                if (wb != WbWeaponEnhancement && wb != WbArmorEnhancement && wb != WbApparelEnhancement) continue;
                foreach (var comp in cobj.ConstructibleComponents ?? Enumerable.Empty<IConstructibleObjectComponentGetter>())
                    dsmUpgradedBases.Add(comp.Component.FormKey);
            }

            int weapons = 0, mk3s = 0, armors = 0, omods = 0, cobjs = 0, skipped = 0;

            foreach (var weapon in targetMod.Weapons)
            {
                if (!UniversalItemFilter.IsValidWeapon(weapon, linkCache)) continue;
                if (weapon.FormKey.ModKey != targetMod.ModKey && dsmUpgradedBases.Contains(weapon.FormKey)) { skipped++; continue; }
                if (UniversalItemFilter.WithType(weapon) is not { } typed) continue;
                BuildWeapon(typed, targetMod, patchMod, linkCache, multiplier, isolation, volatileAmmo, ref omods, ref cobjs, ref mk3s);
                weapons++;
            }

            foreach (var armor in targetMod.Armors)
            {
                if (!UniversalItemFilter.IsValidArmor(armor)) continue;
                ArmorCat? cat = UniversalItemFilter.GetArmorArchetype(armor) switch
                {
                    ArmorArchetype.Spacesuit => ArmorCat.Suit,
                    ArmorArchetype.Helmet => ArmorCat.Helmet,
                    ArmorArchetype.Pack => ArmorCat.Pack,
                    ArmorArchetype.Apparel => ArmorCat.Apparel,
                    ArmorArchetype.Headwear => ArmorCat.Headwear,
                    ArmorArchetype.Neuroamp => ArmorCat.Neuroamp,
                    _ => null // Accessory: DSM has no such category
                };
                if (cat == null) continue;
                if (armor.FormKey.ModKey != targetMod.ModKey && dsmUpgradedBases.Contains(armor.FormKey)) { skipped++; continue; }
                BuildArmor(armor, cat.Value, patchMod, linkCache, ref omods, ref cobjs);
                armors++;
            }

            Console.WriteLine($"  -> Synthesized {weapons} Mk.II weapons and {mk3s} Mk.III weapons.");
            Console.WriteLine($"  -> Synthesized {armors} Mk.II armor pieces.");
            Console.WriteLine($"  -> Synthesized {omods} quality OMODs and {cobjs} recipes.");
            if (skipped > 0) Console.WriteLine($"  -> Skipped {skipped} vanilla items that DSM already upgrades itself.");
        }

        // =====================================================================
        // WEAPONS
        // =====================================================================

        private static void BuildWeapon(IWeaponGetter baseWeapon, IStarfieldModGetter targetMod, StarfieldMod patchMod,
            ILinkCache<IStarfieldMod, IStarfieldModGetter> linkCache, float multiplier, Mk3AmmoIsolation isolation, ModVolatileAmmo volatileAmmo, ref int omods, ref int cobjs, ref int mk3s)
        {
            string x = baseWeapon.EditorID ?? $"Weapon_{baseWeapon.FormKey.ID:X6}";
            string name = SanitizeString(baseWeapon.Name?.String ?? x);
            bool isMelee = UniversalItemFilter.GetWeaponGroup(baseWeapon) == WeaponGroup.Melee;
            string rangedOrMelee = isMelee ? "Melee" : "Ranged";
            var wType = UniversalItemFilter.GetWeaponType(baseWeapon);
            bool isEnergy = wType == WeaponType.Laser || wType == WeaponType.Particle || wType == WeaponType.EM;
            bool isLauncher = baseWeapon.HasKeyword(KwExplosive) || UniversalItemFilter.GetWeaponClass(baseWeapon, linkCache) == WeaponClass.Launcher;
            bool getsMk3 = !isMelee && (baseWeapon.HasKeyword(KwBallistic) || isLauncher);
            string archetype = WeaponDpsEstimator.GetQualityArchetype(baseWeapon, linkCache);
            int anchor = FindLevelAnchor(baseWeapon, linkCache);
            FormKey reticleOmod = PickReticleOmod(baseWeapon, isMelee);

            // --- Mk.II ---
            var kwMk2 = NewModAssociationKeyword(patchMod, $"ma_{x}_Quality_MkII");
            var mk2 = patchMod.Weapons.DuplicateInAsNewRecord(baseWeapon);
            mk2.EditorID = $"DSM_Mk2_{x}";
            ApplyCommonWeaponEdits(mk2, name + " Mk.II", isMelee, kwMk2.FormKey);
            AmmoLists.Correct(mk2, false, targetMod, linkCache, volatileAmmo);
            ApplyWeaponAppr(mk2, isMelee, addPca: wType == WeaponType.Laser || wType == WeaponType.Particle);
            if (isMelee) mk2.AttackDamage = MathF.Round(baseWeapon.AttackDamage * 2.5f, MidpointRounding.AwayFromZero);
            else if (baseWeapon.AmmoCapacity > 0) mk2.AmmoCapacity = (uint)MathF.Round(baseWeapon.AmmoCapacity * 1.5f, MidpointRounding.AwayFromZero);

            // The quality numbers are worked out once from the Mk.II and shared with the Mk.III, as in DSM.
            float q6 = WeaponQ6(mk2, linkCache, multiplier);
            float[] mult = BuildMultiplierLadder(q6);

            var mk2Quality = BuildWeaponQualitySet(patchMod, mk2, x, "Mk2", "Mk.II", kwMk2.FormKey, mult, archetype, isLauncher, isMelee, isMk3: false, ref omods);
            int[] mk2Levels = WeaponTierLevels(anchor, mk3: false);
            var mk2TiersAny = BuildWeaponTiersAny(patchMod, x, "Mk2", "Mk.II", mk2Quality, mk2Levels);
            omods++;
            RebuildWeaponTemplate(mk2, mk2TiersAny.FormKey, reticleOmod, isMelee, linkCache);

            // Recipes: base weapon, Mk.II, quality.
            var baseCobj = NewRecipe(patchMod, $"co_DSM_Weap_{rangedOrMelee}_{x}_Base", "", baseWeapon.FormKey, WbWeaponCrafting, anchor + 15);
            AddComponents(baseCobj, WeaponMaterials(isMelee, isLauncher, isEnergy, archetype));
            baseCobj.RecipeFilters!.Add(RecipeChem.ToLink<IKeywordGetter>());
            baseCobj.Conditions.Add(ResearchCond(isMelee ? ResearchBlades1 : ResearchInternals1));
            cobjs++;

            var mk2Cobj = NewRecipe(patchMod, $"co_DSM_Weap_{rangedOrMelee}_{x}_MkII", $"{name} Mk.II - WARNING: Will consume original", mk2.FormKey, WbWeaponEnhancement, Math.Max(1, anchor - 10));
            AddComponents(mk2Cobj, new[] { (baseWeapon.FormKey, 1u) });
            mk2Cobj.RecipeFilters!.Add(RecipeChem.ToLink<IKeywordGetter>());
            mk2Cobj.InstantiationFilterKeyword.SetTo(ForceQuality01);
            mk2Cobj.Conditions.Add(ConditionFormCond(EnhWeaponCraftOrVip, Condition.RunOnType.Subject));
            cobjs++;

            cobjs += BuildWeaponQualityRecipes(patchMod, x, "MkII", "Mk.II", mk2Quality, mk2Levels, isMelee);

            if (!getsMk3) return;

            // --- Mk.III (ballistic guns and launchers) ---
            var kwMk3 = NewModAssociationKeyword(patchMod, $"ma_{x}_Quality_MkIII");
            var mk3 = patchMod.Weapons.DuplicateInAsNewRecord(baseWeapon);
            mk3.EditorID = $"DSM_Mk3_{x}";
            ApplyCommonWeaponEdits(mk3, name + " Mk.III", isMelee, kwMk3.FormKey);
            AmmoLists.Correct(mk3, true, targetMod, linkCache, volatileAmmo);
            ApplyWeaponAppr(mk3, isMelee, addPca: true);
            mk3.Keywords!.RemoveAll(k => k.FormKey == KwBallistic);
            if (!mk3.Keywords.Any(k => k.FormKey == KwParticleBeam)) mk3.Keywords.Add(KwParticleBeam.ToLink<IKeywordGetter>());

            // Stats: damage and magazine = 2 x Mk.II - base; dtEnergy = half the physical damage, rounded down.
            mk3.AttackDamage = 2f * mk2.AttackDamage - baseWeapon.AttackDamage;
            if (baseWeapon.AmmoCapacity > 0) mk3.AmmoCapacity = (uint)Math.Max(1, 2 * (int)mk2.AmmoCapacity - (int)baseWeapon.AmmoCapacity);
            uint energy = (uint)Math.Floor(mk3.AttackDamage * 0.5f);
            var existingEnergy = mk3.DamageTypes?.FirstOrDefault(d => d.DamageType.FormKey == DtEnergy);
            if (existingEnergy != null) existingEnergy.Value = Math.Max(existingEnergy.Value, energy);
            else if (energy > 0)
            {
                mk3.DamageTypes ??= new ExtendedList<WeaponDamageType>();
                var dt = new WeaponDamageType { Value = energy };
                dt.DamageType.SetTo(DtEnergy);
                mk3.DamageTypes.Add(dt);
            }

            // Ammo: DSM Volatile ammo and its Vile list when DSM knows the caliber; a mod's own caliber gets a Volatile version of its own.
            bool ownVolatile = false;
            if (!baseWeapon.AmmoType.IsNull && VolatileAmmoByBaseAmmo.TryGetValue(baseWeapon.AmmoType.FormKey, out var vol))
            {
                mk3.AmmoType.SetTo(vol.VolatileAmmo);
                FormKey vileList = vol.DefaultVileList;
                // The weapon's own Vile list, when it really hands out this ammo (darkstar.esm's Pacifier one doesn't)
                if (mk3.AmmoList is { IsNull: false } && VileListByVanillaList.TryGetValue(mk3.AmmoList.FormKey, out var exact) && AmmoLists.HandsOutOnly(exact, vol.VolatileAmmo, linkCache)) vileList = exact;
                if (mk3.AmmoList == null) mk3.AmmoList = new FormLinkNullable<ILeveledItemGetter>();
                mk3.AmmoList.SetTo(vileList);
            }
            else if (!isEnergy) ownVolatile = volatileAmmo.Want(mk3); // never a particle launcher, as in DSTGO

            // Particle projectile by type. DSM also puts it on its 2 launchers; we don't (decision 22, changed 2026-10-22;
            // bug report #32): it has no explosion, so launchers keep the base weapon's own rocket while still loading Volatile ammo.
            if (!isLauncher)
            {
                if (mk3.OverrideProjectile == null) mk3.OverrideProjectile = new FormLinkNullable<IProjectileGetter>();
                if (baseWeapon.HasKeyword(KwShotgun)) mk3.OverrideProjectile.SetTo(ProjParticleShotgun);
                else if (UniversalItemFilter.GetWeaponGroup(baseWeapon) == WeaponGroup.Pistol) mk3.OverrideProjectile.SetTo(ProjParticlePistol);
                else mk3.OverrideProjectile.SetTo(ProjParticleRifle);
            }

            var mk3Quality = BuildWeaponQualitySet(patchMod, mk3, x, "Mk3", "Mk.III", kwMk3.FormKey, mult, archetype, isLauncher, isMelee, isMk3: true, ref omods);
            int[] mk3Levels = WeaponTierLevels(anchor, mk3: true);
            var mk3TiersAny = BuildWeaponTiersAny(patchMod, x, "Mk3", "Mk.III", mk3Quality, mk3Levels);
            omods++;
            RebuildWeaponTemplate(mk3, mk3TiersAny.FormKey, reticleOmod, isMelee, linkCache);
            var (isoOmods, isoCobjs) = isolation.Isolate(baseWeapon, mk3, ownVolatile);
            omods += isoOmods;
            cobjs += isoCobjs;

            var mk3Cobj = NewRecipe(patchMod, $"co_DSM_Weap_{rangedOrMelee}_{x}_MkIII", $"{name} Mk.III - WARNING: Will consume Mk.II item", mk3.FormKey, WbWeaponVileCrafting, Math.Max(1, anchor - 5));
            AddComponents(mk3Cobj, new[] { (mk2.FormKey, 1u), (WeaponParticleCore, 1u) });
            mk3Cobj.RecipeFilters!.Add(RecipeChem.ToLink<IKeywordGetter>());
            mk3Cobj.InstantiationFilterKeyword.SetTo(ForceQuality01);
            mk3Cobj.Conditions.Add(ConditionFormCond(VileCraftOrVip, Condition.RunOnType.Subject));
            cobjs++;

            cobjs += BuildWeaponQualityRecipes(patchMod, x, "MkIII", "Mk.III", mk3Quality, mk3Levels, isMelee);
            mk3s++;
        }

        private static void ApplyCommonWeaponEdits(Weapon weap, string name, bool isMelee, FormKey ownQualityKeyword)
        {
            weap.Name = name;
            weap.Description = "";
            if (weap.InstanceNaming == null) weap.InstanceNaming = new FormLinkNullable<IInstanceNamingRulesGetter>();
            weap.InstanceNaming.SetTo(isMelee ? InnrMelee : InnrGun);
            weap.ReticleType = Weapon.ReticleTypeEnum.None;

            if (weap.Components != null)
            {
                for (int i = weap.Components.Count - 1; i >= 0; i--)
                    if (weap.Components[i] is QualityUpgradeComponent) weap.Components.RemoveAt(i);
            }

            weap.Keywords ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
            weap.Keywords.RemoveAll(k => ReticleOmodByVanillaKeyword.ContainsKey(k.FormKey));
            foreach (var kw in new[] { ownQualityKeyword, MaWeaponReticle, isMelee ? MaMeleeLegendary : MaRangedLegendary, DsmItemMarker })
                if (!weap.Keywords.Any(k => k.FormKey == kw)) weap.Keywords.Add(kw.ToLink<IKeywordGetter>());
        }

        // Base APPR list minus vanilla legendary 1-3 and the iron/laser sight slots, then DSM's slots appended in DSM's order.
        // Melee keeps its own rank-4 and stat-upgrade slots (DSM's melee Mk.II swap them for the gun ones; bug fixed).
        private static void ApplyWeaponAppr(Weapon weap, bool isMelee, bool addPca)
        {
            weap.AttachParentSlots ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
            weap.AttachParentSlots.RemoveAll(s => VanillaLegendarySlots.Contains(s.FormKey) || SightSlots.Contains(s.FormKey));
            var add = new List<FormKey>();
            if (addPca) add.Add(ApWeaponPca);
            add.AddRange(new[] { ApWeaponQuality, ApWeaponReticle, ApLegendary1, ApLegendary2, ApLegendary3 });
            add.Add(isMelee ? MeleeRank4Slot : GunRank4Slot);
            add.Add(isMelee ? MeleeStatSlot : GunStatSlot);
            foreach (var fk in add)
                if (!weap.AttachParentSlots.Any(s => s.FormKey == fk)) weap.AttachParentSlots.Add(fk.ToLink<IKeywordGetter>());
        }

        // One template only (DSM): the base's default template, its vanilla quality include swapped for the Mk's own TiersAny,
        // plus a DSM reticle OMOD. No Crafted or Mythic template and no legendary blanks (decision 19).
        private static void RebuildWeaponTemplate(Weapon weap, FormKey tiersAny, FormKey reticleOmod, bool isMelee, ILinkCache linkCache)
        {
            weap.ObjectTemplates ??= new ExtendedList<ObjectTemplate<Weapon.Property>>();
            var keep = weap.ObjectTemplates.FirstOrDefault(t => t.Default) ?? weap.ObjectTemplates.FirstOrDefault();
            if (keep == null)
            {
                keep = new ObjectTemplate<Weapon.Property>
                {
                    Name = "Fallback", IsEditorOnly = true, Default = true, AddonIndex = -1,
                    Includes = new ExtendedList<ObjectTemplateInclude>(),
                    Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>>()
                };
            }
            weap.ObjectTemplates.Clear();
            weap.ObjectTemplates.Add(keep);

            for (int i = keep.Includes.Count - 1; i >= 0; i--)
            {
                if (linkCache.TryResolve<IAObjectModificationGetter>(keep.Includes[i].Mod.FormKey, out var omod) &&
                    (omod.EditorID?.Contains("Quality", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    keep.Includes.RemoveAt(i);
                }
            }

            // Make sure the rank-4 and stat-upgrade "None" mods for the weapon's own slot family are there.
            var leg4None = isMelee ? MeleeLeg4None : GunLeg4None;
            var statNone = isMelee ? MeleeStatNone : GunStatNone;
            var wrongFamily = isMelee ? new[] { GunLeg4None, GunStatNone } : new[] { MeleeLeg4None, MeleeStatNone };
            keep.Includes.RemoveAll(inc => wrongFamily.Contains(inc.Mod.FormKey));
            foreach (var fk in new[] { leg4None, statNone, tiersAny, reticleOmod })
                if (!keep.Includes.Any(inc => inc.Mod.FormKey == fk))
                    keep.Includes.Add(new ObjectTemplateInclude { Mod = new FormLink<IAObjectModificationGetter>(fk), DontUseAll = true });
        }

        private static List<WeaponModification> BuildWeaponQualitySet(StarfieldMod patchMod, Weapon mk, string x, string mkTag, string mkLabel,
            FormKey targetKeyword, float[] mult, string archetype, bool isLauncher, bool isMelee, bool isMk3, ref int omods)
        {
            float[] valueScale = ValueScale.TryGetValue(isMelee ? "Melee" : archetype, out var vs) ? vs : ValueScale["Rifle"];

            // Which damage types get scaled: only the ones the weapon really has (Mk.III: physical + energy).
            bool scalePhysical = mk.AttackDamage > 0;
            var scaledTypes = new List<FormKey>();
            foreach (var dt in mk.DamageTypes ?? Enumerable.Empty<WeaponDamageType>())
                if (dt.Value > 1 && !scaledTypes.Contains(dt.DamageType.FormKey)) scaledTypes.Add(dt.DamageType.FormKey);
            if (isMk3 && !scaledTypes.Contains(DtEnergy)) scaledTypes.Add(DtEnergy);

            var set = new List<WeaponModification>();
            for (int q = 1; q <= 8; q++)
            {
                var omod = new WeaponModification(patchMod.GetNextFormKey(), StarfieldRelease.Starfield)
                {
                    EditorID = $"mod_DSM_{mkTag}_Weapon_{x}_Quality_{q}",
                    Name = $"{mkLabel} {WeaponTierNames[q - 1]}",
                    Description = $"{mkLabel} {WeaponTierNames[q - 1]}",
                    Model = new Model { LightLayer = Light.LightLayer.Default }
                };
                omod.AttachPoint.SetTo(ApWeaponQuality);
                omod.TargetOmodKeywords ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
                omod.TargetOmodKeywords.Add(targetKeyword.ToLink<IKeywordGetter>());

                if (q >= 2) // Q1 has no properties at all (DSM)
                {
                    var fn = isLauncher ? ObjectModProperty.FloatFunctionType.Add : ObjectModProperty.FloatFunctionType.MultAndAdd;
                    float amount = isLauncher ? LauncherFlatDamage[q - 2] : mult[q - 1];
                    if (scalePhysical || isLauncher)
                        omod.Properties.Add(new ObjectModFloatProperty<Weapon.Property> { Property = Weapon.Property.AttackDamage, FunctionType = fn, Value = amount });
                    foreach (var dtKey in scaledTypes)
                    {
                        var p = new ObjectModFormLinkFloatProperty<Weapon.Property> { Property = Weapon.Property.DamageTypeValue, FunctionType = fn, Value = amount };
                        p.Record.SetTo(dtKey);
                        omod.Properties.Add(p);
                    }
                    omod.Properties.Add(new ObjectModFloatProperty<Weapon.Property> { Property = Weapon.Property.Value, FunctionType = ObjectModProperty.FloatFunctionType.MultAndAdd, Value = valueScale[q - 2] });
                    var tag = new ObjectModFormLinkIntProperty<Weapon.Property> { Property = Weapon.Property.Keyword, FunctionType = ObjectModProperty.FormLinkFunctionType.Add, Value = 0 };
                    tag.Record.SetTo(WeaponTierTags[q - 1]);
                    omod.Properties.Add(tag);
                    if (q == 8)
                        omod.Properties.Add(new ObjectModFloatProperty<Weapon.Property> { Property = Weapon.Property.Weight, FunctionType = ObjectModProperty.FloatFunctionType.Set, Value = 0f });
                }

                patchMod.ObjectModifications.Add(omod);
                set.Add(omod);
                omods++;
            }
            return set;
        }

        private static WeaponModification BuildWeaponTiersAny(StarfieldMod patchMod, string x, string mkTag, string mkLabel, List<WeaponModification> set, int[] levels)
        {
            var any = new WeaponModification(patchMod.GetNextFormKey(), StarfieldRelease.Starfield)
            {
                EditorID = $"mod_DSM_{mkTag}_Weapon_{x}_Quality_TiersAny",
                Name = $"{mkLabel} Tiers Any",
                Description = $"{mkLabel} Quality Tiers Any",
                Model = new Model { LightLayer = Light.LightLayer.Default },
                MajorRecordFlagsRaw = 128
            };
            var hide = new ObjectModFormLinkIntProperty<Weapon.Property> { Property = Weapon.Property.Keyword, FunctionType = ObjectModProperty.FormLinkFunctionType.Add, Value = 0 };
            hide.Record.SetTo(DontShowInUi);
            any.Properties.Add(hide);
            for (int q = 1; q <= 8; q++)
                any.Includes.Add(new ObjectModInclude { Mod = new FormLink<IAObjectModificationGetter>(set[q - 1].FormKey), MinimumLevel = ClampLevel(levels[q - 1]), DoNotUseAll = true });
            patchMod.ObjectModifications.Add(any);
            return any;
        }

        private static int BuildWeaponQualityRecipes(StarfieldMod patchMod, string x, string mkTag, string mkLabel, List<WeaponModification> set, int[] levels, bool isMelee)
        {
            for (int q = 1; q <= 8; q++)
            {
                var cobj = NewRecipe(patchMod, $"co_qmod_Weap_{x}_{mkTag}_Quality_{q}", $"{mkLabel} {WeaponTierNames[q - 1]}", set[q - 1].FormKey, WbVanillaWeapon, q == 1 ? 1 : levels[q - 1]);
                cobj.Name = cobj.Description?.String; // every quality recipe in darkstar.esm and DSM has FULL = its DESC
                cobj.MenuSortOrder = q;
                cobj.RecipeFilters!.Add((isMelee ? RecipeMeleeModQuality : RecipeGunModQuality).ToLink<IKeywordGetter>());
                AddQualityCostAndGates(cobj, q);
            }
            return 8;
        }

        // Q2-Q5 = fixed fractions of Q6; Q7 = Q6 + 1.025 x (Q6 - Q5); Q8 = Q7 + 1.03 x (Q7 - Q6). Index 0 = Q1 (unused).
        private static float[] BuildMultiplierLadder(float q6)
        {
            var m = new float[8];
            for (int i = 0; i < 4; i++) m[i + 1] = LowTierFractions[i] * q6;
            m[5] = q6;
            m[6] = m[5] + 1.025f * (m[5] - m[4]);
            m[7] = m[6] + 1.03f * (m[6] - m[5]);
            for (int i = 1; i < 8; i++) m[i] = MathF.Round(m[i], 4);
            return m;
        }

        private static float WeaponQ6(IWeaponGetter mk2, ILinkCache linkCache, float multiplier)
        {
            string key = WeaponDpsEstimator.GetCurveKey(mk2, linkCache);
            var c = Q6Curve.TryGetValue(key, out var cc) ? cc : Q6Curve[key.StartsWith("Melee") ? "Melee_Standard" : "Rifle"];
            float metric = WeaponDpsEstimator.QualityMetric(mk2, linkCache);
            return WeaponDpsEstimator.QualityQ6(metric, c.A, c.B, multiplier, c.Floor, c.Ceiling);
        }

        // Levels per tier (TiersAny MinimumLevel and quality recipe level). Mk.II: 0, L, L+10, L+20, L+30, L+40, L+55, L+85. Mk.III: +5 (Q1 = L-5).
        private static int[] WeaponTierLevels(int anchor, bool mk3)
        {
            int[] steps = { 0, 10, 20, 30, 40, 55, 85 };
            var levels = new int[8];
            levels[0] = mk3 ? Math.Max(0, anchor - 5) : 0;
            for (int q = 2; q <= 8; q++) levels[q - 1] = anchor + steps[q - 2] + (mk3 ? 5 : 0);
            return levels;
        }

        // Anchor L = the Quality_2 level of the base's vanilla quality TiersAny + 5; 20 when there is none (DSM's own default).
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

        private static FormKey PickReticleOmod(IWeaponGetter weapon, bool isMelee)
        {
            foreach (var kw in weapon.Keywords ?? Enumerable.Empty<IFormLinkGetter<IKeywordGetter>>())
                if (ReticleOmodByVanillaKeyword.TryGetValue(kw.FormKey, out var omod)) return omod;
            return isMelee ? ReticleUnarmed : ReticleRifle;
        }

        private static (FormKey, uint)[] WeaponMaterials(bool isMelee, bool isLauncher, bool isEnergy, string archetype)
        {
            if (isMelee) return MatMelee;
            if (archetype == "Heavy" && !isLauncher) return isEnergy ? MatHeavyEnergy : MatHeavy;
            if (archetype == "Pistol") return isEnergy ? MatEnergyPistol : MatPistol;
            return isEnergy ? MatEnergy : MatLongGun;
        }

        // =====================================================================
        // ARMOR
        // =====================================================================

        private static void BuildArmor(IArmorGetter baseArmor, ArmorCat cat, StarfieldMod patchMod, ILinkCache linkCache,
            ref int omods, ref int cobjs)
        {
            string edid = baseArmor.EditorID ?? $"Armor_{baseArmor.FormKey.ID:X6}";
            string core = Program.GetCoreItemName(edid);
            string catWord = cat switch
            {
                ArmorCat.Suit => "Spacesuit", ArmorCat.Helmet => "Helmet", ArmorCat.Pack => "Pack",
                ArmorCat.Apparel => "Apparel", ArmorCat.Headwear => "Headwear", _ => "Cyberware"
            };
            string omodCatWord = cat switch
            {
                ArmorCat.Suit => "Spacesuit", ArmorCat.Helmet => "Helmet", ArmorCat.Pack => "Backpack",
                ArmorCat.Apparel => "Apparel", ArmorCat.Headwear => "Headwear", _ => "Cyberware"
            };
            bool statArmor = cat == ArmorCat.Suit || cat == ArmorCat.Helmet || cat == ArmorCat.Pack;
            string baseName = SanitizeString(baseArmor.Name?.String ?? edid);
            string mk2Name = cat == ArmorCat.Pack && !baseName.Contains("Pack", StringComparison.OrdinalIgnoreCase) ? $"{baseName} Pack Mk.II" : $"{baseName} Mk.II";
            int level = statArmor ? ArmorLevel(cat, baseArmor.ArmorRating) : 1;

            // --- Mk.II record ---
            var mk2 = patchMod.Armors.DuplicateInAsNewRecord(baseArmor);
            // Vanilla neuroamps are Clothes_Neuroamp_*, so the slot word already says Neuroamp (DSM: DSM_Mk2_Cyberware_Neuroamp_NeuroBoost01)
            string mk2Core = cat == ArmorCat.Neuroamp && core.StartsWith("Neuroamp_", StringComparison.OrdinalIgnoreCase) && core.Length > "Neuroamp_".Length
                ? core.Substring("Neuroamp_".Length) : core;
            mk2.EditorID = $"DSM_Mk2_{(cat == ArmorCat.Neuroamp ? "Cyberware_Neuroamp" : catWord)}_{mk2Core}";
            mk2.Name = mk2Name;
            mk2.Description = "";
            if (mk2.InstanceNaming == null) mk2.InstanceNaming = new FormLinkNullable<IInstanceNamingRulesGetter>();
            mk2.InstanceNaming.SetTo(InnrArmor);
            // Bounds stay the base's, copied by DuplicateInAsNewRecord (decision 8; DSM zeroes them).
            if (cat == ArmorCat.Helmet) mk2.ArmorRating = (ushort)Math.Min(ushort.MaxValue, baseArmor.ArmorRating + 2); // decision 11

            mk2.Keywords ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
            var addKeywords = new List<FormKey> { DsmItemMarker };
            Keyword? setKeyword = null;
            if (statArmor)
            {
                setKeyword = NewModAssociationKeyword(patchMod, $"ma_{catWord}{core.Replace("_", "")}Enhanced_Quality");
                addKeywords.Add(setKeyword.FormKey);
                if (cat == ArmorCat.Helmet) addKeywords.Add(MaDsmHelmet);
            }
            else addKeywords.Add(GenericSets[cat].Keyword);
            foreach (var kw in addKeywords)
                if (!mk2.Keywords.Any(k => k.FormKey == kw)) mk2.Keywords.Add(kw.ToLink<IKeywordGetter>());

            ApplyArmorAppr(mk2, cat);

            // --- Quality (own set for suit/helmet/pack; DSM's shared set for the rest) ---
            int[] ladder = ArmorQualityLadder(cat, level);
            FormKey q1, tiersAny;
            List<ArmorModification>? ownSet = null;
            if (statArmor)
            {
                ownSet = BuildArmorQualitySet(patchMod, catWord, omodCatWord, core, setKeyword!.FormKey, cat == ArmorCat.Suit ? SuitQuality : HelmetPackQuality, ref omods);
                var any = new ArmorModification(patchMod.GetNextFormKey(), StarfieldRelease.Starfield)
                {
                    EditorID = $"mod_DSM_Mk2_{catWord}_{core}_Quality_TiersAny",
                    Name = $"Mk.II {omodCatWord} Quality Any",
                    Description = $"Mk.II {omodCatWord} Quality Any",
                    Model = new Model { LightLayer = Light.LightLayer.Default },
                    MajorRecordFlagsRaw = 128
                };
                for (int q = 1; q <= 8; q++)
                    any.Includes.Add(new ObjectModInclude { Mod = new FormLink<IAObjectModificationGetter>(ownSet[q - 1].FormKey), MinimumLevel = ClampLevel(ladder[q - 1]), DoNotUseAll = true });
                patchMod.ObjectModifications.Add(any);
                omods++;
                q1 = ownSet[0].FormKey;
                tiersAny = any.FormKey;
            }
            else
            {
                q1 = GenericSets[cat].Q1;
                tiersAny = GenericSets[cat].TiersAny;
            }

            RebuildArmorTemplates(mk2, cat, q1, tiersAny, linkCache);

            // --- Recipes ---
            bool baseRecipeShowsName = cat != ArmorCat.Suit && cat != ArmorCat.Pack;
            var baseCobj = NewRecipe(patchMod, $"co_DSM_{catWord}_{core}_Base", baseRecipeShowsName ? baseName : "", baseArmor.FormKey, statArmor ? WbArmorCrafting : WbApparelCrafting, level);
            AddComponents(baseCobj, ArmorMaterials[cat]);
            baseCobj.RecipeFilters!.Add(RecipeChem.ToLink<IKeywordGetter>());
            if (statArmor)
            {
                baseCobj.Conditions.Add(HasPerkCond(SpacesuitDesign));
                baseCobj.RequiredPerks ??= new ExtendedList<ConstructibleRequiredPerk>();
                var perk = new ConstructibleRequiredPerk { Rank = 1 };
                perk.Perk.SetTo(SpacesuitDesign);
                baseCobj.RequiredPerks.Add(perk);
            }
            cobjs++;

            var mk2Cobj = NewRecipe(patchMod, $"co_DSM_{catWord}_{core}_MkII", $"{mk2Name}\r\n\r\nWARNING: Will consume original", mk2.FormKey, statArmor ? WbArmorEnhancement : WbApparelEnhancement, level);
            AddComponents(mk2Cobj, new[] { (baseArmor.FormKey, 1u) });
            mk2Cobj.RecipeFilters!.Add(RecipeChem.ToLink<IKeywordGetter>());
            mk2Cobj.InstantiationFilterKeyword.SetTo(ForceQuality01);
            mk2Cobj.Conditions.Add(ConditionFormCond(ArmorMk2Gate[cat], Condition.RunOnType.Subject));
            cobjs++;

            if (ownSet != null)
            {
                for (int q = 1; q <= 8; q++)
                {
                    var cobj = NewRecipe(patchMod, $"co_qmod_{catWord}_{core}_MkII_Quality_{q}", ownSet[q - 1].Name?.String ?? "", ownSet[q - 1].FormKey, WbVanillaArmor, ladder[q - 1]);
                    cobj.Name = cobj.Description?.String; // every quality recipe in darkstar.esm and DSM has FULL = its DESC
                    cobj.MenuSortOrder = q;
                    AddQualityCostAndGates(cobj, q);
                    cobjs++;
                }
            }
        }

        private static List<ArmorModification> BuildArmorQualitySet(StarfieldMod patchMod, string catWord, string omodCatWord, string core, FormKey targetKeyword,
            (float Rating, float Resist, float Value)[] table, ref int omods)
        {
            var set = new List<ArmorModification>();
            for (int q = 1; q <= 8; q++)
            {
                var omod = new ArmorModification(patchMod.GetNextFormKey(), StarfieldRelease.Starfield)
                {
                    EditorID = $"mod_DSM_Mk2_{catWord}_{core}_Quality_{q}",
                    Name = $"Mk.II {ArmorTierNames[q - 1]} {omodCatWord}",
                    Description = $"Mk.II {ArmorTierNames[q - 1]} {omodCatWord}",
                    Model = new Model { LightLayer = Light.LightLayer.Default }
                };
                omod.AttachPoint.SetTo(ApArmorQuality);
                omod.TargetOmodKeywords ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
                omod.TargetOmodKeywords.Add(targetKeyword.ToLink<IKeywordGetter>());

                // Same property order as DSM: Weight, Value, Rating, Keyword, resist EM, resist Energy.
                if (q == 6) omod.Properties.Add(new ObjectModFloatProperty<Armor.Property> { Property = Armor.Property.Weight, FunctionType = ObjectModProperty.FloatFunctionType.MultAndAdd, Value = -0.5f });
                if (q == 8) omod.Properties.Add(new ObjectModFloatProperty<Armor.Property> { Property = Armor.Property.Weight, FunctionType = ObjectModProperty.FloatFunctionType.Set, Value = 0f });
                var t = table[q - 1];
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

                patchMod.ObjectModifications.Add(omod);
                set.Add(omod);
                omods++;
            }
            return set;
        }

        private static void ApplyArmorAppr(Armor armor, ArmorCat cat)
        {
            armor.AttachParentSlots ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
            armor.AttachParentSlots.RemoveAll(s => VanillaLegendarySlots.Contains(s.FormKey));
            bool hasBoostpack = armor.AttachParentSlots.Any(s => s.FormKey == ApBoostpack);

            var add = new List<FormKey> { ApArmorQuality, ApArmorRank4, ApArmorStatUpgrade, ApLegendary1, ApLegendary2, ApLegendary3 };
            switch (cat)
            {
                case ArmorCat.Suit: add.Add(ApSuitSpecial); break;
                case ArmorCat.Helmet: add.Add(ApHelmetSpecial); add.Add(ApArmorLining); break;
                case ArmorCat.Pack: add.Add(ApPackSpecial); if (!hasBoostpack) add.Add(ApPackNonBoostSpecial); break;
                case ArmorCat.Headwear: add.Add(ApArmorLining); break;
            }
            foreach (var fk in add)
                if (!armor.AttachParentSlots.Any(s => s.FormKey == fk)) armor.AttachParentSlots.Add(fk.ToLink<IKeywordGetter>());
        }

        // Template 1 = the base's first template with DSM's include edits; template 2 = "Crafted" (IFK + Q1). Only these two (DSM bug fixed).
        private static void RebuildArmorTemplates(Armor armor, ArmorCat cat, FormKey q1, FormKey tiersAny, ILinkCache linkCache)
        {
            armor.ObjectTemplates ??= new ExtendedList<ObjectTemplate<Armor.Property>>();
            var keep = armor.ObjectTemplates.FirstOrDefault();
            if (keep == null)
            {
                keep = new ObjectTemplate<Armor.Property>
                {
                    Name = "Default", IsEditorOnly = true, Default = true, AddonIndex = -1,
                    Includes = new ExtendedList<ObjectTemplateInclude>(),
                    Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>>()
                };
            }
            armor.ObjectTemplates.Clear();
            armor.ObjectTemplates.Add(keep);

            for (int i = keep.Includes.Count - 1; i >= 0; i--)
            {
                var inc = keep.Includes[i];
                if (LiningTwins.TryGetValue(inc.Mod.FormKey, out var twin)) { inc.Mod.SetTo(twin); continue; }
                if (inc.Mod.FormKey == VanillaBoostpackRandom) { inc.Mod.SetTo(DsmBoostpackRandom); continue; }
                if (linkCache.TryResolve<IAObjectModificationGetter>(inc.Mod.FormKey, out var omod) &&
                    (omod.EditorID?.Contains("Quality", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    keep.Includes.RemoveAt(i);
                }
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
                default: add.Add(ArmorLeg4None); add.Add(ArmorStatNone); break;
            }
            foreach (var fk in add)
                if (!keep.Includes.Any(inc => inc.Mod.FormKey == fk))
                    keep.Includes.Add(new ObjectTemplateInclude { Mod = new FormLink<IAObjectModificationGetter>(fk), DontUseAll = true });

            var crafted = new ObjectTemplate<Armor.Property>
            {
                Name = "Crafted", IsEditorOnly = true, Default = false, AddonIndex = 0,
                Includes = new ExtendedList<ObjectTemplateInclude> { new ObjectTemplateInclude { Mod = new FormLink<IAObjectModificationGetter>(q1), DontUseAll = true } },
                Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { ForceQuality01.ToLink<IKeywordGetter>() }
            };
            armor.ObjectTemplates.Add(crafted);
        }

        private static int ArmorLevel(ArmorCat cat, int ar)
        {
            var bands = cat switch { ArmorCat.Suit => SuitLevelBands, ArmorCat.Helmet => HelmetLevelBands, _ => PackLevelBands };
            int level = 1;
            foreach (var band in bands)
                if (ar >= band.Ar) level = band.Level;
            return level;
        }

        // Quality recipe ladder (and TiersAny levels) Q1..Q8 (armor blueprint 7.2).
        private static int[] ArmorQualityLadder(ArmorCat cat, int level)
        {
            switch (cat)
            {
                case ArmorCat.Apparel: return new[] { 1, 20, 30, 40, 50, 60, 75, 105 };
                case ArmorCat.Headwear: return new[] { 1, 10, 20, 30, 40, 50, 65, 95 };
                case ArmorCat.Neuroamp: return new[] { 1, 15, 25, 35, 45, 55, 70, 100 };
            }
            if (level <= 1) return new[] { 1, 8, 14, 20, 26, 32, 47, 77 };
            return new[] { 1, level + 10, level + 16, level + 22, level + 28, level + 34, level + 49, level + 79 };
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

        // Every DSM recipe starts with GetLevel and the DarkStarDetected gate, both run on the player.
        private static ConstructibleObject NewRecipe(StarfieldMod patchMod, string edid, string description, FormKey created, FormKey bench, int level)
        {
            var cobj = patchMod.ConstructibleObjects.AddNew(edid);
            cobj.Description = description;
            cobj.LearnMethod = ConstructibleObject.LearnMethodEnum.DefaultOrConditions;
            cobj.CreatedObject.SetTo(created);
            cobj.WorkbenchKeyword.SetTo(bench);
            cobj.AmountProduced = 1;
            cobj.ConstructibleComponents = new ExtendedList<ConstructibleObjectComponent>();
            if (cobj.RecipeFilters == null) cobj.RecipeFilters = new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
            cobj.Conditions.Clear();
            cobj.Conditions.Add(LevelCond(level));
            cobj.Conditions.Add(GateCond());
            return cobj;
        }

        // Quality recipe cost: Q1 free, Qn = Quantum Harness x n. Q7/Q8 add the research gate and Special Projects rank 3/4.
        private static void AddQualityCostAndGates(ConstructibleObject cobj, int q)
        {
            if (q >= 2) AddComponents(cobj, new[] { (QuantumHarness, (uint)q) });
            if (q < 7) return;
            cobj.Conditions.Add(ConditionFormCond(q == 7 ? Qual7OrVip : Qual8OrVip, Condition.RunOnType.Reference));
            cobj.RequiredPerks ??= new ExtendedList<ConstructibleRequiredPerk>();
            var perk = new ConstructibleRequiredPerk { Rank = q == 7 ? 3u : 4u };
            perk.Perk.SetTo(SpecialProjects);
            cobj.RequiredPerks.Add(perk);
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

        private static ConditionFloat GateCond()
        {
            var data = new GetValueConditionData { RunOnType = Condition.RunOnType.Reference, Reference = new FormLink<IPlacedObjectGetter>(PlayerRef) };
            data.FirstParameter.SetTo(DarkStarDetected);
            return new ConditionFloat { Data = data, CompareOperator = CompareOperator.EqualTo, ComparisonValue = 0f };
        }

        private static ConditionFloat ConditionFormCond(FormKey conditionForm, Condition.RunOnType runOn)
        {
            var data = new IsTrueForConditionFormConditionData { RunOnType = runOn };
            if (runOn == Condition.RunOnType.Reference) data.Reference = new FormLink<IPlacedObjectGetter>(PlayerRef);
            data.FirstParameter.SetTo(conditionForm);
            return new ConditionFloat { Data = data, CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1f };
        }

        private static ConditionFloat ResearchCond(FormKey research)
        {
            var data = new IsResearchCompleteConditionData { RunOnType = Condition.RunOnType.Reference, Reference = new FormLink<IPlacedObjectGetter>(PlayerRef) };
            data.FirstParameter.SetTo(research);
            return new ConditionFloat { Data = data, CompareOperator = CompareOperator.EqualTo, ComparisonValue = 1f };
        }

        private static ConditionFloat HasPerkCond(FormKey perk)
        {
            var data = new HasPerkConditionData { RunOnType = Condition.RunOnType.Reference, Reference = new FormLink<IPlacedObjectGetter>(PlayerRef) };
            data.FirstParameter.SetTo(perk);
            return new ConditionFloat { Data = data, CompareOperator = CompareOperator.GreaterThanOrEqualTo, ComparisonValue = 1f };
        }

        private static byte ClampLevel(int level) => (byte)Math.Clamp(level, 0, 255);

        private static string SanitizeString(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            return System.Text.RegularExpressions.Regex.Replace(input, @"<ID=[^>]+>", string.Empty).Trim();
        }

        // =====================================================================
        // CALIBRATION (dev only: --dsm-calibrate)
        // =====================================================================

        // Pairs every DSM Mk.II weapon with its Q6 OMOD, computes its DPS with WeaponDpsEstimator, and fits
        // ln(Q6 DPS) = ln(A) + B x ln(DPS) per quality archetype. Writes dsm_quality_curve_fit.md in the current folder.
        public static void RunCalibration()
        {
            string dataFolder = new Mutagen.Bethesda.Installs.GameLocator().GetDataDirectory(GameRelease.Starfield).Path;
            string dsmPath = Path.Combine(dataFolder, DsmFileName);
            if (!File.Exists(dsmPath)) { Console.WriteLine($"[Error] {DsmFileName} not found in {dataFolder}."); return; }

            using var env = LoadOrderLoader.Build(dataFolder, "dsm_calibration.esm", new[] { "Starfield.esm" });
            var readParams = new Mutagen.Bethesda.Plugins.Binary.Parameters.BinaryReadParameters { MasterFlagsLookup = new NativeMasterFlagCache(env.LoadOrder) };
            var dsmMod = env.LoadOrder.ListedOrder.FirstOrDefault(m => m.ModKey == Dsm)?.Mod
                         ?? LoadDsmFromFile(dsmPath, readParams);
            var linkCache = env.LinkCache;

            var qualityKeywords = dsmMod.Keywords.Where(k => k.EditorID != null && k.EditorID.EndsWith("_Quality_MkII", StringComparison.OrdinalIgnoreCase))
                .Select(k => k.FormKey).ToHashSet();
            var q6ByKeyword = new Dictionary<FormKey, IWeaponModificationGetter>();
            foreach (var omod in dsmMod.ObjectModifications.Where(o => o is IWeaponModificationGetter).Select(o => (IWeaponModificationGetter)o))
            {
                if (omod.EditorID == null || !omod.EditorID.EndsWith("_Quality_6", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var kw in omod.TargetOmodKeywords ?? Enumerable.Empty<IFormLinkGetter<IKeywordGetter>>())
                    if (qualityKeywords.Contains(kw.FormKey)) q6ByKeyword[kw.FormKey] = omod;
            }

            Console.WriteLine($"[Calibrate] {qualityKeywords.Count} Mk.II quality keywords, {q6ByKeyword.Count} Q6 OMODs, " +
                $"{dsmMod.ConstructibleObjects.Count(c => c.WorkbenchKeyword.FormKey == WbWeaponEnhancement)} Mk.II weapon recipes, {dsmMod.Weapons.Count} weapons.");
            var rows = new List<(string Edid, string Key, float Metric, float Q6)>();
            foreach (var cobj in dsmMod.ConstructibleObjects.Where(c => c.WorkbenchKeyword.FormKey == WbWeaponEnhancement))
            {
                var mk2 = dsmMod.Weapons.FirstOrDefault(w => w.FormKey == cobj.CreatedObject.FormKey);
                if (mk2 == null) continue;
                var kw = mk2.Keywords?.FirstOrDefault(k => qualityKeywords.Contains(k.FormKey));
                if (kw == null || !q6ByKeyword.TryGetValue(kw.FormKey, out var q6Omod)) continue;
                var damageProps = q6Omod.Properties.Select(p => p switch
                {
                    IObjectModFloatPropertyGetter<Weapon.Property> f when f.Property == Weapon.Property.AttackDamage => (f.FunctionType, f.Value),
                    IObjectModFormLinkFloatPropertyGetter<Weapon.Property> d when d.Property == Weapon.Property.DamageTypeValue => (d.FunctionType, d.Value),
                    _ => ((ObjectModProperty.FloatFunctionType?)null, 0f)
                }).Where(t => t.Item1 != null).ToList();
                if (damageProps.Count == 0 || damageProps.Any(t => t.Item1 != ObjectModProperty.FloatFunctionType.MultAndAdd)) continue; // launchers use flat Add
                rows.Add((mk2.EditorID ?? "", WeaponDpsEstimator.GetCurveKey(mk2, linkCache), WeaponDpsEstimator.QualityMetric(mk2, linkCache), damageProps.Max(t => t.Item2)));
            }

            // Ordinary log-log fit: ln(metric x (1 + Q6)) = ln(A) + B x ln(metric).
            static (int N, float A, float B, float R) Fit(List<(float Metric, float Q6)> pts)
            {
                int n = pts.Count;
                if (n < 2) return (n, 1f, 1f, 0f);
                var xs = pts.Select(p => Math.Log(p.Metric)).ToArray();
                var ys = pts.Select(p => Math.Log(p.Metric * (1 + p.Q6))).ToArray();
                double mx = xs.Average(), my = ys.Average();
                double sxy = xs.Zip(ys, (a, b) => (a - mx) * (b - my)).Sum();
                double sxx = xs.Sum(a => (a - mx) * (a - mx));
                double syy = ys.Sum(b => (b - my) * (b - my));
                double slope = sxx > 0 ? sxy / sxx : 1;
                double r = sxx > 0 && syy > 0 ? sxy / Math.Sqrt(sxx * syy) : 0;
                return (n, (float)Math.Exp(my - slope * mx), (float)slope, (float)r);
            }

            var final = new Dictionary<string, (float A, float B, float Floor, float Ceiling)>();
            var sb = new StringBuilder();
            sb.AppendLine("# DSM quality curve fit (--dsm-calibrate)");
            sb.AppendLine();
            sb.AppendLine($"Generated {DateTime.Now:yyyy-MM-dd HH:mm} from {DsmFileName}: {rows.Count} Mk.II weapons with multiplier quality (launchers excluded; they use flat damage).");
            sb.AppendLine("Model: Q6 strength = A x (Mk.II strength)^B. Strength = sustained DPS for guns, damage per strike for melee.");
            sb.AppendLine();

            // Guns: one fit per archetype; classes with fewer than 5 weapons or a weak fit use the all-guns fit.
            var guns = rows.Where(r => !r.Key.StartsWith("Melee")).Select(r => (r.Metric, r.Q6)).ToList();
            var gunFit = Fit(guns);
            sb.AppendLine("| Curve | Weapons | A | B | r | Q6 min | Q6 max | Used |");
            sb.AppendLine("| :- | :- | :- | :- | :- | :- | :- | :- |");
            foreach (var key in new[] { "Pistol", "Rifle", "Shotgun", "Heavy", "Sniper" })
            {
                var pts = rows.Where(r => r.Key == key).Select(r => (r.Metric, r.Q6)).ToList();
                var fit = Fit(pts);
                bool own = fit.N >= 5 && fit.R >= 0.8f;
                var used = own ? fit : gunFit;
                var range = pts.Count >= 2 ? pts : guns; // the class's own DSM range even when it borrows the all-guns curve (user's call for snipers)
                float floor = range.Min(p => p.Q6), ceiling = range.Max(p => p.Q6);
                final[key] = (used.A, used.B, floor, ceiling);
                sb.AppendLine($"| {key} | {fit.N} | {fit.A:0.####} | {fit.B:0.###} | {fit.R:0.###} | {floor:0.###} | {ceiling:0.###} | {(own ? "own fit" : "all-guns fit")} |");
            }
            sb.AppendLine($"| All guns | {gunFit.N} | {gunFit.A:0.####} | {gunFit.B:0.###} | {gunFit.R:0.###} | | | |");

            // Melee: damage per strike, grouped by speed class. Too few weapons per class for separate fits, so all melee share
            // one B (fitted within each class) and each class gets its own A. A class with no DSM weapon uses Standard's A.
            var melee = rows.Where(r => r.Key.StartsWith("Melee")).ToList();
            var meleeKeys = new[] { "Melee_Knife", "Melee_Sword", "Melee_Standard" };
            double sxyW = 0, sxxW = 0;
            var classMeans = new Dictionary<string, (double Mx, double My, int N)>();
            foreach (var key in meleeKeys)
            {
                var g = melee.Where(r => r.Key == key).ToList();
                if (g.Count == 0) continue;
                var xs = g.Select(r => Math.Log(r.Metric)).ToArray();
                var ys = g.Select(r => Math.Log(r.Metric * (1 + r.Q6))).ToArray();
                double mx = xs.Average(), my = ys.Average();
                sxyW += xs.Zip(ys, (a, b) => (a - mx) * (b - my)).Sum();
                sxxW += xs.Sum(a => (a - mx) * (a - mx));
                classMeans[key] = (mx, my, g.Count);
            }
            float meleeB = sxxW > 0 ? (float)(sxyW / sxxW) : 1f;
            float meleeFloor = melee.Count > 0 ? melee.Min(r => r.Q6) : 0f, meleeCeiling = melee.Count > 0 ? melee.Max(r => r.Q6) : 10f;
            foreach (var key in meleeKeys)
            {
                var m = classMeans.TryGetValue(key, out var cm) ? cm : classMeans.GetValueOrDefault("Melee_Standard");
                float a = (float)Math.Exp(m.My - meleeB * m.Mx);
                final[key] = (a, meleeB, meleeFloor, meleeCeiling);
                sb.AppendLine($"| {key} | {(classMeans.ContainsKey(key) ? cm.N : 0)} | {a:0.####} | {meleeB:0.###} (shared) | | {meleeFloor:0.###} | {meleeCeiling:0.###} | {(classMeans.ContainsKey(key) ? "own A" : "Standard's A")} |");
            }

            sb.AppendLine();
            sb.AppendLine("Hardcode in DsmPatchGenerator.Q6Curve:");
            sb.AppendLine("```csharp");
            foreach (var kv in final) sb.AppendLine($"{{ \"{kv.Key}\", ({kv.Value.A:0.####}f, {kv.Value.B:0.####}f, {kv.Value.Floor:0.###}f, {kv.Value.Ceiling:0.###}f) }},");
            sb.AppendLine("```");
            sb.AppendLine();
            sb.AppendLine("| Editor ID | Curve | Mk.II strength | DSM Q6 | Curve Q6 | Difference |");
            sb.AppendLine("| :- | :- | :- | :- | :- | :- |");
            foreach (var r in rows.OrderBy(r => r.Key).ThenBy(r => r.Metric))
            {
                var c = final[r.Key];
                float ours = WeaponDpsEstimator.QualityQ6(r.Metric, c.A, c.B, 1f, c.Floor, c.Ceiling);
                sb.AppendLine($"| <sub>*{r.Edid}*</sub> | {r.Key} | {r.Metric:0.0} | {r.Q6:0.###} | {ours:0.###} | {(ours - r.Q6) / r.Q6 * 100:+0;-0;0}% |");
            }

            string outPath = Path.Combine(Directory.GetCurrentDirectory(), "dsm_quality_curve_fit.md");
            File.WriteAllText(outPath, sb.ToString());
            Console.WriteLine(sb.ToString());
            Console.WriteLine($"[Calibrate] Wrote {outPath}");
        }
    }
}

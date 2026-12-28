
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Starfield;
using Mutagen.Bethesda.Environments;
using Noggog;
using StarfieldMutagenMultiTool.Patchers;
using Mutagen.Bethesda.Strings;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace StarfieldMutagenMultiTool
{
    public class AllInOneState
    {
        public IGameEnvironment<IStarfieldMod, IStarfieldModGetter>? Environment { get; set; }
        public IStarfieldModGetter? TargetMod { get; set; }
        public StarfieldMod? PatchMod { get; set; }
        public IStarfieldModGetter? DarkstarMod { get; set; }
        public IStarfieldModGetter? DsmMod { get; set; } // DarkStar Manufacturing; kept apart from DarkstarMod (TGO) on purpose

        // User Configuration
        public float MythicMultiplier { get; set; }
        public Dictionary<string, string>? WeaponDict { get; set; }
        public string? TargetInputName { get; set; }
        public string? OutputModName { get; set; }
        public int MwhSelection { get; set; }
        public string? BaseLogicSelection { get; set; }
        public bool TgoBaseHolsters { get; set; } // TGO: also give the mod's own base weapons the holster keyword (default No)
        public bool LongMeleeHolsters { get; set; } // MWH: polearms, staffs and spears get the melee holster too (default No: no holster on them)
    }


    internal class Program
    {
        public static ModKey TargetModKey;

        // "1.0" or "1.0.1", from <Version> in the .csproj: shown in the window title, --help and at the start of every run's log.
        public static string AppVersion
        {
            get
            {
                var v = typeof(Program).Assembly.GetName().Version;
                if (v == null) return "";
                return v.Build > 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
            }
        }

        public static void CPrint(string message)
        {
            Console.WriteLine(message);
        }

        public static string GetCoreItemName(string originalEdid)
        {
            if (string.IsNullOrEmpty(originalEdid)) return "Unknown";
            string coreName = originalEdid;
            
            string[] prefixes = new string[] {
                "SpaceSuit_", "Spacesuit_", "Armor_", "Clothes_", "Clothing_", 
                "Apparel_", "Hat_", "Helmet_", "Pack_", "Backpack_", "Accessory_"
            };

            bool replaced = true;
            while (replaced)
            {
                replaced = false;
                foreach (var prefix in prefixes)
                {
                    if (coreName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        coreName = coreName.Substring(prefix.Length);
                        replaced = true;
                    }
                }
            }

            if (string.IsNullOrEmpty(coreName)) return originalEdid;
            return coreName;
        }

        static void WaitForKey()
        {
            if (Console.IsInputRedirected) return;
            try 
            { 
                while (true)
                {
                    var key = Console.ReadKey(true).Key;
                    if (key == ConsoleKey.Escape) break;
                    if (key == ConsoleKey.X) Environment.Exit(0);
                }
            } catch { }
        }

        // Starfield's Data folder (DataFolder.cs says which one). False, with a message, when it can't be found.
        internal static bool TryGetDataDirectory(out string dataDirectory)
        {
            dataDirectory = DataFolder.Find();
            if (dataDirectory.Length > 0) return true;
            CPrint(DataFolder.Named.Length > 0
                ? $"\n[Error] There is no Starfield.esm in '{DataFolder.Named}'. Name Starfield's folder or its Data folder."
                : "\n[Error] Couldn't find Starfield's Data folder. Make sure Starfield is installed (Steam or Game Pass) and has been started once, or name the folder with --data \"<folder>\".");
            return false;
        }

        // The DPS/quality multiplier: the same range as the window's number box.
        internal const float MultiplierMin = 0.05f, MultiplierMax = 10f;

        // Reads "1.5" and "1,5" alike (a European comma used to read as 15). Only a plain number in range counts.
        internal static bool TryParseMultiplier(string text, out float value)
        {
            value = 1.0f;
            string s = text.Trim().Replace(',', '.');
            if (!float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float parsed)) return false;
            if (float.IsNaN(parsed) || parsed < MultiplierMin || parsed > MultiplierMax) return false;
            value = parsed;
            return true;
        }

        // The menu's overwrite question (a CLI run never gets here: it always overwrites).
        static bool AskOverwrite(string outputModName)
        {
            CPrint($"\n[Warning] The patch file '{outputModName}' already exists.");
            Console.Write("Do you want to overwrite it? (Y/N): ");
            try
            {
                if (Console.IsInputRedirected)
                {
                    var line = Console.ReadLine()?.Trim().ToUpper();
                    Console.WriteLine();
                    return line == "Y" || line == "YES";
                }
                else
                {
                    var keyInfo = Console.ReadKey(false);
                    Console.WriteLine();
                    Console.WriteLine(); // extra blank line
                    return keyInfo.Key == ConsoleKey.Y;
                }
            }
            catch
            {
                var line = Console.ReadLine()?.Trim().ToUpper();
                Console.WriteLine();
                return line == "Y" || line == "YES";
            }
        }

        internal static void DumpError(Exception ex)
        {
            Console.WriteLine($"\n[Fatal Error] {ex.Message}");
            if (ex.TargetSite != null) Console.WriteLine($"[Source] {ex.TargetSite.DeclaringType?.Name}.{ex.TargetSite.Name}");
            Console.WriteLine($"[Stack Trace]\n{ex.StackTrace}");

            Exception? inner = ex.InnerException;
            int depth = 1;
            while (inner != null)
            {
                Console.WriteLine($"\n  -> [Inner Exception {depth}] {inner.Message}");
                if (inner.TargetSite != null) Console.WriteLine($"  -> [Source] {inner.TargetSite.DeclaringType?.Name}.{inner.TargetSite.Name}");
                Console.WriteLine($"  -> [Stack Trace]\n{inner.StackTrace}");
                inner = inner.InnerException;
                depth++;
            }
        }

        static void Main(string[] args)
        {
            // Same text handling on every Windows language: on Turkish Windows "Quality".ToUpper() is "QUALİTY", so the
            // QUALITY/TIER/LEGENDARY checks never matched, and German Windows printed 1.25 as "1,25". English Windows is unchanged.
            System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;

            // --data "<folder>": another copy of the game than the installed one. Taken out here, so every other flag, and a plain
            // start (the window), work as before. In MO2 it can stand in the program's Arguments box.
            int dataIndex = Array.IndexOf(args, "--data");
            if (dataIndex >= 0)
            {
                DataFolder.Named = dataIndex + 1 < args.Length ? args[dataIndex + 1].Trim().Trim('"') : "";
                if (DataFolder.Named.Length == 0 || DataFolder.Named.StartsWith("--") || DataFolder.Named.Contains('"'))
                {
                    CPrint("\n[Error] --data needs a folder after it, for example --data \"D:\\Stock Game\" (no backslash at the end).");
                    Environment.ExitCode = 1;
                    return;
                }
                args = args.Take(dataIndex).Concat(args.Skip(dataIndex + 2)).ToArray();
            }

            if (args.Length > 0 && args[0] == "--dsm-calibrate") {
                DsmPatchGenerator.RunCalibration(); // dev only: re-fits the DSM quality curve from DarkStar_Manufacturing.esm
                return;
            }

            // A plain double-click opens the window. --console gives the old menu, which then runs exactly as with no arguments.
            // Every other flag, and a run with redirected input (run_patcher.ps1), goes the console way as before.
            if (args.Length == 0 && !Console.IsInputRedirected)
            {
                PatcherWindow.Run();
                return;
            }
            if (args.Length > 0 && args[0] == "--console") args = Array.Empty<string>();

            bool keepRunning = true;

            while (keepRunning)
            {
                try { try { try { Console.Clear(); } catch { } } catch { } } catch { }

                int selectedIndex = 0;
                int baseLogicSelection = 0; // 0=None, 1=MR, 2=SnS, 3=SnSP
                bool isDstgoSelected = false;
                bool isDsmSelected = false;
                bool isOmodMergerSelected = false;
                bool isUIDeclutterSelected = false;
                int mwhSelection = 0; // 0=None, 1=P&M, 2=PO, 3=MO

                if (args.Length > 0 && (args[0] == "--help" || args[0] == "-h" || args[0] == "-?"))
                {
                    Console.WriteLine($"All-in-One Patcher {AppVersion} CLI Options:");
                    Console.WriteLine("  --dstgo <mod.esm>      Target DarkStar - Total Gameplay Overhaul 2.1 (DSTGO)");
                    Console.WriteLine("  --dsm <mod.esm>        Target DarkStar Manufacturing 3.0 (DSM)");
                    Console.WriteLine("  --sns <mod.esm>        Target SwapNSave");
                    Console.WriteLine("  --snsp <mod.esm>       Target SwapNSavePlus");
                    Console.WriteLine("  --mr <mod.esm>         Target ModRequired");
                    Console.WriteLine("  --snsp-dstgo <mod.esm> Target SwapNSavePlus + DSTGO");
                    Console.WriteLine("  --mwh <mod.esm>        Target Magnetic Weapon Holsters");
                    Console.WriteLine("  --declutter            Run DSTGO UI Declutter Utility");
                    Console.WriteLine("  --omodmerger           Run OMOD Merger (whole load order, writes omod_merger_patch.esm)");
                    Console.WriteLine("  --console              Open the console menu instead of the window");
                    Console.WriteLine("  --data <folder>        Starfield's folder or its Data folder, when it isn't the installed game (a copied \"Stock Game\");");
                    Console.WriteLine("                         works with every option above, and alone with the window");
                    Console.WriteLine();
                    Console.WriteLine("Automation Flags (Headless Mode):");
                    Console.WriteLine("  --multiplier <float>   Force Global DPS Multiplier");
                    Console.WriteLine("  --base-holsters yes|no TGO: also add the holster keyword to the mod's base weapons (default: no)");
                    Console.WriteLine("  --long-melee-holsters yes|no  MWH/TGO: give polearms, staffs and spears the melee holster (default: no)");
                    Console.WriteLine("  Note: For full headless execution without prompts, you MUST provide --multiplier.");
                    Console.WriteLine();
                    Environment.Exit(0);
                }
                else if (args.Length > 0 && args[0] == "--sns")
                {
                    baseLogicSelection = 2;
                }
                else if (args.Length > 0 && args[0] == "--snsp")
                {
                    baseLogicSelection = 3;
                }
                else if (args.Length > 0 && args[0] == "--mr")
                {
                    baseLogicSelection = 1;
                }
                else if (args.Length > 0 && args[0] == "--snsp-dstgo")
                {
                    baseLogicSelection = 3;
                    isDstgoSelected = true;
                    mwhSelection = 1;
                }
                else if (args.Length > 0 && args[0] == "--dstgo")
                {
                    baseLogicSelection = 0;
                    isDstgoSelected = true;
                    mwhSelection = 1;
                }
                else if (args.Length > 0 && args[0] == "--dsm")
                {
                    baseLogicSelection = 0;
                    isDsmSelected = true;
                }
                else if (args.Length > 0 && args[0] == "--mwh")
                {
                    baseLogicSelection = 0;
                    isDstgoSelected = false;
                    mwhSelection = 1;
                }
                else if (args.Length > 0 && args[0] == "--declutter")
                {
                    var declutterResult = UIDeclutterPatcher.RunPatcher();
                    Environment.Exit(declutterResult == PatchRunResult.Success || declutterResult == PatchRunResult.NoRecords ? 0 : 1);
                }
                else if (args.Length > 0 && args[0] == "--omodmerger")
                {
                    isOmodMergerSelected = true;
                }
                else
                {
                    try { Console.CursorVisible = false; } catch { }
                    while (true)
                    {
                        try { Console.Clear(); } catch { }
                        Console.WriteLine("===============================================================================================");
                        Console.WriteLine("                                       All-in-One Patcher");
                        Console.WriteLine("===============================================================================================");
                        Console.WriteLine("- Select options below to create a compatibility patch for your Mod.");
                        Console.WriteLine("- Choose only the options you want.\n");
                        Console.WriteLine(" Choose only one (if any):");

                        string[] options = {
                            $"[{(baseLogicSelection == 2 ? "X" : " ")}] SwapNSave     (Creates loose mods only)",
                            $"[{(baseLogicSelection == 3 ? "X" : " ")}] SwapNSavePlus (Dual Recipe, Free defaults)",
                            $"[{(baseLogicSelection == 1 ? "X" : " ")}] ModRequired   (Loose mod only to craft, No requirements, Free defaults)",
                            $"[{(mwhSelection == 1 ? "X" : " ")}] Magnetic Weapon Holsters",
                            $"[{(mwhSelection == 2 ? "X" : " ")}] Magnetic Weapon Holsters: Pistols Only",
                            $"[{(mwhSelection == 3 ? "X" : " ")}] Magnetic Weapon Holsters: Melee Only",
                            $"[{(isDstgoSelected ? "X" : " ")}] DarkStar - Total Gameplay Overhaul 2.1 (DSTGO) (includes Magnetic Weapon Holsters by default)",
                            $"[{(isDsmSelected ? "X" : " ")}] DarkStar Manufacturing 3.0 (DSM) (crafting only)",
                            $"[{(isUIDeclutterSelected ? "X" : " ")}] DSTGO UI Declutter (Creates patch to hide quality name, Empty 1,2,3, and Reticle/Beam in item card and workbench UI)",
                            $"[{(isOmodMergerSelected ? "X" : " ")}] OMOD Merger (Merges conflicting OMOD overrides into single omod_merger_patch.esm)",
                        };

                        for (int i = 0; i < options.Length; i++)
                        {
                            if (i == 3)
                            {
                                Console.WriteLine("\n Choose only one (if any):");
                            }
                            else if (i == 6)
                            {
                                Console.WriteLine("\n DarkStar:");
                            }
                            else if (i == 8)
                            {
                                Console.WriteLine("\n Utilities:");
                                Console.WriteLine("- Utilities must be used alone. Selecting one will disable other options.\n");
                            }

                            string prefix = (i == selectedIndex) ? "-> " : "   ";
                            Console.WriteLine(prefix + options[i].PadRight(90));
                        }

                        Console.WriteLine("\n===============================================================================================");
                        Console.WriteLine("Use UP/DOWN arrows to navigate. SPACE to select.");
                        Console.WriteLine("ENTER to confirm.");

                        ConsoleKey key = ConsoleKey.Enter;
                        if (Console.IsInputRedirected) {
                            string? input = Console.ReadLine();
                            // Fed input ran out: stop instead of redrawing the menu forever (UI-freeze override approved 2026-11-08, card 8B-3)
                            if (input == null) { CPrint("\n[Error] The input ended before an option was chosen."); Environment.Exit(1); }
                            if (input != null && input.Trim() == "DSTGO") {
                                isDstgoSelected = true;
                                key = ConsoleKey.Enter;
                            }
                            else if (input != null && input.Trim() == "DSM") {
                                isDsmSelected = true;
                                key = ConsoleKey.Enter;
                            }
                        } else {
                            key = Console.ReadKey(true).Key;
                        }
                        if (key == ConsoleKey.UpArrow)
                        {
                            selectedIndex--;
                            if (selectedIndex < 0) selectedIndex = options.Length - 1;
                        }
                        else if (key == ConsoleKey.DownArrow)
                        {
                            selectedIndex++;
                            if (selectedIndex >= options.Length) selectedIndex = 0;
                        }
                        else if (key == ConsoleKey.Spacebar)
                        {
                            if (selectedIndex >= 0 && selectedIndex <= 2)
                            {
                                isOmodMergerSelected = false;
                                isUIDeclutterSelected = false; // a utility must be used alone (same as the window)
                                int mappedBase = selectedIndex switch {
                                    0 => 2, // SwapNSave
                                    1 => 3, // SwapNSavePlus
                                    2 => 1, // ModRequired
                                    _ => 0
                                };
                                
                                if (baseLogicSelection == mappedBase)
                                {
                                    baseLogicSelection = 0; // Toggle off to "None"
                                }
                                else
                                {
                                    baseLogicSelection = mappedBase;
                                }
                            }
                            else if (selectedIndex >= 3 && selectedIndex <= 5)
                            {
                                isOmodMergerSelected = false;
                                isUIDeclutterSelected = false; // a utility must be used alone (same as the window)
                                int mappedMwh = selectedIndex - 2; // 3->1, 4->2, 5->3
                                if (mwhSelection == mappedMwh)
                                {
                                    mwhSelection = 0;
                                }
                                else
                                {
                                    mwhSelection = mappedMwh;
                                    isDstgoSelected = false;
                                }
                            }
                            else if (selectedIndex == 6) // DSTGO
                            {
                                isOmodMergerSelected = false;
                                isUIDeclutterSelected = false; // a utility must be used alone (same as the window)
                                isDstgoSelected = !isDstgoSelected;
                                if (isDstgoSelected)
                                {
                                    mwhSelection = 0;
                                    isDsmSelected = false;
                                }
                            }
                            else if (selectedIndex == 7) // DSM (DarkStar Manufacturing): locks out TGO; MWH stays selectable
                            {
                                isOmodMergerSelected = false;
                                isUIDeclutterSelected = false; // a utility must be used alone (same as the window)
                                isDsmSelected = !isDsmSelected;
                                if (isDsmSelected)
                                {
                                    isDstgoSelected = false;
                                }
                            }
                            else if (selectedIndex == 8) // UI Declutter
                            {
                                isUIDeclutterSelected = !isUIDeclutterSelected;
                                if (isUIDeclutterSelected)
                                {
                                    baseLogicSelection = 0;
                                    mwhSelection = 0;
                                    isDstgoSelected = false;
                                    isDsmSelected = false;
                                    isOmodMergerSelected = false;
                                }
                            }
                            else if (selectedIndex == 9) // OMOD Merger
                            {
                                isOmodMergerSelected = !isOmodMergerSelected;
                                if (isOmodMergerSelected)
                                {
                                    baseLogicSelection = 0;
                                    mwhSelection = 0;
                                    isDstgoSelected = false;
                                    isDsmSelected = false;
                                    isUIDeclutterSelected = false;
                                }
                            }
                        }
                        else if (key == ConsoleKey.Enter)
                        {
                            break;
                        }
                        else if (key == ConsoleKey.Escape)
                        {
                            try { Console.CursorVisible = true; } catch { }
                            Environment.Exit(0);
                        }
                    }
                    try { Console.CursorVisible = true; } catch { }
                    Console.WriteLine();
                }

                if (isUIDeclutterSelected)
                {
                    UIDeclutterPatcher.RunPatcher();
                    // Keep the result on screen; the menu redraw would clear it at once
                    CPrint("\nPress [Esc] to return to the main menu or [X] to exit the program...");
                    WaitForKey();
                    continue;
                }

                var choices = new PatchChoices
                {
                    BaseLogic = baseLogicSelection,
                    Dstgo = isDstgoSelected,
                    Dsm = isDsmSelected,
                    Mwh = mwhSelection,
                    OmodMerger = isOmodMergerSelected
                };
                bool enableDSM = choices.EnableDSM;

                if (choices.NothingSelected)
                {
                    CPrint("\n[Error] No options selected. Press [Esc] to exit...");
                    WaitForKey();
                    continue;
                }

                bool isPureOmodMerger = choices.IsPureOmodMerger;

                string targetInput = "";
                string givenPath = ""; // a full path names that very file, also when Data has a plugin of the same name
                if (isPureOmodMerger)
                {
                    targetInput = "patch.esm";
                }
                else
                {
                    if (args.Length <= 1) Console.Write($"\nEnter the exact filename to patch (e.g. MyMod.esm):\n> ");
                    string? typedTarget = args.Length > 1 ? args[1] : Console.ReadLine();
                    if (typedTarget == null) { CPrint("\n[Error] The input ended before a file name was given."); Environment.Exit(1); } // fed input ran out
                    targetInput = typedTarget.Trim();
                    if (args.Length <= 1) Console.WriteLine(); // Blank line under prompt
                    targetInput = targetInput.Trim('"');
                    if (targetInput.Contains("\\") || targetInput.Contains("/"))
                    {
                        givenPath = Path.GetFullPath(targetInput);
                        targetInput = Path.GetFileName(targetInput);
                    }
                }

                if (string.IsNullOrWhiteSpace(targetInput))
                {
                    CPrint("\n[Error] Filename cannot be empty. Press [Esc] to try again...");
                    WaitForKey();
                    continue;
                }

                if (!TryGetDataDirectory(out string dataDirectory))
                {
                    if (args.Length > 0) { Environment.ExitCode = 1; keepRunning = false; continue; }
                    CPrint("Press [Esc] to return to the main menu or [X] to exit the program...");
                    WaitForKey();
                    continue;
                }
                string targetPath = givenPath.Length > 0 ? givenPath : Path.Combine(dataDirectory, targetInput);

                if (!File.Exists(targetPath) && !isPureOmodMerger)
                {
                    CPrint(givenPath.Length > 0 ? $"\n[Warning] Could not find '{givenPath}'." : $"\n[Warning] Could not find '{targetInput}' in the Data folder.");
                    DataFolder.PrintMo2Hint();
                    Console.Write($"Please paste the FULL PATH to the mod file:\n> ");
                    string fallbackInput = Console.ReadLine()?.Trim() ?? string.Empty;
                    Console.WriteLine(); // Blank line under prompt
                    targetPath = fallbackInput.Trim('"');

                    if (!File.Exists(targetPath))
                    {
                        CPrint($"\n[Error] File not found at '{targetPath}'.");
                        if (args.Length > 0) { Environment.ExitCode = 1; keepRunning = false; continue; }
                        CPrint("Press [Esc] to return to the main menu or [X] to exit the program...");
                        WaitForKey();
                        continue;
                    }
                    targetInput = Path.GetFileName(targetPath); // the pasted file's name counts, not the one typed before
                }
                


                float userMythicMultiplier = 1.0f;
                bool multiplierGiven = false;

                // 1. Check for explicit --multiplier flag (Headless Execution Automation)
                int multIndex = Array.IndexOf(args, "--multiplier");
                string? cliMultiplier = null;
                if (multIndex >= 0 && multIndex + 1 < args.Length) cliMultiplier = args[multIndex + 1];
                // 2. Legacy positional arg parsing for args[2] if it doesn't start with a flag
                else if ((isDstgoSelected || enableDSM) && args.Length > 2 && !args[2].StartsWith("--")) cliMultiplier = args[2];

                if (cliMultiplier != null)
                {
                    if (!TryParseMultiplier(cliMultiplier, out userMythicMultiplier))
                    {
                        CPrint($"\n[Error] '{cliMultiplier}' is not a valid multiplier. Use a number from {MultiplierMin} to {MultiplierMax}, for example 1.5.");
                        Environment.ExitCode = 1;
                        keepRunning = false;
                        continue;
                    }
                    multiplierGiven = true;
                }
                else if ((isDstgoSelected || enableDSM) && !Console.IsInputRedirected)
                {
                    // 3. User Prompt
                    Console.Write(enableDSM
                        ? "\nEnter a global multiplier for weapon quality damage, Standard to Relic (Default: 1.0):\n> "
                        : "\nEnter a global multiplier for weapon quality damage, Standard to Mythic (Default: 1.0):\n> ");
                    string multStr = Console.ReadLine()?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(multStr))
                    {
                        if (TryParseMultiplier(multStr, out float parsed)) { userMythicMultiplier = parsed; multiplierGiven = true; }
                        else CPrint($"[Warning] '{multStr}' is not a number from {MultiplierMin} to {MultiplierMax}. Using the default, 1.0.");
                    }
                    Console.WriteLine(); // Blank line under prompt
                }
                if (multiplierGiven && (isDstgoSelected || enableDSM)) CPrint($"[System] Using multiplier {userMythicMultiplier}");

                // TGO: Mk.II/Mk.III always get the Magnetic Weapon Holsters keyword; the mod's base weapons only if the user wants it.
                bool tgoBaseHolsters = false;
                if (isDstgoSelected)
                {
                    int holsterIndex = Array.IndexOf(args, "--base-holsters");
                    if (holsterIndex >= 0 && holsterIndex + 1 < args.Length)
                    {
                        tgoBaseHolsters = args[holsterIndex + 1].Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (args.Length == 0 && !Console.IsInputRedirected)
                    {
                        Console.WriteLine("DarkStar Mk.II and Mk.III weapons get the Magnetic Weapon Holsters keyword (native compatibility).");
                        Console.WriteLine("Add it to the mod's own base pistols and melee weapons too? This edits the mod's weapon records,");
                        Console.Write("which can clash with other mods that change them. [y/N]\n> ");
                        string holsterStr = Console.ReadLine()?.Trim() ?? "";
                        tgoBaseHolsters = holsterStr.StartsWith("y", StringComparison.OrdinalIgnoreCase);
                        Console.WriteLine(); // Blank line under prompt
                    }
                }

                // Polearms, staffs and spears: no hip holster by default (your call, 2026-11-08: the rule stays, but the user sees it and chooses).
                // Asked only when melee holsters are in play (MWH, MWH Melee Only, TGO); Pistols Only strips them anyway.
                bool longMeleeHolsters = false;
                if (choices.MeleeHolstersInPlay)
                {
                    int longIndex = Array.IndexOf(args, "--long-melee-holsters");
                    if (longIndex >= 0 && longIndex + 1 < args.Length)
                    {
                        longMeleeHolsters = args[longIndex + 1].Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (args.Length == 0 && !Console.IsInputRedirected)
                    {
                        Console.WriteLine("Polearms, staffs and spears are long melee weapons. A magnetic hip holster looks wrong on them, so by default");
                        Console.Write("they get no holster keyword (and lose one they carry). Give them the melee holster anyway? [y/N]\n> ");
                        string longStr = Console.ReadLine()?.Trim() ?? "";
                        longMeleeHolsters = longStr.StartsWith("y", StringComparison.OrdinalIgnoreCase);
                        Console.WriteLine(); // Blank line under prompt
                    }
                }


                choices.DataDirectory = dataDirectory;
                choices.TargetInput = targetInput;
                choices.TargetPath = targetPath;
                choices.MythicMultiplier = userMythicMultiplier;
                choices.TgoBaseHolsters = tgoBaseHolsters;
                choices.LongMeleeHolsters = longMeleeHolsters;

                // The patch run itself lives in PatchRun.cs, shared with the window. A CLI run (any arg) overwrites without asking.
                // Any error is caught here, as the window does, so a bad target or load order ends with a message, not a crash.
                PatchRunResult result;
                try
                {
                    result = PatchRun.Execute(choices, outputModName => args.Length > 0 || AskOverwrite(outputModName));
                }
                catch (Exception ex)
                {
                    DumpError(ex);
                    result = PatchRunResult.Error;
                }

                switch (result)
                {
                    case PatchRunResult.Cancelled:
                        if (args.Length > 0) { CPrint("\nPatch cancelled."); Environment.ExitCode = 1; keepRunning = false; continue; }
                        CPrint("\nPatch cancelled. Press [Esc] to return to the main menu or [X] to exit the program...");
                        WaitForKey();
                        continue;
                    case PatchRunResult.DsmMissing:
                    case PatchRunResult.DarkStarMissing:
                    case PatchRunResult.UnsupportedVersion:
                    case PatchRunResult.Error:
                        if (args.Length > 0) { Environment.ExitCode = 1; keepRunning = false; continue; } // command-line run: stop, don't loop back to the menu
                        CPrint("Press [Esc] to return to the main menu or [X] to exit the program...");
                        WaitForKey();
                        continue;
                    case PatchRunResult.NoRecords:
                        if (args.Length > 0)
                        {
                            keepRunning = false;
                            continue;
                        }
                        CPrint("\nPress [Esc] to return to the main menu or [X] to exit the program...");
                        WaitForKey();
                        continue;
                    case PatchRunResult.FileLocked:
                        if (args.Length > 0) { Environment.ExitCode = 1; keepRunning = false; continue; } // command-line run: stop, don't build the same patch again
                        CPrint("Press [Esc] to return to the main menu or [X] to exit the program...");
                        WaitForKey();
                        continue;
                }

                if (args.Length > 0)
                {
                    keepRunning = false;
                    continue;
                }

                CPrint("\nPress [Esc] to return to the main menu or [X] to exit the program...");
                WaitForKey();
            }

            Console.ResetColor();
        }

        // ------------------------------------------------------------------------
        // NATIVE DATA SCRAPERS AND INJECTORS
        // ------------------------------------------------------------------------





        // ------------------------------------------------------------------------
        // UNIFIED PATCHER ENGINE (DEEP CLONE OVERRIDE IMPLEMENTATION)
        // ------------------------------------------------------------------------

        public static bool IsNonsense(string edid, string fullName)
        {
            string uEdid = edid.ToUpper();
            string uFull = fullName.ToUpper();
            if (uFull.Contains("EFFECTS")) return true;

            string[] tier1 = { "TEMPLATE", "DONOTUSE", "CUT_MOD", "MOD_NULL", "_TEST", "QUALITY",
                               "TIER", "SKIN", "OUTPOST", "SHIP", "SUIT", "HELMET", "PACK", "CLOTHING",
                               "APPAREL", "AVM", "MODGROUP", "BOT_MODEL", "ENV_MOD", "LDCREATUREMOD",
                               "CCT", "CLOTHES", "FLORA_POD", "MOD_FLOR", "LEGENDARY", "ASPIRATIONAL",
                               "NEUROAMP", "SE_FAB08", "SQ_TREASUREMAP", "SMSSET", "SMOD", "NGPLUS",
                               "ENEMY", "ELITECREW", "EFFECTS", "MOD_MAG_", "MOD_BARREL_", "MOD_RECEIVER_",
                               "MOD_GRIP_", "MOD_STOCK_", "MOD_OPTICS_", "MOD_MUZZLE_", "MOD_INTERNAL_",
                               "MOD_LASER_", "MOD_ENERGY_" };

            if (tier1.Any(t => uEdid.Contains(t))) return true;
            if (uEdid.Contains("OLDEARTH") || uEdid.Contains("OLDWORLD") || uEdid.Contains("ARMORPIERCING") || uEdid.Contains("ARMOR_PIERCING")) return false;
            if (uEdid.Contains("OLDMOD") || uEdid.Contains("_OLD_") || uEdid.Contains("OLD_MOD") || uEdid.Contains("MOD_OLD") || uEdid.Contains("ARMOR")) return true;

            return false;
        }

        public static bool IsStandard(string edid, string fullName)
        {
            string u = fullName.ToUpper();
            if (u.Contains("STANDARD") || u.Contains("NONE") || u.Contains("IRON") || u.Contains("NO MOD")) return true;
            u = edid.ToUpper();
            if (u.Contains("MOD_BRIDGER_RECEIVER_GRENADELAUNCHER") || u.Contains("MOD_NOVABLAST_MAG_EM") ||
                u.Contains("MOD_MICROGUN_RECEIVER_FULLAUTO") || u.Contains("STANDARD") ||
                u.Contains("NONE") || u.Contains("IRON") || u.Contains("NO MOD")) return true;
            return false;
        }

        public static string GetWeaponNameFromOMOD(string edid, Dictionary<string, string> weaponDict)
        {
            string cleanEdid = edid.Replace("MGP_BallisticRifle", "MGPBallisticRifle", StringComparison.OrdinalIgnoreCase)
                                   .Replace("MGP_LaserRifle", "MGPLaserRifle", StringComparison.OrdinalIgnoreCase);

            string lowerEdid = cleanEdid.ToLower();
            string choppedToken = "Weapon";

            int startPos = lowerEdid.IndexOf("_mod_");
            if (startPos >= 0) startPos += 5;
            else
            {
                startPos = lowerEdid.IndexOf("mod_");
                if (startPos >= 0) startPos += 4;
            }

            if (startPos >= 0)
            {
                string tempStr = cleanEdid.Substring(startPos);
                int endPos = tempStr.IndexOf('_');
                choppedToken = endPos >= 0 ? tempStr.Substring(0, endPos) : tempStr;
            }
            else choppedToken = cleanEdid;

            string upperToken = choppedToken.ToUpper();
            if (weaponDict.ContainsKey(upperToken)) return weaponDict[upperToken];
            return SplitCamelCase(choppedToken);
        }

        public static string EnhanceGenericName(string edid, string currentName)
        {
            string result = string.IsNullOrWhiteSpace(currentName) ? "No Mod" : currentName.Trim();
            string uName = result.ToUpper();

            if (uName == "NO MOD" || uName == "NONE")
            {
                string uEdid = edid.ToUpper();
                int p = uEdid.IndexOf("_NONE");
                if (p < 0) p = uEdid.IndexOf("_STANDARD");

                if (p > 0)
                {
                    string tempStr = edid.Substring(0, p);
                    int startPos = tempStr.LastIndexOf('_');
                    string slotName = startPos >= 0 ? tempStr.Substring(startPos + 1) : tempStr;

                    if (slotName.ToUpper() != "MOD" && slotName.ToUpper() != "WEP" && !string.IsNullOrEmpty(slotName))
                    {
                        slotName = char.ToUpper(slotName[0]) + slotName.Substring(1).ToLower();
                        return $"{slotName} No Mod";
                    }
                }
                return "No Mod";
            }
            return string.IsNullOrWhiteSpace(result) ? "No Mod" : result;
        }

        static string SplitCamelCase(string str)
        {
            if (string.IsNullOrEmpty(str)) return str;
            var result = new System.Text.StringBuilder();
            result.Append(str[0]);
            for (int i = 1; i < str.Length; i++)
            {
                char c = str[i];
                char prevC = str[i - 1];
                if ((char.IsUpper(c) && char.IsUpper(prevC)) || (char.IsUpper(c) && char.IsDigit(prevC)) || (char.IsDigit(c) && char.IsLower(prevC))) result.Append(' ');
                result.Append(c);
            }
            return result.ToString();
        }

        public static readonly Dictionary<string, string> WeaponDict = new(StringComparer.OrdinalIgnoreCase)
        {
            // IMPORTANT: DO NOT MOVE THIS TO JSON. MUST REMAIN HARDCODED IN SOURCE CODE.
                { "AA99", "AA-99" },
                { "AA99ELITECREWONLY", "AA-99 ELITE CREW ONLY" },
                { "AK96", "Old Earth Assault Rifle" },
                { "ALLIEDNEGOTIATOR", "Allied Negotiator" },
                { "ALLIEDRESONATORLASERSNIPERRIFLE", "Resonator" },
                { "ANDREJASINFLICTOR", "Andreja's Inflictor" },
                { "ANTIQUEPISTOL", "Custom Antique Pistol" },
                { "ANTIQUEREVOLVER", "Custom Antique Revolver" },
                { "ANTIQUESMG", "Antique Submachine Gun" },
                { "ANTIQUESUBMACHINEGUN", "Antique Submachine Gun" },
                { "APHELION", "Aphelion" },
                { "APHELIONLASERRIFLE", "Aphelion" },
                { "ARCWELDER", "Arc Welder" },
                { "ATLATL270AMISSILELAUNCHER", "Atlatl 270A missile launcher" },
                { "ATLATL270BMISSILELAUNCHER", "Atlatl 270B missile launcher" },
                { "ATLATL270CMISSILELAUNCHER", "Atlatl 270C missile launcher" },
                { "ATLATL280AMISSILELAUNCHER", "Atlatl 280A missile launcher" },
                { "ATLATL280BMISSILELAUNCHER", "Atlatl 280B missile launcher" },
                { "ATLATL280CMISSILELAUNCHER", "Atlatl 280C missile launcher" },
                { "ATLATL290BMISSILELAUNCHER", "Atlatl 290B Missile Launcher" },
                { "AUTORIVET", "Auto-Rivet" },
                { "BARROWKNIFE", "Barrow Knife" },
                { "BEOWULF", "Beowulf" },
                { "BEOWULFELITECREWONLY", "Beowulf ELITE CREW ONLY" },
                { "BIGBANG", "Big Bang" },
                { "BIGBANGELITECREWONLY", "Big Bang ELITE CREW ONLY" },
                { "BLAZE2GWSXLASER", "Blaze 2gw SX Laser" },
                { "BLAZEP2GWSXPULSELASER", "Blaze-P 2gw SX Pulse Laser" },
                { "BLAZEP2GWSXPULSELASERTURRET", "Blaze-P 2gw SX Pulse Laser Turret" },
                { "BREACH", "Breach" },
                { "BREACHELITECREWONLY", "Breach ELITE CREW ONLY" },
                { "BREECHBLOCK", "Breechblock" },
                { "BRIDGER", "Bridger" },
                { "CANNON", "Cannon" },
                { "CATHODE", "Cathode" },
                { "CCT_DUMMYRACEUNARMEDWEAPON", "CCT_DummyRace Unarmed Weapon" },
                { "CE09MISSILELAUNCHER", "CE-09 missile launcher" },
                { "CE19MISSILELAUNCHER", "CE-19 missile launcher" },
                { "CE29MISSILELAUNCHER", "CE-29 missile launcher" },
                { "CE39MISSILELAUNCHER", "CE-39 missile launcher" },
                { "CE49MISSILELAUNCHER", "CE-49 missile launcher" },
                { "CE59MISSILELAUNCHER", "CE-59 missile launcher" },
                { "COACHMAN", "Coachman" },
                { "COMBATECHEQUINOX", "CombaTech EquiNOX" },
                { "COMBATKNIFE", "Combat Knife" },
                { "CREATUREFLOATERHEADLASER", "Creature Floater Head Laser" },
                { "CREATUREGRENADELAUNCHERMOUTH", "Creature Grenade Launcher Mouth" },
                { "CREATUREMOUTHLASER", "Creature Mouth Laser" },
                { "CREATURERANGEDATTACKHEADSPITAOEHAZARD", "Creature Ranged Attack Head Spit AoE Hazard" },
                { "CREATURERANGEDATTACKMOUTH1POD", "Creature Ranged Attack Mouth1 Pod" },
                { "CREATURERANGEDATTACKMOUTH1QUILL", "Creature Ranged Attack Mouth1 Quill" },
                { "CREATURERANGEDATTACKMOUTH1ROCK", "Creature Ranged Attack Mouth1 Rock" },
                { "CREATURERANGEDATTACKMOUTH1SHOUT", "Creature Ranged Attack Mouth1 Shout" },
                { "CREATURERANGEDATTACKMOUTHBASE", "Creature Ranged Attack Mouth Base" },
                { "CREATURERANGEDATTACKMOUTHBASESECONDARY", "Creature Ranged Attack Mouth Base Secondary" },
                { "CREATURERANGEDATTACKMOUTHELECTRICARC", "Creature Ranged Attack Mouth Electric Arc" },
                { "CREATURERANGEDATTACKMOUTHENERGYORB", "Creature Ranged Attack Mouth Energy Orb" },
                { "CREATURERANGEDATTACKMOUTHEXPLOSIVECLOUD", "Creature Ranged Attack Mouth ExplosiveCloud" },
                { "CREATURERANGEDATTACKMOUTHFIRE", "Creature Ranged Attack Mouth Fire" },
                { "CREATURERANGEDATTACKMOUTHICE", "Creature Ranged Attack Mouth Ice" },
                { "CREATURERANGEDATTACKMOUTHNOXIOUSCLOUD", "Creature Ranged Attack Mouth NoxiousCloud" },
                { "CREATURERANGEDATTACKMOUTHOXYGEN", "Creature Ranged Attack Mouth Oxygen" },
                { "CREATURERANGEDATTACKMOUTHSONICBLAST", "Creature Ranged Attack Mouth Sonic Blast" },
                { "CREATURERANGEDATTACKMOUTHSPIT", "Creature Ranged Attack Mouth Spit" },
                { "CREATURERANGEDATTACKMOUTHSPITAOEHAZARD", "Creature Ranged Attack Mouth Spit AoE Hazard" },
                { "CREATURERANGEDATTACKMOUTHVOMIT", "Creature Ranged Attack Mouth Vomit" },
                { "CREATURETAILGRENADE", "Creature Tail Grenade" },
                { "CREATURETAILRANGEDATTACK", "CreatureTailRangedAttack" },
                { "CRMINIBOTRANGEDATTACK_MOUTH1_LASER", "crMiniBotRangedAttack_Mouth1_LASER" },
                { "CRUCIBLEBLADE", "Crucible Blade" },
                { "CRYOMINE", "Cryo Mine" },
                { "CUTTER", "Cutter" },
                { "CUTTERELITECREWONLY", "Cutter ELITE CREW ONLY" },
                { "DANGAN27AUTOCANNON", "Dangan 27 Autocannon" },
                { "DANGAN27CANNON", "Dangan 27 Cannon" },
                { "DANGANWCANNON", "Dangan W Cannon" },
                { "DANGANWRFAUTOCANNON", "Dangan W RF Autocannon" },
                { "DEVASTATOR1500MISSILELAUNCHER", "Devastator 1500 missile launcher" },
                { "DEVASTATOR1510MISSILELAUNCHER", "Devastator 1510 missile launcher" },
                { "DISCARDEDSIDESTAR", "Discarded Sidestar" },
                { "DISRUPTER3300ELECTRONBEAM", "Disrupter 3300 electron beam" },
                { "DISRUPTER3310PROTONBEAM", "Disrupter 3310 proton beam" },
                { "DISRUPTER3330AHELIONOSCILLATOR", "Disrupter 3330A helion oscillator" },
                { "DISRUPTER3340ALPHAOSCILLATOR", "Disrupter 3340 alpha oscillator" },
                { "DISRUPTER3340ALPHAOSCILLATORTURRET", "Disrupter 3340 alpha oscillator Turret" },
                { "DISRUPTOR3300AELECTRONOSCILLATOR", "Disruptor 3300A electron oscillator" },
                { "DISRUPTOR3310APROTONOSCILLATOR", "Disruptor 3310A proton oscillator" },
                { "DISRUPTOR3320AAUTONEUTRONBEAM", "Disruptor 3320A Auto Neutron Beam" },
                { "DISRUPTOR3320NEUTRONBEAM", "Disruptor 3320 Neutron Beam" },
                { "DISRUPTOR3320NEUTRONTURRET", "Disruptor 3320  Neutron Turret" },
                { "DISRUPTOR3330HELIONBEAM", "Disruptor 3330 helion beam" },
                { "DISRUPTOR3340ALPHABEAM", "Disruptor 3340 alpha beam" },
                { "DOGFIGHT", "Dogfight" },
                { "DOUBLEEDGEDHATCHET", "Double Edged Hatchet" },
                { "DRAGON221IRLASER", "Dragon 221 IR Laser" },
                { "DRAGON221MW_LASER", "Dragon 221 MW_Laser" },
                { "DRAGON221PMWPULSELASER", "Dragon 221P MW pulse laser" },
                { "DRAGON231PIRPULSELASER", "Dragon 231P IR Pulse Laser" },
                { "DRAGON241LLASER", "Dragon 241 Llaser" },
                { "DRAGON241PPULSELASER", "Dragon 241P Pulse Laser" },
                { "DRAGON241PPULSELASERTURRET", "Dragon 241P Pulse Laser Turret" },
                { "DRAGON251PUVPULSELASER", "Dragon 251P UV Pulse Laser" },
                { "DRAGON251UVLASER", "Dragon 251 UV Laser" },
                { "DRAGON261PSXPULSELASER", "Dragon 261P SX Pulse Laser" },
                { "DRAGON261SXLASER", "Dragon 261 SX Laser" },
                { "DRAGON261SXLASERTURRET", "Dragon 261 SX Laser Turret" },
                { "DRUMBEAT", "Drum Beat" },
                { "ECLIPTICPISTOL", "Ecliptic Pistol" },
                { "EMBER", "Ember" },
                { "EMCANNON", "EM Cannon" },
                { "EMP1000BROADBANDSUPPRESSOR", "EMP-1000 broadband suppressor" },
                { "EMP200MODULATEDSUPPRESSOR", "EMP-200 modulated suppressor" },
                { "EMP500STOCHASTICSUPPRESSOR", "EMP-500 stochastic suppressor" },
                { "EMP80SUPPRESSOR", "EMP-80 suppressor" },
                { "ENFORCER", "Enforcer Tactical Pistol" },
                { "EON", "Eon" },
                { "EONCOMPANIONONLY", "Eon COMPANION ONLY" },
                { "EQUINOX", "Equinox" },
                { "ERADICATOR75MEVNEUTRONBEAM", "Eradicator 75MeV neutron beam" },
                { "ERADICATORRF75MEVNEUTRONBEAM", "Eradicator-RF 75MeV neutron beam" },
                { "ERADICATORRF75MEVNEUTRONBEAMTURRET", "Eradicator-RF 75MeV neutron beam turret" },
                { "EXTERMINATOR160MEVHELIONBEAM", "Exterminator 160MeV helion beam" },
                { "EXTERMINATORRF160MEVHELIONBEAM", "Exterminator-RF 160MeV helion beam" },
                { "FIREBOLT4000STOCHASTICSUPPRESSOR", "Firebolt 4000 stochastic suppressor" },
                { "FLAIRE15MWIRLASER", "Flaire 15mw IR laser" },
                { "FLAREP15MWIRPULSELASER", "Flare-P 15mw IR pulse laser" },
                { "FRAGGRENADE", "Frag Grenade" },
                { "FRAGMENTATIONMINE", "Fragmentation Mine" },
                { "FULMINATOR8000BROADBANDSUPPRESSOR", "Fulminator 8000 broadband suppressor" },
                { "GRAVITYTORPEDO", "Gravity Torpedo" },
                { "GREASEGUN", "M3 SMG Grease Gun" },
                { "GRENDEL", "Grendel" },
                { "GRENDELELITECREWONLY", "Grendel ELITE CREW ONLY" },
                { "HARDTARGET", "Hard Target" },
                { "HARDTARGETELITECREWONLY", "Hard Target ELITE CREW ONLY" },
                { "HUNTERMAG350MISSILELAUNCHER", "Hunter Mag-350 missile launcher" },
                { "HUNTERMAG450MISSILELAUNCHER", "Hunter Mag-450 missile launcher" },
                { "IMPACTGRENADE", "Impact Grenade" },
                { "INCENDIARYGRENADE", "Incendiary Grenade" },
                { "INFERNOMINE", "Inferno Mine" },
                { "INFILTRATORSC01MISSILELAUNCHER", "Infiltrator SC-01 missile launcher" },
                { "INFILTRATORSC02MISSILELAUNCHER", "Infiltrator SC-02 missile launcher" },
                { "JISHAKUALNICORAILGUN", "Jishaku AlNiCo railgun" },
                { "JISHAKUALNICORFRAILGUN", "Jishaku AlNiCo RF railgun" },
                { "JISHAKUFERAILGUN", "Jishaku Fe railgun" },
                { "JISHAKUFERFRAILGUN", "Jishaku Fe RF railgun" },
                { "JISHAKUFERFRAILGUNTURRET", "Jishaku Fe RF railgun turret" },
                { "JISHAKUNDRAILGUN", "Jishaku Nd Railgun" },
                { "JISHAKUNDRFRAILGUN", "Jishaku Nd RF railgun" },
                { "JISHAKUNDRFRAILGUNTURRET", "Jishaku Nd RF railgun Turret" },
                { "KE20ACANNON", "KE-20A cannon" },
                { "KE20CANNON", "KE-20 cannon" },
                { "KE31AAUTOCANNON", "KE-31A Autocannon" },
                { "KE31CANNON", "KE-31 Cannon" },
                { "KE42ACANNON", "KE-42A cannon" },
                { "KE42CANNON", "KE-42 cannon" },
                { "KE42CANNONTURRET", "KE-42 cannon turret" },
                { "KE49ACANNON", "KE-49A cannon" },
                { "KE49CANNON", "KE-49 cannon" },
                { "KODAMA", "Kodama" },
                { "KODAMAELITECREWONLY", "Kodama ELITE CREW ONLY" },
                { "KRAKEN", "Kraken" },
                { "LASERCANNONUC10X", "Laser Cannon UC-10X" },
                { "LAWGIVER", "Lawgiver" },
                { "LAWGIVERCOMPANIONONLY", "Lawgiver COMPANION ONLY" },
                { "LAWGIVERELITECREW", "Lawgiver - ELITE CREW" },
                { "M1919", "Old Earth Pistol" },
                { "M3SMG", "M3 SMG" },
                { "MAELSTROM", "Maelstrom" },
                { "MAGPULSE", "MagPulse" },
                { "MAGSHEAR", "MagShear" },
                { "MAGSHOT", "MagShot" },
                { "MAGSNIPER", "MagSniper" },
                { "MAGSTORM", "MagStorm" },
                { "MARAUDER114ANCAUTORAILGUN", "Marauder 114ANC Auto Railgun" },
                { "MARAUDER114ANCRAILGUN", "Marauder 114ANC Railgun" },
                { "MARAUDER115NAUTORAILGUN", "Marauder 115N Auto Railgun" },
                { "MARAUDER115NRAILGUN", "Marauder 115N railgun" },
                { "MARAUDER115NRAILGUNTURRET", "Marauder 115N railgun Turret" },
                { "MAULER104LAUTOCANNON", "Mauler 104L autocannon" },
                { "MAULER104LCANNON", "Mauler 104L cannon" },
                { "MAULER105UAUTOCANNON", "Mauler 105U autocannon" },
                { "MAULER105UCANNON", "Mauler 105U cannon" },
                { "MAULER106SSHOTCANNON", "Mauler 106S Shot-Cannon" },
                { "MAULER106TAUTOCANNON", "Mauler 106T autocannon" },
                { "MAULER106TAUTOCANNONTURRET", "Mauler 106T autocannon turret" },
                { "MAULER106TCANNON", "Mauler 106T cannon" },
                { "MAULER107IAUTOCANNON", "Mauler 107I autocannon" },
                { "MAULER107ICANNON", "Mauler 107I cannon" },
                { "MGPBALLISTICRIFLE", "MGP Ballistic Rifle" },
                { "MGPLASER", "MGP Laser Rifle" },
                { "MGPLASERRIFLE", "MGP Laser Rifle" },
                { "MICROGUN", "Microgun" },
                { "MKE4AAUTOGAUSSGUN", "MKE-4A Auto Gauss Gun" },
                { "MKE4GAUSSGUN", "MKE-4 Gauss Gun" },
                { "MKE9AAUTOGAUSSGUN", "MKE-9A Auto Gauss Gun" },
                { "MKE9GAUSSGUN", "MKE-9 Gauss Gun" },
                { "MODELATRACKER", "ModelATracker" },
                { "NEGOTIATOR", "Negotiator" },
                { "NEGOTIATORELITECREWONLY", "Negotiator ELITE CREW ONLY" },
                { "NOVABLAST", "Novablast Disruptor" },
                { "NOVABLASTDISRUPTOR", "Novablast Disruptor" },
                { "NOVALIGHT", "Novalight" },
                { "NOVALIGHTELITECREWONLY", "Novalight ELITE CREW ONLY" },
                { "NOVASTRIKESNIPER", "Arboron Novastrike Sniper" },
                { "NULLFIER1750MODULATEDSUPPRESSOR", "Nullfier 1750 modulated suppressor" },
                { "OBLITERATOR250MEVALPHABEAM", "Obliterator 250MeV Alpha Beam" },
                { "OBLITERATOR250MEVALPHATURRET", "Obliterator 250MeV Alpha Turret" },
                { "OBLITERATORRF250MEVALPHABEAM", "Obliterator-RF 250MeV alpha beam" },
                { "OEREVOLVER", "Custom Old Earth Revolver" },
                { "OLDEARTHAR", "Old Earth Assault Rifle" },
                { "OLDEARTHASSAULTRIFLE", "Old Earth Assault Rifle" },
                { "OLDEARTHHUNTINGRIFLE", "Old Earth Hunting Rifle" },
                { "OLDEARTHPISTOL", "Old Earth Pistol" },
                { "OLDEARTHPISTOLELITECREWONLY", "Old Earth Pistol ELITE CREW ONLY" },
                { "OLDEARTHREVOLVER", "Custom Old Earth Revolver" },
                { "OLDEARTHSHOTGUN", "Old Earth Shotgun" },
                { "ORION", "Orion" },
                { "ORIONELITECREWONLY", "Orion ELITE CREW ONLY" },
                { "ORIONNOTPLAYABLE", "Orion NOT PLAYABLE" },
                { "OSMIUMDAGGER", "Osmium Dagger" },
                { "PACIFIER", "Pacifier" },
                { "PACIFIERELITECREWONLY", "Pacifier ELITE CREW ONLY" },
                { "PARTICLEBEAMTURRET", "Particle Beam Turret" },
                { "PARTICLEGRENADE", "Particle Grenade" },
                { "PARTICLEMACHINEGUN", "Va'ruun Starstorm" },
                { "PARTICLEROCKETLAUNCHER", "Va'ruun Penumbra" },
                { "PB100NEUTRONBEAM", "PB-100 neutron beam" },
                { "PB175HELIONBEAM", "PB-175 helion beam" },
                { "PB300ALPHAPROJECTOR", "PB-300 alpha projector" },
                { "PB30ELECTRONBEAM", "PB-30 Electron Beam" },
                { "PB50PROTONPROJECTOR", "PB-50 proton projector" },
                { "PBO100AUTONEUTRONBEAM", "PBO-100 auto neutron beam" },
                { "PBO100AUTONEUTRONBEAMTURRET", "PBO-100 auto neutron beam turret" },
                { "PBO175AUTOHELIONBEAM", "PBO-175 auto helion beam" },
                { "PBO300ALPHAAUTOPROJECTOR", "PBO-300 alpha autoprojector" },
                { "PBO30ELECTRONAUTOPROJECTOR", "PBO-30 electron autoprojector" },
                { "PBO50PROTONAUTOPROJECTOR", "PBO-50 proton autoprojector" },
                { "PLASMACUTTER", "Arc Might Plasma Cutter" },
                { "PULSELASER", "Pulse Laser" },
                { "PULSELASERTURRET", "Pulse Laser Turret" },
                { "PUMPSHOTGUN", "Old Earth Shotgun" },
                { "RATTLER", "Rattler" },
                { "RATTLERELITECREWONLY", "Rattler ELITE CREW ONLY" },
                { "RAVAGER20MEVELECTRONBEAM", "Ravager 20MeV electron beam" },
                { "RAVAGERRF20MEVELECTRONBEAM", "Ravager-RF 20MeV electron beam" },
                { "RAZORBACK", "Razorback" },
                { "RAZORBACKELITECREWONLY", "Razorback ELITE CREW ONLY" },
                { "REDEEMEDBLADE", "Va'ruun Schimaz" },
                { "REGULATOR", "Regulator" },
                { "REGULATORELITECREWONLY", "Regulator ELITE CREW ONLY" },
                { "RESCUEAXE", "Rescue Axe" },
                { "REZA10PHZUVLASER", "Reza 10 PHz UV Laser" },
                { "REZA10PHZUVPULSELASER", "Reza 10 PHz UV Pulse Laser" },
                { "REZA10PHZUVPULSELASERTURRET", "Reza 10 PHz UV Pulse Laser Turret" },
                { "REZA300PHZSXLASER", "Reza 300 PHz SX Laser" },
                { "REZA300PHZSXPULSELASER", "Reza 300 PHz SX Pulse Laser" },
                { "REZA300PHZSXPULSELASERTURRET", "Reza 300 PHz SX Pulse Laser Turret" },
                { "REZA30THZIRLASER", "Reza 30 THz IR Laser" },
                { "REZA30THZIRPULSELASER", "Reza 30 THz IR Pulse Laser" },
                { "REZA45GHZMWLASER", "Reza 45 GHz MW laser" },
                { "REZA45GHZMWPULSELASER", "Reza 45 GHz MW Pulse Laser" },
                { "REZA600THZLASER", "Reza 600 THz Laser" },
                { "REZA600THZPULSELASER", "Reza 600 THz Pulse Laser" },
                { "RIGHTARM_FIREAUTO", "RightArm_FireAuto" },
                { "RIPSHANK", "Ripshank" },
                { "ROCKETLAUNCHER", "Negotiator" },
                { "RUSSIANASSAULTRIFLE", "Old Earth Assault Rifle" },
                { "RUSSIANHR", "Old Earth Hunting Rifle" },
                { "RUSSIANHUNTINGRIFLE", "Old Earth Hunting Rifle" },
                { "SCORCH60MWLASER", "Scorch 60mw Laser" },
                { "SCORCHP60MWPULSELASER", "Scorch-P 60mw Pulse Laser" },
                { "SCORCHP60MWPULSELASERTURRET", "Scorch-P 60mw Pulse Laser Turret" },
                { "SCORCHS80MWLASERTURRET", "Scorch-S 80mw Laser Turret" },
                { "SEOKGUHBLADE", "Seokguh Blade" },
                { "SHOTTY", "Shotty" },
                { "SHOTTYELITECREWONLY", "Shotty ELITE CREW ONLY" },
                { "SHRAPNELGRENADE", "Shrapnel Grenade" },
                { "SIDESTAR", "Sidestar" },
                { "SIDESTARELITECREWONLY", "Sidestar ELITE CREW ONLY" },
                { "SINGE4MWMWLASER", "Singe 4mw MW laser" },
                { "SINGEP4MWMWPULSELASER", "Singe-P 4mw MW pulse laser" },
                { "SOLARFLAREBEAM", "Solar Flare Beam" },
                { "SOLARFLAREBEAMII", "Solar Flare Beam II" },
                { "SOLARFLAREBEAMIII", "Solar Flare Beam III" },
                { "SOLSTICE", "Solstice" },
                { "SOLSTICECOMPANIONONLY", "Solstice COMPANION ONLY" },
                { "SPARK750SUPPRESSOR", "Spark 750 suppressor" },
                { "STUNMINE", "Stun Mine" },
                { "SUPAKU110GCSUPPRESSOR", "Supaku 110gc suppressor" },
                { "SUPAKU250GCMODULATEDSUPPRESSOR", "Supaku 250gc modulated suppressor" },
                { "SUPAKU600GCSTOCHASTICSUPPRESSOR", "Supaku 600gc stochastic suppressor" },
                { "SUPERNOVA", "Supernova" },
                { "SUPERNOVAII", "Supernova II" },
                { "SUPERNOVAIII", "Supernova III" },
                { "SUPERSHOTGUN", "Super Shotgun" },
                { "TANTO", "Tanto" },
                { "TARGETINGLASER", "Targeting Laser" },
                { "TATSU500EMFIELDSUPPRESSOR", "Tatsu 500EM Field Suppressor" },
                { "TATSU501EMINVERTINGSUPPRESSOR", "Tatsu 501EM inverting suppressor" },
                { "TESLAPYLON", "Tesla Pylon" },
                { "TOMBSTONE", "Tombstone" },
                { "TOMBSTONEELITECREWONLY", "Tombstone ELITE CREW ONLY" },
                { "TORCH250MWLASER", "Torch 250mw Laser" },
                { "TORCHP250MWUVPULSELASER", "Torch-P 250mw UV Pulse Laser" },
                { "TOXICGASMINE", "Toxic Gas Mine" },
                { "TSUKISASU13KMISSILELAUNCHER", "Tsukisasu 13K missile launcher" },
                { "TSUKISASU19KMISSILELAUNCHER", "Tsukisasu 19K missile launcher" },
                { "TSUKISASU25KMISSILELAUNCHER", "Tsukisasu 25k missile launcher" },
                { "TSUKISASU33KMISSILELAUNCHER", "Tsukisasu 33k missile launcher" },
                { "TSUKISASU40KMISSILELAUNCHER", "Tsukisasu 40k missile launcher" },
                { "UCNAVALCUTLASS", "UC Naval Cutlass" },
                { "UNARMEDBIPEDA_BASE", "UnarmedBipedA_Base" },
                { "UNARMEDBIPEDA_HEAD", "UnarmedBipedA_Head" },
                { "UNARMEDBIPEDA_MOUTH", "UnarmedBipedA_Mouth" },
                { "UNARMEDBIPEDA_TAIL", "UnarmedBipedA_Tail" },
                { "UNARMEDFLYERA_CLAW", "UnarmedFlyerA_Claw" },
                { "UNARMEDFLYERA_HEAD", "UnarmedFlyerA_Head" },
                { "UNARMEDHOPPERA_BASE", "UnarmedHopperA_Base" },
                { "UNARMEDHOPPERA_CLAW", "UnarmedHopperA_Claw" },
                { "UNARMEDHOPPERA_HEAD", "UnarmedHopperA_Head" },
                { "UNARMEDHOPPERA_TAIL", "UnarmedHopperA_Tail" },
                { "UNARMEDMANTAA_BASE", "UnarmedMantaA_Base" },
                { "UNARMEDMANTIDA_BASE", "UnarmedMantidA_Base" },
                { "UNARMEDMANTIDA_CLAW", "UnarmedMantidA_Claw" },
                { "UNARMEDMANTIDA_HEAD", "UnarmedMantidA_Head" },
                { "UNARMEDMANTIDA_MOUTH", "UnarmedMantidA_Mouth" },
                { "UNARMEDMANTIDA_TAIL", "UnarmedMantidA_Tail" },
                { "UNARMEDMINIBOTA", "UnarmedMiniBotA" },
                { "UNARMEDOCTOPEDEA_BASE", "UnarmedOctopedeA_Base" },
                { "UNARMEDOCTOPEDEA_CLAW", "UnarmedOctopedeA_Claw" },
                { "UNARMEDOCTOPEDEA_HEAD", "UnarmedOctopedeA_Head" },
                { "UNARMEDOCTOPEDEA_TAIL", "UnarmedOctopedeA_Tail" },
                { "UNARMEDQUADRUPEDA_BASE", "UnarmedQuadrupedA_Base" },
                { "UNARMEDQUADRUPEDA_CLAW", "UnarmedQuadrupedA_Claw" },
                { "UNARMEDQUADRUPEDA_HEAD", "UnarmedQuadrupedA_Head" },
                { "UNARMEDQUADRUPEDA_MOUTH", "UnarmedQuadrupedA_Mouth" },
                { "UNARMEDQUADRUPEDA_TAIL", "UnarmedQuadrupedA_Tail" },
                { "UNARMEDQUADRUPEDC_BASE", "UnarmedQuadrupedC_Base" },
                { "UNARMEDQUADRUPEDC_CLAW", "UnarmedQuadrupedC_Claw" },
                { "UNARMEDQUADRUPEDC_HEAD", "UnarmedQuadrupedC_Head" },
                { "UNARMEDQUADRUPEDC_MOUTH", "UnarmedQuadrupedC_Mouth" },
                { "UNARMEDQUADRUPEDC_TAIL", "UnarmedQuadrupedC_Tail" },
                { "UNARMEDSWIMMERA_BASE", "UnarmedSwimmerA_Base" },
                { "UNARMEDTERRORMORPH_CLAW", "UnarmedTerrormorph_Claw" },
                { "UNARMEDTERRORMORPH_HEAD", "UnarmedTerrormorph_Head" },
                { "UNARMEDTERRORMORPH_MOUTH", "UnarmedTerrormorph_Mouth" },
                { "UNARMEDTERRORMORPH_MOUTH1_RANGED", "UnarmedTerrormorph_Mouth1_Ranged" },
                { "UNARMEDTERRORMORPH_TAIL", "UnarmedTerrormorph_Tail" },
                { "UNARMEHOPPERA_MOUTH", "UnarmeHopperA_Mouth" },
                { "URBANEAGLE", "Urban Eagle" },
                { "URBANEAGLEELITECREWONLY", "Urban Eagle ELITE CREW ONLY" },
                { "VANGAURDHELLFIREAUTOCANNON", "Vangaurd Hellfire Autocannon" },
                { "VANGUARDARESPARTICLECANNON", "Vanguard Ares Particle Cannon" },
                { "VANGUARDOBLITERATORAUTOPROJECTOR", "Vanguard Obliterator Autoprojector" },
                { "VANGUARDSTARSEEKERPULSELASER", "Vanguard Starseeker Pulse Laser" },
                { "VANGUARDTEMPESTCE13MISSILELAUNCHER", "Vanguard Tempest CE-13 Missile Launcher" },
                { "VAPORIZER35MEVPROTONBEAM", "Vaporizer 35MeV proton beam" },
                { "VAPORIZERRF35MEVPROTONBEAM", "Vaporizer-RF 35MeV proton beam" },
                { "VARUUNEQUINOX", "Va'ruun Starlash" },
                { "VARUUNINFLICTOR", "Va'ruun Inflictor" },
                { "VARUUNLONGFANG", "Va'ruun Longfang" },
                { "VARUUNORION", "Va'ruun Longfang" },
                { "VARUUNPAINBLADE", "Va'ruun Painblade" },
                { "VARUUNPENUMBRA", "Va'ruun Penumbra" },
                { "VARUUNQUICKSTRIKE", "Va'ruun Quickstrike" },
                { "VARUUNSCHIMAZ", "Va'ruun Schimaz" },
                { "VARUUNSOLSTICE", "Va'ruun Quickstrike" },
                { "VARUUNSTARLASH", "Va'ruun Starlash" },
                { "VARUUNSTARSHARD", "Va'ruun Starshard" },
                { "VARUUNSTARSTORM", "Va'ruun Starstorm" },
                { "VASCOEQUINOX", "Vasco EquiNOX" },
                { "VSS", "Old Earth Hunting Rifle" },
                { "WAKIZASHI", "Wakizashi" },
                { "XM2311", "XM-2311" },
            };
    }

    class NativeMasterFlagCache : Noggog.IReadOnlyCache<Mutagen.Bethesda.Plugins.Records.IModMasterStyledGetter, Mutagen.Bethesda.Plugins.ModKey>
    {
        private readonly Mutagen.Bethesda.Plugins.Order.ILoadOrderGetter<Mutagen.Bethesda.Plugins.Order.IModListingGetter<Mutagen.Bethesda.Starfield.IStarfieldModGetter>> _loadOrder;
        private readonly Dictionary<Mutagen.Bethesda.Plugins.ModKey, Mutagen.Bethesda.Plugins.Records.IModMasterStyledGetter> _extraMasters = new();

        public NativeMasterFlagCache(Mutagen.Bethesda.Plugins.Order.ILoadOrderGetter<Mutagen.Bethesda.Plugins.Order.IModListingGetter<Mutagen.Bethesda.Starfield.IStarfieldModGetter>> loadOrder)
        { 
            _loadOrder = loadOrder; 
        }

        // A plugin's size (Small/Medium/Full), read from its own header flags
        public static Mutagen.Bethesda.Plugins.MasterStyle GetStyle(Mutagen.Bethesda.Starfield.StarfieldModHeader.HeaderFlag flags)
        {
            if (flags.HasFlag(Mutagen.Bethesda.Starfield.StarfieldModHeader.HeaderFlag.Light)) return Mutagen.Bethesda.Plugins.MasterStyle.Small;
            if (flags.HasFlag(Mutagen.Bethesda.Starfield.StarfieldModHeader.HeaderFlag.Medium)) return Mutagen.Bethesda.Plugins.MasterStyle.Medium;
            return Mutagen.Bethesda.Plugins.MasterStyle.Full;
        }

        // Every official darkstarpatch_*.esm has the Master (ESM) flag, so every patch gets it (Lint F07). The size flag
        // (Light/Medium/Full) is picked by Mutagen when it writes: HeaderSizeFlags = Smallest in CreateWriteParameters,
        // the smallest size whose object-ID range holds the patch's own records. The caller passes its own console prefix.
        public static void SetPatchMasterFlag(StarfieldMod patchMod, Action<string> log)
        {
            int recordCount = patchMod.EnumerateMajorRecords().Count();
            uint maxLocalId = patchMod.EnumerateMajorRecords()
                .Where(r => r.FormKey.ModKey == patchMod.ModKey)
                .Select(r => r.FormKey.ID)
                .DefaultIfEmpty(0u)
                .Max();
            log($"Flagging patch as Master; Mutagen picks its size on write. Total Records: {recordCount} (Max Local FormID: 0x{maxLocalId:X})");
            patchMod.ModHeader.Flags |= Mutagen.Bethesda.Starfield.StarfieldModHeader.HeaderFlag.Master;
        }

        // For a mod read straight from disk because it isn't in the load order (a target picked outside Data).
        // Without this, Mutagen has no size or sort position for it and refuses to write the patch.
        public void AddExtraMaster(Mutagen.Bethesda.Starfield.IStarfieldModGetter? mod)
        {
            if (mod == null || _loadOrder.ContainsKey(mod.ModKey) || _extraMasters.ContainsKey(mod.ModKey)) return;
            _extraMasters[mod.ModKey] = new DummyMasterStyle() { ModKey = mod.ModKey, MasterStyle = GetStyle(mod.ModHeader.Flags) };
        }

        // Mutagen builds the master list itself from what the patch references. We only tell it the
        // load order to sort by (like xEdit's "Sort Masters") and each master's real size.
        // HeaderSizeFlags = Smallest: Mutagen gives the patch the smallest size flag whose object-ID range holds its own
        // records (Light up to 0xFFF, Medium up to 0xFFFF, else Full), as SetPatchSizeFlag used to.
        // RecordCount = Iterate: HEDR's record count is records + groups, as the Creation Kit and xEdit write it (both
        // proven with a test save, 2026-11-28, notes/mutagen/hedr_record_count.md) and as darkstar.esm and every official
        // darkstarpatch_*.esm store it. Mutagen's default for a new Starfield mod is records + 1, Bethesda's release builds'
        // count. The game doesn't use the number.
        public BinaryWriteParameters CreateWriteParameters() => new BinaryWriteParameters()
        {
            MasterFlagsLookup = this,
            MastersListOrdering = new MastersListOrderingByLoadOrder(Keys),
            FormIDCompaction = FormIDCompactionOption.Iterate,
            HeaderSizeFlags = HeaderSizeFlagsOption.Smallest,
            RecordCount = RecordCountOption.Iterate
        };

        public Mutagen.Bethesda.Plugins.Records.IModMasterStyledGetter TryGetValue(Mutagen.Bethesda.Plugins.ModKey key)
        {
            if (_extraMasters.TryGetValue(key, out var extra)) return extra;

            var listing = _loadOrder.ListedOrder.FirstOrDefault(x => x.ModKey == key);
            var style = new DummyMasterStyle() { ModKey = key, MasterStyle = Mutagen.Bethesda.Plugins.MasterStyle.Full };
            if (listing != null && listing.Mod != null)
            {
                style.MasterStyle = GetStyle(listing.Mod.ModHeader.Flags);
            }
            return style;
        }
        public int Count => _loadOrder.Count + _extraMasters.Count;
        public bool ContainsKey(Mutagen.Bethesda.Plugins.ModKey key) => _extraMasters.ContainsKey(key) || _loadOrder.ContainsKey(key);
        public Mutagen.Bethesda.Plugins.Records.IModMasterStyledGetter this[Mutagen.Bethesda.Plugins.ModKey key] => TryGetValue(key);
        public IEnumerable<Mutagen.Bethesda.Plugins.ModKey> Keys => _loadOrder.ListedOrder.Select(x => x.ModKey).Concat(_extraMasters.Keys).Distinct();
        public IEnumerable<Mutagen.Bethesda.Plugins.Records.IModMasterStyledGetter> Items => Keys.Select(k => TryGetValue(k));
        public IEnumerator<Noggog.IKeyValue<Mutagen.Bethesda.Plugins.ModKey, Mutagen.Bethesda.Plugins.Records.IModMasterStyledGetter>> GetEnumerator()
        {
            foreach (var key in Keys)
            {
                yield return new Noggog.KeyValue<Mutagen.Bethesda.Plugins.ModKey, Mutagen.Bethesda.Plugins.Records.IModMasterStyledGetter>(key, TryGetValue(key));
            }
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
    public class DummyMasterStyle : Mutagen.Bethesda.Plugins.Records.IModMasterStyledGetter
    {
        public Mutagen.Bethesda.Plugins.MasterStyle MasterStyle { get; set; } = Mutagen.Bethesda.Plugins.MasterStyle.Full;
        public Mutagen.Bethesda.Plugins.ModKey ModKey { get; set; }
    }

}


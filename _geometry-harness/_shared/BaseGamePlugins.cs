namespace HarnessShared;

// The base-game plugin file names the probes split their populations by (rule 12: Bethesda-on-Bethesda is a population of
// its own), and the unofficial patch's name beside them. One definition; every comparison ignores case, as Windows and
// Mutagen's ModKey do. Creation Club plugins are not in Names: a caller that counts them as Bethesda asks IsCreationClub
// too (PluginKinds.IsBethesda), and navownprobe deliberately does not (decided 2026-09-28).
public static class BaseGamePlugins
{
    /// <summary>Bethesda's shipped game files.</summary>
    public static readonly IReadOnlySet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    { "Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm", "SkyrimVR.esm", "_ResourcePack.esl" };

    /// <summary>The unofficial patch, a population of its own beside the base game.</summary>
    public const string Ussep = "Unofficial Skyrim Special Edition Patch.esp";

    public static bool IsBaseGame(string fileName) => Names.Contains(fileName);
    /// <summary>The Creation Club plugins Bethesda published, as the game's own Skyrim.ccc names them (all 74). Matched whole: a mod
    /// whose name only starts with "cc", such as "CC Harbour Fix.esp", is a mod.</summary>
    public static readonly IReadOnlySet<string> CreationClub = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ccAFDSSE001-DweSanctuary.esm", "ccASVSSE001-ALMSIVI.esm", "ccBGSSSE001-Fish.esm", "ccBGSSSE002-ExoticArrows.esl",
        "ccBGSSSE003-Zombies.esl", "ccBGSSSE004-RuinsEdge.esl", "ccBGSSSE005-Goldbrand.esl", "ccBGSSSE006-StendarsHammer.esl",
        "ccBGSSSE007-Chrysamere.esl", "ccBGSSSE008-Wraithguard.esl", "ccBGSSSE010-PetDwarvenArmoredMudcrab.esl", "ccBGSSSE011-HrsArmrElvn.esl",
        "ccBGSSSE012-HrsArmrStl.esl", "ccBGSSSE013-Dawnfang.esl", "ccBGSSSE014-SpellPack01.esl", "ccBGSSSE016-Umbra.esm",
        "ccBGSSSE018-Shadowrend.esl", "ccBGSSSE019-StaffofSheogorath.esl", "ccBGSSSE020-GrayCowl.esl", "ccBGSSSE021-LordsMail.esl",
        "ccBGSSSE025-AdvDSGS.esm", "ccBGSSSE031-AdvCyrus.esm", "ccBGSSSE034-MntUni.esl", "ccBGSSSE035-PetNHound.esl",
        "ccBGSSSE036-PetBWolf.esl", "ccBGSSSE037-Curios.esl", "ccBGSSSE038-BowofShadows.esl", "ccBGSSSE040-AdvObGobs.esl",
        "ccBGSSSE041-NetchLeather.esl", "ccBGSSSE043-CrossElv.esl", "ccBGSSSE045-Hasedoki.esl", "ccBGSSSE050-BA_Daedric.esl",
        "ccBGSSSE051-BA_DaedricMail.esl", "ccBGSSSE052-BA_Iron.esl", "ccBGSSSE053-BA_Leather.esl", "ccBGSSSE054-BA_Orcish.esl",
        "ccBGSSSE055-BA_OrcishScaled.esl", "ccBGSSSE056-BA_Silver.esl", "ccBGSSSE057-BA_Stalhrim.esl", "ccBGSSSE058-BA_Steel.esl",
        "ccBGSSSE059-BA_Dragonplate.esl", "ccBGSSSE060-BA_Dragonscale.esl", "ccBGSSSE061-BA_Dwarven.esl", "ccBGSSSE062-BA_DwarvenMail.esl",
        "ccBGSSSE063-BA_Ebony.esl", "ccBGSSSE064-BA_Elven.esl", "ccBGSSSE066-Staves.esl", "ccBGSSSE067-DaedInv.esm",
        "ccBGSSSE068-Bloodfall.esl", "ccBGSSSE069-Contest.esl", "ccCBHSSE001-Gaunt.esl", "ccEDHSSE001-NorJewel.esl",
        "ccEDHSSE002-SplKntSet.esl", "ccEDHSSE003-Redguard.esl", "ccEEJSSE001-Hstead.esm", "ccEEJSSE002-Tower.esl",
        "ccEEJSSE003-Hollow.esl", "ccEEJSSE004-Hall.esl", "ccEEJSSE005-Cave.esm", "ccFFBSSE001-ImperialDragon.esl",
        "ccFFBSSE002-CrossbowPack.esl", "ccFSVSSE001-Backpacks.esl", "ccKRTSSE001_Altar.esl", "ccMTYSSE001-KnightsoftheNine.esl",
        "ccMTYSSE002-VE.esl", "ccPEWSSE002-ArmsOfChaos.esl", "ccQDRSSE001-SurvivalMode.esl", "ccQDRSSE002-Firewood.esl",
        "ccRMSSSE001-NecroHouse.esl", "ccTWBSSE001-PuzzleDungeon.esm", "ccVSVSSE001-Winter.esl", "ccVSVSSE002-Pets.esl",
        "ccVSVSSE003-NecroArts.esl", "ccVSVSSE004-BeAFarmer.esl",
    };

    /// <summary>A Creation Club plugin Bethesda published (<see cref="CreationClub"/>).</summary>
    public static bool IsCreationClub(string fileName) => CreationClub.Contains(fileName);

    public static bool IsUssep(string fileName) => string.Equals(fileName, Ussep, StringComparison.OrdinalIgnoreCase);

    /// <summary>The two masters every plugin carries: Skyrim.esm and Update.esm (overlapprobe's default candidate filter).</summary>
    public static bool IsCoreMaster(string fileName) =>
        string.Equals(fileName, "Skyrim.esm", StringComparison.OrdinalIgnoreCase) || string.Equals(fileName, "Update.esm", StringComparison.OrdinalIgnoreCase);
}

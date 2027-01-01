using HarnessShared;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>Which plugins are Bethesda's: the published Creation Club files by name, never a mod whose name starts with "cc".</summary>
public class BaseGamePluginsTests
{
    [Theory]
    [InlineData("ccbgssse001-fish.esm")]
    [InlineData("ccBGSSSE025-AdvDSGS.esm")]
    [InlineData("ccQDRSSE001-SurvivalMode.esl")]
    [InlineData("ccKRTSSE001_Altar.esl")]        // the one published name with an underscore
    [InlineData("CCVSVSSE004-BeAFarmer.esl")]
    public void A_published_Creation_Club_plugin_is_Bethesdas(string name) => Assert.True(BaseGamePlugins.IsCreationClub(name));

    [Theory]
    [InlineData("CC Harbour Fix.esp")]
    [InlineData("ccFish.esm")]
    [InlineData("ccBGSSSE001-Fish Patch.esp")]
    [InlineData("ccBGSSSE001-Fish.esp")]
    [InlineData("Cc.esp")]
    public void A_mod_whose_name_starts_with_cc_is_a_mod(string name) => Assert.False(BaseGamePlugins.IsCreationClub(name));

    [Fact]
    public void The_list_holds_every_plugin_the_games_own_file_names() => Assert.Equal(74, BaseGamePlugins.CreationClub.Count);
}

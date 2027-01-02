using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Sim.Commands;

namespace Yaat.Client.Tests;

public class CallsignArgumentResolverTests
{
    private static readonly CommandScheme Scheme = CommandScheme.Default();

    private static AircraftModel Ac(string callsign) => new() { Callsign = callsign };

    private static IReadOnlyCollection<AircraftModel> Aircraft(params string[] callsigns) => [.. callsigns.Select(Ac)];

    [Fact]
    public void Follow_UniqueSubstring_Rewrites()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("FOLLOW AAL", Scheme, Aircraft("AAL1234"));

        Assert.Null(result.Error);
        Assert.Equal("FOLLOW AAL1234", result.Text);
    }

    [Fact]
    public void Follow_ExactMatch_LeavesUntouched()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("FOLLOW AAL1234", Scheme, Aircraft("AAL1234", "SWA456"));

        Assert.Null(result.Error);
        Assert.Equal("FOLLOW AAL1234", result.Text);
    }

    /// <summary>The side is never a callsign, also with an aircraft called, or containing, "L".</summary>
    [Theory]
    [InlineData("KEEP L 807", "KEEP L FDX3807")]
    [InlineData("keep right 807", "keep right FDX3807")]
    [InlineData("KEEP L", "KEEP L")]
    [InlineData("KEEP L L", "KEEP L L")]
    public void Keep_OnlyTheSecondArgumentIsACallsign(string input, string expected)
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite(input, Scheme, Aircraft("FDX3807", "L", "DAL12"));

        Assert.Null(result.Error);
        Assert.Equal(expected, result.Text);
    }

    [Fact]
    public void Followg_UniqueSubstring_Rewrites()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("FOLLOWG SWA", Scheme, Aircraft("SWA456", "AAL1234"));

        Assert.Null(result.Error);
        Assert.Equal("FOLLOWG SWA456", result.Text);
    }

    [Fact]
    public void Rtis_NoArg_LeavesUntouched()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("RTIS", Scheme, Aircraft("AAL1234"));

        Assert.Null(result.Error);
        Assert.Equal("RTIS", result.Text);
    }

    [Fact]
    public void Rtis_UniqueSubstring_Rewrites()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("RTIS AAL", Scheme, Aircraft("AAL1234", "SWA456"));

        Assert.Null(result.Error);
        Assert.Equal("RTIS AAL1234", result.Text);
    }

    [Fact]
    public void Rtisf_UniqueSubstring_Rewrites()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("RTISF SWA", Scheme, Aircraft("AAL1234", "SWA456"));

        Assert.Null(result.Error);
        Assert.Equal("RTISF SWA456", result.Text);
    }

    [Fact]
    public void Rtis_Ambiguous_ReturnsError()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("RTIS A", Scheme, Aircraft("AAL1234", "AWE5"));

        Assert.Null(result.Text);
        Assert.NotNull(result.Error);
        Assert.Contains("\"A\"", result.Error);
        Assert.Contains("AAL1234", result.Error);
        Assert.Contains("AWE5", result.Error);
    }

    [Fact]
    public void Rtis_DescriptiveClockArg_NotRewrittenAsCallsign()
    {
        AssertUnchanged("RTIS 3 5 N C172", Aircraft("UAL237", "SWA456"));
        AssertUnchanged("RTIS 3 5 N C172", Aircraft("UAL237", "UAL389"));
        AssertUnchanged("RTIS 3 5 N C172 045", Aircraft("UAL237", "SWA456"));
        AssertUnchanged("RTIS L 2 C172", Aircraft("UAL123"));
        AssertUnchanged("RTIS DW L 2 28R C172", Aircraft("N123DW"));

        static void AssertUnchanged(string input, IReadOnlyCollection<AircraftModel> aircraft)
        {
            CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite(input, Scheme, aircraft);
            Assert.Null(result.Error);
            Assert.Equal(input, result.Text);
        }
    }

    [Fact]
    public void Rtis_NoMatch_LeavesUntouched()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("RTIS ZZZ", Scheme, Aircraft("AAL1234"));

        Assert.Null(result.Error);
        Assert.Equal("RTIS ZZZ", result.Text);
    }

    [Fact]
    public void Cva_FollowSuffix_Rewrites()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("CVA 28R LEFT FOLLOW AAL", Scheme, Aircraft("AAL1234"));

        Assert.Null(result.Error);
        Assert.Equal("CVA 28R LEFT FOLLOW AAL1234", result.Text);
    }

    [Fact]
    public void Cva_WithoutFollow_LeavesUntouched()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("CVA 28R LEFT", Scheme, Aircraft("AAL1234"));

        Assert.Null(result.Error);
        Assert.Equal("CVA 28R LEFT", result.Text);
    }

    [Fact]
    public void Cva_FollowSuffix_Ambiguous_ReturnsError()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("CVA 28R FOLLOW A", Scheme, Aircraft("AAL1234", "AWE5"));

        Assert.Null(result.Text);
        Assert.NotNull(result.Error);
        Assert.Contains("\"A\"", result.Error);
    }

    [Fact]
    public void CompoundBlocks_EachBlockResolvedIndependently()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("FH 270 ; RTIS AAL", Scheme, Aircraft("AAL1234"));

        Assert.Null(result.Error);
        Assert.Equal("FH 270 ; RTIS AAL1234", result.Text);
    }

    [Fact]
    public void CompoundBlocks_CommaSeparated_EachBlockResolvedIndependently()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("RTIS AAL , FOLLOW SWA", Scheme, Aircraft("AAL1234", "SWA456"));

        Assert.Null(result.Error);
        Assert.Equal("RTIS AAL1234 , FOLLOW SWA456", result.Text);
    }

    [Fact]
    public void LvConditionPrefix_PreservedVerbatim_FollowCallsignResolved()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("LV 050 FOLLOW AAL", Scheme, Aircraft("AAL1234"));

        Assert.Null(result.Error);
        Assert.Equal("LV 050 FOLLOW AAL1234", result.Text);
    }

    [Fact]
    public void AcceptHandoff_CallsignArg_LeavesUntouched()
    {
        // ACCEPT has a callsign-typed argument but is explicitly out of scope for partial matching.
        // The resolver's allowlist excludes it — the server decides whether the pending handoff
        // matches the typed callsign exactly.
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("ACCEPT AAL", Scheme, Aircraft("AAL1234"));

        Assert.Null(result.Error);
        Assert.Equal("ACCEPT AAL", result.Text);
    }

    [Fact]
    public void UnknownVerb_LeavesUntouched()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("NOTAVERB AAL", Scheme, Aircraft("AAL1234"));

        Assert.Null(result.Error);
        Assert.Equal("NOTAVERB AAL", result.Text);
    }

    [Fact]
    public void NonCallsignCommand_LeavesUntouched()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("FH 270", Scheme, Aircraft("AAL1234"));

        Assert.Null(result.Error);
        Assert.Equal("FH 270", result.Text);
    }

    [Fact]
    public void EmptyInput_ReturnsUnchanged()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("", Scheme, Aircraft("AAL1234"));

        Assert.Null(result.Error);
        Assert.Equal("", result.Text);
    }

    [Fact]
    public void EmptyAircraftList_ReturnsUnchanged()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("FOLLOW AAL", Scheme, []);

        Assert.Null(result.Error);
        Assert.Equal("FOLLOW AAL", result.Text);
    }

    [Fact]
    public void Behind_UniqueSubstring_RewritesCallsign()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("BEHIND 152SP TAXI C D", Scheme, Aircraft("N152SP", "N569SX"));

        Assert.Null(result.Error);
        Assert.Equal("BEHIND N152SP TAXI C D", result.Text);
    }

    [Fact]
    public void Giveway_UniqueSubstring_RewritesCallsign()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("GIVEWAY 152SP TAXI C", Scheme, Aircraft("N152SP", "N569SX"));

        Assert.Null(result.Error);
        Assert.Equal("GIVEWAY N152SP TAXI C", result.Text);
    }

    [Fact]
    public void Behind_NoMatch_LeavesUntouched()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("BEHIND ZZZ TAXI C", Scheme, Aircraft("N152SP"));

        Assert.Null(result.Error);
        Assert.Equal("BEHIND ZZZ TAXI C", result.Text);
    }

    [Fact]
    public void Behind_Ambiguous_ReturnsError()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("BEHIND N1 TAXI C", Scheme, Aircraft("N152SP", "N172SP"));

        Assert.Null(result.Text);
        Assert.NotNull(result.Error);
        Assert.Contains("\"N1\"", result.Error);
    }

    [Fact]
    public void Behind_ExactMatch_LeavesUntouched()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("BEHIND N152SP TAXI C", Scheme, Aircraft("N152SP"));

        Assert.Null(result.Error);
        Assert.Equal("BEHIND N152SP TAXI C", result.Text);
    }

    [Fact]
    public void GwAlias_UniqueSubstring_RewritesCallsign()
    {
        // "GW" is the short alias for the GIVEWAY condition prefix. Its callsign argument
        // must resolve exactly like the spelled-out "GIVEWAY 152SP ..." form.
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("GW 152SP TAXI C", Scheme, Aircraft("N152SP", "N569SX"));

        Assert.Null(result.Error);
        Assert.Equal("GW N152SP TAXI C", result.Text);
    }

    [Fact]
    public void GwAlias_ExactMatch_LeavesUntouched()
    {
        CallsignArgumentResolver.Result result = CallsignArgumentResolver.TryRewrite("GW N152SP TAXI C", Scheme, Aircraft("N152SP"));

        Assert.Null(result.Error);
        Assert.Equal("GW N152SP TAXI C", result.Text);
    }
}

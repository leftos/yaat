using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests;

public class VectoringLevelOffTests
{
    private static AircraftState CreateAircraft(double altitude = 15000)
    {
        return new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "B738",
            Position = new LatLon(37.0, -122.0),
            TrueHeading = new TrueHeading(360),
            TrueTrack = new TrueHeading(360),
            Altitude = altitude,
            IndicatedAirspeed = 250,
            Targets = { TargetAltitude = 5000, AssignedAltitude = 5000 },
        };
    }

    private static AircraftState CreateStarAircraft()
    {
        AircraftState ac = CreateAircraft(altitude: 15000);
        ac.Procedure.ActiveStarId = "BDEGA3";
        ac.Procedure.StarViaMode = true;
        ac.Targets.TargetAltitude = 5000;
        ac.Targets.AssignedAltitude = 5000;
        // Build a procedure route: fixes A, B, C
        ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = "FIXAA", Position = new LatLon(37.5, -122.5) });
        ac.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Name = "FIXBB",
                Position = new LatLon(37.6, -122.6),
                AltitudeRestriction = new Yaat.Sim.Data.Vnas.CifpAltitudeRestriction(Yaat.Sim.Data.Vnas.CifpAltitudeRestrictionType.AtOrAbove, 8000),
            }
        );
        ac.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Name = "FIXCC",
                Position = new LatLon(37.7, -122.7),
                AltitudeRestriction = new Yaat.Sim.Data.Vnas.CifpAltitudeRestriction(Yaat.Sim.Data.Vnas.CifpAltitudeRestrictionType.At, 5000),
            }
        );
        return ac;
    }

    private static AircraftState CreateSidAircraft()
    {
        AircraftState ac = CreateAircraft(altitude: 5000);
        ac.Procedure.ActiveSidId = "PORTE3";
        ac.Procedure.SidViaMode = true;
        ac.Targets.TargetAltitude = 10000;
        ac.Targets.AssignedAltitude = 10000;
        ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = "SIDAA", Position = new LatLon(37.5, -122.5) });
        ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = "SIDBB", Position = new LatLon(37.6, -122.6) });
        ac.Targets.NavigationRoute.Add(new NavigationTarget { Name = "SIDCC", Position = new LatLon(37.7, -122.7) });
        return ac;
    }

    // =================================================================
    // Part 1: Level off when vectored off procedure
    // =================================================================

    [Fact]
    public void Fh_WithoutAltitude_LevelsOff()
    {
        AircraftState ac = CreateStarAircraft();

        CommandDispatcher.Dispatch(new FlyHeadingCommand(new MagneticHeading(270)), ac, TestDispatch.Context(Random.Shared));

        Assert.Null(ac.Targets.TargetAltitude);
        Assert.Null(ac.Targets.DesiredVerticalRate);
        Assert.False(ac.Procedure.IsExpediting);
        Assert.Single(ac.PendingWarnings);
        Assert.Contains("without an altitude", ac.PendingWarnings[0]);
    }

    [Fact]
    public void Fh_WithAltitude_InCompound_KeepsTarget()
    {
        AircraftState ac = CreateStarAircraft();

        var compound = new CompoundCommand([
            new ParsedBlock(null, [new FlyHeadingCommand(new MagneticHeading(270)), new DescendMaintainCommand(5000)]),
        ]);
        CommandDispatcher.DispatchCompound(compound, ac, TestDispatch.Context(Random.Shared));

        Assert.Equal(5000.0, ac.Targets.TargetAltitude);
        Assert.Empty(ac.PendingWarnings);
    }

    [Fact]
    public void Dct_OffProcedure_WithoutAltitude_LevelsOff()
    {
        AircraftState ac = CreateStarAircraft();
        var fixes = new List<ResolvedFix> { new("ZZZZZ", 38.0, -123.0) };

        CommandDispatcher.Dispatch(new DirectToCommand(fixes, [], fixes.Count), ac, TestDispatch.Context(Random.Shared, validateDctFixes: false));

        Assert.Null(ac.Procedure.ActiveStarId);
        Assert.Null(ac.Targets.TargetAltitude);
        Assert.Single(ac.PendingWarnings);
    }

    [Fact]
    public void Dct_OffProcedure_WithAltitude_KeepsTarget()
    {
        AircraftState ac = CreateStarAircraft();
        var fixes = new List<ResolvedFix> { new("ZZZZZ", 38.0, -123.0) };

        var compound = new CompoundCommand([new ParsedBlock(null, [new DirectToCommand(fixes, [], fixes.Count), new DescendMaintainCommand(5000)])]);
        CommandDispatcher.DispatchCompound(compound, ac, TestDispatch.Context(Random.Shared, validateDctFixes: false));

        Assert.Equal(5000.0, ac.Targets.TargetAltitude);
        Assert.Empty(ac.PendingWarnings);
    }

    [Fact]
    public void PresentHeading_LevelsOff()
    {
        AircraftState ac = CreateStarAircraft();

        CommandDispatcher.Dispatch(new FlyPresentHeadingCommand(), ac, TestDispatch.Context(Random.Shared));

        Assert.Null(ac.Targets.TargetAltitude);
        Assert.Single(ac.PendingWarnings);
    }

    [Fact]
    public void NoProcedure_Fh_NoChange()
    {
        AircraftState ac = CreateAircraft();
        ac.Targets.TargetAltitude = 10000;
        ac.Targets.AssignedAltitude = 10000;

        CommandDispatcher.Dispatch(new FlyHeadingCommand(new MagneticHeading(270)), ac, TestDispatch.Context(Random.Shared));

        // No procedure was active — altitude should not change
        Assert.Equal(10000.0, ac.Targets.TargetAltitude);
        Assert.Empty(ac.PendingWarnings);
    }

    // =================================================================
    // Part 2: Auto-preserve procedure on DCT to on-procedure fix
    // =================================================================

    [Fact]
    public void Dct_OnProcedureFix_PreservesStar()
    {
        AircraftState ac = CreateStarAircraft();
        var fixes = new List<ResolvedFix> { new("FIXBB", 37.6, -122.6) };

        CommandDispatcher.Dispatch(new DirectToCommand(fixes, [], fixes.Count), ac, TestDispatch.Context(Random.Shared, validateDctFixes: false));

        Assert.Equal("BDEGA3", ac.Procedure.ActiveStarId);
    }

    [Fact]
    public void Dct_OnProcedureFix_DisablesViaMode()
    {
        AircraftState ac = CreateStarAircraft();
        var fixes = new List<ResolvedFix> { new("FIXBB", 37.6, -122.6) };

        CommandDispatcher.Dispatch(new DirectToCommand(fixes, [], fixes.Count), ac, TestDispatch.Context(Random.Shared, validateDctFixes: false));

        Assert.False(ac.Procedure.StarViaMode);
    }

    [Fact]
    public void Dct_OnProcedureFix_TruncatesRoute()
    {
        AircraftState ac = CreateStarAircraft();
        var fixes = new List<ResolvedFix> { new("FIXBB", 37.6, -122.6) };

        CommandDispatcher.Dispatch(new DirectToCommand(fixes, [], fixes.Count), ac, TestDispatch.Context(Random.Shared, validateDctFixes: false));

        // Route should be [FIXBB, FIXCC] — FIXAA removed
        Assert.Equal(2, ac.Targets.NavigationRoute.Count);
        Assert.Equal("FIXBB", ac.Targets.NavigationRoute[0].Name);
        Assert.Equal("FIXCC", ac.Targets.NavigationRoute[1].Name);
        // Constraints preserved
        Assert.NotNull(ac.Targets.NavigationRoute[0].AltitudeRestriction);
        Assert.NotNull(ac.Targets.NavigationRoute[1].AltitudeRestriction);
    }

    [Fact]
    public void Dct_OnProcedureFix_NoAlt_LevelsOff()
    {
        AircraftState ac = CreateStarAircraft();
        var fixes = new List<ResolvedFix> { new("FIXBB", 37.6, -122.6) };

        CommandDispatcher.Dispatch(new DirectToCommand(fixes, [], fixes.Count), ac, TestDispatch.Context(Random.Shared, validateDctFixes: false));

        // Via-mode disabled without altitude/DVIA → level off
        Assert.Null(ac.Targets.TargetAltitude);
        Assert.Single(ac.PendingWarnings);
    }

    /// <summary>
    /// A JARR sent alone to an aircraft descending via its STAR ends the descend via with no altitude in the block: the
    /// "vectored off procedure" warning and the level-off apply, as for a direct to a fix on the procedure.
    /// </summary>
    [Fact]
    public void Jarr_UnderDvia_NoAlt_LevelsOffAndWarns()
    {
        var request = new SpawnRequest
        {
            Rules = FlightRulesKind.Ifr,
            Weight = WeightClass.Heavy,
            Engine = EngineKind.Jet,
            PositionType = SpawnPositionType.OnStar,
            StarEntryFix = "OAKES",
            StarId = "OAKES3",
            StarRunway = "12",
            DescendVia = true,
            StarAltitude = 16000,
            DestinationAirportId = "KOAK",
        };
        (AircraftState? ac, string? error) = AircraftGenerator.Generate(request, "KOAK", [], groundLayout: null, new Random(1), new BeaconCodePool());
        Assert.Null(error);
        Assert.NotNull(ac);
        Assert.True(ac.Procedure.StarViaMode, "setup: the aircraft must be descending via OAKES3");

        CommandResult result = CommandDispatcher.Dispatch(new JoinStarCommand("OAKES3", null, null), ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success, result.Message);
        Assert.False(AltitudeRestrictionInForce.ProcedureAltitudesInForce(ac), "setup: the JARR must end the descend via");
        Assert.Contains("Vectored off procedure without an altitude assignment", ac.PendingWarnings);
        Assert.Null(ac.Targets.TargetAltitude);
    }

    [Fact]
    public void Dct_OnProcedureFix_WithDvia_NoLevelOff()
    {
        AircraftState ac = CreateStarAircraft();
        var fixes = new List<ResolvedFix> { new("FIXBB", 37.6, -122.6) };

        // DCT FIXBB, DVIA — parallel block
        var compound = new CompoundCommand([new ParsedBlock(null, [new DirectToCommand(fixes, [], fixes.Count), new DescendViaCommand(null)])]);
        CommandDispatcher.DispatchCompound(compound, ac, TestDispatch.Context(Random.Shared, validateDctFixes: false));

        Assert.True(ac.Procedure.StarViaMode);
        Assert.Equal("BDEGA3", ac.Procedure.ActiveStarId);
        Assert.Empty(ac.PendingWarnings);
    }

    [Fact]
    public void Dct_OnProcedureFix_WithAltitude_NoLevelOff()
    {
        AircraftState ac = CreateStarAircraft();
        var fixes = new List<ResolvedFix> { new("FIXBB", 37.6, -122.6) };

        var compound = new CompoundCommand([new ParsedBlock(null, [new DirectToCommand(fixes, [], fixes.Count), new DescendMaintainCommand(8000)])]);
        CommandDispatcher.DispatchCompound(compound, ac, TestDispatch.Context(Random.Shared, validateDctFixes: false));

        Assert.Equal(8000.0, ac.Targets.TargetAltitude);
        Assert.Empty(ac.PendingWarnings);
    }

    [Fact]
    public void Dct_OffProcedureFix_ClearsProcedure()
    {
        AircraftState ac = CreateStarAircraft();
        var fixes = new List<ResolvedFix> { new("ZZZZZ", 38.0, -123.0) };

        CommandDispatcher.Dispatch(new DirectToCommand(fixes, [], fixes.Count), ac, TestDispatch.Context(Random.Shared, validateDctFixes: false));

        Assert.Null(ac.Procedure.ActiveStarId);
        Assert.False(ac.Procedure.StarViaMode);
    }

    [Fact]
    public void ForceDct_OnProcedureFix_PreservesStar()
    {
        AircraftState ac = CreateStarAircraft();
        var fixes = new List<ResolvedFix> { new("FIXBB", 37.6, -122.6) };

        CommandDispatcher.Dispatch(
            new ForceDirectToCommand(fixes, [], fixes.Count),
            ac,
            TestDispatch.Context(Random.Shared, validateDctFixes: false)
        );

        Assert.Equal("BDEGA3", ac.Procedure.ActiveStarId);
        Assert.False(ac.Procedure.StarViaMode);
        Assert.Equal(2, ac.Targets.NavigationRoute.Count);
        Assert.Equal("FIXBB", ac.Targets.NavigationRoute[0].Name);
    }

    [Fact]
    public void Dct_OnSidFix_PreservesSid()
    {
        AircraftState ac = CreateSidAircraft();
        var fixes = new List<ResolvedFix> { new("SIDBB", 37.6, -122.6) };

        CommandDispatcher.Dispatch(new DirectToCommand(fixes, [], fixes.Count), ac, TestDispatch.Context(Random.Shared, validateDctFixes: false));

        Assert.Equal("PORTE3", ac.Procedure.ActiveSidId);
        Assert.False(ac.Procedure.SidViaMode);
        Assert.Equal(2, ac.Targets.NavigationRoute.Count);
        Assert.Equal("SIDBB", ac.Targets.NavigationRoute[0].Name);
        Assert.Equal("SIDCC", ac.Targets.NavigationRoute[1].Name);
    }
}

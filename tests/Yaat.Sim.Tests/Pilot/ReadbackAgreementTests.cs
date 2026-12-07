using System.Text.RegularExpressions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// The RSP text (<see cref="CommandResult.Message"/>) of a transmission agrees with the pilot's Terminal readback
/// (<see cref="PilotResponder.BuildReadback(CompoundCommand, AircraftState, ActiveRunways)"/>): the readback's phraseology is
/// the reference, and the RSP may only add RPO-only parentheticals. Both texts are normalized (parenthesized spans removed,
/// lower case, commas and thousands separators removed, whitespace collapsed) and the RSP must be contained, whole words, in the
/// Terminal. A row with an exemption reason is listed, not compared. Later items add rows to <see cref="Rows"/>, with fixtures
/// of their own where a row needs more than an airborne aircraft.
/// </summary>
public partial class ReadbackAgreementTests
{
    public ReadbackAgreementTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>What a row dispatches on: the aircraft, the room's active runways and the dispatch context.</summary>
    public sealed record AgreementFixture(AircraftState Aircraft, ActiveRunways ActiveRunways, DispatchContext Context);

    /// <summary>One table row: the transmission dispatched on the fixture <see cref="Setup"/> builds, or an exemption.</summary>
    public sealed record AgreementRow(string Name, Func<AgreementFixture>? Setup, Func<CompoundCommand>? Command, string? ExemptionReason)
    {
        /// <summary>A row whose RSP is compared to its Terminal readback.</summary>
        public static AgreementRow Compared(string name, Func<AgreementFixture> setup, Func<CompoundCommand> command) =>
            new(name, setup, command, null);

        /// <summary>A row listed with the reason it is not compared.</summary>
        public static AgreementRow Exempt(string name, string reason) => new(name, null, null, reason);
    }

    private static CompoundCommand One(ParsedCommand command) => new([new ParsedBlock(null, [command])]);

    private static AgreementFixture Fixture(AircraftState aircraft) => new(aircraft, ActiveRunways.Empty, TestDispatch.Context(Random.Shared));

    private static AircraftState NewAircraft(double altitude, string flightRules, string route) =>
        new()
        {
            Callsign = "N98W",
            AircraftType = "B738",
            TrueHeading = new TrueHeading(180),
            TrueTrack = new TrueHeading(180),
            Altitude = altitude,
            IndicatedAirspeed = 250,
            Position = new LatLon(37.72, -122.22),
            FlightPlan = new AircraftFlightPlan { Route = route, FlightRules = flightRules },
        };

    private static AgreementFixture Airborne(double altitude) => Fixture(NewAircraft(altitude, "IFR", ""));

    private static AgreementFixture AirborneVfr(double altitude) => Fixture(NewAircraft(altitude, "VFR", ""));

    private static AgreementFixture AirborneFiled(string route) => Fixture(NewAircraft(5000, "IFR", route));

    private static AgreementFixture WithPriorHeading()
    {
        AircraftState aircraft = NewAircraft(5000, "IFR", "");
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(250);
        return Fixture(aircraft);
    }

    private static AgreementFixture Climbing()
    {
        AircraftState aircraft = NewAircraft(5000, "IFR", "");
        aircraft.Targets.TargetAltitude = 8000;
        aircraft.Targets.AssignedAltitude = 8000;
        return Fixture(aircraft);
    }

    private static ResolvedFix RealFix(string name)
    {
        (double Lat, double Lon)? pos = NavigationDatabase.Instance.GetFixPosition(name);
        Assert.NotNull(pos);
        return new ResolvedFix(name, pos.Value.Lat, pos.Value.Lon);
    }

    private static CompoundCommand DirectToSunol() => One(new DirectToCommand([RealFix("SUNOL")], [], 1));

    public static IReadOnlyList<AgreementRow> Rows { get; } =
    [
        // Brief 1 (FlightCommandHandler)
        AgreementRow.Compared("SPD 250", () => Airborne(5000), () => One(new SpeedCommand(250))),
        AgreementRow.Compared("SPD 250+", () => Airborne(5000), () => One(new SpeedCommand(250, SpeedModifier.Floor))),
        AgreementRow.Compared("SPD 250-", () => Airborne(5000), () => One(new SpeedCommand(250, SpeedModifier.Ceiling))),
        AgreementRow.Compared("CM 8000 at 5000", () => Airborne(5000), () => One(new ClimbMaintainCommand(8000))),
        AgreementRow.Compared("CM 3000 at 5000", () => Airborne(5000), () => One(new ClimbMaintainCommand(3000))),
        AgreementRow.Compared("DM 3000 at 5000", () => Airborne(5000), () => One(new DescendMaintainCommand(3000))),
        AgreementRow.Compared("DM 8000 at 5000", () => Airborne(5000), () => One(new DescendMaintainCommand(8000))),
        AgreementRow.Compared("CM 24000 at 10000", () => Airborne(10000), () => One(new ClimbMaintainCommand(24000))),
        AgreementRow.Compared("DM 19000 at 30000", () => Airborne(30000), () => One(new DescendMaintainCommand(19000))),
        AgreementRow.Compared("CM 5000 at 5000", () => Airborne(5000), () => One(new ClimbMaintainCommand(5000))),
        AgreementRow.Compared("DM 5000 at 5000", () => Airborne(5000), () => One(new DescendMaintainCommand(5000))),
        AgreementRow.Compared(
            "CM 24000+ (at or above)",
            () => Airborne(10000),
            () => One(new ClimbMaintainCommand(24000, AltitudeAssignmentModifier.AtOrAbove))
        ),
        AgreementRow.Compared(
            "CM 5000+ VFR",
            () => AirborneVfr(3000),
            () => One(new ClimbMaintainCommand(5000, AltitudeAssignmentModifier.AtOrAbove))
        ),
        AgreementRow.Compared("CM 5000+ IFR", () => Airborne(3000), () => One(new ClimbMaintainCommand(5000, AltitudeAssignmentModifier.AtOrAbove))),
        AgreementRow.Compared(
            "CM 5000- VFR",
            () => AirborneVfr(5000),
            () => One(new ClimbMaintainCommand(5000, AltitudeAssignmentModifier.AtOrBelow))
        ),
        AgreementRow.Compared("CM 5000- IFR", () => Airborne(5000), () => One(new ClimbMaintainCommand(5000, AltitudeAssignmentModifier.AtOrBelow))),
        AgreementRow.Compared("FH E", WithPriorHeading, () => One(new FlyHeadingCommand(new MagneticHeading(90)) { Cardinal = "E" })),
        AgreementRow.Compared("FH NW", WithPriorHeading, () => One(new FlyHeadingCommand(new MagneticHeading(315)) { Cardinal = "NW" })),
        AgreementRow.Compared("FPH", WithPriorHeading, () => One(new FlyPresentHeadingCommand())),
        AgreementRow.Compared("T20L", WithPriorHeading, () => One(new LeftTurnCommand(20))),
        AgreementRow.Compared("T20R", WithPriorHeading, () => One(new RightTurnCommand(20))),
        AgreementRow.Compared("EXP 8000 at 5000", () => Airborne(5000), () => One(new ExpediteCommand(8000))),
        AgreementRow.Compared("EXP 3000 at 5000", () => Airborne(5000), () => One(new ExpediteCommand(3000))),
        AgreementRow.Compared("EXP 24000 at 10000", () => Airborne(10000), () => One(new ExpediteCommand(24000))),
        AgreementRow.Compared("EXP climbing", Climbing, () => One(new ExpediteCommand())),
        AgreementRow.Compared("NORM", Climbing, () => One(new NormalRateCommand())),
        AgreementRow.Compared("DSR", () => Airborne(5000), () => One(new DeleteSpeedRestrictionsCommand())),
        AgreementRow.Compared("RFAS", () => Airborne(5000), () => One(new ReduceToFinalApproachSpeedCommand())),
        AgreementRow.Compared("DCT SUNOL", () => Airborne(5000), DirectToSunol),
        AgreementRow.Compared("DCT SUNOL then filed route", () => AirborneFiled("SUNOL MOD"), DirectToSunol),
        AgreementRow.Compared("IDENT", () => Airborne(5000), () => One(new IdentCommand())),
        AgreementRow.Compared("SPDMAX", () => Airborne(5000), () => One(new SpeedMaxCommand())),
        // Already agreeing at base
        AgreementRow.Compared("TL 270", WithPriorHeading, () => One(new TurnLeftCommand(new MagneticHeading(270)))),
        AgreementRow.Compared("TR 090", WithPriorHeading, () => One(new TurnRightCommand(new MagneticHeading(90)))),
        AgreementRow.Compared("SQ 4321", () => Airborne(5000), () => One(new SquawkCommand(4321))),
        AgreementRow.Compared("SQVFR", () => AirborneVfr(5000), () => One(new SquawkVfrCommand())),
        AgreementRow.Compared("SQNORM", () => Airborne(5000), () => One(new SquawkNormalCommand())),
        AgreementRow.Compared("SQSBY", () => Airborne(5000), () => One(new SquawkStandbyCommand())),
        AgreementRow.Compared("RNS", () => Airborne(5000), () => One(new ResumeNormalSpeedCommand())),
        AgreementRow.Compared("RPS", () => Airborne(5000), () => One(new ResumePublishedSpeedCommand())),
        AgreementRow.Compared("MACH .78", () => Airborne(35000), () => One(new MachCommand(0.78))),
        // Exemptions
        AgreementRow.Exempt("TAXI", "two independent outputs (owner ruling, docs/pilot-phraseology.md TAXI bullet)"),
        AgreementRow.Exempt("solo traffic callsign", "the solo RSP names the traffic by callsign where the readback says 'the traffic'"),
        AgreementRow.Exempt("ADCT", "ADCT readback wording under review (booked)"),
    ];

    public static TheoryData<string> ComparedRows() => [.. Rows.Where(r => r.ExemptionReason is null).Select(r => r.Name)];

    public static TheoryData<string> ExemptRows() => [.. Rows.Where(r => r.ExemptionReason is not null).Select(r => r.Name)];

    [Theory]
    [MemberData(nameof(ComparedRows))]
    public void Rsp_AgreesWithTerminalReadback(string name)
    {
        AgreementRow row = Rows.Single(r => r.Name == name);
        AgreementFixture fixture = row.Setup!();
        CompoundCommand compound = row.Command!();

        CommandResult result = CommandDispatcher.DispatchCompound(compound, fixture.Aircraft, fixture.Context);
        Assert.True(result.Success, result.Message);
        string? terminal = PilotResponder.BuildReadback(compound, fixture.Aircraft, fixture.ActiveRunways)?.Terminal;
        Assert.NotNull(terminal);

        Assert.True(Agrees(result.Message!, terminal), $"RSP '{result.Message}' is not in Terminal '{terminal}'");
    }

    [Theory]
    [MemberData(nameof(ExemptRows))]
    public void ExemptRow_NamesItsReasonAndIsNotCompared(string name)
    {
        AgreementRow row = Rows.Single(r => r.Name == name);

        Assert.False(string.IsNullOrWhiteSpace(row.ExemptionReason));
        Assert.Null(row.Command);
    }

    /// <summary>
    /// A CM or DM to the altitude the aircraft is already at (within the altitude snap) reads "Maintain" in the RSP and the
    /// readback (7110.65 4-5-7.a); one outside the snap keeps its climb-or-descend verb.
    /// </summary>
    [Theory]
    [InlineData(true, 5000.0, "Maintain 5000", "maintain 5000")]
    [InlineData(false, 5000.0, "Maintain 5000", "maintain 5000")]
    [InlineData(true, 5005.0, "Maintain 5000", "maintain 5000")]
    [InlineData(true, 5100.0, "Descend and maintain 5000", "descend and maintain 5000")]
    public void AssignmentAtPresentAltitude_ReadsMaintain(bool climb, double altitude, string rsp, string terminal)
    {
        AgreementFixture fixture = Airborne(altitude);
        CompoundCommand compound = One(climb ? new ClimbMaintainCommand(5000) : new DescendMaintainCommand(5000));

        CommandResult result = CommandDispatcher.DispatchCompound(compound, fixture.Aircraft, fixture.Context);

        Assert.True(result.Success, result.Message);
        Assert.Equal(rsp, result.Message);
        Assert.Equal(terminal, PilotResponder.BuildReadback(compound, fixture.Aircraft, fixture.ActiveRunways)?.Terminal);
    }

    [Fact]
    public void RowNames_AreUnique() => Assert.Equal(Rows.Count, Rows.Select(r => r.Name).Distinct().Count());

    [Theory]
    [InlineData("Turn 20 degrees left (heading 250)", "turn 20 degrees left")]
    [InlineData("Fly present heading (270) (was 250)", "fly present heading")]
    [InlineData("Maintain VFR at or above 5,000", "maintain vfr at or above 5000")]
    [InlineData("Reduce to final approach speed (180 kts)", "reduce to final approach speed")]
    [InlineData("Proceed direct SUNOL (then filed route)", "proceed direct sunol")]
    [InlineData("Climb  and maintain 15,000,  expedite climb ", "climb and maintain 15000 expedite climb")]
    public void Normalize_StripsParentheticalsCaseCommasAndWhitespace(string text, string expected) => Assert.Equal(expected, Normalize(text));

    [Theory]
    [InlineData("Maintain 250 knots", "maintain 250 knots", true)]
    [InlineData("Climb and maintain 3000", "climb and maintain 3000, N98W", true)]
    [InlineData("Maintain 25 knots", "maintain 250 knots", false)]
    [InlineData("Climb and maintain 300", "climb and maintain 3000", false)]
    [InlineData("Ident", "squawk identification", false)]
    public void Agrees_MatchesWholeWordsOnly(string rsp, string terminal, bool expected) => Assert.Equal(expected, Agrees(rsp, terminal));

    /// <summary>Whether the normalized RSP appears in the normalized Terminal as whole words.</summary>
    private static bool Agrees(string rsp, string terminal) => $" {Normalize(terminal)} ".Contains($" {Normalize(rsp)} ", StringComparison.Ordinal);

    /// <summary>Removes every parenthesized span, lower-cases, drops commas (thousands separators included) and collapses whitespace.</summary>
    internal static string Normalize(string text)
    {
        string stripped = Parenthetical().Replace(text, " ");
        string lowered = stripped.ToLowerInvariant().Replace(",", "", StringComparison.Ordinal);
        return Whitespace().Replace(lowered, " ").Trim();
    }

    [GeneratedRegex(@"\([^()]*\)")]
    private static partial Regex Parenthetical();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

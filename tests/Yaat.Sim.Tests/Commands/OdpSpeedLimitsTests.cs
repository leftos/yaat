using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.Odps;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// The obstacle departure speed notes (`speed_max_kias` with its `until`): every shipped note reads as a typed end event, and
/// a limit below the type's minimum departure speed is refused with the VCOA's own wording.
/// </summary>
public sealed class OdpSpeedLimitsTests
{
    public OdpSpeedLimitsTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void EveryShippedSpeedNote_Reads()
    {
        OdpCatalog odps = NavigationDatabase.Instance.Odps;
        List<string> unreadable = [];
        int read = 0;
        foreach (string airport in odps.AirportIds)
        {
            foreach (OdpProcedure clause in odps.For(airport)?.Procedures ?? [])
            {
                IReadOnlyList<IReadOnlyDictionary<string, JsonElement>>[] noteLists = [clause.Notes, clause.Vcoa?.Notes ?? []];
                foreach (IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> notes in noteLists)
                {
                    read += OdpSpeedLimits.Read(notes, out string? until).Count;
                    if (until is not null)
                    {
                        unreadable.Add($"{airport} {clause.Runway}: {until}");
                    }
                }
            }
        }

        Assert.Empty(unreadable);
        Assert.True(read > 0, "no speed note was read");
    }

    [Theory]
    [InlineData("IZA", "8", false, 150, "Established", null, null)]
    [InlineData("12N", "21", false, 150, "Altitude", 1700, null)]
    [InlineData("12N", "21", true, 180, "Altitude", 1800, null)]
    [InlineData("PLU", "17", false, 175, "InHold", null, null)]
    [InlineData("RIV", "14", false, 250, "ProcedureEnd", null, null)]
    [InlineData("SKX", "4", false, 240, "PassingFix", null, "TAS")]
    [InlineData("4B0", "19", true, 180, "FieldCrossing", null, null)]
    [InlineData("M57", "6", true, 210, "Altitude", 4000, null)]
    [InlineData("P19", "17", true, 200, "ProcedureEnd", null, null)]
    public void Note_ReadsItsUntilEvent(string airport, string runway, bool vcoa, int kias, string until, int? altitudeFt, string? fix)
    {
        OdpSpeedLimitNote note = Assert.Single(OdpSpeedLimits.Read(NotesOf(airport, runway, vcoa), out string? unreadable));

        Assert.Null(unreadable);
        Assert.Equal(kias, note.MaxKias);
        Assert.Equal(Enum.Parse<OdpSpeedLimitUntil>(until), note.Until);
        Assert.Equal(altitudeFt, note.AltitudeFt);
        Assert.Equal(fix, note.Fix);
    }

    [Fact]
    public void RefuseBelowFloor_VcoaWording()
    {
        string? refusal = OdpSpeedLimits.RefuseBelowFloor(ClauseLimits("IZA", "8"), Request("B738"), "The runway 8 VCOA at KIZA");

        Assert.Equal("The runway 8 VCOA at KIZA limits the speed to 150 KIAS, below the B738's minimum departure speed of 159 KIAS", refusal);
    }

    /// <summary>A limit until established on a radial or course holds through the VI leg and ends on the course leg it intercepts.</summary>
    [Theory]
    [InlineData("LKV", "17", 240)]
    [InlineData("7KA", "31", 180)]
    public void Established_OnARadial_EndsOnTheCourseLegAfterTheIntercept(string airport, string runway, int kias)
    {
        IReadOnlyList<ProcedureSpeedLimit?> limits = ClauseLimits(airport, runway);

        Assert.Equal(new ProcedureSpeedLimit(kias, ProcedureSpeedLimitEnd.LegEnd, null), limits[0]);
        Assert.Equal(new ProcedureSpeedLimit(kias, ProcedureSpeedLimitEnd.Established, null), limits[1]);
    }

    /// <summary>BVU 27: "until turn completion" ends on the turning VI leg itself.</summary>
    [Fact]
    public void Established_ByTurnCompletion_EndsOnTheTurningLeg()
    {
        IReadOnlyList<ProcedureSpeedLimit?> limits = ClauseLimits("BVU", "27");

        Assert.Equal(new ProcedureSpeedLimit(200, ProcedureSpeedLimitEnd.Established, null), limits[0]);
        Assert.Null(limits[1]);
    }

    /// <summary>A VCOA limit until established on a navaid's radial ends on the VCOA leg that flies it, the climb held to its end.</summary>
    [Theory]
    [InlineData("7KA", "31", 180)]
    [InlineData("JAU", "5", 210)]
    public void VcoaEstablishedOnARadial_EndsOnTheVcoaLegFlyingIt(string airport, string runway, int kias)
    {
        OdpVcoaEntry vcoa = Clause(airport, runway, true).Vcoa!;

        (ProcedureSpeedLimit? climb, IReadOnlyList<ProcedureSpeedLimit?> legs) = OdpSpeedLimits.AssignVcoa(
            OdpSpeedLimits.ReadVcoa(vcoa, out _),
            OdpPath.Of(vcoa.Legs ?? [], vcoa.OnCourse, null)
        );

        Assert.Equal(new ProcedureSpeedLimit(kias, ProcedureSpeedLimitEnd.LegEnd, null), climb);
        Assert.Equal(new ProcedureSpeedLimit(kias, ProcedureSpeedLimitEnd.Established, null), legs[0]);
    }

    /// <summary>The floor is rounded up once: a limit one knot below a fractional floor is refused, the text naming the floor rounded up.</summary>
    [Fact]
    public void RefuseBelowFloor_PrintsTheFloorRoundedUp()
    {
        (string type, double raw) = FaaAircraftDatabase
            .Records.Keys.Order(StringComparer.Ordinal)
            .Select(t => (t, AircraftPerformance.MinimumDepartureSpeedKts(t, AircraftCategorization.Categorize(t))))
            .First(x => ((x.Item2 % 1) > 0.01) && ((x.Item2 % 1) < 0.5));
        int kias = (int)Math.Floor(raw);

        string? refusal = OdpSpeedLimits.RefuseBelowFloor(
            [new ProcedureSpeedLimit(kias, ProcedureSpeedLimitEnd.LegEnd, null)],
            Request(type),
            "Lead"
        );

        Assert.Equal($"Lead limits the speed to {kias} KIAS, below the {type}'s minimum departure speed of {kias + 1} KIAS", refusal);
    }

    [Fact]
    public void RefuseBelowFloor_NamesTheBaseType()
    {
        string? refusal = OdpSpeedLimits.RefuseBelowFloor(ClauseLimits("IZA", "8"), Request("H/B77W/L"), "The runway 8 obstacle departure at KIZA");

        Assert.Equal(
            "The runway 8 obstacle departure at KIZA limits the speed to 150 KIAS, below the B77W's minimum departure speed of 164 KIAS",
            refusal
        );
    }

    /// <summary>
    /// Only the limits on the flown path are judged. No shipped clause differs today, so IZA 8's clause gains a lower in-hold
    /// limit, which none of its legs (no HA leg) carries: the E75L, above the clause's own 150, is not refused.
    /// </summary>
    [Fact]
    public void RefuseSpeedLimit_JudgesOnlyTheLimitsOnTheFlownPath()
    {
        OdpProcedure shipped = Clause("IZA", "8", false);
        Dictionary<string, JsonElement> note = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            """{"speed_max_kias":100,"until":"when climb-in-hold"}"""
        )!;
        OdpProcedure clause = WithNotes(shipped, [.. shipped.Notes, note]);

        string? refusal = OdpRouteResolver.RefuseSpeedLimit(
            Request("E75L"),
            clause,
            new OdpDeparture("8", null),
            new OdpRouteResolver.OdpPlace("KIZA", "8"),
            OdpPath.Of(clause.Legs, clause.OnCourse, clause.OnCourseTurn)
        );

        Assert.Null(refusal);
    }

    private static OdpRequest Request(string type) => new("KIZA", "KIZA", "GVO", "IFR", "N123AB", null, type, null);

    private static IReadOnlyList<ProcedureSpeedLimit?> ClauseLimits(string airport, string runway)
    {
        OdpProcedure clause = Clause(airport, runway, false);
        return OdpSpeedLimits.Assign(OdpSpeedLimits.Read(clause.Notes, out _), OdpPath.Of(clause.Legs, clause.OnCourse, clause.OnCourseTurn));
    }

    private static OdpProcedure Clause(string airport, string runway, bool vcoa)
    {
        OdpAirport? odps = NavigationDatabase.Instance.Odps.For(airport);
        Assert.True(odps is not null, $"{airport} has no Odps file in the test navdata");
        return odps.ClausesFor(runway).First(c => (vcoa ? (c.Vcoa is not null) : (c.Legs.Count > 0)) || ((!vcoa) && (c.HeadingRange is not null)));
    }

    private static IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> NotesOf(string airport, string runway, bool vcoa)
    {
        OdpProcedure clause = Clause(airport, runway, vcoa);
        return vcoa ? clause.Vcoa!.Notes ?? [] : clause.Notes;
    }

    private static OdpProcedure WithNotes(OdpProcedure c, IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> notes) =>
        new()
        {
            Runway = c.Runway,
            IsCoded = c.IsCoded,
            Text = c.Text,
            TextHash = c.TextHash,
            Status = c.Status,
            Guards = c.Guards,
            Unparsed = c.Unparsed,
            Legs = c.Legs,
            OnCourse = c.OnCourse,
            OnCourseTurn = c.OnCourseTurn,
            OnCourseDirection = c.OnCourseDirection,
            HeadingRange = c.HeadingRange,
            HeadingRangeAlternatives = c.HeadingRangeAlternatives,
            AssignedHeading = c.AssignedHeading,
            Referral = c.Referral,
            NotAuthorised = c.NotAuthorised,
            OrNextClause = c.OrNextClause,
            Alternatives = c.Alternatives,
            AlternativeFixes = c.AlternativeFixes,
            Groups = c.Groups,
            Crossings = c.Crossings,
            RouteAltitudes = c.RouteAltitudes,
            MinimumAltitudes = c.MinimumAltitudes,
            Vcoa = c.Vcoa,
            VcoaIsCoded = c.VcoaIsCoded,
            Notes = notes,
        };
}

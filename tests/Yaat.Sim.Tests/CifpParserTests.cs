using System.Globalization;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests;

public class CifpParserTests
{
    [Theory]
    [InlineData("N38573910", 38.960861)]
    [InlineData("N37424600", 37.712778)]
    [InlineData("S33525000", -33.880556)]
    public void ParseArinc424Latitude_ValidInput_ReturnsDecimalDegrees(string input, double expected)
    {
        double? result = CifpParser.ParseArinc424Latitude(input);

        Assert.NotNull(result);
        Assert.Equal(expected, result.Value, precision: 4);
    }

    [Theory]
    [InlineData("W121292540", -121.490389)]
    [InlineData("W122131200", -122.220000)]
    [InlineData("E002174200", 2.295000)]
    public void ParseArinc424Longitude_ValidInput_ReturnsDecimalDegrees(string input, double expected)
    {
        double? result = CifpParser.ParseArinc424Longitude(input);

        Assert.NotNull(result);
        Assert.Equal(expected, result.Value, precision: 4);
    }

    [Theory]
    [InlineData("")]
    [InlineData("N38")]
    [InlineData("X38573910")]
    public void ParseArinc424Latitude_InvalidInput_ReturnsNull(string input)
    {
        double? result = CifpParser.ParseArinc424Latitude(input);

        Assert.Null(result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("W121")]
    [InlineData("X121292540")]
    public void ParseArinc424Longitude_InvalidInput_ReturnsNull(string input)
    {
        double? result = CifpParser.ParseArinc424Longitude(input);

        Assert.Null(result);
    }

    [Fact]
    public void Parse_ApproachRecordWithFaf_ExtractsFafFix()
    {
        // Minimal CIFP file with one approach record containing a FAF (D at pos 42)
        // and one terminal waypoint record
        string[] lines =
        [
            // Approach record: airport KOAK, subsection F at pos 12,
            // approach ID I28L (ILS 28L), FAF fix FITKI at pos 29-33,
            // waypoint desc D at pos 42
            BuildApproachLine("KOAK", "I28L  ", "FITKI", 'D'),
            // Terminal waypoint for FITKI
            BuildTerminalWaypointLine("KOAK", "FITKI", "N37424600", "W122131200"),
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            CifpParseResult result = CifpParser.Parse(tmpFile);

            Assert.True(result.FafFixes.ContainsKey(("OAK", "28L")));
            Assert.Equal("FITKI", result.FafFixes[("OAK", "28L")]);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void Parse_IlsPreferredOverRnav_WhenBothExist()
    {
        string[] lines =
        [
            // RNAV approach (H prefix = lower priority than ILS)
            BuildApproachLine("KOAK", "H28L  ", "RNFIX", 'F'),
            // ILS approach (I prefix = highest priority)
            BuildApproachLine("KOAK", "I28L  ", "ILFIX", 'F'),
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            CifpParseResult result = CifpParser.Parse(tmpFile);

            Assert.True(result.FafFixes.ContainsKey(("OAK", "28L")));
            Assert.Equal("ILFIX", result.FafFixes[("OAK", "28L")]);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void Parse_TerminalWaypoints_ExtractsCoordinates()
    {
        string[] lines = [BuildTerminalWaypointLine("KOAK", "FITKI", "N37424600", "W122131200")];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            CifpParseResult result = CifpParser.Parse(tmpFile);

            Assert.True(result.TerminalWaypoints.ContainsKey("FITKI"));
            (double lat, double lon) = result.TerminalWaypoints["FITKI"];
            Assert.Equal(37.7128, lat, precision: 3);
            Assert.Equal(-122.22, lon, precision: 2);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void Parse_RunwayExtraction_HandlesVariants()
    {
        // I28LY = ILS 28L variant Y
        string[] lines = [BuildApproachLine("KSFO", "I28LY ", "DUMOS", 'F')];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            CifpParseResult result = CifpParser.Parse(tmpFile);

            Assert.True(result.FafFixes.ContainsKey(("SFO", "28L")));
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    // --- ParseApproaches tests ---

    [Fact]
    public void ParseApproaches_IlsApproach_ExtractsCommonLegs()
    {
        string[] lines =
        [
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 10, "GROVE", CifpFixRole.IAF, "IF"),
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 20, "FITKI", CifpFixRole.IF, "TF"),
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 30, "MUXED", CifpFixRole.FAF, "TF"),
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 40, "RW28L", CifpFixRole.MAP, "CF"),
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpApproachProcedure> approaches = CifpParser.ParseApproaches(tmpFile, "KOAK");

            Assert.Single(approaches);
            CifpApproachProcedure proc = approaches[0];
            Assert.Equal("OAK", proc.Airport);
            Assert.Equal("I28L", proc.ApproachId);
            Assert.Equal('I', proc.TypeCode);
            Assert.Equal("ILS", proc.ApproachTypeName);
            Assert.Equal("28L", proc.Runway);
            Assert.Equal(4, proc.CommonLegs.Count);
            Assert.Equal("GROVE", proc.CommonLegs[0].FixIdentifier);
            Assert.Equal(CifpFixRole.IAF, proc.CommonLegs[0].FixRole);
            Assert.Equal("FITKI", proc.CommonLegs[1].FixIdentifier);
            Assert.Equal(CifpFixRole.IF, proc.CommonLegs[1].FixRole);
            Assert.Equal("MUXED", proc.CommonLegs[2].FixIdentifier);
            Assert.Equal(CifpFixRole.FAF, proc.CommonLegs[2].FixRole);
            Assert.Equal("RW28L", proc.CommonLegs[3].FixIdentifier);
            Assert.Equal(CifpFixRole.MAP, proc.CommonLegs[3].FixRole);
            Assert.Empty(proc.Transitions);
            Assert.Empty(proc.MissedApproachLegs);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseApproaches_WithTransition_SeparatesTransitionAndCommon()
    {
        string[] lines =
        [
            // Transition "SUNOL" with route type 'A'
            BuildFullApproachLine("KOAK", "I28L  ", 'A', "SUNOL", 10, "SUNOL", CifpFixRole.IAF, "IF"),
            BuildFullApproachLine("KOAK", "I28L  ", 'A', "SUNOL", 20, "GROVE", CifpFixRole.None, "TF"),
            // Common legs
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 30, "FITKI", CifpFixRole.IF, "TF"),
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 40, "MUXED", CifpFixRole.FAF, "TF"),
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 50, "RW28L", CifpFixRole.MAP, "CF"),
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpApproachProcedure> approaches = CifpParser.ParseApproaches(tmpFile, "KOAK");

            Assert.Single(approaches);
            CifpApproachProcedure proc = approaches[0];
            Assert.Single(proc.Transitions);
            Assert.True(proc.Transitions.ContainsKey("SUNOL"));
            Assert.Equal(2, proc.Transitions["SUNOL"].Legs.Count);
            Assert.Equal("SUNOL", proc.Transitions["SUNOL"].Legs[0].FixIdentifier);
            Assert.Equal(3, proc.CommonLegs.Count);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseApproaches_MissedApproach_SeparatedAfterMahp()
    {
        string[] lines =
        [
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 10, "FITKI", CifpFixRole.IF, "TF"),
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 20, "MUXED", CifpFixRole.FAF, "TF"),
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 30, "RW28L", CifpFixRole.MAP, "CF"),
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 40, "GROVE", CifpFixRole.None, "TF"),
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 50, "SUNOL", CifpFixRole.None, "DF"),
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpApproachProcedure> approaches = CifpParser.ParseApproaches(tmpFile, "KOAK");

            CifpApproachProcedure proc = approaches[0];
            // MAP itself is in common legs (3 = IF, FAF, MAP)
            Assert.Equal(3, proc.CommonLegs.Count);
            Assert.Equal(2, proc.MissedApproachLegs.Count);
            Assert.Equal("GROVE", proc.MissedApproachLegs[0].FixIdentifier);
            Assert.Equal("SUNOL", proc.MissedApproachLegs[1].FixIdentifier);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseApproaches_HoldInLieu_Detected()
    {
        string[] lines =
        [
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 10, "GROVE", CifpFixRole.IAF, "IF"),
            // HA = hold-in-lieu path terminator
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 20, "FITKI", CifpFixRole.IF, "HA"),
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 30, "MUXED", CifpFixRole.FAF, "TF"),
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 40, "RW28L", CifpFixRole.MAP, "CF"),
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpApproachProcedure> approaches = CifpParser.ParseApproaches(tmpFile, "KOAK");

            CifpApproachProcedure proc = approaches[0];
            Assert.True(proc.HasHoldInLieu);
            Assert.NotNull(proc.HoldInLieuLeg);
            Assert.Equal("FITKI", proc.HoldInLieuLeg.FixIdentifier);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseApproaches_RnavApproach_CorrectTypeName()
    {
        string[] lines =
        [
            BuildFullApproachLine("KOAK", "H28LZ ", ' ', "", 10, "GROVE", CifpFixRole.IAF, "IF"),
            BuildFullApproachLine("KOAK", "H28LZ ", ' ', "", 20, "RW28L", CifpFixRole.MAP, "TF"),
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpApproachProcedure> approaches = CifpParser.ParseApproaches(tmpFile, "KOAK");

            Assert.Single(approaches);
            Assert.Equal('H', approaches[0].TypeCode);
            Assert.Equal("RNP", approaches[0].ApproachTypeName);
            Assert.Equal("28L", approaches[0].Runway);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseApproaches_MultipleApproaches_AllReturned()
    {
        string[] lines =
        [
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 10, "FITKI", CifpFixRole.FAF, "TF"),
            BuildFullApproachLine("KOAK", "I28L  ", ' ', "", 20, "RW28L", CifpFixRole.MAP, "CF"),
            BuildFullApproachLine("KOAK", "I30   ", ' ', "", 10, "DUMBA", CifpFixRole.FAF, "TF"),
            BuildFullApproachLine("KOAK", "I30   ", ' ', "", 20, "RW30 ", CifpFixRole.MAP, "CF"),
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpApproachProcedure> approaches = CifpParser.ParseApproaches(tmpFile, "KOAK");

            Assert.Equal(2, approaches.Count);
            Assert.Contains(approaches, a => a.ApproachId == "I28L");
            Assert.Contains(approaches, a => a.ApproachId == "I30");
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseApproaches_WrongAirport_ReturnsEmpty()
    {
        string[] lines = [BuildFullApproachLine("KSFO", "I28L  ", ' ', "", 10, "FITKI", CifpFixRole.FAF, "TF")];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpApproachProcedure> approaches = CifpParser.ParseApproaches(tmpFile, "KOAK");

            Assert.Empty(approaches);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    // ARINC 424 altitude fields are 5-char zero-padded feet (e.g., "01700") or "FLnnn" for flight levels.
    [Theory]
    [InlineData('+', "01700", null, CifpAltitudeRestrictionType.AtOrAbove, 1700)]
    [InlineData('-', "04000", null, CifpAltitudeRestrictionType.AtOrBelow, 4000)]
    [InlineData('@', "03400", null, CifpAltitudeRestrictionType.At, 3400)]
    [InlineData(' ', "03400", null, CifpAltitudeRestrictionType.At, 3400)]
    [InlineData('B', "05000", "03000", CifpAltitudeRestrictionType.Between, 5000)]
    [InlineData('G', "03400", null, CifpAltitudeRestrictionType.GlideSlopeIntercept, 3400)]
    public void ParseAltitudeRestriction_VariousTypes(
        char desc,
        string alt1Str,
        string? alt2Str,
        CifpAltitudeRestrictionType expectedType,
        int expectedAlt1
    )
    {
        CifpAltitudeRestriction? result = CifpParser.ParseAltitudeRestriction(desc, alt1Str, alt2Str ?? "     ");

        Assert.NotNull(result);
        Assert.Equal(expectedType, result.Type);
        Assert.Equal(expectedAlt1, result.Altitude1Ft);
    }

    [Fact]
    public void ParseArinc424Altitude_FlightLevel_ReturnsCorrectFeet()
    {
        // ARINC 424 flight levels use the FLnnn format where nnn is hundreds of feet.
        Assert.Equal(28000, CifpParser.ParseArinc424Altitude("FL280"));
        Assert.Equal(18000, CifpParser.ParseArinc424Altitude("FL180"));
        Assert.Equal(8000, CifpParser.ParseArinc424Altitude("FL080"));
    }

    [Fact]
    public void ParseArinc424Altitude_NumericFeet_ReturnsCorrectFeet()
    {
        // Numeric altitude fields are in feet, zero-padded to 5 chars.
        Assert.Equal(3400, CifpParser.ParseArinc424Altitude("03400"));
        Assert.Equal(17000, CifpParser.ParseArinc424Altitude("17000"));
        Assert.Equal(500, CifpParser.ParseArinc424Altitude("00500"));
    }

    [Fact]
    public void ParseArinc424Altitude_EmptyOrZero_ReturnsNull()
    {
        Assert.Null(CifpParser.ParseArinc424Altitude("     "));
        Assert.Null(CifpParser.ParseArinc424Altitude("00000"));
    }

    [Fact]
    public void ParseApproaches_ExistingParseMethod_StillWorks()
    {
        // Regression: ensure the original Parse() method is unaffected
        string[] lines = [BuildApproachLine("KOAK", "I28L  ", "FITKI", 'D'), BuildTerminalWaypointLine("KOAK", "FITKI", "N37424600", "W122131200")];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            CifpParseResult result = CifpParser.Parse(tmpFile);

            Assert.True(result.FafFixes.ContainsKey(("OAK", "28L")));
            Assert.Equal("FITKI", result.FafFixes[("OAK", "28L")]);
            Assert.True(result.TerminalWaypoints.ContainsKey("FITKI"));
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    // --- ParseTerminalWaypoints (per-airport) ---

    [Fact]
    public void ParseTerminalWaypoints_FiltersbyAirport()
    {
        string[] lines =
        [
            BuildTerminalWaypointLine("KABQ", "CFPTK", "N35004612", "W106431818"),
            BuildTerminalWaypointLine("KABQ", "CFDXH", "N35010000", "W106400000"),
            BuildTerminalWaypointLine("KOAK", "CFOAK", "N37424600", "W122131200"),
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyDictionary<string, (double Lat, double Lon)> waypoints = CifpParser.ParseTerminalWaypoints(tmpFile, "KABQ");

            Assert.Equal(2, waypoints.Count);
            Assert.True(waypoints.ContainsKey("CFPTK"));
            Assert.True(waypoints.ContainsKey("CFDXH"));
            Assert.False(waypoints.ContainsKey("CFOAK"));

            // Verify coordinate parsing: N35°00'46.12" → 35.012811
            (double lat, double lon) = waypoints["CFPTK"];
            Assert.Equal(35.0128, lat, precision: 3);
            Assert.Equal(-106.7217, lon, precision: 3);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseTerminalWaypoints_EmptyForUnknownAirport()
    {
        string[] lines = [BuildTerminalWaypointLine("KABQ", "CFPTK", "N35004612", "W106431818")];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyDictionary<string, (double Lat, double Lon)> waypoints = CifpParser.ParseTerminalWaypoints(tmpFile, "KJFK");

            Assert.Empty(waypoints);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    // --- RF/AF arc field extraction ---

    [Fact]
    public void ParseApproaches_RealKothH05Z_RfLegHasArcData()
    {
        // Real CIFP lines from FAACIFP18 (KOTH RNAV (RNP) Z RWY 5 H05-Z, DEROY transition).
        // Leg 040 at PIVLY is an RF leg with arc center fix CFLTZ, radius 0.300 NM (rho=300 thousandths),
        // turn direction Right. CFLTZ is a CIFP terminal waypoint at the airport.
        // To regenerate: grep '^SUSAP KOTHK1FH05-Z ADEROY' tests/Yaat.Sim.Tests/TestData/FAACIFP18.gz (after gunzip)
        string[] lines =
        [
            RealCifpLines.KothCfltzTerminalWaypoint,
            RealCifpLines.KothH05ZDeroy010,
            RealCifpLines.KothH05ZDeroy020,
            RealCifpLines.KothH05ZDeroy030,
            RealCifpLines.KothH05ZDeroy040PivlyRf,
            RealCifpLines.KothH05ZDeroy050FogixRf,
            RealCifpLines.KothH05ZDeroy060Oxvak,
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpApproachProcedure> approaches = CifpParser.ParseApproaches(tmpFile, "KOTH");

            Assert.Single(approaches);
            CifpTransition deroy = approaches[0].Transitions["DEROY"];
            CifpLeg pivlyRf = deroy.Legs.First(l => l.FixIdentifier == "PIVLY");
            Assert.Equal(CifpPathTerminator.RF, pivlyRf.PathTerminator);
            Assert.Equal(3.0, pivlyRf.ArcRadiusNm!.Value, precision: 2);
            Assert.Equal('R', pivlyRf.TurnDirection);
            // Outbound course on RF leg = tangent course at end of arc (0308.3°)
            Assert.NotNull(pivlyRf.OutboundCourse);
            Assert.Equal(308.3, pivlyRf.OutboundCourse!.Value, precision: 1);
            // Center fix CFLTZ should be resolved from the terminal waypoint
            Assert.NotNull(pivlyRf.ArcCenterLat);
            Assert.NotNull(pivlyRf.ArcCenterLon);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseApproaches_RealKabqI03_AfLegHasNavaidAndArcData()
    {
        // Real CIFP lines from FAACIFP18 (KABQ ILS RWY 3 I03, NODME transition).
        // Leg 020 at BIBQU is an AF leg referencing the ABQ navaid with theta/rho/arc data.
        // To regenerate: grep '^SUSAP KABQK2FI03   ANODME' tests/Yaat.Sim.Tests/TestData/FAACIFP18.gz (after gunzip)
        string[] lines = [RealCifpLines.KabqI03Nodme010, RealCifpLines.KabqI03Nodme020BibquAf];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpApproachProcedure> approaches = CifpParser.ParseApproaches(tmpFile, "KABQ");

            Assert.Single(approaches);
            CifpTransition nodme = approaches[0].Transitions["NODME"];
            CifpLeg bibquAf = nodme.Legs.First(l => l.FixIdentifier == "BIBQU");
            Assert.Equal(CifpPathTerminator.AF, bibquAf.PathTerminator);
            Assert.Equal("ABQ", bibquAf.RecommendedNavaidId);
            Assert.Equal('L', bibquAf.TurnDirection);
            Assert.NotNull(bibquAf.Theta);
            Assert.NotNull(bibquAf.Rho);
            // Real published values for the BIBQU AF leg from CFR ILS 3 NODME transition
            Assert.Equal(163.9, bibquAf.Theta!.Value, precision: 1);
            Assert.Equal(10.0, bibquAf.Rho!.Value, precision: 1);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseApproaches_RealKgsoI32Y_CnfLegCarriesTerminalWaypointCoordinates()
    {
        // CFMLD (the I32-Y MAP) is a CNF that exists in the CIFP terminal waypoints but not in
        // vNAS NavData, so the parsed leg must carry its coordinates directly.
        string[] lines =
        [
            RealCifpLines.KgsoCfmldTerminalWaypoint,
            RealCifpLines.KgsoI32YCommon010Llink,
            RealCifpLines.KgsoI32YCommon020Ulide,
            RealCifpLines.KgsoI32YCommon030CfmldMap,
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpApproachProcedure> approaches = CifpParser.ParseApproaches(tmpFile, "KGSO");

            Assert.Single(approaches);
            CifpLeg cfmld = approaches[0].CommonLegs.First(l => l.FixIdentifier == "CFMLD");
            Assert.Equal(CifpFixRole.MAP, cfmld.FixRole);
            // N36°05'14.04" W079°56'13.17"
            Assert.NotNull(cfmld.FixLat);
            Assert.NotNull(cfmld.FixLon);
            Assert.Equal(36.0872333, cfmld.FixLat!.Value, precision: 4);
            Assert.Equal(-79.9369917, cfmld.FixLon!.Value, precision: 4);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseApproaches_RealKiahH08Ry_SkipsContinuationRecord_NoDuplicateMatonNoPhantomSpeed()
    {
        // Real CIFP for KIAH ILS 08R (H08RY). The FAF MATON has a primary record and an
        // ARINC 424 continuation record (continuation-record-number '2' at col 38). The
        // continuation's reserved padding carries a stray "2" in the speed-limit columns.
        // Issue #184: the parser must skip continuation records, so MATON appears exactly
        // once and never carries a phantom 2-knot speed restriction.
        string[] lines =
        [
            RealCifpLines.KiahH08RyCommon010Jelli,
            RealCifpLines.KiahH08RyCommon011Reign,
            RealCifpLines.KiahH08RyCommon012Eelpo,
            RealCifpLines.KiahH08RyCommon020MatonPrimary,
            RealCifpLines.KiahH08RyCommon020MatonContinuation,
            RealCifpLines.KiahH08RyCommon030Rw08R,
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpApproachProcedure> approaches = CifpParser.ParseApproaches(tmpFile, "KIAH");

            Assert.Single(approaches);
            IReadOnlyList<CifpLeg> common = approaches[0].CommonLegs;

            // MATON appears exactly once (continuation record did not create a duplicate leg).
            Assert.Equal(1, common.Count(l => l.FixIdentifier == "MATON"));

            // No leg carries the phantom 2-knot restriction from the continuation padding.
            Assert.DoesNotContain(common, l => l.Speed is { SpeedKts: 2 });

            // The MATON FAF has no published speed restriction at all (the primary record is blank).
            CifpLeg maton = common.First(l => l.FixIdentifier == "MATON");
            Assert.Null(maton.Speed);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    // --- SID/STAR parser tests ---

    [Fact]
    public void ParseSids_BasicSid_ExtractsCommonAndRunwayTransitions()
    {
        string[] lines =
        [
            // Runway transition "RW28R"
            BuildSidStarLine('D', "KOAK", "PORTE3", "RW28R", 10, "OAK  "),
            BuildSidStarLine('D', "KOAK", "PORTE3", "RW28R", 20, "REBAS"),
            // Common legs
            BuildSidStarLine('D', "KOAK", "PORTE3", "", 30, "PORTE"),
            BuildSidStarLine('D', "KOAK", "PORTE3", "", 40, "BRIXX"),
            // Enroute transition "MOLIN"
            BuildSidStarLine('D', "KOAK", "PORTE3", "MOLIN", 50, "MOLIN"),
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpSidProcedure> sids = CifpParser.ParseSids(tmpFile, "KOAK");

            Assert.Single(sids);
            CifpSidProcedure sid = sids[0];
            Assert.Equal("OAK", sid.Airport);
            Assert.Equal("PORTE3", sid.ProcedureId);

            // Common legs
            Assert.Equal(2, sid.CommonLegs.Count);
            Assert.Equal("PORTE", sid.CommonLegs[0].FixIdentifier);
            Assert.Equal("BRIXX", sid.CommonLegs[1].FixIdentifier);

            // Runway transition
            Assert.Single(sid.RunwayTransitions);
            Assert.True(sid.RunwayTransitions.ContainsKey("RW28R"));
            Assert.Equal(2, sid.RunwayTransitions["RW28R"].Legs.Count);
            Assert.Equal("OAK", sid.RunwayTransitions["RW28R"].Legs[0].FixIdentifier);

            // Enroute transition
            Assert.Single(sid.EnrouteTransitions);
            Assert.True(sid.EnrouteTransitions.ContainsKey("MOLIN"));
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseStars_BasicStar_ExtractsTransitions()
    {
        string[] lines =
        [
            // Enroute transition "FAITH"
            BuildSidStarLine('E', "KOAK", "SUNOL1", "FAITH", 10, "FAITH"),
            BuildSidStarLine('E', "KOAK", "SUNOL1", "FAITH", 20, "KENNO"),
            // Common legs
            BuildSidStarLine('E', "KOAK", "SUNOL1", "", 30, "SUNOL"),
            BuildSidStarLine('E', "KOAK", "SUNOL1", "", 40, "GROVE"),
            // Runway transition "RW28L"
            BuildSidStarLine('E', "KOAK", "SUNOL1", "RW28L", 50, "FITKI"),
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpStarProcedure> stars = CifpParser.ParseStars(tmpFile, "KOAK");

            Assert.Single(stars);
            CifpStarProcedure star = stars[0];
            Assert.Equal("OAK", star.Airport);
            Assert.Equal("SUNOL1", star.ProcedureId);

            Assert.Equal(2, star.CommonLegs.Count);
            Assert.Equal("SUNOL", star.CommonLegs[0].FixIdentifier);
            Assert.Equal("GROVE", star.CommonLegs[1].FixIdentifier);

            Assert.Single(star.EnrouteTransitions);
            Assert.True(star.EnrouteTransitions.ContainsKey("FAITH"));
            Assert.Equal(2, star.EnrouteTransitions["FAITH"].Legs.Count);

            Assert.Single(star.RunwayTransitions);
            Assert.True(star.RunwayTransitions.ContainsKey("RW28L"));
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseSids_RealKsfoCiity3_ExtractsAltOrAbove5000AtCiity()
    {
        // Real CIFP line from FAACIFP18 (KSFO CIITY3 SID, RW10L runway transition).
        // Leg 040 at fix CIITY has altitude restriction "+ 05000" → AtOrAbove 5000ft.
        // To regenerate: grep '^SUSAP KSFOK2DCIITY3' tests/Yaat.Sim.Tests/TestData/FAACIFP18.gz (after gunzip)
        string[] lines =
        [
            RealCifpLines.KsfoCiity3Rw10LLeg010,
            RealCifpLines.KsfoCiity3Rw10LLeg020,
            RealCifpLines.KsfoCiity3Rw10LLeg030,
            RealCifpLines.KsfoCiity3Rw10LLeg040CiityAtOrAbove5000,
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpSidProcedure> sids = CifpParser.ParseSids(tmpFile, "KSFO");

            Assert.Single(sids);
            CifpSidProcedure sid = sids[0];
            Assert.Equal("CIITY3", sid.ProcedureId);

            CifpTransition rw10L = sid.RunwayTransitions["RW10L"];
            CifpLeg ciityLeg = rw10L.Legs.First(l => l.FixIdentifier == "CIITY");
            Assert.NotNull(ciityLeg.Altitude);
            Assert.Equal(CifpAltitudeRestrictionType.AtOrAbove, ciityLeg.Altitude.Type);
            Assert.Equal(5000, ciityLeg.Altitude.Altitude1Ft);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseStars_RealKiahDoobi3_ReadsSpeedLimitDescription()
    {
        // ARINC 424 §5.261: HHART carries "230 +" → AtOrAbove (a minimum); the blank-qualifier
        // legs (DOOBI 250, BOPPR 210) → Mandatory. The parser must read the description at
        // column 117, not assume every speed limit is a maximum.
        string[] lines =
        [
            RealCifpLines.KiahDoobi3AllLeg010Doobi,
            RealCifpLines.KiahDoobi3AllLeg020HhartAtOrAbove230,
            RealCifpLines.KiahDoobi3AllLeg030Boppr,
            RealCifpLines.KiahDoobi3AllLeg040Odiss,
            RealCifpLines.KiahDoobi3AllLeg050Bozzz,
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpStarProcedure> stars = CifpParser.ParseStars(tmpFile, "KIAH");

            Assert.Single(stars);
            var allLegs = stars[0]
                .CommonLegs.Concat(stars[0].EnrouteTransitions.Values.SelectMany(t => t.Legs))
                .Concat(stars[0].RunwayTransitions.Values.SelectMany(t => t.Legs))
                .ToList();

            CifpLeg hhart = allLegs.First(l => l.FixIdentifier == "HHART");
            Assert.NotNull(hhart.Speed);
            Assert.Equal(CifpSpeedRestrictionType.AtOrAbove, hhart.Speed.Type);
            Assert.Equal(230, hhart.Speed.SpeedKts);

            CifpLeg doobi = allLegs.First(l => l.FixIdentifier == "DOOBI");
            Assert.NotNull(doobi.Speed);
            Assert.Equal(CifpSpeedRestrictionType.Mandatory, doobi.Speed.Type);
            Assert.Equal(250, doobi.Speed.SpeedKts);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    // ARINC 424 §5.261 speed-limit description: '+' = at or above (minimum), '-' = at or below
    // (maximum), blank = charted speed with no qualifier (Mandatory).
    [Theory]
    [InlineData("230", '+', CifpSpeedRestrictionType.AtOrAbove, 230)]
    [InlineData("230", '-', CifpSpeedRestrictionType.AtOrBelow, 230)]
    [InlineData("280", ' ', CifpSpeedRestrictionType.Mandatory, 280)]
    public void ParseSpeedRestriction_VariousTypes(string speedStr, char desc, CifpSpeedRestrictionType expectedType, int expectedKts)
    {
        CifpSpeedRestriction? result = CifpParser.ParseSpeedRestriction(speedStr, desc);

        Assert.NotNull(result);
        Assert.Equal(expectedType, result.Type);
        Assert.Equal(expectedKts, result.SpeedKts);
    }

    [Theory]
    [InlineData("", ' ')]
    [InlineData("000", '-')]
    public void ParseSpeedRestriction_EmptyOrZero_ReturnsNull(string speedStr, char desc) =>
        Assert.Null(CifpParser.ParseSpeedRestriction(speedStr, desc));

    [Fact]
    public void ParseSids_WrongAirport_ReturnsEmpty()
    {
        string[] lines = [BuildSidStarLine('D', "KSFO", "PORTE3", "", 10, "PORTE")];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpSidProcedure> sids = CifpParser.ParseSids(tmpFile, "KOAK");

            Assert.Empty(sids);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseStars_AllTransitionName_TreatedAsCommon()
    {
        string[] lines =
        [
            BuildSidStarLine('E', "KOAK", "SUNOL1", "ALL  ", 10, "SUNOL"),
            BuildSidStarLine('E', "KOAK", "SUNOL1", "ALL  ", 20, "GROVE"),
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpStarProcedure> stars = CifpParser.ParseStars(tmpFile, "KOAK");

            Assert.Single(stars);
            Assert.Equal(2, stars[0].CommonLegs.Count);
            Assert.Empty(stars[0].EnrouteTransitions);
            Assert.Empty(stars[0].RunwayTransitions);
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    [Fact]
    public void ParseSids_MultipleRunwayTransitions_AllCaptured()
    {
        string[] lines =
        [
            BuildSidStarLine('D', "KOAK", "PORTE3", "RW28R", 10, "OAK  "),
            BuildSidStarLine('D', "KOAK", "PORTE3", "RW28L", 10, "REBAS"),
            BuildSidStarLine('D', "KOAK", "PORTE3", "", 20, "PORTE"),
        ];

        string tmpFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tmpFile, lines);
            IReadOnlyList<CifpSidProcedure> sids = CifpParser.ParseSids(tmpFile, "KOAK");

            Assert.Single(sids);
            Assert.Equal(2, sids[0].RunwayTransitions.Count);
            Assert.True(sids[0].RunwayTransitions.ContainsKey("RW28R"));
            Assert.True(sids[0].RunwayTransitions.ContainsKey("RW28L"));
        }
        finally
        {
            File.Delete(tmpFile);
        }
    }

    // --- Helpers ---

    /// <summary>
    /// Builds a minimal ARINC 424 SID/STAR record line (subsection D or E).
    /// </summary>
    private static string BuildSidStarLine(char subsection, string icao, string procedureId, string transition, int sequence, string fixId)
    {
        char[] line = new char[120];
        Array.Fill(line, ' ');
        "SUSAP".CopyTo(0, line, 0, 5);
        icao.PadRight(4).CopyTo(0, line, 6, 4);
        line[12] = subsection;
        procedureId.PadRight(6).CopyTo(0, line, 13, 6);
        line[19] = ' ';
        transition.PadRight(5).CopyTo(0, line, 20, 5);
        sequence.ToString("D3", CultureInfo.InvariantCulture).CopyTo(0, line, 26, 3);
        fixId.PadRight(5).CopyTo(0, line, 29, 5);
        "TF".CopyTo(0, line, 47, 2);
        return new string(line);
    }

    /// <summary>
    /// Builds a minimal ARINC 424 approach record line (subsection F).
    /// Positions are 0-indexed; the record must be at least 50 chars.
    /// </summary>
    private static string BuildApproachLine(string icao, string approachId, string fixId, char waypointDesc)
    {
        // Positions (0-indexed):
        // 0-4: "SUSAP"
        // 5: space
        // 6-9: airport ICAO (4 chars)
        // 10-11: padding
        // 12: subsection 'F'
        // 13-18: approach ID (6 chars)
        // 19: route type
        // 20-24: transition
        // 25: space
        // 26-28: sequence "010"
        // 29-33: fix identifier (5 chars)
        // 34-41: padding
        // 42: waypoint description code
        // 43-49: padding to reach 50 chars min
        char[] line = new char[55];
        Array.Fill(line, ' ');
        "SUSAP".CopyTo(0, line, 0, 5);
        icao.PadRight(4).CopyTo(0, line, 6, 4);
        line[12] = 'F';
        approachId.PadRight(6).CopyTo(0, line, 13, 6);
        line[19] = ' '; // main route
        "010".CopyTo(0, line, 26, 3);
        fixId.PadRight(5).CopyTo(0, line, 29, 5);
        line[42] = waypointDesc;
        return new string(line);
    }

    /// <summary>
    /// Builds a minimal ARINC 424 terminal waypoint record (subsection C).
    /// </summary>
    private static string BuildTerminalWaypointLine(string icao, string ident, string latArinc, string lonArinc)
    {
        // Positions (0-indexed):
        // 0-4: "SUSAP"
        // 5: space
        // 6-9: airport ICAO
        // 10-11: padding
        // 12: subsection 'C'
        // 13-17: waypoint identifier (5 chars)
        // 18-31: padding
        // 32: N/S latitude start (we place at position 32)
        // 32-40: latitude (9 chars)
        // 41-50: longitude (10 chars)
        char[] line = new char[55];
        Array.Fill(line, ' ');
        "SUSAP".CopyTo(0, line, 0, 5);
        icao.PadRight(4).CopyTo(0, line, 6, 4);
        line[12] = 'C';
        ident.PadRight(5).CopyTo(0, line, 13, 5);
        latArinc.CopyTo(0, line, 32, latArinc.Length);
        lonArinc.CopyTo(0, line, 32 + latArinc.Length, lonArinc.Length);
        return new string(line);
    }

    /// <summary>
    /// Builds a full-length ARINC 424 approach record (subsection F) with altitude/speed fields.
    /// Line is 120 chars to cover all parsed positions.
    /// </summary>
    private static string BuildFullApproachLine(
        string icao,
        string approachId,
        char routeType,
        string transition,
        int sequence,
        string fixId,
        CifpFixRole fixRole,
        string pathTerminator
    )
    {
        char[] line = new char[120];
        Array.Fill(line, ' ');
        "SUSAP".CopyTo(0, line, 0, 5);
        icao.PadRight(4).CopyTo(0, line, 6, 4);
        line[12] = 'F';
        approachId.PadRight(6).CopyTo(0, line, 13, 6);
        line[19] = routeType == '\0' ? ' ' : routeType;
        if (transition.Length > 0)
        {
            transition.PadRight(5).CopyTo(0, line, 20, 5);
        }

        sequence.ToString("D3", CultureInfo.InvariantCulture).CopyTo(0, line, 26, 3);
        fixId.PadRight(5).CopyTo(0, line, 29, 5);

        // Waypoint description code at position 42 (fix role)
        line[42] = fixRole switch
        {
            CifpFixRole.IAF => 'A',
            CifpFixRole.IF => 'B',
            CifpFixRole.FAF => 'F',
            CifpFixRole.MAP => 'M',
            _ => ' ',
        };

        // Path terminator at positions 47-48
        if (pathTerminator.Length >= 2)
        {
            line[47] = pathTerminator[0];
            line[48] = pathTerminator[1];
        }

        return new string(line);
    }

    // --- Route kind (ARINC 424 route type, column 20) on the committed CIFP ---

    [Theory]
    [InlineData("KSFO", "SSTIK5", ProcedureRouteKind.Rnav)]
    [InlineData("KSFO", "MOLEN9", ProcedureRouteKind.Conventional)]
    [InlineData("KSFO", "GAPP7", ProcedureRouteKind.RadarVector)]
    [InlineData("KOAK", "OAK7", ProcedureRouteKind.RadarVector)]
    [InlineData("KOAK", "SALAD6", ProcedureRouteKind.Conventional)]
    public void ParseSids_RealCifp_RouteKindFromRouteTypeColumn(string airport, string sidId, ProcedureRouteKind expected)
    {
        TestVnasData.EnsureInitialized();

        CifpSidProcedure? sid = NavigationDatabase.Instance.GetSid(airport, sidId);

        Assert.NotNull(sid);
        Assert.Equal(sidId, sid.ProcedureId);
        Assert.Equal(expected, sid.RouteKind);
    }

    [Theory]
    [InlineData("KLAX", "ANJLL4", ProcedureRouteKind.Rnav)]
    [InlineData("KLAX", "SADDE8", ProcedureRouteKind.Conventional)]
    public void ParseStars_RealCifp_RouteKindFromRouteTypeColumn(string airport, string starId, ProcedureRouteKind expected)
    {
        TestVnasData.EnsureInitialized();

        CifpStarProcedure? star = NavigationDatabase.Instance.GetStar(airport, starId);

        Assert.NotNull(star);
        Assert.Equal(starId, star.ProcedureId);
        Assert.Equal(expected, star.RouteKind);
    }

    // --- Approach type (ARINC 424 route type of the final-approach legs, column 20) on the committed CIFP ---

    /// <summary>
    /// An approach's type is the route type of its final-approach legs, not its id's first letter: a circling id names its
    /// type by a prefix (GPS-A is a GPS approach, LBC-B a localizer back course, VDM-B a VOR/DME), and H is RNAV (RNP).
    /// </summary>
    [Theory]
    [InlineData("KOAK", "I30", 'I', "ILS")]
    [InlineData("KOTH", "H05-Z", 'H', "RNP")]
    [InlineData("KMFR", "LBC-B", 'B', "LOC BC")]
    [InlineData("KVNY", "LDA-C", 'X', "LDA")]
    [InlineData("KAVX", "VDM-B", 'D', "VOR/DME")]
    [InlineData("KAVX", "VOR-A", 'S', "VOR")]
    [InlineData("S59", "GPS-A", 'P', "GPS")]
    [InlineData("KCLW", "RNV-A", 'R', "RNAV")]
    public void ParseApproaches_RealCifp_TypeFromFinalApproachRouteType(string airport, string approachId, char type, string name)
    {
        TestVnasData.EnsureInitialized();

        CifpApproachProcedure? approach = NavigationDatabase.Instance.GetApproach(airport, approachId);

        Assert.NotNull(approach);
        Assert.Equal(approachId, approach.ApproachId);
        Assert.Equal((type, name), (approach.TypeCode, approach.ApproachTypeName));
    }
}

/// <summary>
/// Real ARINC 424 records extracted verbatim from FAACIFP18.gz (test data bundle).
/// Each constant documents the source approach/SID and what it exercises.
/// To regenerate after a CIFP cycle update:
///   gunzip -c tests/Yaat.Sim.Tests/TestData/FAACIFP18.gz \
///     | grep '^SUSAP K&lt;ICAO&gt;K2&lt;sub&gt;&lt;procedure&gt;'
/// Lines must be exactly 132 chars (the parser requires Length &gt; column for each field).
/// </summary>
internal static class RealCifpLines
{
    // --- KSFO CIITY3 SID, RW10L runway transition ---
    // Source: FAACIFP18 lines 314556-314559

    public const string KsfoCiity3Rw10LLeg010 =
        "SUSAP KSFOK2DCIITY34RW10L 010         0        VA                     1038        + 00520     18000                        145541509";

    public const string KsfoCiity3Rw10LLeg020 =
        "SUSAP KSFOK2DCIITY34RW10L 020ORYANK2PC0E       DF                                                                          145551509";

    public const string KsfoCiity3Rw10LLeg030 =
        "SUSAP KSFOK2DCIITY34RW10L 030SAHEYK2PC0E       TF                                                                          145561509";

    public const string KsfoCiity3Rw10LLeg040CiityAtOrAbove5000 =
        "SUSAP KSFOK2DCIITY34RW10L 040CIITYK2PC0EE      TF                                 + 05000                                  145571509";

    // --- KIAH DOOBI3 STAR, common "ALL" segment (exercises ARINC 424 §5.261 speed-limit desc) ---
    // Source: FAACIFP18 (grep '^SUSAP KIAHK4EDOOBI35ALL'). HHART carries "230 +" (a minimum,
    // AtOrAbove); DOOBI/BOPPR/ODISS/BOZZZ carry blank-qualifier speeds (Mandatory).

    public const string KiahDoobi3AllLeg010Doobi =
        "SUSAP KIAHK4EDOOBI35ALL   010DOOBIK4PC0E       IF                                 B 170001500018000250                     213252506";

    public const string KiahDoobi3AllLeg020HhartAtOrAbove230 =
        "SUSAP KIAHK4EDOOBI35ALL   020HHARTK4PC0E       TF                                 B 1300010000     230               +     213262506";

    public const string KiahDoobi3AllLeg030Boppr =
        "SUSAP KIAHK4EDOOBI35ALL   030BOPPRK4PC0E       TF                                 + 09000          210                     213272506";

    public const string KiahDoobi3AllLeg040Odiss =
        "SUSAP KIAHK4EDOOBI35ALL   040ODISSK4PC0E       TF                                 + 08000          210                     213282506";

    public const string KiahDoobi3AllLeg050Bozzz =
        "SUSAP KIAHK4EDOOBI35ALL   050BOZZZK4PC0EE      TF                                   08000          210                     213292506";

    // --- KOTH RNAV (RNP) Z RWY 5 H05-Z, DEROY transition (contains RF curved-final segments) ---
    // Source: FAACIFP18 lines 281582-281587 (DEROY transition) + 281530 (CFLTZ terminal waypoint)

    public const string KothCfltzTerminalWaypoint =
        "SUSAP KOTHK1CCFLTZ K10    A     N43191954W124204723                       E0144     NAR           CFLTZ(CNF)               815272504";

    public const string KothH05ZDeroy010 =
        "SUSAP KOTHK1FH05-Z ADEROY 010DEROYK1EA0E  A    IF                                             18000                 A FS   815792004";

    public const string KothH05ZDeroy020 =
        "SUSAP KOTHK1FH05-Z ADEROY 020JISDIK1PC0E  B 010TF                                 + 03600          180              A-FS   815802004";

    public const string KothH05ZDeroy030 =
        "SUSAP KOTHK1FH05-Z ADEROY 030HEKNOK1PC0E    010TF                                 + 02500                           A FS   815812004";

    public const string KothH05ZDeroy040PivlyRf =
        "SUSAP KOTHK1FH05-Z ADEROY 040PIVLYK1PC0E   R010RF       0030002567    30830027    + 02400                 CFLTZ K1PCA FS   815822004";

    public const string KothH05ZDeroy050FogixRf =
        "SUSAP KOTHK1FH05-Z ADEROY 050FOGIXK1PC0E   R010RF       0030003083    04560051    + 01900                 CFLTZ K1PCA FS   815832004";

    public const string KothH05ZDeroy060Oxvak =
        "SUSAP KOTHK1FH05-Z ADEROY 060OXVAKK1PC0EE   010TF                                 + 01300                           A FS   815842004";

    // --- KABQ ILS RWY 3 I03, NODME transition (contains AF arc-to-fix leg referencing ABQ navaid) ---
    // Source: FAACIFP18 lines 113817-113818

    public const string KabqI03Nodme010 =
        "SUSAP KABQK2FI03   ANODME 010NODMEK2EA0E  A    IF                                             18000                 0 DS   138132305";

    public const string KabqI03Nodme020BibquAf =
        "SUSAP KABQK2FI03   ANODME 020BIBQUK2PC0EE BL   AF ABQ K2      163901000230    D   + 08000                           0 DS   138142305";

    // --- KIAH ILS 08R H08RY, "H" common segment (final + missed) ---
    // The FAF MATON has TWO records: a primary (continuation-record-number '1' at col 38)
    // and a continuation ('2'). The continuation's reserved padding puts a stray "2" in the
    // speed-limit columns (99-101), which the parser must NOT read as a 2-knot restriction;
    // it must also not produce a duplicate MATON leg.
    // To regenerate: grep '^SUSAP KIAHK4FH08RY H ' tests/Yaat.Sim.Tests/TestData/FAACIFP18.gz (after gunzip)
    public const string KiahH08RyCommon010Jelli =
        "SUSAP KIAHK4FH08RY H      010JELLIK4PC0E  I    IF                                 + 05000     18000                 A FS   220221811";

    public const string KiahH08RyCommon011Reign =
        "SUSAP KIAHK4FH08RY H      011REIGNK4PC0E    010TF                                 + 04000                           A FS   220231811";

    public const string KiahH08RyCommon012Eelpo =
        "SUSAP KIAHK4FH08RY H      012EELPOK4PC0E    010TF                                 + 03000                           A FS   220241811";

    public const string KiahH08RyCommon020MatonPrimary =
        "SUSAP KIAHK4FH08RY H      020MATONK4PC1E  F 010TF                                 + 02000                 RW08R K4PGA FS   220251310";

    public const string KiahH08RyCommon020MatonContinuation =
        "SUSAP KIAHK4FH08RY H      020MATONK4PC2W                                                A031A142A132                  FS   220261406";

    public const string KiahH08RyCommon030Rw08R =
        "SUSAP KIAHK4FH08RY H      030RW08RK4PG0GY M 031TF                                   00149             -300          A FS   220271811";

    // --- KGSO ILS Y RWY 32 I32-Y, common "I" segment (MAP is the CNF CFMLD) ---
    // CFMLD is a computer navigation fix present in the CIFP's terminal waypoints but absent
    // from vNAS NavData, so its coordinates must ride on the parsed leg itself.
    // To regenerate: grep '^SUSAP KGSOK7FI32-Y I ' tests/Yaat.Sim.Tests/TestData/FAACIFP18.gz (after gunzip)
    public const string KgsoCfmldTerminalWaypoint =
        "SUSAP KGSOK7CCFMLD K70    W     N36051404W079561317                       W0086     NAR           CFMLD(CNF)               051242305";

    public const string KgsoI32YCommon010Llink =
        "SUSAP KGSOK7FI32-Y I      010LLINKK7PC0E  I    IF IGFNK7      14520119        PI  J 037000250018000                 0 DS   052831604";

    public const string KgsoI32YCommon020Ulide =
        "SUSAP KGSOK7FI32-Y I      020ULIDEK7PC0E  F    CF IGFNK7      1452005932500059PI  H 0250002500                      0 DS   052842106";

    public const string KgsoI32YCommon030CfmldMap =
        "SUSAP KGSOK7FI32-Y I      030CFMLDK7PC0EY M    CF IGFNK7      1452001032500049PI    00953             -300          0 DS   052851604";
}

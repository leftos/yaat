using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Realism guardrail: when the generator picks an airline + aircraft type for an IFR
/// arrival, the chosen type must be one that airline actually operates (per
/// <see cref="AirlineFleets"/>). Without this, callsigns like "Southwest 1234" with an
/// A320 — which Southwest doesn't fly — would slip through.
///
/// We sample many spawns per (weight, engine) bucket and assert every generated
/// (airline, type) pair is operationally realistic. We pin <see cref="Random"/>
/// seeds so failures reproduce.
/// </summary>
public class AircraftGeneratorAirlineFleetMatchTests(ITestOutputHelper output)
{
    private const int SamplesPerSeed = 200;

    // SmallPlus+Jet is intentionally absent: that pool is upper-small business jets (Citation
    // Excel/XLS/Sovereign, Learjets) that no scheduled airline operates, so they spawn under
    // N-numbers — the airline-fleet-match premise does not apply.
    [Theory]
    [InlineData(WeightClass.Large, EngineKind.Jet)]
    [InlineData(WeightClass.Heavy, EngineKind.Jet)]
    [InlineData(WeightClass.SmallPlus, EngineKind.Turboprop)]
    public void GeneratedTypeIsOperatedByGeneratedAirline(WeightClass weight, EngineKind engine)
    {
        TestVnasData.EnsureInitialized();
        if (!AircraftProfileDatabase.IsInitialized)
        {
            output.WriteLine("AircraftProfileDatabase not initialized; skipping (test data missing)");
            return;
        }
        if (AirlineFleets.AirlineCount == 0)
        {
            output.WriteLine("AirlineFleets data not loaded; skipping");
            return;
        }

        var rng = new Random(0xA1BCAA);
        int mismatches = 0;
        int fleetUnknown = 0;
        var sampleMismatches = new List<string>();

        for (int i = 0; i < SamplesPerSeed; i++)
        {
            var request = new SpawnRequest
            {
                Rules = FlightRulesKind.Ifr,
                Weight = weight,
                Engine = engine,
                PositionType = SpawnPositionType.Bearing,
                Bearing = 270,
                DistanceNm = 30,
                Altitude = 8000,
            };

            (AircraftState? state, string? error) = AircraftGenerator.Generate(request, "OAK", [], groundLayout: null, rng, new BeaconCodePool());
            Assert.Null(error);
            Assert.NotNull(state);

            // Recover the airline ICAO from the callsign prefix (3 letters before the digits).
            string? airline = ExtractAirlineIcao(state.Callsign);
            Assert.NotNull(airline);

            if (!AirlineFleets.TryGetTypes(airline, out IReadOnlyDictionary<string, int>? fleet))
            {
                fleetUnknown++;
                continue;
            }

            if (!fleet.ContainsKey(state.AircraftType))
            {
                mismatches++;
                if (sampleMismatches.Count < 5)
                {
                    sampleMismatches.Add($"{airline} -> {state.AircraftType} (fleet has: {string.Join(",", fleet.Keys)})");
                }
            }
        }

        output.WriteLine($"{weight}+{engine}: samples={SamplesPerSeed}, mismatches={mismatches}, fleetUnknown={fleetUnknown}");
        foreach (string mismatch in sampleMismatches)
        {
            output.WriteLine($"  MISMATCH: {mismatch}");
        }

        Assert.Equal(0, mismatches);
    }

    [Fact]
    public void ExplicitAirlineConstrainsType()
    {
        TestVnasData.EnsureInitialized();
        if (!AircraftProfileDatabase.IsInitialized)
        {
            output.WriteLine("AircraftProfileDatabase not initialized; skipping");
            return;
        }
        if (AirlineFleets.AirlineCount == 0)
        {
            output.WriteLine("AirlineFleets data not loaded; skipping");
            return;
        }

        // Southwest only flies 737-family. Sample heavily and assert every type is in its fleet.
        var rng = new Random(0xBEEF);
        if (!AirlineFleets.TryGetTypes("SWA", out IReadOnlyDictionary<string, int>? swaFleet))
        {
            output.WriteLine("SWA missing from AirlineFleets; skipping");
            return;
        }

        for (int i = 0; i < 50; i++)
        {
            var request = new SpawnRequest
            {
                Rules = FlightRulesKind.Ifr,
                Weight = WeightClass.Large,
                Engine = EngineKind.Jet,
                PositionType = SpawnPositionType.Bearing,
                Bearing = 270,
                DistanceNm = 30,
                Altitude = 8000,
                ExplicitAirline = "SWA",
            };

            (AircraftState? state, string? error) = AircraftGenerator.Generate(request, "OAK", [], groundLayout: null, rng, new BeaconCodePool());
            Assert.Null(error);
            Assert.NotNull(state);
            Assert.StartsWith("SWA", state.Callsign);
            Assert.True(
                swaFleet.ContainsKey(state.AircraftType),
                $"SWA paired with {state.AircraftType}, which is not in its fleet ({string.Join(",", swaFleet.Keys)})"
            );
        }
    }

    [Fact]
    public void PreferredAirportConstrainsGeneratedAirline()
    {
        TestVnasData.EnsureInitialized();
        if (!AircraftProfileDatabase.IsInitialized)
        {
            output.WriteLine("AircraftProfileDatabase not initialized; skipping");
            return;
        }
        if (AirlineFleets.AirlineCount == 0 || AirportAirlines.AirportCount == 0)
        {
            output.WriteLine("Airline or airport-airline data not loaded; skipping");
            return;
        }

        Assert.True(AirportAirlines.TryGetAirlinesForAirport("OAK", out IReadOnlyList<AirportAirlineEntry>? oakAirlines));
        string[]? bucketTypes = AircraftGenerator.GetTypesForCombo(WeightClass.Large, EngineKind.Jet);
        Assert.NotNull(bucketTypes);

        var compatibleOakAirlines = oakAirlines
            .Where(a => AirlineFleets.TryGetTypes(a.Icao, out IReadOnlyDictionary<string, int>? fleet) && bucketTypes.Any(t => fleet.ContainsKey(t)))
            .Select(a => a.Icao)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.NotEmpty(compatibleOakAirlines);

        var rng = new Random(0xA110CA7);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < 100; i++)
        {
            var request = new SpawnRequest
            {
                Rules = FlightRulesKind.Ifr,
                Weight = WeightClass.Large,
                Engine = EngineKind.Jet,
                PositionType = SpawnPositionType.Bearing,
                Bearing = 270,
                DistanceNm = 30,
                Altitude = 8000,
                PreferredAirlineAirportId = "OAK",
            };

            (AircraftState? state, string? error) = AircraftGenerator.Generate(request, "OAK", [], groundLayout: null, rng, new BeaconCodePool());
            Assert.Null(error);
            Assert.NotNull(state);

            string? airline = ExtractAirlineIcao(state.Callsign);
            Assert.NotNull(airline);
            seen.Add(airline);
            Assert.Contains(airline, compatibleOakAirlines);
            Assert.True(AirlineFleets.Operates(airline, state.AircraftType), $"{airline} paired with {state.AircraftType}");
        }

        output.WriteLine($"OAK generated airline sample: {string.Join(", ", seen.Order())}");
    }

    [Fact]
    public void TypedAddWithoutAirline_PicksAnOperatorOfTheType()
    {
        TestVnasData.EnsureInitialized();
        if (!AircraftProfileDatabase.IsInitialized)
        {
            output.WriteLine("AircraftProfileDatabase not initialized; skipping");
            return;
        }
        if (AirlineFleets.AirlineCount == 0)
        {
            output.WriteLine("AirlineFleets data not loaded; skipping");
            return;
        }

        // Only SKW among the curated airlines flies the CRJ7, so the bucket-based pick paired it with
        // SWA/JBU; the typed pick must come from the type's actual operators.
        for (int seed = 1; seed <= 50; seed++)
        {
            var request = new SpawnRequest
            {
                Rules = FlightRulesKind.Ifr,
                Weight = WeightClass.Large,
                Engine = EngineKind.Jet,
                PositionType = SpawnPositionType.Bearing,
                Bearing = 270,
                DistanceNm = 30,
                Altitude = 8000,
                ExplicitType = "CRJ7",
            };

            (AircraftState? state, string? error) = AircraftGenerator.Generate(
                request,
                "KOAK",
                [],
                groundLayout: null,
                new Random(seed),
                new BeaconCodePool()
            );
            Assert.Null(error);
            Assert.NotNull(state);
            Assert.Equal("CRJ7", state.AircraftType);

            string? airline = ExtractAirlineIcao(state.Callsign);
            Assert.NotNull(airline);
            Assert.True(AirlineFleets.Operates(airline, "CRJ7"), $"seed {seed}: {airline} does not operate CRJ7 (callsign {state.Callsign})");
        }
    }

    [Fact]
    public void TypedB738AtAnAirportWithData_PicksOneOfTheAirportsOperators()
    {
        TestVnasData.EnsureInitialized();
        if (!AircraftProfileDatabase.IsInitialized)
        {
            output.WriteLine("AircraftProfileDatabase not initialized; skipping");
            return;
        }
        if (AirlineFleets.AirlineCount == 0 || AirportAirlines.AirportCount == 0)
        {
            output.WriteLine("Airline or airport-airline data not loaded; skipping");
            return;
        }

        Assert.True(AirportAirlines.TryGetAirlinesForAirport("KOAK", out IReadOnlyList<AirportAirlineEntry>? oakAirlines));
        var b738AtOak = oakAirlines
            .Where(a => AirlineFleets.Operates(a.Icao, "B738"))
            .Select(a => a.Icao)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.NotEmpty(b738AtOak);

        for (int seed = 1; seed <= 50; seed++)
        {
            var request = new SpawnRequest
            {
                Rules = FlightRulesKind.Ifr,
                Weight = WeightClass.Large,
                Engine = EngineKind.Jet,
                PositionType = SpawnPositionType.Bearing,
                Bearing = 270,
                DistanceNm = 30,
                Altitude = 8000,
                ExplicitType = "B738",
            };

            (AircraftState? state, string? error) = AircraftGenerator.Generate(
                request,
                "KOAK",
                [],
                groundLayout: null,
                new Random(seed),
                new BeaconCodePool()
            );
            Assert.Null(error);
            Assert.NotNull(state);
            Assert.Equal("B738", state.AircraftType);

            string? airline = ExtractAirlineIcao(state.Callsign);
            Assert.NotNull(airline);
            Assert.True(AirlineFleets.Operates(airline, "B738"), $"seed {seed}: {airline} does not operate B738");
            Assert.NotEqual("RPA", airline);
            Assert.Contains(airline, b738AtOak);
        }
    }

    [Fact]
    public void TypedAddAtAnAirportWithoutAirlineData_PicksAnOperatorOfTheType()
    {
        TestVnasData.EnsureInitialized();
        if (!AircraftProfileDatabase.IsInitialized)
        {
            output.WriteLine("AircraftProfileDatabase not initialized; skipping");
            return;
        }
        if (AirlineFleets.AirlineCount == 0 || AirportAirlines.AirportCount == 0)
        {
            output.WriteLine("Airline or airport-airline data not loaded; skipping");
            return;
        }

        Assert.False(
            AirportAirlines.TryGetAirlinesForAirport("KLVK", out _),
            "KLVK now has airport-airline data; pick an airport absent from the fixture"
        );

        for (int seed = 1; seed <= 10; seed++)
        {
            var request = new SpawnRequest
            {
                Rules = FlightRulesKind.Ifr,
                Weight = WeightClass.Large,
                Engine = EngineKind.Jet,
                PositionType = SpawnPositionType.Bearing,
                Bearing = 270,
                DistanceNm = 30,
                Altitude = 8000,
                ExplicitType = "CRJ7",
            };

            (AircraftState? state, string? error) = AircraftGenerator.Generate(
                request,
                "KLVK",
                [],
                groundLayout: null,
                new Random(seed),
                new BeaconCodePool()
            );
            Assert.Null(error);
            Assert.NotNull(state);
            Assert.Equal("CRJ7", state.AircraftType);

            string? airline = ExtractAirlineIcao(state.Callsign);
            Assert.NotNull(airline);
            Assert.True(AirlineFleets.Operates(airline, "CRJ7"), $"seed {seed}: {airline} does not operate CRJ7");
        }
    }

    [Fact]
    public void TypedGeneralAviationType_KeepsTheTypeAndGetsAnNNumber()
    {
        TestVnasData.EnsureInitialized();
        if (!AircraftProfileDatabase.IsInitialized)
        {
            output.WriteLine("AircraftProfileDatabase not initialized; skipping");
            return;
        }
        if (AirlineFleets.AirlineCount == 0)
        {
            output.WriteLine("AirlineFleets data not loaded; skipping");
            return;
        }

        Assert.False(AirlineFleets.TryGetAirlinesForType("C172", out _), "C172 is now in the fleet data; pick a type absent from it");

        var request = new SpawnRequest
        {
            Rules = FlightRulesKind.Ifr,
            Weight = WeightClass.Small,
            Engine = EngineKind.Piston,
            PositionType = SpawnPositionType.Bearing,
            Bearing = 270,
            DistanceNm = 30,
            Altitude = 8000,
            ExplicitType = "C172",
        };

        (AircraftState? state, string? error) = AircraftGenerator.Generate(
            request,
            "KOAK",
            [],
            groundLayout: null,
            new Random(11),
            new BeaconCodePool()
        );
        Assert.Null(error);
        Assert.NotNull(state);
        Assert.Equal("C172", state.AircraftType);
        Assert.StartsWith("N", state.Callsign);
        Assert.True(char.IsDigit(state.Callsign[1]), $"A GA type produced a non-GA callsign: {state.Callsign}");
    }

    [Fact]
    public void ExplicitAirlineOnATypeItDoesNotOperate_StaysExplicit()
    {
        TestVnasData.EnsureInitialized();
        if (!AircraftProfileDatabase.IsInitialized)
        {
            output.WriteLine("AircraftProfileDatabase not initialized; skipping");
            return;
        }
        if (AirlineFleets.AirlineCount == 0)
        {
            output.WriteLine("AirlineFleets data not loaded; skipping");
            return;
        }

        Assert.False(AirlineFleets.Operates("SWA", "CRJ7"), "SWA now operates CRJ7; pick an airline/type pair it does not fly");

        var request = new SpawnRequest
        {
            Rules = FlightRulesKind.Ifr,
            Weight = WeightClass.Large,
            Engine = EngineKind.Jet,
            PositionType = SpawnPositionType.Bearing,
            Bearing = 270,
            DistanceNm = 30,
            Altitude = 8000,
            ExplicitType = "CRJ7",
            ExplicitAirline = "SWA",
        };

        (AircraftState? state, string? error) = AircraftGenerator.Generate(
            request,
            "KOAK",
            [],
            groundLayout: null,
            new Random(12),
            new BeaconCodePool()
        );
        Assert.Null(error);
        Assert.NotNull(state);
        Assert.Equal("CRJ7", state.AircraftType);
        Assert.StartsWith("SWA", state.Callsign);
    }

    [Fact]
    public void TypedPickIsDeterministicAndResolvesTiersAgainstTheCallersDraw()
    {
        TestVnasData.EnsureInitialized();
        if (!AircraftProfileDatabase.IsInitialized)
        {
            output.WriteLine("AircraftProfileDatabase not initialized; skipping");
            return;
        }
        if (AirlineFleets.AirlineCount == 0 || AirportAirlines.AirportCount == 0)
        {
            output.WriteLine("Airline or airport-airline data not loaded; skipping");
            return;
        }

        var request = new SpawnRequest
        {
            Rules = FlightRulesKind.Ifr,
            Weight = WeightClass.Large,
            Engine = EngineKind.Jet,
            PositionType = SpawnPositionType.Bearing,
            Bearing = 270,
            DistanceNm = 30,
            Altitude = 8000,
            ExplicitType = "CRJ7",
        };

        (AircraftState? first, _) = AircraftGenerator.Generate(request, "KOAK", [], groundLayout: null, new Random(4242), new BeaconCodePool());
        (AircraftState? second, _) = AircraftGenerator.Generate(request, "KOAK", [], groundLayout: null, new Random(4242), new BeaconCodePool());
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first.Callsign, second.Callsign);

        // The pick resolves its tiers against the caller's single draw: the airport's list when it has one,
        // the type's operators when it does not, and no airline when the type is unknown.
        string? fromAirportData = AircraftGenerator.PickAirlineForType("KOAK", "CRJ7", 0.5);
        string? fromOperators = AircraftGenerator.PickAirlineForType("KLVK", "CRJ7", 0.5);
        string? noAirline = AircraftGenerator.PickAirlineForType("KOAK", "C172", 0.5);

        Assert.NotNull(fromAirportData);
        Assert.True(AirlineFleets.Operates(fromAirportData, "CRJ7"));
        Assert.NotNull(fromOperators);
        Assert.True(AirlineFleets.Operates(fromOperators, "CRJ7"));
        Assert.Null(noAirline);
    }

    [Fact]
    public void TypedStarAddWithoutAirline_KeysThePickOnTheStarDestination()
    {
        TestVnasData.EnsureInitialized();
        if (!AircraftProfileDatabase.IsInitialized)
        {
            output.WriteLine("AircraftProfileDatabase not initialized; skipping");
            return;
        }
        if (AirlineFleets.AirlineCount == 0 || AirportAirlines.AirportCount == 0)
        {
            output.WriteLine("Airline or airport-airline data not loaded; skipping");
            return;
        }

        Assert.True(AirportAirlines.TryGetAirlinesForAirport("KBOS", out IReadOnlyList<AirportAirlineEntry>? bostonAirlines));
        var bostonCrj7 = bostonAirlines
            .Where(a => AirlineFleets.Operates(a.Icao, "CRJ7"))
            .Select(a => a.Icao)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.NotEmpty(bostonCrj7);
        Assert.True(AirportAirlines.TryGetAirlinesForAirport("KOAK", out IReadOnlyList<AirportAirlineEntry>? oakAirlines));
        var oakCrj7 = oakAirlines.Where(a => AirlineFleets.Operates(a.Icao, "CRJ7")).Select(a => a.Icao).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // The STAR form keys its airline pick on the STAR's destination, not the scenario's primary airport.
        // Keeping KBOS's CRJ7 operators disjoint from KOAK's proves which airport the pick consulted.
        Assert.Contains("SKW", oakCrj7);
        Assert.DoesNotContain("SKW", bostonCrj7);

        (string StarId, string EntryFix)? fixture = TryBuildStarFixture("KBOS");
        Assert.NotNull(fixture);
        (string StarId, string EntryFix) starFixture = fixture.Value;

        for (int seed = 1; seed <= 50; seed++)
        {
            var request = new SpawnRequest
            {
                Rules = FlightRulesKind.Ifr,
                Weight = WeightClass.Large,
                Engine = EngineKind.Jet,
                PositionType = SpawnPositionType.OnStar,
                StarEntryFix = starFixture.EntryFix,
                StarId = starFixture.StarId,
                DestinationAirportId = "KBOS",
                ExplicitType = "CRJ7",
            };

            (AircraftState? state, string? error) = AircraftGenerator.Generate(
                request,
                "KOAK",
                [],
                groundLayout: null,
                new Random(seed),
                new BeaconCodePool()
            );
            Assert.Null(error);
            Assert.NotNull(state);
            Assert.Equal("CRJ7", state.AircraftType);

            string? airline = ExtractAirlineIcao(state.Callsign);
            Assert.NotNull(airline);
            Assert.Contains(airline, bostonCrj7);
        }
    }

    /// <summary>
    /// A typed ADD may draw from the shared RNG only when its airline pick always did: once when the weight/engine
    /// bucket has a compatible curated airline, and not at all when it does not (the explicit type never drew). Both
    /// requests carry the same explicit type, so the same callsign path; the Large+Jet request (bucket with compatible
    /// airlines) must leave its RNG exactly one sample ahead of the Small+Piston one.
    /// </summary>
    [Fact]
    public void TypedAdd_DrawsForTheAirlineOnlyWhenTheBucketPickWould()
    {
        TestVnasData.EnsureInitialized();
        if (!AircraftProfileDatabase.IsInitialized)
        {
            output.WriteLine("AircraftProfileDatabase not initialized; skipping");
            return;
        }
        if (AirlineFleets.AirlineCount == 0)
        {
            output.WriteLine("AirlineFleets data not loaded; skipping");
            return;
        }

        Assert.False(AirlineFleets.TryGetAirlinesForType("C172", out _), "C172 is now in the fleet data; pick a type absent from it");
        string[]? smallPistonTypes = AircraftGenerator.GetTypesForCombo(WeightClass.Small, EngineKind.Piston);
        Assert.NotNull(smallPistonTypes);
        Assert.DoesNotContain(AircraftGenerator.GetAirlines(), a => smallPistonTypes.Any(t => AirlineFleets.Operates(a, t)));

        SpawnRequest bucketWithAirlines = new()
        {
            Rules = FlightRulesKind.Ifr,
            Weight = WeightClass.Large,
            Engine = EngineKind.Jet,
            PositionType = SpawnPositionType.Bearing,
            Bearing = 270,
            DistanceNm = 10,
            Altitude = 3000,
            ExplicitType = "C172",
        };
        SpawnRequest bucketWithoutAirlines = new()
        {
            Rules = FlightRulesKind.Ifr,
            Weight = WeightClass.Small,
            Engine = EngineKind.Piston,
            PositionType = SpawnPositionType.Bearing,
            Bearing = 270,
            DistanceNm = 10,
            Altitude = 3000,
            ExplicitType = "C172",
        };

        var bucketRng = new Random(42);
        (AircraftState? bucketState, string? bucketError) = AircraftGenerator.Generate(
            bucketWithAirlines,
            "KOAK",
            [],
            groundLayout: null,
            bucketRng,
            new BeaconCodePool()
        );
        var gaBucketRng = new Random(42);
        (AircraftState? gaBucketState, string? gaBucketError) = AircraftGenerator.Generate(
            bucketWithoutAirlines,
            "KOAK",
            [],
            groundLayout: null,
            gaBucketRng,
            new BeaconCodePool()
        );

        Assert.Null(bucketError);
        Assert.NotNull(bucketState);
        Assert.Equal("C172", bucketState.AircraftType);
        Assert.Null(gaBucketError);
        Assert.NotNull(gaBucketState);
        Assert.Equal("C172", gaBucketState.AircraftType);

        // The bucket run drew once for its airline, the GA bucket run not at all: it is exactly one sample ahead.
        int bucketNext = bucketRng.Next();
        gaBucketRng.Next();
        int gaBucketSecond = gaBucketRng.Next();
        Assert.Equal(bucketNext, gaBucketSecond);
    }

    /// <summary>
    /// A typed ADD whose bucket has no compatible curated airline but whose type has operators must still draw: with
    /// 0.0 it would collapse to the first candidate and every such ADD would get the same airline. Small+Turboprop
    /// has no compatible curated airline and the DH8D has operators, so seeds must spread across those operators.
    /// </summary>
    [Fact]
    public void TypedAddWithNoCompatibleBucketButTypeOperators_PicksAcrossTheOperatorSet()
    {
        TestVnasData.EnsureInitialized();
        if (!AircraftProfileDatabase.IsInitialized)
        {
            output.WriteLine("AircraftProfileDatabase not initialized; skipping");
            return;
        }
        if (AirlineFleets.AirlineCount == 0)
        {
            output.WriteLine("AirlineFleets data not loaded; skipping");
            return;
        }

        string[]? turbopropTypes = AircraftGenerator.GetTypesForCombo(WeightClass.Small, EngineKind.Turboprop);
        Assert.NotNull(turbopropTypes);
        Assert.DoesNotContain(AircraftGenerator.GetAirlines(), a => turbopropTypes.Any(t => AirlineFleets.Operates(a, t)));
        Assert.True(AirlineFleets.TryGetAirlinesForType("DH8D", out IReadOnlyDictionary<string, int>? dh8dOperators));
        Assert.NotEmpty(dh8dOperators);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int seed = 1; seed <= 20; seed++)
        {
            var request = new SpawnRequest
            {
                Rules = FlightRulesKind.Ifr,
                Weight = WeightClass.Small,
                Engine = EngineKind.Turboprop,
                PositionType = SpawnPositionType.Bearing,
                Bearing = 270,
                DistanceNm = 30,
                Altitude = 8000,
                ExplicitType = "DH8D",
            };

            (AircraftState? state, string? error) = AircraftGenerator.Generate(
                request,
                "KLVK",
                [],
                groundLayout: null,
                new Random(seed),
                new BeaconCodePool()
            );
            Assert.Null(error);
            Assert.NotNull(state);
            Assert.Equal("DH8D", state.AircraftType);

            string? airline = ExtractAirlineIcao(state.Callsign);
            Assert.NotNull(airline);
            Assert.True(dh8dOperators.ContainsKey(airline), $"seed {seed}: {airline} does not operate DH8D");
            seen.Add(airline);
        }

        Assert.True(seen.Count >= 2, $"all 20 seeds picked the same airline: {string.Join(", ", seen)}");
    }

    /// <summary>
    /// Derive a spawnable STAR and its entry fix for <paramref name="airportId"/> from the bundled CIFP cycle, or
    /// null when the airport has no STAR whose common legs begin at a resolvable fix.
    /// </summary>
    private static (string StarId, string EntryFix)? TryBuildStarFixture(string airportId)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        foreach (CifpStarProcedure star in navDb.GetStars(airportId))
        {
            if (star.CommonLegs.Count == 0)
            {
                continue;
            }

            List<NavigationTarget> targets = DepartureClearanceHandler.ResolveLegsToTargets([.. star.CommonLegs]);
            if (targets.Count == 0 || navDb.GetFixPosition(targets[0].Name) is null)
            {
                continue;
            }

            return (star.ProcedureId, targets[0].Name);
        }

        return null;
    }

    private static string? ExtractAirlineIcao(string callsign)
    {
        if (string.IsNullOrWhiteSpace(callsign) || callsign.Length < 4)
        {
            return null;
        }
        // Airline ICAO callsigns are 3 letters then digits (e.g. "SWA1234", "NKS5678").
        // VFR N-numbers are 'N' then mostly digits (e.g. "N123AB"). Disambiguate by
        // checking whether the first three chars are all letters — works for "NKS"
        // (N-K-S all letters → airline) and excludes "N123" (digits at index 1).
        string prefix = callsign[..3];
        return prefix.All(char.IsLetter) ? prefix.ToUpperInvariant() : null;
    }
}

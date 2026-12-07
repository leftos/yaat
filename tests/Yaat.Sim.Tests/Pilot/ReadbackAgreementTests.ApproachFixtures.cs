using Yaat.Sim.Commands;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// The fixtures the Brief 5 (ApproachCommandHandler) rows dispatch on: an IFR arrival on vectors into KOAK for the
/// clearances, joins, PTAC and EAPP, an arrival with the field in sight for the visual clearances, and the untowered
/// Petaluma arrival an airport-level CVA picks its own runway for.
/// </summary>
public partial class ReadbackAgreementTests
{
    /// <summary>An IFR B738 at 5000 on a vector into KOAK.</summary>
    private static AgreementFixture KoakArrivalOnVectors()
    {
        AircraftState aircraft = NewAircraft(5000, "IFR", "");
        aircraft.FlightPlan.Destination = "KOAK";
        aircraft.Targets.AssignedMagneticHeading = new MagneticHeading(280);
        return Fixture(aircraft);
    }

    /// <summary>An IFR B738 five miles east of the KOAK 28R threshold heading 295: a straight-in join within the intercept limit.</summary>
    private static AgreementFixture Koak28RStraightIn()
    {
        AircraftState aircraft = NewAircraft(3000, "IFR", "");
        aircraft.IndicatedAirspeed = 180;
        aircraft.Position = new LatLon(37.735, -122.12);
        aircraft.TrueHeading = new TrueHeading(295);
        aircraft.TrueTrack = new TrueHeading(295);
        aircraft.FlightPlan.Destination = "KOAK";
        return Fixture(aircraft);
    }

    /// <summary><see cref="Koak28RStraightIn"/> with the field in sight: a straight-in visual join.</summary>
    private static AgreementFixture KoakFieldInSight()
    {
        AgreementFixture fixture = Koak28RStraightIn();
        fixture.Aircraft.Approach.HasReportedFieldInSight = true;
        return fixture;
    }

    /// <summary><see cref="KoakFieldInSight"/> following <paramref name="callsign"/>, whose traffic the pilot reports in sight.</summary>
    private static AgreementFixture KoakFollowing(string callsign)
    {
        AgreementFixture fixture = KoakFieldInSight();
        fixture.Aircraft.Approach.HasReportedTrafficInSight = true;
        fixture.Aircraft.Approach.LastReportedTrafficCallsign = callsign;
        return fixture;
    }

    /// <summary>A C172 IFR arrival eight miles south-east of Petaluma (O69), an untowered field, in a 290 at 12 wind.</summary>
    private static AgreementFixture PetalumaArrivalInWind()
    {
        AircraftState aircraft = NewAircraft(3000, "IFR", "");
        aircraft.AircraftType = "C172";
        aircraft.IndicatedAirspeed = 120;
        aircraft.Position = new LatLon(38.17, -122.50);
        aircraft.FlightPlan.Destination = "O69";
        aircraft.Approach.HasReportedFieldInSight = true;
        WeatherProfile wind = new() { WindLayers = [new WindLayer { Direction = 290, Speed = 12 }] };
        return new AgreementFixture(aircraft, ActiveRunways.Empty, TestDispatch.Context(new Random(1), weather: wind));
    }

    private static ClearedApproachCommand Capp(bool forced) => new("ILS28R", null, forced, null, null, null, null, null, null, null, null);

    /// <summary>The CAPP that routes direct SUNOL and crosses it at or above 3400, the readback naming both first.</summary>
    private static CompoundCommand CappDctCrossing()
    {
        ResolvedFix sunol = RealFix("SUNOL");
        return One(
            new ClearedApproachCommand("ILS28R", null, false, null, null, null, "SUNOL", sunol.Lat, sunol.Lon, 3400, CrossFixAltitudeType.AtOrAbove)
        );
    }
}

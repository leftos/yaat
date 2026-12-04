using Xunit;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests;

/// <summary>
/// YAAT-3422: the A388's takeoff roll and rotation speed come from a takeoff-only override entry. The type still has no
/// profile of its own, so every other performance value keeps its category fallback, and a profiled type's takeoff
/// figures stay exactly what its profile says.
/// </summary>
public sealed class TakeoffOverrideTests
{
    // Pin the singletons (AircraftProfileDatabase, AircraftCategorization, ...) before any test body reads them —
    // see tests/CLAUDE.md "Static singleton races".
    public TakeoffOverrideTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void A388_TakeoffOverride_IsThe3Point2And150Pair() =>
        Assert.Equal<(double? GroundAccelRate, double? RotateSpeed)>((3.2, 150.0), AircraftProfileDatabase.TakeoffOverride("A388"));

    [Fact]
    public void A388_GroundAccelRate_Is3Point2() =>
        Assert.Equal(3.2, AircraftPerformance.GroundAccelRate("A388", AircraftCategorization.Categorize("A388")), 3);

    [Fact]
    public void A388_HasNoFullProfile() => Assert.Null(AircraftProfileDatabase.Get("A388"));

    // --- the routing rule: which entries land in the takeoff-only table ---

    [Fact]
    public void IsTakeoffOnly_NoProfileTypeWithOnlyTakeoffFigures_IsTakeoffOnly()
    {
        // Vmo/Mmo and the note live outside the profile merge, so they do not stop the entry being takeoff-only.
        var ov = new AircraftProfileOverride
        {
            TypeCode = "ZZZA",
            Note = "test entry",
            Vmo = 300,
            Mmo = 0.8,
            GroundAccelRate = 3.2,
            RotateSpeed = 150,
        };
        (_, IReadOnlySet<string> fields) = ov.ApplyTo(CategoryPerformance.BaselineProfile(AircraftCategory.Jet));

        Assert.True(AircraftProfileDatabase.IsTakeoffOnly(false, fields));
    }

    [Fact]
    public void IsTakeoffOnly_NoProfileTypeWithAnotherProfileField_Merges()
    {
        var ov = new AircraftProfileOverride
        {
            TypeCode = "ZZZB",
            GroundAccelRate = 3.2,
            RotateSpeed = 150,
            ClimbSpeedInitial = 200,
        };
        (_, IReadOnlySet<string> fields) = ov.ApplyTo(CategoryPerformance.BaselineProfile(AircraftCategory.Jet));

        Assert.False(AircraftProfileDatabase.IsTakeoffOnly(false, fields));
    }

    [Fact]
    public void IsTakeoffOnly_TypeWithItsOwnOrSiblingsProfile_Merges()
    {
        AircraftProfile own = AircraftProfileDatabase.Get("B738") ?? throw new InvalidOperationException("B738 must ship a profile");
        var ov = new AircraftProfileOverride
        {
            TypeCode = "B738",
            GroundAccelRate = 3.2,
            RotateSpeed = 150,
        };

        (_, IReadOnlySet<string> fields) = ov.ApplyTo(own);

        Assert.False(AircraftProfileDatabase.IsTakeoffOnly(true, fields));
    }

    [Fact]
    public void B738_TakeoffFiguresUnchanged()
    {
        // B738's profile gives Vr 145 and no steady ground rate, so the rate is the Jet category's 5.0 kt/s.
        AircraftCategory cat = AircraftCategorization.Categorize("B738");
        Assert.Equal(145, AircraftPerformance.RotationSpeed("B738", cat));
        Assert.Equal(5.0, AircraftPerformance.GroundAccelRate("B738", cat));
    }
}

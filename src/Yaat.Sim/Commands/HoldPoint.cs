using Yaat.Sim.Data;

namespace Yaat.Sim.Commands;

/// <summary>The point a <c>HOLDP</c> names: a fix, or a full fix-radial-distance (<c>OAK106035</c>).</summary>
internal static class HoldPoint
{
    /// <summary>
    /// The position <paramref name="name"/> names, or why it names none. A fix's own name wins over the fix-radial-distance it
    /// may look like. A radial with no distance names no point, though <see cref="FrdResolver"/> reads one as its anchor.
    /// </summary>
    internal static ((double Lat, double Lon)? Position, string Refusal) Resolve(NavigationDatabase navDb, string name, FixResolutionContext ctx)
    {
        if (FlownAliasFix.Position(navDb, name, ctx) is { } fix)
        {
            return (fix, "");
        }

        string notFound = $"fix '{name}' not found";
        if (FrdResolver.ParseFrd(name) is not { Radial: not null, Distance: not null })
        {
            return (null, notFound);
        }

        if (NavaidCapabilities.TypedFrdRefusal(navDb, name, ctx) is { } refusal)
        {
            return (null, refusal);
        }

        return (FrdResolver.Resolve(name, navDb, ctx) is { } point) ? ((point.Lat, point.Lon), "") : (null, notFound);
    }
}

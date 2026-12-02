namespace Yaat.Client.Views.Scope.Profiles;

/// <summary>
/// The Scope's datablock setting, beside its profile: the profile keeps the scope's look, its target symbols and its
/// commands; this picks the datablock's layout and behaviour.
/// </summary>
public enum ScopeDatablockKind
{
    /// <summary>The profile's own datablock: STARS, ERAM, or each track's owner kind under Mixed.</summary>
    Default,

    /// <summary>The EuroScope datablock on every track, with its field clicks and flyouts, whatever the profile.</summary>
    EuroScope,
}

using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Rules;

/// <summary>One decision rule of a controller.</summary>
internal interface IControllerRule
{
    /// <summary>The rule's name. It feeds the think-time draw, so it never changes.</summary>
    string Name { get; }

    /// <summary>Decides for one position over the whole picture.</summary>
    /// <param name="picture">The traffic.</param>
    /// <param name="positionId">The position the rule runs for; it is in the picture.</param>
    /// <param name="desk">That position's desk.</param>
    void Evaluate(TrafficPicture picture, string positionId, Desk desk);
}

using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;

namespace Yaat.ControllerAi.Tests;

/// <summary>One rule of one position, run picture by picture at a desk with a fixed think time and gap.</summary>
internal sealed class RuleBench(IControllerRule rule, PositionPicture position)
{
    /// <summary>How long the bench's controller thinks before it speaks.</summary>
    public const double ThinkSeconds = 6;

    /// <summary>How long it leaves between two transmissions.</summary>
    public const double GapSeconds = 5;

    private readonly BenchDesk _desk = new(position.Id);

    /// <summary>What the controller says at that instant, over those aircraft.</summary>
    public IReadOnlyList<IssuedInstruction> At(double nowSeconds, params AircraftPicture[] aircraft) =>
        At(Pictures.Traffic(nowSeconds, [position], aircraft));

    /// <summary>What the controller says over that picture.</summary>
    public IReadOnlyList<IssuedInstruction> At(TrafficPicture picture)
    {
        _desk.BeginTick(picture.NowSeconds);
        rule.Evaluate(picture, position.Id, _desk);
        return _desk.IssuedThisTick;
    }

    /// <summary>A desk that acts once for each aircraft.</summary>
    private sealed class BenchDesk(string positionId) : IDesk
    {
        private readonly Dictionary<string, double> _noticedAt = new(StringComparer.Ordinal);
        private readonly HashSet<string> _done = new(StringComparer.Ordinal);
        private double _now;
        private double _freeAt;
        private long _count;

        public List<IssuedInstruction> IssuedThisTick { get; private set; } = [];

        public void BeginTick(double nowSeconds)
        {
            _now = nowSeconds;
            IssuedThisTick = [];
        }

        public bool CanAct(string aircraftId) => !_done.Contains(aircraftId);

        public void Notice(string aircraftId) => _noticedAt.TryAdd(aircraftId, _now);

        public void Forget(string aircraftId) => _noticedAt.Remove(aircraftId);

        public bool TryIssue(string aircraftId, Instruction instruction, Reason why)
        {
            Assert.True(_noticedAt.TryGetValue(aircraftId, out double noticedAt), $"{aircraftId} was told something before it was noticed");
            if ((_now < noticedAt + ThinkSeconds) || (_now < _freeAt))
            {
                return false;
            }

            _freeAt = _now + GapSeconds;
            _done.Add(aircraftId);
            _count++;
            IssuedThisTick.Add(new IssuedInstruction(_count, positionId, aircraftId, instruction, why));
            return true;
        }
    }
}

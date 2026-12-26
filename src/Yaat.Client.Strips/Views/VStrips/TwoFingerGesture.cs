using Avalonia;

namespace Yaat.Client.Views.VStrips;

/// <summary>What a touch contact is to the <see cref="TwoFingerGesture"/>.</summary>
internal enum TwoFingerContact
{
    /// <summary>The only finger down: the view handles it as a one-finger press.</summary>
    Solo,

    /// <summary>The second finger: the two-finger gesture starts with it.</summary>
    Engaged,

    /// <summary>
    /// A finger landing while the gesture holds (a third finger, or one after a lift), or while a held contact is down:
    /// ignored.
    /// </summary>
    Absorbed,
}

/// <summary>One two-finger move: the fingers' midpoint before and after it, and the scale since the gesture began.</summary>
internal readonly record struct TwoFingerStep(Point PreviousMidpoint, Point Midpoint, double Scale);

/// <summary>
/// The touch contacts of the vStrips two-finger pan and pinch, kept free of Avalonia pointer events so
/// they test without a touch device. The first finger is solo (the view's one-finger press); the
/// second contact engages the gesture with no travel threshold, and from then on every move of either
/// finger reports the midpoint's travel and the distance ratio to the fingers' spacing at that second
/// contact. A third finger is ignored. One of the two lifting ends the pan and pinch, and every finger
/// still down (or landing) stays owned, doing nothing, until all have lifted. A contact that landed while a pen or
/// mouse owned the press, or that rested alone when a pen stroke started, is held apart, never a contact of the
/// gesture: while any held contact is down every new finger is held too, and none forms the gesture.
/// </summary>
internal sealed class TwoFingerGesture
{
    private const int NoPointer = int.MinValue;

    private readonly HashSet<int> _down = [];
    private readonly HashSet<int> _stale = [];
    private readonly HashSet<int> _held = [];
    private int _firstId = NoPointer;
    private int _secondId = NoPointer;
    private Point _first;
    private Point _second;
    private double _baseDistance;
    private double _lastScale = 1.0;

    /// <summary>True from the second contact until every finger has lifted.</summary>
    public bool IsEngaged { get; private set; }

    /// <summary>True while both of the gesture's fingers are down: their moves pan and pinch.</summary>
    public bool IsActive { get; private set; }

    /// <summary>True when the pointer is down and belongs to the engaged gesture, not to a one-finger press.</summary>
    public bool Owns(int pointerId) => IsEngaged && _down.Contains(pointerId);

    /// <summary>True when the pointer is a held contact: down, and never a contact of the gesture.</summary>
    public bool IsHeld(int pointerId) => _held.Contains(pointerId);

    /// <summary>True when the pointer's moves and lift are the tracker's alone: a finger of the engaged gesture, or a held contact.</summary>
    public bool Absorbs(int pointerId) => Owns(pointerId) || IsHeld(pointerId);

    /// <summary>A touch contact landed at <paramref name="point"/>.</summary>
    public TwoFingerContact Down(int pointerId, Point point)
    {
        if (_held.Count > 0)
        {
            _held.Add(pointerId);
            return TwoFingerContact.Absorbed;
        }
        if (IsEngaged)
        {
            _down.Add(pointerId);
            return TwoFingerContact.Absorbed;
        }
        if ((_down.Count == 0) || _down.Contains(pointerId))
        {
            _down.Clear();
            _down.Add(pointerId);
            (_firstId, _first) = (pointerId, point);
            return TwoFingerContact.Solo;
        }
        _down.Add(pointerId);
        (_secondId, _second) = (pointerId, point);
        _baseDistance = Distance(_first, _second);
        _lastScale = 1.0;
        IsEngaged = true;
        IsActive = true;
        return TwoFingerContact.Engaged;
    }

    /// <summary>
    /// A touch contact landed while a pen or mouse owns the press: it is held apart until it lifts, never a contact of
    /// the gesture, and every finger landing while it is down is held too.
    /// </summary>
    public void Hold(int pointerId) => _held.Add(pointerId);

    /// <summary>
    /// A pen stroke started while a lone finger rested: that contact becomes a held one, as if it had landed during the
    /// stroke. False, changing nothing, when the pointer is not a down finger or the two-finger gesture holds.
    /// </summary>
    public bool HoldSolo(int pointerId)
    {
        if (IsEngaged || !_down.Remove(pointerId))
        {
            return false;
        }
        _stale.Remove(pointerId);
        _held.Add(pointerId);
        _firstId = NoPointer;
        return true;
    }

    /// <summary>A touch contact moved; the step when it is one of the two active fingers, else null.</summary>
    public TwoFingerStep? Move(int pointerId, Point point)
    {
        if (!IsActive)
        {
            if (!IsEngaged && (pointerId == _firstId))
            {
                _first = point;
                _stale.Remove(pointerId);
            }
            return null;
        }
        Point previous = Midpoint(_first, _second);
        if (!TrySetPosition(pointerId, point))
        {
            return null;
        }
        if (_stale.Remove(pointerId))
        {
            // The finger's position was stale: take the gesture's scale on from
            // its fresh spacing, and report no step for the jump.
            double distance = Distance(_first, _second);
            _baseDistance = ((distance > 0) && (_lastScale > 0)) ? distance / _lastScale : _baseDistance;
            return null;
        }
        _lastScale = (_baseDistance > 0) ? Distance(_first, _second) / _baseDistance : 1.0;
        return new TwoFingerStep(previous, Midpoint(_first, _second), _lastScale);
    }

    private bool TrySetPosition(int pointerId, Point point)
    {
        if (pointerId == _firstId)
        {
            _first = point;
            return true;
        }
        if (pointerId == _secondId)
        {
            _second = point;
            return true;
        }
        return false;
    }

    /// <summary>A touch contact lifted or was cancelled; unknown pointers are ignored.</summary>
    public void Up(int pointerId)
    {
        if (_held.Remove(pointerId) || !_down.Remove(pointerId))
        {
            return;
        }
        _stale.Remove(pointerId);
        if ((pointerId == _firstId) || (pointerId == _secondId))
        {
            IsActive = false;
        }
        if (_down.Count == 0)
        {
            IsEngaged = false;
            IsActive = false;
            (_firstId, _secondId) = (NoPointer, NoPointer);
        }
    }

    /// <summary>Marks a down finger whose position is stale (its moves went elsewhere); its next move rebases the gesture.</summary>
    public void MarkStale(int pointerId)
    {
        if (_down.Contains(pointerId))
        {
            _stale.Add(pointerId);
        }
    }

    /// <summary>Forgets every contact (the view left the tree, so their lifts will not arrive).</summary>
    public void Reset()
    {
        _down.Clear();
        _stale.Clear();
        _held.Clear();
        IsEngaged = false;
        IsActive = false;
        (_firstId, _secondId) = (NoPointer, NoPointer);
    }

    private static Point Midpoint(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    private static double Distance(Point a, Point b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));
}

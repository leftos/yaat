namespace Yaat.ControllerAi.Picture;

/// <summary>A place in a field's flat frame, in feet. The host makes the frame; the core only compares places of one field.</summary>
/// <param name="EastFt">Feet east of the frame's origin.</param>
/// <param name="NorthFt">Feet north of it.</param>
public readonly record struct FieldPoint(double EastFt, double NorthFt);

/// <summary>A unit vector in a field's flat frame, which the host makes from a heading.</summary>
/// <param name="East">Its eastward part.</param>
/// <param name="North">Its northward part.</param>
public readonly record struct FieldDirection(double East, double North);

using System.Numerics;

namespace Notch.Core.Mascot;

/// <summary>
/// Keeps the mascot's legs attached while the body leans (the look-around when it's idle). The body rotates about its
/// bottom middle and shifts, and each leg tilts about its foot. This works out how far a leg has to stretch, about its
/// foot, so its whole top edge gets past the body's tilted bottom edge, where the body covers it. Lengths are in cells,
/// angles in degrees, y points down and rotations go clockwise, same as Composition's <c>RotationAngleInDegrees</c> and
/// <see cref="Matrix3x2.CreateRotation(float)"/>.
/// </summary>
public static class MascotLegRig
{
    /// <summary>
    /// The Y scale for a leg of <paramref name="legHeight"/> that stands on <paramref name="foot"/> (bottom middle) and
    /// tilts by <paramref name="legDegrees"/> about it. It makes the top tuck <paramref name="overlap"/> under a body
    /// whose bottom edge goes through <paramref name="bodyPivot"/>, before the body is rotated about that point by
    /// <paramref name="bodyDegrees"/> and moved by <paramref name="bodyOffset"/>.
    /// </summary>
    public static float Stretch(
        Vector2 foot, float legHeight, float legDegrees,
        Vector2 bodyPivot, float bodyDegrees, Vector2 bodyOffset, float overlap)
    {
        var leg = Matrix3x2.CreateRotation(Radians(legDegrees));
        var body = Matrix3x2.CreateRotation(Radians(bodyDegrees));

        // The body's bottom edge: a point on it, and its normal pointing out (down).
        var edge = bodyPivot + bodyOffset;
        var normal = Vector2.TransformNormal(Vector2.UnitY, body);

        // Each side of the leg runs up from the foot corner along the leg's axis. Whichever side meets the edge later
        // wins.
        var down = Vector2.TransformNormal(Vector2.UnitY, leg);
        var across = Vector2.TransformNormal(new Vector2(0.5f, 0), leg);
        var facing = MathF.Max(Vector2.Dot(normal, down), 0.1f); // these are never close to parallel at mascot angles, but check anyway

        var reach = float.MinValue;
        foreach (var side in (ReadOnlySpan<float>)[-1, 1])
        {
            var corner = foot + (side * across);
            reach = MathF.Max(reach, (Vector2.Dot(normal, corner - edge) + overlap) / facing);
        }

        return reach / legHeight;
    }

    private static float Radians(float degrees) => degrees * MathF.PI / 180;
}

using System;
using System.Numerics;

namespace Sanctuary.Game.Pathing;

public sealed record ChaseSettings(float MinDistance, float MaxDistance, float SpreadAngleRadians, float StopTolerance, float ReplanFrequency)
{
    public (float AngleOffset, float Distance) RollApproach() =>
    (
        (Random.Shared.NextSingle() * 2f - 1f) * SpreadAngleRadians,
        MinDistance + Random.Shared.NextSingle() * (MaxDistance - MinDistance)
    );

    public static Vector3 GetOffset(Vector3 chaserPosition, Vector3 targetPosition, float angleOffset, float distance)
    {
        var approachAngle = MathF.Atan2(chaserPosition.X - targetPosition.X, chaserPosition.Z - targetPosition.Z) + angleOffset;

        return new Vector3(MathF.Sin(approachAngle), 0f, MathF.Cos(approachAngle)) * distance;
    }
}

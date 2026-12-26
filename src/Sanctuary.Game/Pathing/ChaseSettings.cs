using System;

namespace Sanctuary.Game.Pathing;

public sealed record ChaseSettings(float StopTolerance, float ReplanFrequency, float FaceToleranceRadians, float DistanceVariation)
{
    public float FaceToleranceCosine => MathF.Cos(FaceToleranceRadians);
}

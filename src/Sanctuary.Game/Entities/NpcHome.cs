using System.Numerics;

using Sanctuary.Core.Extensions;

namespace Sanctuary.Game.Entities;

// TODO: eventually we will clean up entity poses and a pose looks exactly like this record.
public readonly record struct NpcHome(Vector4 Position, Quaternion Rotation)
{
    public float DistanceTo(Vector4 position) => Vector3.Distance(Position.ToVector3(), position.ToVector3());
}

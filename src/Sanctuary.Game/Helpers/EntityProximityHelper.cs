using System;
using System.Collections.Concurrent;
using System.Numerics;

using Sanctuary.Core.Extensions;
using Sanctuary.Game.Entities;

namespace Sanctuary.Game.Helpers;

// TODO: once this merges with combat stuff, consolidate this math into one thing
public static class EntityProximityHelper
{
    public static T? GetClosest<T>(this IEntity entity, ConcurrentDictionary<ulong, T> candidates, float radius, Func<T, bool>? filter = null)
        where T : class, IEntity
    {
        var position = entity.Position.ToVector3();
        var closestDistanceSquared = radius * radius;
        T? closest = null;

        foreach (var (_, candidate) in candidates)
        {
            if (candidate == entity || (filter is not null && !filter(candidate)))
                continue;

            var distanceSquared = Vector3.DistanceSquared(position, candidate.Position.ToVector3());

            if (distanceSquared > closestDistanceSquared)
                continue;

            closestDistanceSquared = distanceSquared;
            closest = candidate;
        }

        return closest;
    }
}

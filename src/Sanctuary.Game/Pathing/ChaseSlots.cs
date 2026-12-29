using System;
using System.Collections.Generic;
using System.Numerics;

using Sanctuary.Core.Extensions;
using Sanctuary.Game.Entities;

namespace Sanctuary.Game.Pathing;

// TODO: Increase slots for larger rings!
public sealed class ChaseSlots(IEntity owner, ChaseSlotLayout layout)
{
    private readonly Dictionary<IEntity, (int Ring, int Slot)> _claims = [];

    public int SlotCount { get; } = Math.Max(1, (int)MathF.Round(MathF.Tau / layout.SlotSpacingRadians));

    public Vector3 Claim(IEntity chaser, float ringDistance, float distance)
    {
        var ownerPosition = owner.Position.ToVector3();
        var chaserPosition = chaser.Position.ToVector3();
        var approachAngle = MathF.Atan2(chaserPosition.X - ownerPosition.X, chaserPosition.Z - ownerPosition.Z);
        var ring = (int)(ringDistance / layout.RingWidth);

        int slot;

        lock (_claims)
        {
            _claims.Remove(chaser);

            slot = FindClosestSlot(ring, approachAngle, true);

            if (slot < 0)
                slot = FindClosestSlot(ring, approachAngle, false);

            _claims[chaser] = (ring, slot);
        }

        var slotAngle = GetSlotAngle(slot);

        return ownerPosition + new Vector3(MathF.Sin(slotAngle), 0f, MathF.Cos(slotAngle)) * distance;
    }

    public void Release(IEntity chaser)
    {
        lock (_claims)
            _claims.Remove(chaser);
    }

    private float GetSlotAngle(int slot) => MathF.Tau * slot / SlotCount;

    private int FindClosestSlot(int ring, float approachAngle, bool freeOnly)
    {
        var closestSlot = -1;
        var closestDifference = float.MaxValue;

        for (var slot = 0; slot < SlotCount; slot++)
        {
            if (freeOnly && _claims.ContainsValue((ring, slot)))
                continue;

            var difference = MathF.Abs(MathF.IEEERemainder(GetSlotAngle(slot) - approachAngle, MathF.Tau));

            if (difference >= closestDifference)
                continue;

            closestDifference = difference;
            closestSlot = slot;
        }

        return closestSlot;
    }
}

using System;

namespace Sanctuary.Game.Pathing;

public sealed record ChaseSlotLayout(float SlotSpacingRadians, float RingWidth)
{
    public static ChaseSlotLayout Default { get; } = new(SlotSpacingRadians: MathF.PI / 5f, RingWidth: 1f);
}

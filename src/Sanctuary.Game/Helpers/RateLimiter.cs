using System;

namespace Sanctuary.Game.Helpers;

public sealed class RateLimiter(int maxBurst, int perSecond)
{
    private double _available = maxBurst;
    private long _lastRefill;

    public bool TryAcquire(long now, int amount = 1)
    {
        _available = Math.Min(maxBurst, _available + (now - _lastRefill) * perSecond / 1000d);
        _lastRefill = now;

        if (_available < amount)
            return false;

        _available -= amount;

        return true;
    }
}

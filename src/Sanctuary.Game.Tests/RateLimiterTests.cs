using Microsoft.VisualStudio.TestTools.UnitTesting;

using Sanctuary.Game.Helpers;

namespace Sanctuary.Game.Tests;

[TestClass]
public sealed class RateLimiterTests
{
    private const long Now = 1_000_000;

    [TestMethod]
    public void TryAcquire_RejectsAfterBurst()
    {
        var limiter = new RateLimiter(3, 1);

        for (var i = 0; i < 3; i++)
            Assert.IsTrue(limiter.TryAcquire(Now));

        Assert.IsFalse(limiter.TryAcquire(Now));
    }

    [TestMethod]
    public void TryAcquire_RefillsOverTime()
    {
        var limiter = new RateLimiter(10, 5);

        Assert.IsTrue(limiter.TryAcquire(Now, 10));
        Assert.IsFalse(limiter.TryAcquire(Now + 199));
        Assert.IsTrue(limiter.TryAcquire(Now + 200));
        Assert.IsFalse(limiter.TryAcquire(Now + 200));
    }

    [TestMethod]
    public void TryAcquire_NeverRefillsPastBurst()
    {
        var limiter = new RateLimiter(10, 5);

        Assert.IsTrue(limiter.TryAcquire(Now));
        Assert.IsFalse(limiter.TryAcquire(Now + 3_600_000, 11));
        Assert.IsTrue(limiter.TryAcquire(Now + 3_600_000, 10));
    }

    [TestMethod]
    public void TryAcquire_RejectedAmountIsNotTaken()
    {
        var limiter = new RateLimiter(10, 1);

        Assert.IsFalse(limiter.TryAcquire(Now, 11));
        Assert.IsTrue(limiter.TryAcquire(Now, 10));
    }
}

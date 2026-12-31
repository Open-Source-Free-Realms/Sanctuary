using System;
using System.Threading;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Sanctuary.Game.Routines;

namespace Sanctuary.Game.Tests;

[TestClass]
public sealed class RoutineManagerTests
{
    [TestMethod]
    public void SetRoutine_WhileTheOldOneCancelsItself_DoesNotDeadlock()
    {
        var routines = new RoutineManager(NullLogger.Instance, TimeSpan.Zero);
        using var stepping = new ManualResetEventSlim();

        routines.SetRoutine("Test", () =>
        {
            stepping.Set();
            Thread.Sleep(200);
            routines.Cancel("Test");
            return true;
        });

        var tick = new Thread(routines.OnTick) { IsBackground = true };
        tick.Start();
        stepping.Wait();

        var network = new Thread(() => routines.SetRoutine("Test", () => true)) { IsBackground = true };
        network.Start();

        Assert.IsTrue(network.Join(5000) && tick.Join(5000));
    }
}

using System;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Sanctuary.Core.IO;

namespace Sanctuary.Game.Tests;

[TestClass]
public sealed class PacketUtilsTests
{
    [TestMethod]
    public void ToLogString_ShortData_IsKept()
    {
        Assert.AreEqual("01FF", PacketUtils.ToLogString(new byte[] { 0x01, 0xFF }));
        Assert.AreEqual("1.910.1.530630", PacketUtils.ToLogString("1.910.1.530630"));
        Assert.IsNull(PacketUtils.ToLogString((string?)null));
    }

    [TestMethod]
    public void ToLogString_LargeData_IsCutShort()
    {
        Assert.AreEqual($"{new string('0', 512)}... 1048576 bytes", PacketUtils.ToLogString(new byte[1024 * 1024]));
        Assert.AreEqual($"{new string('a', 256)}... 1048576 characters", PacketUtils.ToLogString(new string('a', 1024 * 1024)));
    }
}

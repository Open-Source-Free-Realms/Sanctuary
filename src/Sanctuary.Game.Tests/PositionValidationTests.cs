using System.Numerics;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Sanctuary.Core.Extensions;

namespace Sanctuary.Game.Tests;

[TestClass]
public sealed class PositionValidationTests
{
    [TestMethod]
    [DataRow(0f, true)]
    [DataRow(-1500f, true)]
    [DataRow(1e30f, false)]
    [DataRow(-1e30f, false)]
    [DataRow(float.NaN, false)]
    [DataRow(float.PositiveInfinity, false)]
    public void IsValidPosition_RejectsPositionsOutsideAnyZone(float coordinate, bool expected)
    {
        Assert.AreEqual(expected, new Vector4(coordinate, 0f, 0f, 1f).IsValidPosition());
        Assert.AreEqual(expected, new Vector4(0f, coordinate, 0f, 1f).IsValidPosition());
        Assert.AreEqual(expected, new Vector4(0f, 0f, coordinate, 1f).IsValidPosition());
    }

    [TestMethod]
    [DataRow(1f, true)]
    [DataRow(1e30f, false)]
    [DataRow(float.NaN, false)]
    public void IsValidRotation_RejectsRotationsThatAreNotNumbers(float value, bool expected)
    {
        Assert.AreEqual(expected, new Quaternion(value, 0f, 0f, 0f).IsValidRotation());
    }
}

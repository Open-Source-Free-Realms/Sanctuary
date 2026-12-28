using System;
using System.Diagnostics;

namespace Sanctuary.Core.Helpers;

/// <summary>
/// Keeps track of how much server time one connection uses. Every player shares one thread, so a client that keeps it busy would freeze the server for everyone.
/// </summary>
public sealed class ServerTimeLimit
{
    // The share of real time a connection gets back after using server time.
    private const double Recovery = 0.05;

    // One packet never counts for more than this, so a slow database can't disconnect normal players.
    private static readonly TimeSpan MaxPacketTime = TimeSpan.FromMilliseconds(50);

    private TimeSpan _usedTime;
    private long _updatedAt = Stopwatch.GetTimestamp();

    /// <summary>
    /// Adds the time since <paramref name="startedAt"/>. Returns false once the connection has used more than <paramref name="maxSeconds"/>, 0 is no limit.
    /// </summary>
    public bool TryUse(long startedAt, int maxSeconds)
    {
        if (maxSeconds == 0)
            return true;

        var packetTime = Stopwatch.GetElapsedTime(startedAt);

        _usedTime -= Stopwatch.GetElapsedTime(_updatedAt, startedAt) * Recovery;
        _updatedAt = startedAt;

        if (_usedTime < TimeSpan.Zero)
            _usedTime = TimeSpan.Zero;

        _usedTime += packetTime < MaxPacketTime ? packetTime : MaxPacketTime;

        return _usedTime <= TimeSpan.FromSeconds(maxSeconds);
    }
}

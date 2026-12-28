using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;

namespace Sanctuary.Core.Helpers;

/// <summary>
/// Keeps track of how much server time each address uses. Every player shares one thread, so a client that keeps it busy would freeze the server for everyone.
/// It counts per address, so reconnecting doesn't start over.
/// </summary>
public sealed class ServerTimeLimit
{
    // The share of real time an address gets back after using server time.
    private const double Recovery = 0.05;

    // One packet never counts for more than this, so a slow database can't disconnect normal players.
    private static readonly TimeSpan MaxPacketTime = TimeSpan.FromMilliseconds(50);

    private readonly Dictionary<IPAddress, (TimeSpan UsedTime, long UpdatedAt)> _addresses = [];

    /// <summary>
    /// Adds the time since <paramref name="startedAt"/>. Returns false once <paramref name="address"/> has used more than <paramref name="maxSeconds"/>, 0 is no limit.
    /// </summary>
    public bool TryUse(IPAddress address, long startedAt, int maxSeconds)
    {
        if (maxSeconds == 0)
            return true;

        var packetTime = Stopwatch.GetElapsedTime(startedAt);

        if (!_addresses.ContainsKey(address))
            RemoveRecovered(startedAt);

        var usedTime = GetUsedTime(_addresses.GetValueOrDefault(address), startedAt);

        usedTime += packetTime < MaxPacketTime ? packetTime : MaxPacketTime;

        _addresses[address] = (usedTime, startedAt);

        return usedTime <= TimeSpan.FromSeconds(maxSeconds);
    }

    private static TimeSpan GetUsedTime((TimeSpan UsedTime, long UpdatedAt) usage, long now)
    {
        var usedTime = usage.UsedTime - Stopwatch.GetElapsedTime(usage.UpdatedAt, now) * Recovery;

        return usedTime > TimeSpan.Zero ? usedTime : TimeSpan.Zero;
    }

    // Forget old addresses so the list doesn't keep growing.
    private void RemoveRecovered(long now)
    {
        foreach (var (address, usage) in _addresses)
        {
            if (GetUsedTime(usage, now) == TimeSpan.Zero)
                _addresses.Remove(address);
        }
    }
}

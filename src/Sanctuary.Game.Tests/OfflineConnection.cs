using System;
using System.Net;

using Sanctuary.UdpLibrary;
using Sanctuary.UdpLibrary.Abstractions;
using Sanctuary.UdpLibrary.Configuration;
using Sanctuary.UdpLibrary.Enumerations;
using Sanctuary.UdpLibrary.Packets;

namespace Sanctuary.Game.Tests;

public sealed class OfflineConnection() : UdpConnection(new OfflineManager(), new IPEndPoint(IPAddress.Loopback, 1).Serialize(), 0L)
{
    public override void OnConnectComplete() { }
    public override void OnCrcReject(Span<byte> data) { }
    public override void OnPacketCorrupt(Span<byte> data, UdpCorruptionReason reason) { }
    public override void OnRoutePacket(Span<byte> data) { }
    public override void OnTerminated() { }
    protected override int DecryptUserSupplied(Span<byte> destData, Span<byte> sourceData) => 0;
    protected override int EncryptUserSupplied(Span<byte> destData, Span<byte> sourceData) => 0;

    private sealed class OfflineManager : IUdpManager
    {
        public long CachedClock => 0;
        public UdpParams Params { get; set; } = new();
        public long ProcessingInducedLag => 0;
        public uint LocalSyncStampLong() => 0;
        public ushort LocalSyncStampShort() => 0;
        public long CachedClockElapsed(long start) => 0;
        public int Random() => 0;
        public void ActualSend(ReadOnlySpan<byte> data, int dataLen, SocketAddress socketAddress) { }
        public void SendPortAlive(SocketAddress socketAddress) { }
        public void SetPriority(UdpConnection con, long stamp) { }
        public LogicalPacket CreatePacket(Span<byte> data, int dataLen, Span<byte> data2 = default, int dataLen2 = 0) => throw new NotSupportedException();
        public void CallbackRoutePacket(UdpConnection con, Span<byte> data) { }
        public void CallbackCrcReject(UdpConnection con, Span<byte> data) { }
        public void CallbackPacketCorrupt(UdpConnection con, Span<byte> data, UdpCorruptionReason reason) { }
        public void CallbackConnectComplete(UdpConnection con) { }
        public void KeepUntilDisconnected(UdpConnection udpConnection) { }
        public void RemoveConnection(UdpConnection con) { }
        public void CallbackTerminated(UdpConnection con) { }
        public void IncrementCrcRejectedPackets() { }
        public void IncrementOrderRejectedPackets() { }
        public void IncrementDuplicatePacketsReceived() { }
        public void IncrementResentPacketsAccelerated() { }
        public void IncrementResentPacketsTimedOut() { }
        public void IncrementApplicationPacketsSent() { }
        public void IncrementApplicationPacketsReceived() { }
        public void IncrementCorruptPacketErrors() { }
    }
}

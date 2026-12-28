using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Sanctuary.UdpLibrary.Abstractions;
using Sanctuary.UdpLibrary.Configuration;
using Sanctuary.UdpLibrary.Enumerations;

namespace Sanctuary.UdpLibrary.Tests;

[TestClass]
public sealed class QueuedCallbackTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ZoneSend_CanFinishDuringCallback_OnlyWhenQueued(bool queued)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var manager = new CallbackManager(services, queued);
        var connection = manager.CreateConnection();
        var zoneLock = new object();
        using var zoneLocked = new ManualResetEventSlim();
        using var callbackEntered = new ManualResetEventSlim();
        using var sendFinished = new ManualResetEventSlim();
        var sentDuringCallback = false;

        // Reproduce the production lock order: respawn owns the zone lock and sends
        // while the pickup callback needs the same zone. Bound the wait to avoid hanging CI.
        var respawn = new Thread(() =>
        {
            lock (zoneLock)
            {
                zoneLocked.Set();
                if (!callbackEntered.Wait(TimeSpan.FromSeconds(5)))
                    return;

                connection.Send(UdpChannel.Reliable1, new byte[] { 7 });
                sendFinished.Set();
            }
        }) { IsBackground = true };
        connection.PacketAction = _ =>
        {
            callbackEntered.Set();
            sentDuringCallback = sendFinished.Wait(TimeSpan.FromSeconds(2));
            if (sentDuringCallback)
            {
                lock (zoneLock) { }
            }
        };

        respawn.Start();
        try
        {
            Assert.IsTrue(zoneLocked.Wait(TimeSpan.FromSeconds(5)));
            manager.Receive(connection, new byte[] { 1, 2, 3 });
            manager.GiveTime(50, giveConnectionsTime: false);
        }
        finally
        {
            callbackEntered.Set();
            Assert.IsTrue(respawn.Join(TimeSpan.FromSeconds(5)), "Respawn send did not finish.");
        }

        Assert.AreEqual(queued, sentDuringCallback);
        Assert.HasCount(1, connection.Packets);
    }

    [TestMethod]
    public void QueuedLifecycleEvents_AreDeliveredOnceWithoutBlockingPackets()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var manager = new CallbackManager(services, true);
        var connection = manager.CreateConnection();
        manager.CallbackConnectComplete(connection);
        manager.CallbackRoutePacket(connection, new byte[] { 1, 2, 3 });
        manager.CallbackTerminated(connection);
        manager.CallbackRoutePacket(connection, new byte[] { 4, 5 });

        Assert.AreEqual(0, connection.ConnectedCallbacks);
        Assert.HasCount(0, connection.Packets);
        manager.GiveTime(50, giveConnectionsTime: false);
        manager.GiveTime(50, giveConnectionsTime: false);

        Assert.AreEqual(1, connection.ConnectedCallbacks);
        Assert.AreEqual(1, connection.TerminatedCallbacks);
        Assert.HasCount(2, connection.Packets);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, connection.Packets[0]);
        CollectionAssert.AreEqual(new byte[] { 4, 5 }, connection.Packets[1]);
        manager.GetStats(out var stats);
        Assert.AreEqual(0, stats.EventListCount);
        Assert.AreEqual(0, stats.EventListBytes);
    }

    [TestMethod]
    public void QueuedPackets_OwnTheirDataAndPreserveOrderAndLength()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var manager = new CallbackManager(services, true);
        var connection = manager.CreateConnection();
        byte[] buffer = [1, 2, 3];
        manager.Receive(connection, buffer);
        buffer[0] = 9;
        manager.Receive(connection, buffer);
        Array.Clear(buffer);

        Assert.HasCount(0, connection.Packets);
        manager.GiveTime(50, giveConnectionsTime: false);

        Assert.HasCount(2, connection.Packets);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, connection.Packets[0]);
        CollectionAssert.AreEqual(new byte[] { 9, 2, 3 }, connection.Packets[1]);
    }

    [TestMethod]
    [DataRow(0, 5)]
    [DataRow(2, 2)]
    public void ConnectionsPerAddress_AreLimited_WithoutAffectingOtherAddresses(int limit, int accepted)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var manager = new ConnectManager(services, limit);

        for (var port = 1; port <= 5; port++)
            manager.Connect(IPAddress.Loopback, port);

        Assert.AreEqual(accepted, manager.Count);

        manager.Connect(IPAddress.Parse("127.0.0.2"), 1);

        Assert.AreEqual(accepted + 1, manager.Count);
    }

    [TestMethod]
    public void ConnectionsPerAddress_FreesTheSlot_WhenOneDisconnects()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var manager = new ConnectManager(services, 1);

        manager.Connect(IPAddress.Loopback, 1);
        manager.DisconnectAll();
        manager.Connect(IPAddress.Loopback, 2);

        Assert.AreEqual(1, manager.Count);
    }

    [TestMethod]
    public void ConnectionLimitReached_IsReportedOncePerAddressEachMinute()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var driver = new TestDriver();
        using var manager = new ConnectManager(services, 1, driver);
        var other = IPAddress.Parse("127.0.0.2");

        manager.Connect(IPAddress.Loopback, 1);
        manager.Connect(other, 1);
        Assert.HasCount(0, manager.LimitedAddresses);

        for (var port = 2; port <= 5; port++)
        {
            manager.Connect(IPAddress.Loopback, port);
            manager.Connect(other, port);
        }

        CollectionAssert.AreEqual(new[] { IPAddress.Loopback, other }, manager.LimitedAddresses);

        driver.Elapsed += 30_000;
        manager.GiveTime(50, giveConnectionsTime: false);
        manager.Connect(IPAddress.Loopback, 6);
        Assert.HasCount(2, manager.LimitedAddresses);

        driver.Elapsed += 30_000;
        manager.GiveTime(50, giveConnectionsTime: false);
        manager.Connect(IPAddress.Loopback, 7);
        manager.Connect(IPAddress.Loopback, 8);
        Assert.HasCount(3, manager.LimitedAddresses);
    }

    [TestMethod]
    public void MaxConnectionsReached_IsReportedOnceEachMinute()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var driver = new TestDriver();
        using var manager = new ConnectManager(services, 0, driver);
        manager.Params.MaxConnections = 2;

        manager.Connect(IPAddress.Loopback, 1);
        manager.Connect(IPAddress.Loopback, 2);
        Assert.AreEqual(0, manager.MaxConnectionsReports);

        manager.Connect(IPAddress.Loopback, 3);
        manager.Connect(IPAddress.Parse("127.0.0.2"), 1);
        Assert.AreEqual(1, manager.MaxConnectionsReports);

        driver.Elapsed += 30_000;
        manager.GiveTime(50, giveConnectionsTime: false);
        manager.Connect(IPAddress.Loopback, 4);
        Assert.AreEqual(1, manager.MaxConnectionsReports);

        driver.Elapsed += 30_000;
        manager.GiveTime(50, giveConnectionsTime: false);
        manager.Connect(IPAddress.Loopback, 5);
        manager.Connect(IPAddress.Loopback, 6);
        Assert.AreEqual(2, manager.MaxConnectionsReports);
        Assert.AreEqual(2, manager.Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ConnectionError_OnlyDropsThatConnection(bool queued)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var driver = new TestDriver();
        using var manager = new CallbackManager(services, queued, driver);
        manager.Params.DropConnectionOnError = true;
        var failing = manager.CreateConnection(1);
        var other = manager.CreateConnection(2);
        failing.PacketAction = _ => throw new InvalidOperationException();

        driver.Incoming.Enqueue((failing.SocketAddress, [1, 2, 3]));
        driver.Incoming.Enqueue((other.SocketAddress, [4, 5, 6]));

        for (var i = 0; i < 5; i++)
            manager.GiveTime(50, giveConnectionsTime: false);

        Assert.AreEqual(Status.Disconnected, failing.Status);
        Assert.AreEqual(1, failing.TerminatedCallbacks);
        Assert.AreEqual(Status.Connected, other.Status);
        Assert.HasCount(1, other.Packets);
        Assert.HasCount(1, manager.Errors);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ConnectionError_IsThrown_ByDefault(bool queued)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var manager = new CallbackManager(services, queued);
        var connection = manager.CreateConnection();
        connection.TerminatedAction = () => throw new InvalidOperationException();

        Assert.ThrowsExactly<InvalidOperationException>(() =>
        {
            connection.Disconnect();
            manager.GiveTime(50);
        });
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public void ErrorWhileTimingOut_IsNotRepeated(bool queued, bool parallel)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var driver = new TestDriver();
        using var manager = new CallbackManager(services, queued, driver);
        manager.Params.DropConnectionOnError = true;
        manager.Params.ParallelConnectionGiveTime = parallel;
        var connection = manager.CreateConnection();
        connection.NoDataTimeout = 1000;
        connection.TerminatedAction = () => throw new InvalidOperationException();
        connection.GiveTime();

        driver.Elapsed += 2000;

        for (var i = 0; i < 5; i++)
            manager.GiveTime(50);

        Assert.AreEqual(Status.Disconnected, connection.Status);
        Assert.AreEqual(1, connection.TerminatedCallbacks);
        Assert.HasCount(1, manager.Errors);
    }

    [TestMethod]
    public void ConnectionErrors_AreReportedOnceEachMinute()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var driver = new TestDriver();
        using var manager = new CallbackManager(services, false, driver);
        manager.Params.DropConnectionOnError = true;

        for (var port = 1; port <= 5; port++)
        {
            var connection = manager.CreateConnection(port);
            connection.PacketAction = _ => throw new InvalidOperationException();
            driver.Incoming.Enqueue((connection.SocketAddress, [1, 2, 3]));
        }

        manager.GiveTime(50, giveConnectionsTime: false);
        Assert.HasCount(1, manager.Errors);

        driver.Elapsed += 60_000;
        var late = manager.CreateConnection(6);
        late.PacketAction = _ => throw new InvalidOperationException();
        driver.Incoming.Enqueue((late.SocketAddress, [1, 2, 3]));
        manager.GiveTime(50, giveConnectionsTime: false);
        Assert.HasCount(2, manager.Errors);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(484)]
    [DataRow(485)]
    [DataRow(100_000)]
    public void FragmentedPackets_AreReassembled(int length)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var manager = new CallbackManager(services, true);
        var connection = manager.CreateConnection();
        var expected = new List<byte[]>();
        ushort id = 0;

        // Twice, so the second one starts from a clean buffer.
        for (var i = 0; i < 2; i++)
        {
            var packet = new byte[length];
            new Random(i).NextBytes(packet);
            packet[0] = 1;
            expected.Add(packet);

            for (var offset = 0; offset < length; offset += 484)
                manager.Receive(connection, CreateFragment(id++, offset == 0 ? length : null, packet.AsSpan(offset, Math.Min(484, length - offset))));
        }

        while (manager.GiveTime(50, giveConnectionsTime: false)) { }

        Assert.HasCount(2, connection.Packets);
        CollectionAssert.AreEqual(expected[0], connection.Packets[0]);
        CollectionAssert.AreEqual(expected[1], connection.Packets[1]);
        Assert.AreEqual(Status.Connected, connection.Status);
    }

    [TestMethod]
    public void FragmentedPackets_OnlyUseMemoryForReceivedData()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        using var manager = new CallbackManager(services, true);
        var connection = manager.CreateConnection();
        manager.Receive(connection, CreateFragment(0, 10, [1, 2, 3]));
        manager.Receive(connection, CreateFragment(1, null, [4, 5, 6, 7, 8, 9, 10]));

        var before = GC.GetAllocatedBytesForCurrentThread();
        manager.Receive(connection, CreateFragment(2, 1024 * 1024, [1, 2, 3]));

        Assert.IsLessThan(64 * 1024, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.AreEqual(Status.Connected, connection.Status);
    }

    // The first fragment starts with the length of the whole packet.
    private static byte[] CreateFragment(ushort id, int? totalLength, ReadOnlySpan<byte> data)
    {
        var packet = new List<byte> { 0, 13, (byte)(id >> 8), (byte)id };

        if (totalLength is { } length)
            packet.AddRange([(byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length]);

        packet.AddRange(data);

        return [.. packet];
    }

    private sealed class ConnectManager : UdpManager<UdpConnection>
    {
        public int Count => ConnectionList.Count;
        public List<IPAddress> LimitedAddresses { get; } = [];
        public int MaxConnectionsReports { get; private set; }

        public ConnectManager(IServiceProvider services, int limit, TestDriver? driver = null)
            : base(new UdpParams { MaxConnectionsPerAddress = limit, UdpDriver = driver ?? new TestDriver(), LingerDelay = 0 }, services)
        {
        }

        public override bool OnConnectRequest(UdpConnection udpConnection) => true;
        public override void OnMaxConnectionsReached() => MaxConnectionsReports++;
        public override void OnConnectionLimitReached(IPAddress address) => LimitedAddresses.Add(address);

        // A connect packet: type, protocol version, connect code, max packet size and an empty protocol name.
        public void Connect(IPAddress address, int port) =>
            ProcessRawPacket(new IPEndPoint(address, port).Serialize(), new byte[] { 0, 1, 0, 0, 0, 3, 0, 0, 0, (byte)port, 0, 0, 2, 0, 0 });

        public void DisconnectAll()
        {
            foreach (var connection in ConnectionList.ToArray())
                connection.Disconnect();
        }
    }

    private sealed class CallbackManager : UdpManager<CallbackConnection>
    {
        public List<Exception> Errors { get; } = [];

        public CallbackManager(IServiceProvider services, bool queued, TestDriver? driver = null)
            : base(new UdpParams { EventQueuing = queued, UdpDriver = driver ?? new TestDriver(), LingerDelay = 0 }, services)
        {
        }

        public override void OnConnectionError(UdpConnection? udpConnection, Exception exception) => Errors.Add(exception);

        public CallbackConnection CreateConnection(int port = 12345)
        {
            var connection = new CallbackConnection(this, port);
            AddConnection(connection);
            return connection;
        }

        public void Receive(CallbackConnection connection, byte[] packet) =>
            ProcessRawPacket(connection.SocketAddress, packet);
    }

    private sealed class CallbackConnection : UdpConnection
    {
        public List<byte[]> Packets { get; } = [];
        public Action<byte[]>? PacketAction { get; set; }
        public Action? TerminatedAction { get; set; }
        public int ConnectedCallbacks { get; private set; }
        public int TerminatedCallbacks { get; private set; }

        public CallbackConnection(CallbackManager manager, int port)
            : base(manager, new IPEndPoint(IPAddress.Loopback, port).Serialize(), port)
        {
        }

        public override void OnRoutePacket(Span<byte> data)
        {
            var packet = data.ToArray();
            Packets.Add(packet);
            PacketAction?.Invoke(packet);
        }

        public override void OnConnectComplete() => ConnectedCallbacks++;

        public override void OnTerminated()
        {
            TerminatedCallbacks++;
            TerminatedAction?.Invoke();
        }
    }

    private sealed class TestDriver : IUdpDriver
    {
        public long Elapsed { get; set; }
        public Queue<(SocketAddress From, byte[] Data)> Incoming { get; } = [];

        public bool SocketOpen(int port, int incomingBufferSize, int outgoingBufferSize, string? bindIpAddress) => true;
        public void SocketClose() { }

        public int SocketReceive(Span<byte> buffer, SocketAddress socketAddress)
        {
            if (!Incoming.TryDequeue(out var packet))
                return -1;

            packet.From.Buffer.CopyTo(socketAddress.Buffer);
            packet.Data.CopyTo(buffer);
            return packet.Data.Length;
        }

        public bool SocketSend(ReadOnlySpan<byte> data, SocketAddress socketAddress) => true;
        public void SocketSendPortAlive(ReadOnlySpan<byte> data, SocketAddress socketAddress) { }
        public bool SocketGetLocalIp(out IPAddress ipAddress) { ipAddress = IPAddress.Loopback; return true; }
        public int SocketGetLocalPort() => 12345;
        public bool GetHostByName(out IPAddress ipAddress, string hostName) { ipAddress = IPAddress.Loopback; return true; }
        public long Clock() => Environment.TickCount64 + Elapsed;
        public void Sleep(int lingerDelay) { }
    }
}

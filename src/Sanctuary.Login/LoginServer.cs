using System;
using System.Buffers.Binary;
using System.Linq;
using System.Net;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Sanctuary.Core.Configuration;
using Sanctuary.Core.Helpers;
using Sanctuary.UdpLibrary;
using Sanctuary.UdpLibrary.Configuration;

namespace Sanctuary.Login;

public class LoginServer : UdpManager<LoginConnection>
{
    private readonly ILogger _logger;
    private readonly GatewayServer _gatewayServer;

    private LoginServerOptions _options;

    public ServerTimeLimit ServerTimeLimit { get; } = new();

    public LoginServer(ILogger<LoginServer> logger, IOptionsMonitor<LoginServerOptions> options, GatewayServer gatewayServer, UdpParams udpParams, IServiceProvider serviceProvider) : base(udpParams, serviceProvider)
    {
        _logger = logger;
        _gatewayServer = gatewayServer;

        _options = options.CurrentValue;
        options.OnChange(o => _options = o);
    }

    public override bool OnConnectRequest(UdpConnection udpConnection)
    {
        _logger.LogInformation("{connection} connected.", udpConnection);

        return true;
    }

    public override void OnMaxConnectionsReached()
    {
        _logger.LogWarning("Server is full, ignoring new connections. It already has {limit} connections.", Params.MaxConnections);
    }

    public override void OnConnectionLimitReached(IPAddress address)
    {
        _logger.LogWarning("Ignoring connections from {address}, it already has {limit} connections.", address, Params.MaxConnectionsPerAddress);
    }

    public override void OnConnectionError(UdpConnection? udpConnection, Exception exception)
    {
        _logger.LogError(exception, "Dropping {connection} because of an error.", udpConnection);
    }

    public override void OnServerStatusRequest(SocketAddress socketAddress)
    {
        // 1 - Is Online
        // 1 - Is Locked
        // 4 - Online Players
        Span<byte> buf = stackalloc byte[20];

        buf[0] = Convert.ToByte(_gatewayServer.Gateways.Any());
        buf[1] = Convert.ToByte(_options.IsLocked);

        var onlinePlayers = _gatewayServer.Gateways.Sum(x => x.OnlineCount);

        BinaryPrimitives.WriteInt32LittleEndian(buf.Slice(2), onlinePlayers);

        ActualSend(buf, buf.Length, socketAddress);
    }
}
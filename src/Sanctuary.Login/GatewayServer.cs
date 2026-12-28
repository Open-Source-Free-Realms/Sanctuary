using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

using Microsoft.Extensions.Logging;

using Sanctuary.UdpLibrary;
using Sanctuary.UdpLibrary.Configuration;

namespace Sanctuary.Login;

public class GatewayServer : UdpManager<GatewayConnection>
{
    private readonly ILogger _logger;

    // Only gateways that passed the challenge; other connections could be anyone.
    public IEnumerable<GatewayConnection> Gateways => ConnectionList.Where(x => x.IsLoggedIn);

    public GatewayServer(ILogger<GatewayServer> logger, UdpParams udpParams, IServiceProvider serviceProvider) : base(udpParams, serviceProvider)
    {
        _logger = logger;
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
}
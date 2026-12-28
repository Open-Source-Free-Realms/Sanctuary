using System;
using System.Collections.Generic;

using Microsoft.Extensions.Logging;

using Sanctuary.Packet;
using Sanctuary.UdpLibrary;
using Sanctuary.UdpLibrary.Configuration;

namespace Sanctuary.Gateway;

public class LoginClient : UdpManager<LoginConnection>
{
    private readonly ILogger _logger;

    public IReadOnlyCollection<LoginConnection> Connections => ConnectionList;

    public LoginClient(ILogger<LoginClient> logger, UdpParams udpParams, IServiceProvider serviceProvider) : base(udpParams, serviceProvider)
    {
        _logger = logger;
    }

    public override void OnConnectionError(UdpConnection? udpConnection, Exception exception)
    {
        _logger.LogError(exception, "Dropping {connection} because of an error.", udpConnection);
    }

    public void SendCharacterLogin(ulong id, ulong session)
    {
        foreach (var connection in Connections)
        {
            var gatewayCharacterLogin = new GatewayCharacterLogin()
            {
                Id = id,
                Session = session
            };

            connection.Send(gatewayCharacterLogin);
        }
    }

    public void SendCharacterLogout(ulong id, ulong session)
    {
        foreach (var connection in Connections)
        {
            var gatewayCharacterLogout = new GatewayCharacterLogout()
            {
                id = id,
                Session = session
            };

            connection.Send(gatewayCharacterLogout);
        }
    }
}
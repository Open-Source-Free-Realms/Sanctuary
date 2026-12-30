using System;
using System.Linq;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Sanctuary.Game;
using Sanctuary.Game.Helpers;
using Sanctuary.Game.MiniGames;
using Sanctuary.Packet;
using Sanctuary.Packet.Common.Attributes;

namespace Sanctuary.Gateway.Handlers;

[PacketHandler]
public static class PacketWorldTeleportRequestHandler
{
    private const int NoTeleportToPlayerMessageId = 427135;

    private static ILogger _logger = null!;
    private static IZoneManager _zoneManager = null!;
    private static IMiniGameManager _miniGameManager = null!;

    public static void ConfigureServices(IServiceProvider serviceProvider)
    {
        var loggerFactory = serviceProvider.GetRequiredService<ILoggerFactory>();
        _logger = loggerFactory.CreateLogger(nameof(PacketWorldTeleportRequestHandler));

        _zoneManager = serviceProvider.GetRequiredService<IZoneManager>();
        _miniGameManager = serviceProvider.GetRequiredService<IMiniGameManager>();
    }

    public static bool HandlePacket(GatewayConnection connection, Span<byte> data)
    {
        if (!PacketWorldTeleportRequest.TryDeserialize(data, out var packet))
        {
            _logger.LogError("Failed to deserialize {packet}.", nameof(PacketWorldTeleportRequest));
            return false;
        }

        _logger.LogTrace("Received {name} packet. ( {packet} )", nameof(PacketWorldTeleportRequest), packet);

        if (!connection.Player.Friends.Any(friend => friend.Guid == packet.Guid))
            return true;

        if (!_zoneManager.TryGetPlayer(packet.Guid, out var player))
            return true;

        if (_miniGameManager.IsPlaying(connection.Player) || _miniGameManager.IsPlaying(player))
        {
            MiniGameHelper.SendMessage(connection.Player, NoTeleportToPlayerMessageId);
            return true;
        }

        var position = player.Position;
        var rotation = player.Rotation;

        connection.Player.Teleport(position, rotation);

        return true;
    }
}

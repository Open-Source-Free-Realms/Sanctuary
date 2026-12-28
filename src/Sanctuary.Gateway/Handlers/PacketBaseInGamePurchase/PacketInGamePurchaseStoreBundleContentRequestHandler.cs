using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Sanctuary.Game;
using Sanctuary.Game.Helpers;
using Sanctuary.Packet;
using Sanctuary.Packet.Common;
using Sanctuary.Packet.Common.Attributes;

namespace Sanctuary.Gateway.Handlers;

[PacketHandler]
public static class PacketInGamePurchaseStoreBundleContentRequestHandler
{
    private static ILogger _logger = null!;
    private static IResourceManager _resourceManager = null!;

    // The client only asks for one or two bundles at a time.
    private const int MaxItemDefinitions = 100;

    public static void ConfigureServices(IServiceProvider serviceProvider)
    {
        var loggerFactory = serviceProvider.GetRequiredService<ILoggerFactory>();
        _logger = loggerFactory.CreateLogger(nameof(PacketBaseInGamePurchaseHandler));

        _resourceManager = serviceProvider.GetRequiredService<IResourceManager>();
    }

    public static bool HandlePacket(GatewayConnection connection, ReadOnlySpan<byte> data)
    {
        if (!PacketInGamePurchaseStoreBundleContentRequest.TryDeserialize(data, out var packet))
        {
            _logger.LogError("Failed to deserialize {packet}.", nameof(PacketInGamePurchaseStoreBundleContentRequest));
            return false;
        }

        _logger.LogTrace("Received {name} packet. ( {packet} )", nameof(PacketInGamePurchaseStoreBundleContentRequest), packet);

        var itemDefinitionCount = packet.Requests.Sum(request => request.MarketingItemIds.Count);

        if (itemDefinitionCount > MaxItemDefinitions)
        {
            _logger.LogWarning("{name} requested too many item definitions. ( Count: {count} )", connection.Player.Name.FullName, itemDefinitionCount);
            return true;
        }

        if (!connection.IsWithinLimit(connection.Player.CoinStoreItemDefinitionLimiter, "shop items", Math.Max(1, itemDefinitionCount)))
            return true;

        List<ClientItemDefinition> clientItemDefinitions = [];

        foreach (var request in packet.Requests)
        {
            foreach (var marketingItemId in request.MarketingItemIds)
            {
                if (!_resourceManager.ClientItemDefinitions.TryGetValue(marketingItemId, out var clientItemDefinition))
                    continue;

                clientItemDefinitions.Add(clientItemDefinition);
            }
        }

        if (clientItemDefinitions.Count < itemDefinitionCount)
            _logger.LogWarning("Received request for {count} unknown item definitions.", itemDefinitionCount - clientItemDefinitions.Count);

        ItemDefinitionHelper.SendItemDefinitions(connection.Player, _resourceManager, clientItemDefinitions);

        var packetInGamePurchaseStoreBundleContentResponse = new PacketInGamePurchaseStoreBundleContentResponse();

        foreach (var request in packet.Requests)
        {
            packetInGamePurchaseStoreBundleContentResponse.Responses.Add(new PacketInGamePurchaseStoreBundleContentResponse.ResponseData
            {
                StoreId = request.StoreId,
                BundleId = request.BundleId,
            });
        }

        connection.SendTunneled(packetInGamePurchaseStoreBundleContentResponse);

        return true;
    }
}
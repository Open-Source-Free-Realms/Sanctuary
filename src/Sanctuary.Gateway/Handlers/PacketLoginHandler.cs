using System;
using System.Linq;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Sanctuary.Core.Configuration;
using Sanctuary.Core.Helpers;
using Sanctuary.Database;
using Sanctuary.Game;
using Sanctuary.Game.Helpers;
using Sanctuary.Packet;
using Sanctuary.Packet.Common.Attributes;
using Sanctuary.UdpLibrary.Enumerations;

namespace Sanctuary.Gateway.Handlers;

[PacketHandler]
public static class PacketLoginHandler
{
    private static ILogger _logger = null!;
    private static LoginClient _loginClient = null!;
    private static GatewayServerOptions _options = null!;
    private static IResourceManager _resourceManager = null!;
    private static IDbContextFactory<DatabaseContext> _dbContextFactory = null!;

    public static void ConfigureServices(IServiceProvider serviceProvider)
    {
        var loggerFactory = serviceProvider.GetRequiredService<ILoggerFactory>();
        _logger = loggerFactory.CreateLogger(nameof(PacketLoginHandler));

        _loginClient = serviceProvider.GetRequiredService<LoginClient>();

        _resourceManager = serviceProvider.GetRequiredService<IResourceManager>();
        _dbContextFactory = serviceProvider.GetRequiredService<IDbContextFactory<DatabaseContext>>();

        var options = serviceProvider.GetRequiredService<IOptionsMonitor<GatewayServerOptions>>();
        _options = options.CurrentValue;
        options.OnChange(o => _options = o);
    }

    public static bool HandlePacket(GatewayConnection connection, Span<byte> data)
    {
        if (!PacketLogin.TryDeserialize(data, out var packetLogin))
        {
            _logger.LogError("Failed to deserialize {packet}.", nameof(PacketLogin));
            return false;
        }

        _logger.LogTrace("Received {name} packet. ( {packet} )", nameof(PacketLogin), packetLogin);

        // A login that was refused is already being disconnected.
        if (connection.Status != Status.Connected)
            return true;

        var packetLoginReply = new PacketLoginReply();

        if (packetLogin.Version != _options.ClientVersion)
        {
            _logger.LogError("{connection} connected with a different client version. ( Guid: {guid}, ClientVersion: \"{version}\" )", connection, packetLogin.Guid, packetLogin.Version);

            connection.Send(packetLoginReply);

            connection.Disconnect();

            return true;
        }

        if (!Guid.TryParse(packetLogin.Ticket, out var ticket))
        {
            _logger.LogError("{connection} connected with an invalid ticket. ( Guid: {guid}, Ticket: \"{ticket}\" )", connection, packetLogin.Guid, packetLogin.Ticket);

            connection.Send(packetLoginReply);

            connection.Disconnect();

            return true;
        }

        // Use ticket as key.
        connection.InitializeCipher(packetLogin.Ticket);

        using var dbContext = _dbContextFactory.CreateDbContext();

        if (CharacterHelper.IsTooLarge(dbContext, GuidHelper.GetPlayerId(packetLogin.Guid)))
        {
            _logger.LogError("{connection} tried to log in with a character that has too many pets or items to load. ( Id: {id} )", connection, GuidHelper.GetPlayerId(packetLogin.Guid));

            connection.Send(packetLoginReply);

            connection.Disconnect();

            return true;
        }

        var character = dbContext.Characters
            .AsNoTrackingWithIdentityResolution()
            .Include(x => x.User)
            .Include(x => x.Items)
            .Include(x => x.CollectionEntries)
            .Include(x => x.Titles)
            .Include(x => x.Mounts)
            .Include(x => x.Pets)
                .ThenInclude(x => x.Items)
            .Include(x => x.Friends)
                .ThenInclude(x => x.FriendCharacter)
            .Include(x => x.Ignores)
                .ThenInclude(x => x.IgnoreCharacter)
            .Include(x => x.Profiles)
                .ThenInclude(x => x.Items)
            .Include(x => x.Quests)
                .ThenInclude(x => x.Progress)
            .Include(x => x.GuildMember!)
                .ThenInclude(x => x.Guild)
                    .ThenInclude(x => x.Members)
                        .ThenInclude(x => x.Character)
            .AsSplitQuery()
            .SingleOrDefault(x => x.Id == GuidHelper.GetPlayerId(packetLogin.Guid)
#if !DEBUG
                && x.Ticket == ticket
#endif
            );

        if (character is null)
        {
            _logger.LogWarning("{connection} connected with an invalid guid or ticket. ( Guid: {guid}, Ticket: \"{ticket}\" )", connection, packetLogin.Guid, packetLogin.Ticket);

            connection.Send(packetLoginReply);

            connection.Disconnect();

            return true;
        }

        if (character.User.LockedUntil != null)
        {
            DateTimeOffset currentTime = DateTimeOffset.UtcNow;
            DateTimeOffset? lockedUntil = character.User.LockedUntil;
            if (lockedUntil <= currentTime)
            {
                dbContext.Users
                    .Where(x => x.Id == character.User.Id)
                    .ExecuteUpdate(x => x
                        .SetProperty(u => u.LockedUntil, (DateTimeOffset?)null));
            }
            else
            {
                _logger.LogWarning("{connection} connected with a banned account. ( Guid: {guid}, Ticket: \"{ticket}\" )", connection, packetLogin.Guid, packetLogin.Ticket);

                connection.Send(packetLoginReply);

                connection.Disconnect();

                return true;
            }
        }

        var orphanedIgnores = character.Ignores
            .Where(x => x.IgnoreCharacter is null)
            .ToList();

        if (orphanedIgnores.Count > 0)
        {
            var orphanedIgnoreIds = orphanedIgnores
                .Select(x => x.IgnoreCharacterId)
                .ToList();

            dbContext.Ignores
                .Where(x => x.CharacterId == character.Id && orphanedIgnoreIds.Contains(x.IgnoreCharacterId))
                .ExecuteDelete();

            foreach (var orphanedIgnore in orphanedIgnores)
            {
                character.Ignores.Remove(orphanedIgnore);
            }
        }

        bool isReferee = character.User.IsMod || character.User.IsAdmin;
        if (isReferee)
        {
            ProfileHelper.AddSpecialProfile(character, dbContext, _resourceManager, _logger, SpecialProfileIds.Referee);
            ProfileHelper.AddSpecialProfile(character, dbContext, _resourceManager, _logger, SpecialProfileIds.Enforcer);
        }
        else
        {
            // if user is no longer a mod, remove referee profile
            ProfileHelper.RemoveSpecialProfile(character, dbContext, _logger, SpecialProfileIds.Referee);
            ProfileHelper.RemoveSpecialProfile(character, dbContext, _logger, SpecialProfileIds.Enforcer);
        }
#if !DEBUG
        var result = dbContext.Characters
            .Where(x => x.Id == character.Id)
            .ExecuteUpdate(x => x.SetProperty(x => x.Ticket, (Guid?)null));

        if (result <= 0)
        {
            connection.Send(packetLoginReply);

            connection.Disconnect();

            return true;
        }
#endif

        if (!connection.CreatePlayerFromDatabase(character))
        {
            connection.Send(packetLoginReply);

            connection.Disconnect();

            return true;
        }

        dbContext.Characters
            .Where(x => x.Id == character.Id)
            .ExecuteUpdate(x => x.SetProperty(x => x.LastLogin, connection.Player.LoginStartedAt));

        connection.BeginLoginSession();
        _loginClient.SendCharacterLogin(character.Id, connection.LoginSession);

        packetLoginReply.Success = true;

        connection.Send(packetLoginReply);

        // TODO
        // AchievementObjectiveActivatedPacket - Part 1?

        var encounterOverworldCombatPacket = new EncounterOverworldCombatPacket
        {
            InWorldCombat = true
        };

        connection.SendTunneled(encounterOverworldCombatPacket);

        connection.SendInitializationParameters();
        connection.SendZoneDetails();
        connection.ClientGameSettings();
        connection.SendItemDefinitions();

        // TODO
        // AnnoucementDataSendPacket
        // AchievementObjectiveActivatedPacket - Part 2?

        connection.SendSelfToClient();

        _logger.LogInformation("{address} successfully logged in with character {name} ({id}).", connection.EndPoint.Address, character.FullName, character.Id);

        return true;
    }
}

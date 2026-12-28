using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Numerics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Sanctuary.Core.Configuration;
using Sanctuary.Core.Cryptography;
using Sanctuary.Core.Helpers;
using Sanctuary.Core.IO;
using Sanctuary.Database;
using Sanctuary.Database.Entities;
using Sanctuary.Game;
using Sanctuary.Game.Entities;
using Sanctuary.Game.Helpers;
using Sanctuary.Game.Quests;
using Sanctuary.Gateway.Handlers;
using Sanctuary.Packet;
using Sanctuary.Packet.Common;
using Sanctuary.UdpLibrary;
using Sanctuary.UdpLibrary.Enumerations;

namespace Sanctuary.Gateway;

public class GatewayConnection : UdpConnection
{
    // The share of real time a connection gets back after using server time.
    private const double ServerTimeRecovery = 0.05;

    // One packet never counts for more than this, so a slow database can't disconnect normal players.
    private static readonly TimeSpan MaxPacketTime = TimeSpan.FromMilliseconds(50);

    private const int MaxQueuedWork = 500;

    private readonly ILogger _logger;
    private readonly LoginClient _loginClient;
    private ulong _loginSession;
    private readonly IZoneManager _zoneManager;
    private readonly GatewayServer _gatewayServer;
    private readonly GatewayServerOptions _options;
    private readonly IServiceProvider _serviceProvider;
    private readonly IResourceManager _resourceManager;
    private readonly IDbContextFactory<DatabaseContext> _dbContextFactory;

    private readonly object _workLock = new();
    private Task _workTail = Task.CompletedTask;
    private int _queuedWork;

    private TimeSpan _usedServerTime;
    private long _serverTimeUpdatedAt = Stopwatch.GetTimestamp();
    private bool _isOverLimit;

    private bool _zoneAreasReloaded;

    private ICipher _cipher;
#pragma warning disable CS0649
    private bool _useEncryption; // Hardcoded in the client.
#pragma warning restore CS0649

    // Player will only be null during login.
    public Player Player { get; private set; } = null!;

    public string Locale { get; set; } = "en_US";

    public GatewayConnection(ILogger<GatewayConnection> logger, IOptions<GatewayServerOptions> options, IZoneManager zoneManager, LoginClient loginClient, GatewayServer gatewayServer, IResourceManager resourceManager, IServiceProvider serviceProvider, IDbContextFactory<DatabaseContext> dbContextFactory, SocketAddress socketAddress, int connectCode) : base(gatewayServer, socketAddress, connectCode)
    {
        _logger = logger;
        _options = options.Value;
        _loginClient = loginClient;
        _zoneManager = zoneManager;
        _gatewayServer = gatewayServer;
        _resourceManager = resourceManager;
        _serviceProvider = serviceProvider;
        _dbContextFactory = dbContextFactory;

        _cipher = new CipherCCM();
    }

    public ulong LoginSession => _loginSession;

    /// <summary>
    /// Set when login asked to release this session. Runs at the end of <see cref="OnTerminated"/>, after the save,
    /// so the next login of this character can't load data from before it.
    /// </summary>
    public Action? OnReleased { get; set; }

    public void BeginLoginSession()
    {
        _loginSession = (ulong)Random.Shared.NextInt64(1, long.MaxValue);
    }

    public void InitializeCipher(string key)
    {
        _cipher.Initialize(Encoding.ASCII.GetBytes(key));
    }

    public override void OnTerminated()
    {
        var reason = DisconnectReason == DisconnectReason.OtherSideTerminated
            ? OtherSideDisconnectReason
            : DisconnectReason;

        _logger.LogInformation("{connection} disconnected. {reason}", this, reason);

        // Just in case check if player is null.
        if (Player is null)
        {
            OnReleased?.Invoke();
            return;
        }

        // Each step runs on its own, so one that fails can't leave the character stuck in the zone.
        RunDisconnectStep("cancel the trade", () => _serviceProvider.GetRequiredService<TradeManager>().Disconnect(Player));

        // The login only gets a session once the character has fully loaded; saving a half loaded one would overwrite its data.
        if (_loginSession != 0)
        {
            RunDisconnectStep("tell friends", SendFriendOffline);
            RunDisconnectStep("tell guild members", SendGuildMemberOffline);

            // Save before telling login the character is offline, so a quick re-login can't load the data from before this save.
            RunDisconnectStep("save character data to database", SavePlayerToDatabase);
            RunDisconnectStep("tell login", () => _loginClient.SendCharacterLogout(GuidHelper.GetPlayerId(Player.Guid), _loginSession));
        }

        RunDisconnectStep("remove the player", Player.Dispose);

        OnReleased?.Invoke();
    }

    private void RunDisconnectStep(string name, Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{connection} failed to {step} while disconnecting.", this, name);
        }
    }

    public void QueueWork(Action work)
    {
        if (Interlocked.Increment(ref _queuedWork) > MaxQueuedWork)
        {
            Interlocked.Decrement(ref _queuedWork);
            DisconnectOverLimit("queued work");
            return;
        }

        lock (_workLock)
        {
            _workTail = _workTail.ContinueWith(_ =>
            {
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "{connection} queued work failed.", this);
                }
                finally
                {
                    Interlocked.Decrement(ref _queuedWork);
                }
            }, TaskScheduler.Default);
        }
    }

    public override void OnRoutePacket(Span<byte> data)
    {
        // Packets that were already waiting when it was disconnected.
        if (_isOverLimit)
            return;

        var startedAt = Stopwatch.GetTimestamp();

        RoutePacket(data);

        UseServerTime(startedAt);
    }

    // Every player shares one thread, so a client that keeps it busy would freeze the server for everyone.
    private void UseServerTime(long startedAt)
    {
        if (_options.MaxServerTimeSeconds == 0)
            return;

        var packetTime = Stopwatch.GetElapsedTime(startedAt);

        _usedServerTime -= Stopwatch.GetElapsedTime(_serverTimeUpdatedAt, startedAt) * ServerTimeRecovery;
        _serverTimeUpdatedAt = startedAt;

        if (_usedServerTime < TimeSpan.Zero)
            _usedServerTime = TimeSpan.Zero;

        _usedServerTime += packetTime < MaxPacketTime ? packetTime : MaxPacketTime;

        if (_usedServerTime > TimeSpan.FromSeconds(_options.MaxServerTimeSeconds))
            DisconnectOverLimit("server time");
    }

    private void DisconnectOverLimit(string limit)
    {
        _isOverLimit = true;

        _logger.LogWarning("{connection} used too much {limit}; disconnecting it. ( Name: {name} )", this, limit, Player?.Name.FullName);

        Disconnect();
    }

    private void RoutePacket(Span<byte> data)
    {
        if ((!_useEncryption || !_cipher.Decrypt(data, out var finalLength))
            && (_useEncryption || !PacketUtils.UnwrapPacket(data, out finalLength, _cipher)))
        {
            _logger.LogError("{connection} failed to unwrap/decrypt packet. ( Data: {data} )", this, Convert.ToHexString(data));
            return;
        }

        OnHandlePacket(data.Slice(0, finalLength));
    }

    private void OnHandlePacket(Span<byte> data)
    {
        var reader = new PacketReader(data);

        if (!reader.TryRead(out short opCode))
            return;

        // Nothing but the login is accepted until the player is loaded.
        if (Player is null && opCode != PacketLogin.OpCode)
            return;

        // Logging in twice would leave the first character behind in the zone.
        if (Player is not null && opCode == PacketLogin.OpCode)
        {
            _logger.LogWarning("{connection} tried to log in twice.", this);

            Disconnect();
            return;
        }

        bool handled;

        // The try-catch here only applies to release mode, where we don't want an unhandled
        // exception in a single packet to crash the entire server.
        // Crashing is fine in debug mode; that way it's not missed and we can fix it properly.

#if !DEBUG
        try
        {
#endif
            handled = opCode switch
            {
                PacketLogin.OpCode => PacketLoginHandler.HandlePacket(this, data),
                PacketTunneledClientPacket.OpCode => PacketTunneledClientPacketHandler.HandlePacket(this, data),
                PacketTunneledClientWorldPacket.OpCode => PacketTunneledClientWorldPacketHandler.HandlePacket(this, data),
                _ => false
            };
#if !DEBUG
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{connection} threw an unhandled exception while handling packet. ( OpCode: {opcode}, Data: {data} )", this, opCode, Convert.ToHexString(data));

            // The login failed partway, so don't let them play with a half loaded character.
            if (_loginSession == 0)
                Disconnect();

            return;
        }
#endif

#if DEBUG
        if (!handled)
        {
            _logger.LogWarning("{connection} received an unhandled packet. ( OpCode: {opcode}, Data: {data} )", this, opCode, Convert.ToHexString(data));
        }
#endif
    }

    public override void OnCrcReject(Span<byte> data)
    {
        _logger.LogError("[CrcReject] Guid: {guid}, Data: {data}", Player?.Guid, Convert.ToHexString(data));
    }

    public override void OnPacketCorrupt(Span<byte> data, UdpCorruptionReason reason)
    {
        _logger.LogError("[PacketCorrupt] Guid: {guid}, Reason: {reason}, Data: {data}", Player?.Guid, reason, Convert.ToHexString(data));
    }

    public void SendTunneled(ISerializablePacket serializablePacket, bool reliable = true, bool secure = false)
    {
        var packetTunneledClientPacket = new PacketTunneledClientPacket
        {
            Payload = serializablePacket.Serialize()
        };

        Send(packetTunneledClientPacket, reliable, secure);
    }

    public void Send(ISerializablePacket serializablePacket, bool reliable = true, bool secure = false)
    {
        var data = serializablePacket.Serialize();

        if (secure)
            InternalSendSecure(data);
        else
            InternalSend(data, reliable);
    }

    private void InternalSend(Span<byte> data, bool reliable)
    {
        if (_useEncryption)
        {
            InternalSendSecure(data);
            return;
        }

        Send(reliable ? UdpChannel.Reliable1 : UdpChannel.Unreliable, data);
    }

    private void InternalSendSecure(Span<byte> data)
    {
        if (_cipher is null || !_cipher.IsInitialized)
            return;

        using var writer = new PacketWriter();

        if (_useEncryption)
        {
            if (!_cipher.Encrypt(data, writer))
                return;
        }
        else
        {
            if (!PacketUtils.WrapPacket(data, writer, true, _cipher))
                return;
        }

        Send(UdpChannel.Reliable1, writer.Buffer);
    }

    public bool CreatePlayerFromDatabase(DbCharacter dbCharacter)
    {
        var startingZone = _zoneManager.StartingZone;

        if (!startingZone.TryCreatePlayer(GuidHelper.GetPlayerGuid(dbCharacter.Id), this, out var player))
        {
            _logger.LogError("Failed to create player entity.");
            return false;
        }

        Player = player;
        player.LoginStartedAt = DateTimeOffset.UtcNow;
        player.SecondsSinceLastLogin = WelcomeScreenHelper.SecondsSinceLastLogin(dbCharacter.LastLogin, player.LoginStartedAt);

        // Start - ClientPcData

        Player.Model = dbCharacter.Model;

        Player.Head = dbCharacter.Head;
        Player.HeadId = dbCharacter.HeadId;

        Player.Hair = dbCharacter.Hair;
        Player.HairId = dbCharacter.HairId;

        Player.HairColor = dbCharacter.HairColor;
        Player.EyeColor = dbCharacter.EyeColor;

        Player.SkinTone = dbCharacter.SkinTone;
        Player.SkinToneId = dbCharacter.SkinToneId;

        Player.FacePaint = dbCharacter.FacePaint;
        Player.FacePaintId = dbCharacter.FacePaintId ?? 0;

        Player.ModelCustomization = dbCharacter.ModelCustomization;
        Player.ModelCustomizationId = dbCharacter.ModelCustomizationId ?? 0;

        var position = dbCharacter.PositionX.HasValue && dbCharacter.PositionY.HasValue && dbCharacter.PositionZ.HasValue
            ? new Vector4(dbCharacter.PositionX.Value, dbCharacter.PositionY.Value, dbCharacter.PositionZ.Value, 1f)
            : startingZone.SpawnPosition;

        var rotation = dbCharacter.RotationX.HasValue && dbCharacter.RotationZ.HasValue
            ? new Quaternion(dbCharacter.RotationX.Value, 0f, dbCharacter.RotationZ.Value, 0f)
            : startingZone.SpawnRotation;

        if (startingZone.IsOutOfBounds(position))
        {
            _logger.LogWarning("{name} was saved out of bounds at {position}, moving to the zone spawn.", dbCharacter.FullName, position);

            position = startingZone.SpawnPosition;
            rotation = startingZone.SpawnRotation;
        }

        Player.UpdatePosition(position, rotation);

        Player.Name.FirstName = dbCharacter.FirstName;
        Player.Name.LastName = dbCharacter.LastName ?? string.Empty;

        Player.Coins = dbCharacter.Coins;

        Player.CharacterId = dbCharacter.Id;

        Player.Quests.ActiveQuestId = dbCharacter.ActiveQuestId ?? 0;

        foreach (var dbQuest in dbCharacter.Quests)
        {
            if (dbQuest.Completed)
            {
                Player.Quests.AddCompleted(dbQuest.QuestId);
                continue;
            }

            if (!_resourceManager.Quests.TryGet(dbQuest.QuestId, out var questDefinition))
            {
                _logger.LogWarning("Character {character} has quest {quest} in progress, but it no longer exists. Skipping it.",
                    dbCharacter.Id, dbQuest.QuestId);
                continue;
            }

            var questProgress = new QuestProgress(dbQuest.QuestId) { Started = dbQuest.Started };
            Player.Quests.Add(questProgress);

            var goalIndex = dbQuest.CurrentGoalId == QuestManager.AllGoalsDoneGoalId
                ? questDefinition.Goals.Count
                : questDefinition.Goals.FindIndex(goal => goal.NameId == dbQuest.CurrentGoalId);

            if (goalIndex < 0)
            {
                _logger.LogWarning("Character {character} was on goal {goal} of quest {quest}, which no longer has that goal. Restarting the quest from its first goal.",
                    dbCharacter.Id, dbQuest.CurrentGoalId, dbQuest.QuestId);
                questProgress.StartStep(questDefinition, 0);
                continue;
            }

            questProgress.StartStep(questDefinition, questDefinition.StepStartOf(goalIndex));

            foreach (var progress in dbQuest.Progress)
            {
                var progressGoalIndex = questDefinition.Goals.FindIndex(goal => goal.NameId == progress.GoalId);
                if (!questProgress.OpenGoals.TryGetValue(progressGoalIndex, out var goalProgress))
                    continue;

                if (progress.Count == QuestManager.GoalDoneCount)
                    questProgress.FinishGoal(questDefinition, progressGoalIndex);
                else
                    goalProgress.Load(progress.TargetId, progress.Count);
            }
        }

        Player.Birthday = dbCharacter.Created;
        Player.PlayTime = dbCharacter.PlayTime;

        Player.MembershipStatus = dbCharacter.MembershipStatus;
        Player.ShowMemberNagScreen = _options.ShowMemberNagScreen;

        foreach (var dbProfile in dbCharacter.Profiles)
        {
            if (!_resourceManager.Profiles.TryGetValue(dbProfile.Id, out var profileData))
                continue;

            var clientPcProfile = new ClientPcProfile();

            clientPcProfile.Id = dbProfile.Id;

            clientPcProfile.NameId = profileData.NameId;
            clientPcProfile.DescriptionId = profileData.DescriptionId;

            clientPcProfile.Type = profileData.Type;
            clientPcProfile.Icon = profileData.Icon;

            clientPcProfile.AbilityBgImageSet = profileData.AbilityBgImageSet;
            clientPcProfile.BadgeImageSet = profileData.BadgeImageSet;
            clientPcProfile.ButtonImageSet = profileData.ButtonImageSet;

            clientPcProfile.MembersOnly = profileData.MembersOnly;

            clientPcProfile.ItemClasses = profileData.ItemClasses;

            clientPcProfile.Rank = dbProfile.Level;
            clientPcProfile.RankPercent = dbProfile.LevelXP;

            foreach (var dbItem in dbProfile.Items)
            {
                if (!_resourceManager.ClientItemDefinitions.TryGetValue(dbItem.Definition, out var clientItemDefinition))
                    continue;

                if (clientPcProfile.Items.TryGetValue(clientItemDefinition.Slot, out var profileItem))
                    profileItem.Id = dbItem.Id;
                else
                {
                    profileItem = new ProfileItem
                    {
                        Id = dbItem.Id,
                        Slot = clientItemDefinition.Slot
                    };

                    clientPcProfile.Items.Add(clientItemDefinition.Slot, profileItem);
                }
            }

            Player.Profiles.Add(clientPcProfile);

            if (!Player.ProfileTypes.Any(x => x.Type == profileData.Type))
            {
                Player.ProfileTypes.Add(new ProfileTypeEntry
                {
                    Type = profileData.Type,
                    ProfileId = profileData.Id
                });
            }
        }

        if (Player.Profiles.Count == 0)
        {
            _logger.LogError("Character {id} has no valid profiles.", dbCharacter.Id);
            return false;
        }

        if (!Player.Profiles.Any(x => x.Id == dbCharacter.ActiveProfileId))
        {
            _logger.LogWarning(
                "Character {id} has invalid ActiveProfileId {profileId}; using first profile.",
                dbCharacter.Id,
                dbCharacter.ActiveProfileId);

            dbCharacter.ActiveProfileId = Player.Profiles[0].Id;
        }

        Player.ActiveProfileId = dbCharacter.ActiveProfileId;

        foreach (var dbItem in dbCharacter.Items)
        {
            Player.Items.Add(new ClientItem
            {
                Id = dbItem.Id,
                Tint = dbItem.Tint,
                Count = dbItem.Count,
                Definition = dbItem.Definition
            });
        }

        foreach (var collectionEntry in dbCharacter.CollectionEntries)
            Player.CollectedCollectionEntryIds.TryAdd(collectionEntry.EntryId);

        Player.Gender = dbCharacter.Gender;

        foreach (var dbMount in dbCharacter.Mounts)
        {
            if (!_resourceManager.Mounts.TryGetValue(dbMount.Definition, out var mountDefinition))
                continue;

            Player.Mounts.Add(new PacketMountInfo
            {
                Id = dbMount.Id,
                Definition = mountDefinition.Id,
                NameId = mountDefinition.NameId,
                ImageSetId = mountDefinition.ImageSetId,
                TintId = dbMount.Tint,
                TintAlias = mountDefinition.TintAlias,
                MembersOnly = mountDefinition.MembersOnly,
                IsUpgradable = mountDefinition.IsUpgradable,
                IsUpgraded = dbMount.IsUpgraded,
            });
        }

        foreach (var dbPet in dbCharacter.Pets)
        {
            if (!_resourceManager.ClientItemDefinitions.TryGetValue(dbPet.Definition, out var clientItemDefinition) ||
                !PetHelper.TryGetModel(_resourceManager, clientItemDefinition, out var modelDefinition))
            {
                continue;
            }

            PetHelper.AddPet(Player, _resourceManager, dbPet, clientItemDefinition, modelDefinition);
        }

        // TODO

        // Start - Store on DB

        var clientActionBar = new ClientActionBar();

        clientActionBar.Id = 2; // ItemActionBar

        clientActionBar.Slots.Add(0, new ActionBarSlot() { IsEmpty = true });
        clientActionBar.Slots.Add(1, new ActionBarSlot() { IsEmpty = true });
        clientActionBar.Slots.Add(2, new ActionBarSlot() { IsEmpty = true });
        clientActionBar.Slots.Add(3, new ActionBarSlot() { IsEmpty = true });

        Player.ActionBars.Add(clientActionBar.Id, clientActionBar);
        // End - Store on DB

        foreach (var dbTitle in dbCharacter.Titles)
        {
            if (!_resourceManager.PlayerTitles.TryGetValue(dbTitle.Id, out var playerTitle))
                continue;

            Player.Titles.Add(playerTitle);
        }

        Player.ActiveTitle = dbCharacter.ActiveTitleId ?? 0;

        Player.VipRank = dbCharacter.VipRank;

        // End ClientPcData

        Player.ChatBubbleForegroundColor = dbCharacter.ChatBubbleForegroundColor;
        Player.ChatBubbleBackgroundColor = dbCharacter.ChatBubbleBackgroundColor;
        Player.ChatBubbleSize = dbCharacter.ChatBubbleSize;

        Player.IsAdmin = dbCharacter.User.IsAdmin;
        Player.IsMod = dbCharacter.User.IsMod;
        Player.MutedUntil = dbCharacter.User.MutedUntil;

        foreach (var dbFriend in dbCharacter.Friends)
        {
            var friendData = new FriendData
            {
                Name =
                {
                    FirstName = dbFriend.FriendCharacter.FirstName,
                    LastName = dbFriend.FriendCharacter.LastName ?? string.Empty
                },
                Guid = GuidHelper.GetPlayerGuid(dbFriend.FriendCharacterId),
                IsLocal = true,
                IsInStaticZone = true
            };

            if (_zoneManager.TryGetPlayer(GuidHelper.GetPlayerGuid(dbFriend.FriendCharacterId), out var friendPlayer))
            {
                friendData.Online = true;

                friendData.Status.ProfileId = friendPlayer.ActiveProfile.Id;
                friendData.Status.ProfileRank = friendPlayer.ActiveProfile.Rank;
                friendData.Status.ProfileIconId = friendPlayer.ActiveProfile.Icon;
                friendData.Status.ProfileNameId = friendPlayer.ActiveProfile.NameId;
                friendData.Status.ProfileBackgroundImageId = friendPlayer.ActiveProfile.BadgeImageSet;
            }

            Player.Friends.Add(friendData);
        }

        foreach (var dbIgnore in dbCharacter.Ignores)
        {
            var ignoreData = new IgnoreData
            {
                Guid = GuidHelper.GetPlayerGuid(dbIgnore.IgnoreCharacterId),
                Name = dbIgnore.IgnoreCharacter.FullName
            };

            Player.Ignores.Add(ignoreData);
        }

        Player.StationCash = dbCharacter.StationCash;

        if (dbCharacter.GuildMember?.Guild is { } dbGuild)
        {
            var guildData = new GuildData
            {
                Guid = GuidHelper.GetGuildGuid(dbGuild.Id),

                Name = dbGuild.Name,

                CanRenameGuild = true,

                MaxMembers = dbGuild.MaxMembers
            };

            foreach (var dbGuildMember in dbGuild.Members)
            {
                var memberGuid = GuidHelper.GetPlayerGuid(dbGuildMember.Id);

                var guildMember = new GuildMember
                {
                    Guid = memberGuid,

                    Role = dbGuildMember.Role,

                    Name =
                    {
                        FirstName = dbGuildMember.Character.FirstName,
                        LastName = dbGuildMember.Character.LastName ?? string.Empty
                    }
                };

                if (_zoneManager.TryGetPlayer(memberGuid, out var memberPlayer))
                {
                    guildMember.Online = true;

                    guildMember.WorldId = memberPlayer.Zone.Id;

                    guildMember.ProfileId = memberPlayer.ActiveProfileId;
                    guildMember.ProfileRank = memberPlayer.ActiveProfile.Rank;
                }

                guildData.Members.Add(memberGuid, guildMember);
            }

            player.GuildData = guildData;
        }

        return true;
    }

    private void SavePlayerToDatabase()
    {
        using var dbContext = _dbContextFactory.CreateDbContext();

        var dbCharacter = dbContext.Characters.FirstOrDefault(x => x.Id == GuidHelper.GetPlayerId(Player.Guid));

        if (dbCharacter is null)
        {
            _logger.LogError("Failed to get character data from database.");
            return;
        }

        // Start - ClientPcData

        Vector4 position;
        Quaternion rotation;

        if (Player.Zone == _zoneManager.StartingZone)
        {
            position = Player.Zone.IsOutOfBounds(Player.Position) ? _zoneManager.StartingZone.SpawnPosition : Player.Position;
            rotation = Player.Zone.IsOutOfBounds(Player.Position) ? _zoneManager.StartingZone.SpawnRotation : Player.Rotation;
        }
        else
        {
            position = Player.StartingZonePosition;
            rotation = Player.StartingZoneRotation;
        }

        dbCharacter.PositionX = float.IsFinite(position.X) ? position.X : null;
        dbCharacter.PositionY = float.IsFinite(position.Y) ? position.Y : null;
        dbCharacter.PositionZ = float.IsFinite(position.Z) ? position.Z : null;

        dbCharacter.RotationX = float.IsFinite(rotation.X) ? rotation.X : null;
        dbCharacter.RotationZ = float.IsFinite(rotation.Z) ? rotation.Z : null;

        dbCharacter.ActiveProfileId = Player.ActiveProfileId;

        dbCharacter.ActiveTitleId = Player.ActiveTitle;

        dbCharacter.PlayTime += (int)Math.Max(0, (DateTimeOffset.UtcNow - Player.LoginStartedAt).TotalMinutes);

        // End ClientPcData

        dbCharacter.ChatBubbleForegroundColor = Player.ChatBubbleForegroundColor;
        dbCharacter.ChatBubbleBackgroundColor = Player.ChatBubbleBackgroundColor;
        dbCharacter.ChatBubbleSize = Player.ChatBubbleSize;

        foreach (var dbPet in dbContext.Pets.Where(pet => pet.CharacterId == dbCharacter.Id))
            PetHelper.SavePetState(Player, dbPet);

        if (dbContext.SaveChanges() <= 0)
            _logger.LogError("Failed to save character data to database");
    }

    public void SendInitializationParameters()
    {
        var packetInitializationParameters = new PacketInitializationParameters();

        packetInitializationParameters.Environment = _options.Environment;

        SendTunneled(packetInitializationParameters);
    }

    public void SendZoneDetails()
    {
        var packetSendZoneDetails = new PacketSendZoneDetails
        {
            Name = Player.Zone.Name,
            Id = Player.Zone.Id
        };

        SendTunneled(packetSendZoneDetails);
    }

    public void ReloadZoneAreas()
    {
        if (_zoneAreasReloaded)
            return;

        _zoneAreasReloaded = true;

        SendZoneDetails();
    }

    public void ClientGameSettings()
    {
        var packetClientGameSettings = new PacketClientGameSettings
        {
            Unknown = 4,
            Unknown2 = 7,
            PowerHourEffectTag = 268,
            Unknown4 = true,
            GameTimeScalar = 1.0f
        };

        SendTunneled(packetClientGameSettings);
    }

    public void SendItemDefinitions()
    {
        var clientItemDefinitions = new List<ClientItemDefinition>();

        foreach (var item in Player.Items)
        {
            if (!_resourceManager.ClientItemDefinitions.TryGetValue(item.Definition, out var clientItemDefinition))
                continue;

            clientItemDefinitions.Add(clientItemDefinition);
        }

        using var writer = new PacketWriter();

        writer.Write(clientItemDefinitions);

        var playerUpdatePacketItemDefinitions = new PlayerUpdatePacketItemDefinitions();

        playerUpdatePacketItemDefinitions.Payload = writer.Buffer;

        SendTunneled(playerUpdatePacketItemDefinitions);
    }

    public void SendSelfToClient()
    {
        var ownedItemDefinitionIds = Player.Items
            .Select(item => item.Definition)
            .ToHashSet();

        var collectedEntryIds = Player.CollectedCollectionEntryIds.ToHashSet();

        Player.Collections = _resourceManager.Collections.CreateClientCollections(
            Player.Guid, ownedItemDefinitionIds, collectedEntryIds);

        Player.QuestData = _serviceProvider.GetRequiredService<IQuestManager>().GetClientQuestData(Player);

        var packetSendSelfToClient = new PacketSendSelfToClient();

        packetSendSelfToClient.Payload = Player.Serialize();

        SendTunneled(packetSendSelfToClient);
    }

    public void SendFriendOffline()
    {
        var friendOfflinePacket = new FriendOfflinePacket();

        friendOfflinePacket.Guid = Player.Guid;

        foreach (var friend in Player.Friends)
        {
            if (!_zoneManager.TryGetPlayer(friend.Guid, out var friendPlayer))
                continue;

            var otherFriendPlayer = friendPlayer.Friends.FirstOrDefault(x => x.Guid == Player.Guid);

            if (otherFriendPlayer is null)
                continue;

            otherFriendPlayer.Online = false;

            friendPlayer.SendTunneled(friendOfflinePacket);
        }
    }

    public void SendGuildMemberOffline()
    {
        if (Player.GuildData is null)
            return;

        if (!Player.GuildData.Members.TryGetValue(Player.Guid, out var playerGuildMember))
            return;

        var guildMemberStatusUpdatePacket = new GuildMemberStatusUpdatePacket
        {
            GuildGuid = Player.GuildData.Guid,
            MemberGuid = Player.Guid,

            Name = Player.Name,
            Role = playerGuildMember.Role,
            Online = false,
            Type = 6,
            WorldId = 0,
            ProfileId = Player.ActiveProfileId,
            ProfileRank = Player.ActiveProfile.Rank
        };

        foreach (var guildMember in Player.GuildData.Members)
        {
            if (guildMember.Key == Player.Guid)
                continue;

            if (!_zoneManager.TryGetPlayer(guildMember.Key, out var guildPlayer))
                continue;

            if (guildPlayer.GuildData is null)
                continue;

            if (guildPlayer.GuildData.Members.TryGetValue(Player.Guid, out var onlineMember))
            {
                onlineMember.Online = false;
                onlineMember.Role = playerGuildMember.Role;
                onlineMember.WorldId = 0;
                onlineMember.ProfileId = Player.ActiveProfileId;
                onlineMember.ProfileRank = Player.ActiveProfile.Rank;
            }

            guildPlayer.SendTunneled(guildMemberStatusUpdatePacket);
        }
    }

    #region Packet Compression

    protected override int DecryptUserSupplied(Span<byte> destData, Span<byte> sourceData)
    {
        if (!_options.UseCompression)
            return base.DecryptUserSupplied(destData, sourceData);

        if (sourceData.IsEmpty)
            return -1;

        if (sourceData[0] == 1)
        {
            return ZLib.Decompress(sourceData.Slice(1), destData);
        }
        else
        {
            sourceData.Slice(1).CopyTo(destData);

            return sourceData.Length - 1;
        }
    }

    protected override int EncryptUserSupplied(Span<byte> destData, Span<byte> sourceData)
    {
        if (!_options.UseCompression)
            return base.EncryptUserSupplied(destData, sourceData);

        if (sourceData.Length >= 24)
        {
            var compressedLength = ZLib.Compress(sourceData, destData.Slice(1));

            if (compressedLength > 0 && compressedLength < sourceData.Length)
            {
                destData[0] = 1;

                return compressedLength + 1;
            }
        }

        destData[0] = 0;

        sourceData.CopyTo(destData.Slice(1));

        return sourceData.Length + 1;
    }

    #endregion
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using Sanctuary.Core.Extensions;
using Sanctuary.Game.Entities;
using Sanctuary.Game.Helpers;

namespace Sanctuary.Game.ChatCommands;

public class NpcChatCommand : IChatCommand
{
    private const int HostileDefinitionId = 33936;
    private const string HostileScriptName = "hostile";
    private const int HostileDisposition = 0;
    private const float HostileSpawnDistance = 30f;
    private const float HostileGroupRadius = 4f;
    private const int MaxHostileCount = 20;
    private const string DespawnArgument = "despawn";

    private readonly IChatCommandManager _chatCommandManager;
    private readonly IResourceManager _resourceManager;
    private readonly ConcurrentDictionary<ulong, List<ulong>> _hostileNpcs = new();

    public string KeyWord => "npc";

    public string Usage => "spawn <definitionId> | hostile [count] [definitionId] [script] | hostile despawn | despawn [guid]";

    public string Description => "Spawn an NPC from a definition at your location, or despawn the nearest (or specified) NPC.";

    public ChatCommandRole RequiredRole => ChatCommandRole.Admin;

    public NpcChatCommand(IChatCommandManager chatCommandManager, IResourceManager resourceManager)
    {
        _chatCommandManager = chatCommandManager;
        _resourceManager = resourceManager;
    }

    private void LogAction(Player invoker, string action, string? targetName = null, string? detail = null)
    {
        _chatCommandManager.LogAction(this, invoker, action, targetName, detail);
    }

    public bool Handle(Player invoker, string[] args)
    {
        if (args.Length < 1)
            return false;

        switch (args[0].ToLowerInvariant())
        {
            case "spawn":
                return Spawn(invoker, args[1..]);
            case "hostile":
                return Hostile(invoker, args[1..]);
            case "despawn":
                return Despawn(invoker, args[1..]);
            default:
                return false;
        }
    }

    private bool Spawn(Player invoker, string[] args)
    {
        if (args.Length != 1 || !int.TryParse(args[0], out var definitionId))
            return false;

        if (!_resourceManager.Npcs.TryGetValue(definitionId, out var definition))
        {
            ChatHelper.SendSystemMessage(invoker, $"No NPC definition with id {definitionId} was found.");
            return true;
        }

        if (!invoker.Zone.TryCreateNpc(null, definition, out var npc))
        {
            ChatHelper.SendSystemMessage(invoker, "The NPC could not be spawned.");
            return true;
        }

        npc.UpdatePosition(invoker.Position, invoker.Rotation);
        npc.Home = new NpcHome(invoker.Position, invoker.Rotation);

        LogAction(invoker, "Spawn NPC", $"#{definitionId}", $"guid={npc.Guid}, position={npc.Position}");
        ChatHelper.SendSystemMessage(invoker, $"Spawned NPC {npc.Name} (def #{definitionId} guid {npc.Guid}).");
        return true;
    }

    private bool Hostile(Player invoker, string[] args)
    {
        if (args.Length == 1 && args[0].Equals(DespawnArgument, StringComparison.OrdinalIgnoreCase))
            return DespawnHostiles(invoker);

        return SpawnHostiles(invoker, args);
    }

    private bool SpawnHostiles(Player invoker, string[] args)
    {
        var count = 1;
        var definitionId = HostileDefinitionId;
        var scriptName = HostileScriptName;

        if (args.Length > 3
            || (args.Length > 0 && (!int.TryParse(args[0], out count) || count < 1 || count > MaxHostileCount))
            || (args.Length > 1 && !int.TryParse(args[1], out definitionId)))
        {
            return false;
        }

        if (args.Length == 3)
            scriptName = args[2];

        if (!_resourceManager.Npcs.TryGetValue(definitionId, out var definition))
        {
            ChatHelper.SendSystemMessage(invoker, $"No NPC definition with id {definitionId} was found.");
            return true;
        }

        var playerPosition = invoker.Position.ToVector3();
        var center = playerPosition + invoker.GetFacingDirection() * HostileSpawnDistance;
        var spawned = _hostileNpcs.GetOrAdd(invoker.Guid, static _ => []);
        var spawnedCount = 0;

        for (var index = 0; index < count; index++)
        {
            var angle = MathF.Tau * index / count;
            var position = count == 1 ? center : center + new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle)) * HostileGroupRadius;
            var rotation = (playerPosition - position).ToFlatRotation();

            if (!invoker.Zone.TryCreateNpc(null, definition, out var npc))
                break;

            npc.Disposition = HostileDisposition;
            npc.Notification = null;
            npc.Notifications.Clear();
            npc.HasCursor = false;
            npc.CursorId = 0;
            npc.IsInteractable = false;

            if (!npc.TrySpawnNear(position, rotation))
            {
                npc.Dispose();
                continue;
            }

            npc.Home = new NpcHome(npc.Position, npc.Rotation);
            npc.TryAddScript(scriptName);

            lock (spawned)
                spawned.Add(npc.Guid);

            spawnedCount++;
        }

        LogAction(invoker, "Spawn hostile NPCs", $"#{definitionId}", $"count={spawnedCount}, script={scriptName}");
        ChatHelper.SendSystemMessage(invoker, $"Spawned {spawnedCount} hostile {definition.Name} NPC(s) {HostileSpawnDistance:0} m ahead with script {scriptName}.");
        return true;
    }

    private bool DespawnHostiles(Player invoker)
    {
        if (!_hostileNpcs.TryRemove(invoker.Guid, out var spawned))
        {
            ChatHelper.SendSystemMessage(invoker, "You have no hostile NPCs to despawn.");
            return true;
        }

        var despawnedCount = 0;

        lock (spawned)
        {
            foreach (var guid in spawned)
            {
                if (!invoker.Zone.TryGetNpc(guid, out var npc))
                    continue;

                npc.Dispose();
                despawnedCount++;
            }
        }

        LogAction(invoker, "Despawn hostile NPCs", null, $"count={despawnedCount}");
        ChatHelper.SendSystemMessage(invoker, $"Despawned {despawnedCount} hostile NPC(s).");
        return true;
    }

    private bool Despawn(Player invoker, string[] args)
    {
        if (args.Length > 1)
            return false;

        Npc? target;

        if (args.Length == 1)
        {
            if (!ulong.TryParse(args[0], out var guid))
                return false;

            if (!invoker.Zone.TryGetNpc(guid, out target) || !IsDespawnable(target))
            {
                ChatHelper.SendSystemMessage(invoker, $"No NPC with guid {guid} was found in your zone.");
                return true;
            }
        }
        else
        {
            target = FindNearestNpc(invoker);

            if (target is null)
            {
                ChatHelper.SendSystemMessage(invoker, "There are no NPCs in your zone to despawn.");
                return true;
            }
        }

        var removedGuid = target.Guid;
        var removedName = target.Name;
        target.Dispose();

        LogAction(invoker, "Despawn NPC", $"guid={removedGuid}");
        ChatHelper.SendSystemMessage(invoker, $"Despawned NPC {removedName} (guid {removedGuid}).");
        return true;
    }

    private static Npc? FindNearestNpc(Player invoker)
    {
        return invoker.Zone.Npcs
            .Where(IsDespawnable)
            .MinBy(npc => Vector4.DistanceSquared(invoker.Position, npc.Position));
    }

    private static bool IsDespawnable(Npc npc)
    {
        // Mounts are owned by players and collection nodes are managed by their pools,
        // so neither should be removed directly through this command.
        return npc is not Mount and not CollectionNode;
    }
}

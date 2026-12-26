using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;

using Sanctuary.Game.Pathing;
using Sanctuary.Game.Routines;
using Sanctuary.Game.Zones;

namespace Sanctuary.Game.Entities;

public interface IEntity : IEquatable<IEntity>, IDisposable
{
    ulong Guid { get; init; }

    Vector4 Position { get; }
    Quaternion Rotation { get; }

    bool Visible { get; set; }

    RoutineManager Routines { get; }

    ChaseSlots ChaseSlots { get; }

    #region Zone

    IZone Zone { get; }
    ZoneTile ZoneTile { get; }

    #endregion

    #region Visibility

    ConcurrentDictionary<ulong, Npc> VisibleNpcs { get; }
    ConcurrentDictionary<ulong, Player> VisiblePlayers { get; }

    #endregion

    #region Update

    void UpdatePosition(Vector4 position, Quaternion rotation);
    bool TeleportToZone(IZone zone, Vector4 position, Quaternion rotation);

    void UpdateEveryTick();
    void UpdateEverySecond();

    #endregion

    #region Events

    void OnInteract(Player player);

    void OnAddVisibleNpcs(params IEnumerable<Npc> npcs);
    void OnAddVisiblePlayers(params IEnumerable<Player> players);
    void OnRemoveVisibleNpcs(params IEnumerable<Npc> npcs);
    void OnRemoveVisiblePlayers(params IEnumerable<Player> players);

    #endregion
}
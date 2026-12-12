using System;
using System.Collections.Generic;
using HarmonyLib;
using PugMod;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

// Client: draw our markers as vanilla "player" dots (tinted by the owner) at the real mount position.

// MapMarkerCD is not replicated, so changing it locally is stable: the map then draws our marker with the
// player-marker prefab. The display position is computed here and applied when the map reads positions.
[WorldSystemFilter(WorldSystemFilterFlags.ClientSimulation)]
[UpdateInGroup(typeof(PresentationSystemGroup))]
public partial class MountMarkerClientSystem : SystemBase
{
    private EntityQuery _query, _mountQuery;

    protected override void OnCreate()
    {
        _query = GetEntityQuery(ComponentType.ReadWrite<MapMarkerCD>(), ComponentType.ReadOnly<MapMarkerCustomDataCD>(), ComponentType.ReadOnly<LocalTransform>());
        _mountQuery = GetEntityQuery(ComponentType.ReadOnly<MountCD>(), ComponentType.ReadOnly<ClaimedByPlayerGuidCD>(),
            ComponentType.ReadOnly<ObjectDataCD>(), ComponentType.ReadOnly<LocalTransform>());
    }

    protected override void OnUpdate()
    {
        MountMarkerClient.Hidden.Clear();
        MountMarkerClient.Display.Clear();
        using var ents = _query.ToEntityArray(Allocator.Temp);
        var markers = new List<Entity>();
        foreach (var e in ents)
        {
            if (EntityManager.GetComponentData<MapMarkerCustomDataCD>(e).variantIndex != MountMarkerShared.Magic) continue;
            var marker = EntityManager.GetComponentData<MapMarkerCD>(e);
            if (marker.mapMarkerType != MapMarkerType.Player)
            {
                marker.mapMarkerType = MapMarkerType.Player;
                EntityManager.SetComponentData(e, marker);
            }
            MountMarkerClient.Display[e] = MountMarkerShared.FromWire(EntityManager.GetComponentData<LocalTransform>(e).Position);
            markers.Add(e);
        }
        if (markers.Count == 0) return;

        // Mounts this client has loaded know their exact position: they override the server's marker.
        using var mounts = _mountQuery.ToEntityArray(Allocator.Temp);
        var pairs = new List<(float d2, int m, int k)>();
        for (int i = 0; i < mounts.Length; i++)
        {
            var mp = EntityManager.GetComponentData<LocalTransform>(mounts[i]).Position;
            MountMarkerShared.EncodeGuid(EntityManager.GetComponentData<ClaimedByPlayerGuidCD>(mounts[i]).playerGuid, out var lo, out var hi);
            int id = (int)EntityManager.GetComponentData<ObjectDataCD>(mounts[i]).objectID;
            for (int j = 0; j < markers.Count; j++)
            {
                if (!MountMarkerShared.TryDecodeName(EntityManager.GetComponentData<NameCD>(markers[j]).Value.ToString(), out var objectId, out _, out var kLo, out var kHi, out _)
                    || kLo != lo || kHi != hi || objectId != id) continue;
                var kp = MountMarkerClient.Display[markers[j]];
                var dx = mp.x - kp.x; var dz = mp.z - kp.z;
                pairs.Add((dx * dx + dz * dz, i, j));
            }
        }
        pairs.Sort((a, b) => a.d2.CompareTo(b.d2));
        var usedM = new HashSet<int>(); var usedK = new HashSet<int>();
        foreach (var (_, i, j) in pairs)
        {
            if (usedM.Contains(i) || usedK.Contains(j)) continue;
            usedM.Add(i); usedK.Add(j);
            MountMarkerClient.Display[markers[j]] = EntityManager.GetComponentData<LocalTransform>(mounts[i]).Position;
            // A ridden mount sits under its rider's own icon.
            if (EntityManager.HasComponent<ControlledByOtherEntityCD>(mounts[i])
                && EntityManager.GetComponentData<ControlledByOtherEntityCD>(mounts[i]).controlledByEntity != Entity.Null)
                MountMarkerClient.Hidden.Add(markers[j]);
        }
    }
}

internal static class MountMarkerClient
{
    internal static readonly Color OfflineOwnerColor = new Color(0.6f, 0.6f, 0.6f, 1f);
    // Per frame: markers not drawn (ridden mount) and where each of our markers is drawn.
    internal static readonly HashSet<Entity> Hidden = new HashSet<Entity>();
    internal static readonly Dictionary<Entity, float3> Display = new Dictionary<Entity, float3>();

    // The game's own localized texts: the item name term (as PlayerController.GetObjectName builds it, mod objects
    // included) and the mount command button texts.
    internal static TextAndFormatFields TypeText(int objectId)
    {
        var id = (ObjectID)objectId;
        var name = id.ToString();
        if (API.Authoring.ObjectProperties.TryGetPropertyString(id, "name", out var modName)) name = modName;
        return new TextAndFormatFields { text = "Items/" + name };
    }

    internal static TextAndFormatFields ModeText(int mode)
    {
        switch ((CommandedMountState)mode)
        {
            case CommandedMountState.Stay: return new TextAndFormatFields { text = "toggleMountStateStay" };
            case CommandedMountState.Follow: return new TextAndFormatFields { text = "toggleMountStateFollow" };
            default: return new TextAndFormatFields { text = "toggleMountStateOff" };
        }
    }

    internal static bool IsOurs(Entity entity, out EntityManager em)
    {
        em = default;
        var world = Manager.ecs?.ClientWorld;
        if (world == null || !world.IsCreated || entity == Entity.Null) return false;
        em = world.EntityManager;
        return em.Exists(entity) && em.HasComponent<MapMarkerCustomDataCD>(entity)
               && em.GetComponentData<MapMarkerCustomDataCD>(entity).variantIndex == MountMarkerShared.Magic;
    }

    // The controller whose PlayerGuidCD matches the guid stored in the marker, or null if that player is not here.
    internal static PlayerController FindOwner(Entity marker, EntityManager em)
    {
        if (!MountMarkerShared.TryDecodeName(em.GetComponentData<NameCD>(marker).Value.ToString(), out _, out _, out var ownerLo, out var ownerHi, out _)) return null;
        var players = Manager.main?.allPlayers;
        if (players == null) return null;
        foreach (var p in players)
        {
            if (p == null || !em.Exists(p.entity) || !em.HasComponent<PlayerGuidCD>(p.entity)) continue;
            MountMarkerShared.EncodeGuid(em.GetComponentData<PlayerGuidCD>(p.entity).Value, out var lo, out var hi);
            if (lo == ownerLo && hi == ownerHi) return p;
        }
        return null;
    }
}

// The map reads every marker position here: ours are moved from the far-away wire position to the real one.
[HarmonyPatch(typeof(MapUI), "UpdateMarkerEntityPositions")]
public static class MountMarkerPositionPatch
{
    [HarmonyPrefix]
    public static void Prefix(NativeArray<Entity> entities, NativeArray<LocalTransform> transforms)
    {
        try
        {
            if (MountMarkerClient.Display.Count == 0) return;
            for (int i = 0; i < entities.Length; i++)
            {
                if (!MountMarkerClient.Display.TryGetValue(entities[i], out var pos)) continue;
                var t = transforms[i];
                t.Position = pos;
                transforms[i] = t;
            }
        }
        catch (Exception) { }
    }
}

// Point the marker at its owner so the vanilla color code tints it (no owner: the game would use the local player's color).
[HarmonyPatch(typeof(MapMarkerUIElement), "LateUpdate")]
public static class MountMarkerOwnerPatch
{
    [HarmonyPrefix]
    public static void Prefix(MapMarkerUIElement __instance)
    {
        try
        {
            if (!MountMarkerClient.IsOurs(__instance.mapMarkerEntity, out var em)) return;
            __instance.player = MountMarkerClient.FindOwner(__instance.mapMarkerEntity, em);
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(MapMarkerUIElement), "GetHoverTitle")]
public static class MountMarkerTitlePatch
{
    [HarmonyPostfix]
    public static void Postfix(MapMarkerUIElement __instance, ref TextAndFormatFields __result)
    {
        try
        {
            if (!MountMarkerClient.IsOurs(__instance.mapMarkerEntity, out var em)) return;
            if (!MountMarkerShared.TryDecodeName(em.GetComponentData<NameCD>(__instance.mapMarkerEntity).Value.ToString(), out var objectId, out _, out _, out _, out var name)) return;
            __result = string.IsNullOrEmpty(name) ? MountMarkerClient.TypeText(objectId) : new TextAndFormatFields { text = name, dontLocalize = true };
        }
        catch (Exception) { }
    }
}

[HarmonyPatch(typeof(MapMarkerUIElement), "GetHoverDescription")]
public static class MountMarkerDescriptionPatch
{
    [HarmonyPostfix]
    public static void Postfix(MapMarkerUIElement __instance, ref List<TextAndFormatFields> __result)
    {
        try
        {
            if (!MountMarkerClient.IsOurs(__instance.mapMarkerEntity, out var em)) return;
            if (!MountMarkerShared.TryDecodeName(em.GetComponentData<NameCD>(__instance.mapMarkerEntity).Value.ToString(), out var objectId, out var mode, out _, out _, out var name)) return;
            // Unnamed mounts already show their type as the title.
            __result = new List<TextAndFormatFields>();
            if (!string.IsNullOrEmpty(name)) __result.Add(MountMarkerClient.TypeText(objectId));
            __result.Add(MountMarkerClient.ModeText(mode));
        }
        catch (Exception) { }
    }
}

// Switch our markers to the player type at creation, before the game picks the user-marker prefab.
[HarmonyPatch(typeof(MapUI), "TryCreateNewMarker")]
public static class MountMarkerCreatePatch
{
    [HarmonyPrefix]
    public static void Prefix(Entity entity, ref MapMarkerCD mapMarkerData)
    {
        try
        {
            if (MountMarkerClient.IsOurs(entity, out _)) mapMarkerData.mapMarkerType = MapMarkerType.Player;
        }
        catch (Exception) { }
    }
}

// Mount dots are drawn smaller than player dots, gray when the owner is offline, and not at all when hidden.
[HarmonyPatch(typeof(MapMarkerUIElement), "LateUpdate")]
public static class MountMarkerLookPatch
{
    private const float Scale = 0.7f;

    [HarmonyPostfix]
    public static void Postfix(MapMarkerUIElement __instance)
    {
        try
        {
            var entity = __instance.mapMarkerEntity;
            if (MountMarkerClient.Hidden.Contains(entity)) { __instance.transform.localScale = new Vector3(0f, 0f, 1f); return; }
            if (!MountMarkerClient.IsOurs(entity, out _)) return;
            __instance.transform.localScale = new Vector3(Scale, Scale, 1f);
            if (__instance.player != null) return;
            if (__instance.colorIcon != null) __instance.colorIcon.color = MountMarkerClient.OfflineOwnerColor;
            if (__instance.miniMapColorIcon != null) __instance.miniMapColorIcon.color = MountMarkerClient.OfflineOwnerColor;
        }
        catch (Exception) { }
    }
}

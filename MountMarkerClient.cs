using System;
using System.Collections.Generic;
using HarmonyLib;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

// Client: turn our markers into vanilla "player" markers (dot, tinted by the owner) and fix the tooltip.

// MapMarkerCD is not replicated, so changing it locally is stable: the map then draws our marker
// with the player-marker prefab instead of the user-marker one.
[WorldSystemFilter(WorldSystemFilterFlags.ClientSimulation)]
[UpdateInGroup(typeof(PresentationSystemGroup))]
public partial class MountMarkerClientSystem : SystemBase
{
    private EntityQuery _query;

    protected override void OnCreate()
    {
        Debug.Log(ShowMountsOnMapMod.Tag + "client system created");
        _query = GetEntityQuery(ComponentType.ReadWrite<MapMarkerCD>(), ComponentType.ReadOnly<MapMarkerCustomDataCD>());
    }

    protected override void OnUpdate()
    {
        using var ents = _query.ToEntityArray(Allocator.Temp);
        foreach (var e in ents)
        {
            if (EntityManager.GetComponentData<MapMarkerCustomDataCD>(e).variantIndex != MountMarkerShared.Magic) continue;
            var marker = EntityManager.GetComponentData<MapMarkerCD>(e);
            if (marker.mapMarkerType == MapMarkerType.Player) continue;
            marker.mapMarkerType = MapMarkerType.Player;
            EntityManager.SetComponentData(e, marker);
        }
    }
}

internal static class MountMarkerClient
{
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
        var addr = em.GetComponentData<MapMarkerCustomDataCD>(marker).iconAddress;
        var players = Manager.main?.allPlayers;
        if (players == null) return null;
        foreach (var p in players)
        {
            if (p == null || !em.Exists(p.entity) || !em.HasComponent<PlayerGuidCD>(p.entity)) continue;
            MountMarkerShared.EncodeGuid(em.GetComponentData<PlayerGuidCD>(p.entity).Value, out var lo, out var hi);
            if (lo == addr.lowBits && hi == addr.highBits) return p;
        }
        return null;
    }
}

// Point the marker at its owner so the vanilla color code tints it.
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
            if (!MountMarkerShared.TryDecodeName(em.GetComponentData<NameCD>(__instance.mapMarkerEntity).Value.ToString(), out var objectId, out _, out var name)) return;
            __result = new TextAndFormatFields { text = string.IsNullOrEmpty(name) ? MountMarkerShared.DisplayType(objectId) : name, dontLocalize = true };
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
            if (!MountMarkerShared.TryDecodeName(em.GetComponentData<NameCD>(__instance.mapMarkerEntity).Value.ToString(), out var objectId, out var mode, out _)) return;
            __result = new List<TextAndFormatFields>
            {
                new TextAndFormatFields { text = "Type: " + MountMarkerShared.DisplayType(objectId), dontLocalize = true },
                new TextAndFormatFields { text = "Mode: " + MountMarkerShared.DisplayMode(mode), dontLocalize = true }
            };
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

// Draw mount dots smaller than player dots so the two are easy to tell apart.
[HarmonyPatch(typeof(MapMarkerUIElement), "LateUpdate")]
public static class MountMarkerSizePatch
{
    private const float Scale = 0.7f;

    [HarmonyPostfix]
    public static void Postfix(MapMarkerUIElement __instance)
    {
        try
        {
            if (!MountMarkerClient.IsOurs(__instance.mapMarkerEntity, out _)) return;
            __instance.transform.localScale = new Vector3(Scale, Scale, 1f);
        }
        catch (Exception) { }
    }
}

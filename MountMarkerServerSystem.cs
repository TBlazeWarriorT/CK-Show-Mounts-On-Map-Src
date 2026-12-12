using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

// Keeps exactly one vanilla map-marker entity per claimed mount. The game saves and replicates
// markers at any distance, so a mount stays on the map after it is unloaded (last known position).
[WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
[UpdateInGroup(typeof(SimulationSystemGroup))]
public partial class MountMarkerServerSystem : PugSimulationSystemBase
{
    private const double TickSeconds = 0.25;
    private const float MatchRadiusSq = 30f * 30f;   // a marker this close to a same-owner/type mount is that mount's
    private const float PlayerNearSq = 40f * 40f;    // players this close load every mount, so a missing mount is really gone
    private const int StaleTicks = 120;              // ~30 s of being unmatched near a player before a marker is destroyed

    private struct MountInfo { public float3 Pos; public long Lo, Hi; public int ObjectId, Mode; public string Name; public bool Matched, Loaded; public Entity Entity; }
    private struct MarkerInfo { public Entity Entity; public float3 Pos; public long Lo, Hi; public int ObjectId, Mode; public string Text; public bool Matched; }
    private struct Pair { public int Mount, Marker; public float D2; }

    private EntityQuery _mountAnyQuery, _dbQuery, _mountQuery, _markerQuery, _playerQuery;
    private double _nextRun, _nextStatus;
    private readonly Dictionary<Entity, int> _unmatchedTicks = new Dictionary<Entity, int>();
    private bool _failedLogged;
    // Which marker belongs to which mount entity, to notice a mount being picked up or dying.
    private readonly Dictionary<Entity, Entity> _markerOfMount = new Dictionary<Entity, Entity>();

    protected override void OnCreate()
    {
        base.OnCreate();
        Debug.Log(ShowMountsOnMapMod.Tag + "server system created");
        _mountAnyQuery = GetEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<MountCD>() }, Options = EntityQueryOptions.IncludeDisabledEntities });
        _dbQuery = GetEntityQuery(ComponentType.ReadOnly<PugDatabase.DatabaseBankCD>());
        _mountQuery = GetEntityQuery(new EntityQueryDesc
        {
            All = new[]
            {
                ComponentType.ReadOnly<MountCD>(), ComponentType.ReadOnly<ClaimedByPlayerGuidCD>(),
                ComponentType.ReadOnly<LocalTransform>(), ComponentType.ReadOnly<ObjectDataCD>()
            },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        _markerQuery = GetEntityQuery(new EntityQueryDesc
        {
            All = new[]
            {
                ComponentType.ReadOnly<MapMarkerCustomDataCD>(), ComponentType.ReadOnly<NameCD>(),
                ComponentType.ReadOnly<LocalTransform>()
            },
            Options = EntityQueryOptions.IncludeDisabledEntities
        });
        _playerQuery = GetEntityQuery(ComponentType.ReadOnly<PlayerGhost>(), ComponentType.ReadOnly<LocalTransform>());
    }

    protected override void OnUpdate()
    {
        var now = UnityEngine.Time.realtimeSinceStartupAsDouble;
        if (now >= _nextRun)
        {
            _nextRun = now + TickSeconds;
            try { Reconcile(); }
            catch (Exception e)
            {
                if (!_failedLogged) { _failedLogged = true; Debug.Log(ShowMountsOnMapMod.Tag + "server reconcile failed: " + e); }
            }
        }
        base.OnUpdate();
    }

    private void Reconcile()
    {
        var em = EntityManager;
        var db = default(Unity.Entities.BlobAssetReference<PugDatabase.PugDatabaseBank>);
        bool dbReady = _dbQuery.CalculateEntityCount() == 1;
        if (dbReady) db = _dbQuery.GetSingleton<PugDatabase.DatabaseBankCD>().databaseBankBlob;
        if (UnityEngine.Time.realtimeSinceStartupAsDouble >= _nextStatus)
        {
            _nextStatus = UnityEngine.Time.realtimeSinceStartupAsDouble + 15;
            Debug.Log(ShowMountsOnMapMod.Tag + $"status: db={dbReady} mounts={_mountQuery.CalculateEntityCount()} markers={_markerQuery.CalculateEntityCount()} mountCDany={_mountAnyQuery.CalculateEntityCount()}");
        }
        if (!dbReady) return;

        var mounts = new List<MountInfo>();
        using (var ents = _mountQuery.ToEntityArray(Allocator.Temp))
        {
            foreach (var e in ents)
            {
                var guid = em.GetComponentData<ClaimedByPlayerGuidCD>(e).playerGuid;
                MountMarkerShared.EncodeGuid(guid, out var lo, out var hi);
                if (lo == 0 && hi == 0) continue;
                mounts.Add(new MountInfo
                {
                    Entity = e, Pos = em.GetComponentData<LocalTransform>(e).Position,
                    Lo = lo, Hi = hi, Loaded = !em.HasComponent<Disabled>(e),
                    ObjectId = (int)em.GetComponentData<ObjectDataCD>(e).objectID,
                    Mode = em.HasComponent<MountCommandStateCD>(e) ? (int)em.GetComponentData<MountCommandStateCD>(e).commandedMountState : 0,
                    Name = em.HasComponent<NameCD>(e) ? em.GetComponentData<NameCD>(e).Value.ToString() : ""
                });
            }
        }

        var markers = new List<MarkerInfo>();
        var legacy = new List<Entity>();
        using (var ents = _markerQuery.ToEntityArray(Allocator.Temp))
        {
            foreach (var e in ents)
            {
                var data = em.GetComponentData<MapMarkerCustomDataCD>(e);
                if (data.variantIndex == MountMarkerShared.LegacyMagic) { legacy.Add(e); continue; }
                if (data.variantIndex != MountMarkerShared.Magic) continue;
                var text = em.GetComponentData<NameCD>(e).Value.ToString();
                if (!MountMarkerShared.TryDecodeName(text, out var objectId, out var mode, out var lo, out var hi, out _)) continue;
                markers.Add(new MarkerInfo
                {
                    Entity = e, Pos = em.GetComponentData<LocalTransform>(e).Position,
                    Lo = lo, Hi = hi,
                    ObjectId = objectId, Mode = mode, Text = text
                });
            }
        }

        var players = new List<float3>();
        using (var pt = _playerQuery.ToComponentDataArray<LocalTransform>(Allocator.Temp))
            foreach (var t in pt) players.Add(t.Position);

        var ecb = CreateCommandBuffer();
        foreach (var e in legacy) ecb.DestroyEntity(e);
        if (legacy.Count > 0) Debug.Log(ShowMountsOnMapMod.Tag + $"removed {legacy.Count} old format markers");

        // A mount that vanishes next to a player was not unloaded: it was picked up, stored or died.
        var alive = new HashSet<Entity>();
        foreach (var m in mounts) alive.Add(m.Entity);
        var gone = new List<Entity>();
        foreach (var kv in _markerOfMount) if (!alive.Contains(kv.Key)) gone.Add(kv.Key);
        foreach (var mount in gone)
        {
            var marker = _markerOfMount[mount];
            _markerOfMount.Remove(mount);
            int j = markers.FindIndex(x => x.Entity == marker);
            if (j < 0 || !IsNear(players, markers[j].Pos)) continue;
            ecb.DestroyEntity(marker);
            Debug.Log(ShowMountsOnMapMod.Tag + $"removed marker of a {MountMarkerShared.DisplayType(markers[j].ObjectId)} that is gone");
            markers.RemoveAt(j);
        }

        // Greedy nearest-first matching (same owner and type). A loaded mount may claim a marker at any distance.
        var pairs = new List<Pair>();
        for (int i = 0; i < mounts.Count; i++)
            for (int j = 0; j < markers.Count; j++)
            {
                var m = mounts[i]; var k = markers[j];
                if (m.Lo != k.Lo || m.Hi != k.Hi || m.ObjectId != k.ObjectId) continue;
                var d2 = Dist2(m.Pos, k.Pos);
                if (d2 <= MatchRadiusSq || m.Loaded) pairs.Add(new Pair { Mount = i, Marker = j, D2 = d2 });
            }
        pairs.Sort((a, b) => a.D2.CompareTo(b.D2));
        foreach (var p in pairs)
        {
            var m = mounts[p.Mount]; var k = markers[p.Marker];
            if (m.Matched || k.Matched) continue;
            m.Matched = true; k.Matched = true;
            mounts[p.Mount] = m; markers[p.Marker] = k;
            _markerOfMount[m.Entity] = k.Entity;
            UpdateMarker(em, k, m);
        }

        // Mounts without a marker get one.
        var hasIcon = TryGetIcon(out var icon);
        for (int i = 0; i < mounts.Count; i++)
        {
            var m = mounts[i];
            if (m.Matched || !hasIcon) continue;
            var marker = EntityUtility.CreateEntity(ecb, m.Pos, ObjectID.MapMarker, 1, db, 0);
            ecb.SetComponent(marker, new MapMarkerCustomDataCD { iconAddress = icon, variantIndex = MountMarkerShared.Magic });
            ecb.SetComponent(marker, new NameCD { Value = MountMarkerShared.EncodeName(m.ObjectId, m.Mode, m.Lo, m.Hi, m.Name) });
            Debug.Log(ShowMountsOnMapMod.Tag + $"created marker for {MountMarkerShared.DisplayType(m.ObjectId)} at ({m.Pos.x:F0},{m.Pos.z:F0})");
        }

        // Markers without a mount: keep (mount is unloaded) unless a player is next to it and still no mount shows up.
        for (int j = 0; j < markers.Count; j++)
        {
            var k = markers[j];
            if (k.Matched) { _unmatchedTicks.Remove(k.Entity); continue; }
            if (!IsNear(players, k.Pos)) { _unmatchedTicks.Remove(k.Entity); continue; }
            _unmatchedTicks.TryGetValue(k.Entity, out var n);
            if (++n >= StaleTicks)
            {
                ecb.DestroyEntity(k.Entity);
                _unmatchedTicks.Remove(k.Entity);
                Debug.Log(ShowMountsOnMapMod.Tag + $"removed stale marker for {MountMarkerShared.DisplayType(k.ObjectId)}");
            }
            else _unmatchedTicks[k.Entity] = n;
        }
    }

    private void UpdateMarker(EntityManager em, MarkerInfo k, MountInfo m)
    {
        if (Dist2(m.Pos, k.Pos) > 0.0625f)
        {
            var t = em.GetComponentData<LocalTransform>(k.Entity);
            t.Position = m.Pos;
            em.SetComponentData(k.Entity, t);
        }
        var name = MountMarkerShared.EncodeName(m.ObjectId, m.Mode, m.Lo, m.Hi, m.Name);
        if (name.ToString() != k.Text) em.SetComponentData(k.Entity, new NameCD { Value = name });
    }

    // Any real marker icon: without the mod our markers then look like ordinary user markers.
    private static bool TryGetIcon(out DataBlockAddress address)
    {
        address = default;
        var blocks = ScriptableData.GetDataBlocks<MapMarkerIconDataBlock>();
        if (blocks == null || blocks.Count == 0) return false;
        address = ScriptableData.GetPersistentAddress(blocks[0]);
        return ScriptableData.TryGetDataBlock<MapMarkerIconDataBlock>(address, out _);
    }

    private static bool IsNear(List<float3> players, float3 pos)
    {
        foreach (var p in players) if (Dist2(p, pos) <= PlayerNearSq) return true;
        return false;
    }

    private static float Dist2(float3 a, float3 b)
    {
        var dx = a.x - b.x; var dz = a.z - b.z;
        return dx * dx + dz * dz;
    }
}

using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;

// Keeps one in-memory map marker per claimed mount. The truth is read from the game itself: live mounts (also
// far away and disabled) plus unloaded ones in the SerializeWorld, which holds the whole save. Nothing is saved.
[WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
[UpdateInGroup(typeof(SimulationSystemGroup))]
public partial class MountMarkerServerSystem : PugSimulationSystemBase
{
    private const double TickSeconds = 0.25;
    private const double UnloadedScanSeconds = 1;
    private const double FullRescanSeconds = 30;
    private const int GraceTicks = 8;            // ~2 s: a mount moving between the two worlds may be missing briefly
    private const float SameMountSq = 2f * 2f;   // an unloaded copy this close to a live mount is that mount

    private struct Mount { public float3 Pos; public long Lo, Hi; public int ObjectId, Mode; public string Name; }
    private struct Marker { public Entity Entity; public float3 Pos; public long Lo, Hi; public int ObjectId; public string Text; }
    private struct Pair { public int Mount, Marker; public float D2; }
    private sealed class ChunkScan { public int Start, Capacity, Count; public uint Version; public readonly List<Mount> Mounts = new List<Mount>(); }

    private EntityQuery _dbQuery, _liveQuery, _markerQuery, _prefabQuery, _swQuery, _unloadedQuery;
    private double _nextRun, _nextUnloadedScan, _nextFullRescan;
    private bool _failedLogged, _firstSyncDone;
    private (int, int) _lastCounts = (-1, -1);
    private HashSet<int> _mountIds;
    private readonly Dictionary<int, ChunkScan> _chunkScans = new Dictionary<int, ChunkScan>();
    private readonly List<Mount> _unloaded = new List<Mount>();
    private readonly Dictionary<Entity, int> _missingTicks = new Dictionary<Entity, int>();

    protected override void OnCreate()
    {
        base.OnCreate();
        _dbQuery = GetEntityQuery(ComponentType.ReadOnly<PugDatabase.DatabaseBankCD>());
        _liveQuery = GetEntityQuery(new EntityQueryDesc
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
        _prefabQuery = GetEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadOnly<MountCD>(), ComponentType.ReadOnly<ObjectDataCD>() },
            Options = EntityQueryOptions.IncludePrefab | EntityQueryOptions.IncludeDisabledEntities
        });
        _swQuery = GetEntityQuery(ComponentType.ReadOnly<SerializeWorldDataCD>());
        _unloadedQuery = GetEntityQuery(ComponentType.ReadOnly<UnloadedChunkCD>());
    }

    protected override void OnUpdate()
    {
        var now = UnityEngine.Time.realtimeSinceStartupAsDouble;
        if (now >= _nextRun)
        {
            _nextRun = now + TickSeconds;
            try { Reconcile(now); }
            catch (Exception e)
            {
                if (!_failedLogged) { _failedLogged = true; Debug.Log(ShowMountsOnMapMod.Tag + "server update failed: " + e); }
            }
        }
        base.OnUpdate();
    }

    private void Reconcile(double now)
    {
        if (_dbQuery.CalculateEntityCount() != 1) return;
        var db = _dbQuery.GetSingleton<PugDatabase.DatabaseBankCD>().databaseBankBlob;
        var em = EntityManager;
        var ecb = CreateCommandBuffer();

        var markers = ReadMarkers(em, ecb);
        var mounts = ReadLiveMounts(em);
        int liveCount = mounts.Count;
        if (now >= _nextUnloadedScan)
        {
            _nextUnloadedScan = now + UnloadedScanSeconds;
            ScanUnloaded(now);
        }
        foreach (var u in _unloaded)
            if (!IsLiveMount(mounts, liveCount, u)) mounts.Add(u);

        // Markers are never saved, so none should exist before our first sync.
        if (!_firstSyncDone && markers.Count > 0) Debug.Log(ShowMountsOnMapMod.Tag + $"WARNING: {markers.Count} markers were loaded from the save");
        _firstSyncDone = true;
        var counts = (liveCount, mounts.Count - liveCount);
        if (counts != _lastCounts) { _lastCounts = counts; Debug.Log(ShowMountsOnMapMod.Tag + $"tracking {mounts.Count} mounts ({liveCount} live, {counts.Item2} unloaded)"); }

        Sync(em, ecb, db, mounts, markers);
    }

    private List<Marker> ReadMarkers(EntityManager em, EntityCommandBuffer ecb)
    {
        var markers = new List<Marker>();
        using var ents = _markerQuery.ToEntityArray(Allocator.Temp);
        foreach (var e in ents)
        {
            if (em.GetComponentData<MapMarkerCustomDataCD>(e).variantIndex != MountMarkerShared.Magic) continue;
            var text = em.GetComponentData<NameCD>(e).Value.ToString();
            if (!MountMarkerShared.TryDecodeName(text, out var objectId, out _, out var lo, out var hi, out _)) { ecb.DestroyEntity(e); continue; }
            markers.Add(new Marker
            {
                Entity = e, Pos = MountMarkerShared.FromWire(em.GetComponentData<LocalTransform>(e).Position),
                Lo = lo, Hi = hi, ObjectId = objectId, Text = text
            });
        }
        return markers;
    }

    private List<Mount> ReadLiveMounts(EntityManager em)
    {
        var mounts = new List<Mount>();
        using var ents = _liveQuery.ToEntityArray(Allocator.Temp);
        foreach (var e in ents)
        {
            MountMarkerShared.EncodeGuid(em.GetComponentData<ClaimedByPlayerGuidCD>(e).playerGuid, out var lo, out var hi);
            if (lo == 0 && hi == 0) continue;
            mounts.Add(new Mount
            {
                Pos = em.GetComponentData<LocalTransform>(e).Position, Lo = lo, Hi = hi,
                ObjectId = (int)em.GetComponentData<ObjectDataCD>(e).objectID,
                Mode = em.HasComponent<MountCommandStateCD>(e) ? (int)em.GetComponentData<MountCommandStateCD>(e).commandedMountState : 0,
                Name = em.HasComponent<NameCD>(e) ? em.GetComponentData<NameCD>(e).Value.ToString() : ""
            });
        }
        return mounts;
    }

    // Unloaded mounts live in the SerializeWorld chunks that the main world marks with UnloadedChunkCD; the
    // SerializeWorld also keeps autosave copies of loaded chunks, which are ignored. Unchanged chunks are not rescanned.
    private void ScanUnloaded(double now)
    {
        if (_swQuery.CalculateEntityCount() != 1) { _chunkScans.Clear(); _unloaded.Clear(); return; }
        var sw = _swQuery.GetSingleton<SerializeWorldDataCD>();
        if (sw.State != SerializeWorldState.Idle) return;
        if (now >= _nextFullRescan) { _nextFullRescan = now + FullRescanSeconds; _chunkScans.Clear(); }

        var mountIds = MountIds();
        var sem = sw.entityManager;
        var seen = new HashSet<int>();
        using (var unloaded = _unloadedQuery.ToComponentDataArray<UnloadedChunkCD>(Allocator.Temp))
        {
            foreach (var u in unloaded)
            {
                int ci = u.ChunkListIndex;
                if (ci < 0 || ci >= sw.chunks.Length || !seen.Add(ci)) continue;
                var c = sw.chunks[ci];
                if (_chunkScans.TryGetValue(ci, out var scan) && scan.Start == c.StartIndex && scan.Capacity == c.Capacity
                    && scan.Count == c.Count && scan.Version == c.ChangeVersion) continue;
                if (scan == null) { scan = new ChunkScan(); _chunkScans[ci] = scan; }
                scan.Start = c.StartIndex; scan.Capacity = c.Capacity; scan.Count = c.Count; scan.Version = c.ChangeVersion;
                scan.Mounts.Clear();
                int end = math.min(c.StartIndex + c.Capacity, sw.serializedEntities.Length);
                for (int i = math.max(c.StartIndex, 0); i < end; i++)
                {
                    var e = sw.serializedEntities[i];
                    if (e == Entity.Null || !sem.Exists(e) || !sem.HasComponent<ClaimedByPlayerGuidSerializedCD>(e)
                        || !sem.HasComponent<ObjectDataSerializedCD>(e) || !sem.HasComponent<Translation>(e)) continue;
                    int id = (int)sem.GetComponentData<ObjectDataSerializedCD>(e).ObjectID;
                    if (mountIds != null ? !mountIds.Contains(id) : !sem.HasComponent<MountCommandStateSerialized>(e)) continue;
                    MountMarkerShared.EncodeGuid(sem.GetComponentData<ClaimedByPlayerGuidSerializedCD>(e).Value, out var lo, out var hi);
                    if (lo == 0 && hi == 0) continue;
                    scan.Mounts.Add(new Mount
                    {
                        Pos = sem.GetComponentData<Translation>(e).Value, Lo = lo, Hi = hi, ObjectId = id,
                        Mode = sem.HasComponent<MountCommandStateSerialized>(e) ? (int)sem.GetComponentData<MountCommandStateSerialized>(e).commandedMountState : 0,
                        Name = sem.HasComponent<NameSerializedCD>(e) ? sem.GetComponentData<NameSerializedCD>(e).Value.ToString() : ""
                    });
                }
            }
        }

        var loadedAgain = new List<int>();
        foreach (var ci in _chunkScans.Keys) if (!seen.Contains(ci)) loadedAgain.Add(ci);
        foreach (var ci in loadedAgain) _chunkScans.Remove(ci);
        _unloaded.Clear();
        foreach (var scan in _chunkScans.Values) _unloaded.AddRange(scan.Mounts);
    }

    // Object types whose prefab is a mount; null until prefabs are loaded (then the serialized mount state decides).
    private HashSet<int> MountIds()
    {
        if (_mountIds != null) return _mountIds;
        using var data = _prefabQuery.ToComponentDataArray<ObjectDataCD>(Allocator.Temp);
        if (data.Length == 0) return null;
        _mountIds = new HashSet<int>();
        foreach (var d in data) _mountIds.Add((int)d.objectID);
        return _mountIds;
    }

    private static bool IsLiveMount(List<Mount> mounts, int liveCount, Mount u)
    {
        for (int i = 0; i < liveCount; i++)
        {
            var m = mounts[i];
            if (m.Lo == u.Lo && m.Hi == u.Hi && m.ObjectId == u.ObjectId && Dist2(m.Pos, u.Pos) <= SameMountSq) return true;
        }
        return false;
    }

    // Every mount is known, so markers are paired nearest-first per owner and type; leftovers are created or removed.
    private void Sync(EntityManager em, EntityCommandBuffer ecb, BlobAssetReference<PugDatabase.PugDatabaseBank> db, List<Mount> mounts, List<Marker> markers)
    {
        var pairs = new List<Pair>();
        for (int i = 0; i < mounts.Count; i++)
            for (int j = 0; j < markers.Count; j++)
            {
                var m = mounts[i]; var k = markers[j];
                if (m.Lo == k.Lo && m.Hi == k.Hi && m.ObjectId == k.ObjectId)
                    pairs.Add(new Pair { Mount = i, Marker = j, D2 = Dist2(m.Pos, k.Pos) });
            }
        pairs.Sort((a, b) => a.D2.CompareTo(b.D2));
        var mountDone = new bool[mounts.Count];
        var markerDone = new bool[markers.Count];
        foreach (var p in pairs)
        {
            if (mountDone[p.Mount] || markerDone[p.Marker]) continue;
            mountDone[p.Mount] = markerDone[p.Marker] = true;
            UpdateMarker(em, markers[p.Marker], mounts[p.Mount]);
        }

        bool hasIcon = TryGetIcon(out var icon);
        for (int i = 0; i < mounts.Count; i++)
        {
            if (mountDone[i] || !hasIcon) continue;
            var m = mounts[i];
            var marker = EntityUtility.CreateEntity(ecb, MountMarkerShared.ToWire(m.Pos), ObjectID.MapMarker, 1, db, 0);
            ecb.SetComponent(marker, new MapMarkerCustomDataCD { iconAddress = icon, variantIndex = MountMarkerShared.Magic });
            ecb.SetComponent(marker, new NameCD { Value = MountMarkerShared.EncodeName(m.ObjectId, m.Mode, m.Lo, m.Hi, m.Name) });
            ecb.AddComponent<DontSerializeCD>(marker);
        }

        for (int j = 0; j < markers.Count; j++)
        {
            var e = markers[j].Entity;
            if (markerDone[j]) { _missingTicks.Remove(e); continue; }
            _missingTicks.TryGetValue(e, out var n);
            if (++n < GraceTicks) { _missingTicks[e] = n; continue; }
            _missingTicks.Remove(e);
            ecb.DestroyEntity(e);
        }
    }

    private static void UpdateMarker(EntityManager em, Marker k, Mount m)
    {
        if (Dist2(m.Pos, k.Pos) > 0.0025f)
        {
            var t = em.GetComponentData<LocalTransform>(k.Entity);
            t.Position = MountMarkerShared.ToWire(m.Pos);
            em.SetComponentData(k.Entity, t);
        }
        var name = MountMarkerShared.EncodeName(m.ObjectId, m.Mode, m.Lo, m.Hi, m.Name);
        if (name.ToString() != k.Text) em.SetComponentData(k.Entity, new NameCD { Value = name });
    }

    // Any real marker icon, so a client without the mod gets a well-formed marker (far off the map).
    private static bool TryGetIcon(out DataBlockAddress address)
    {
        address = default;
        var blocks = ScriptableData.GetDataBlocks<MapMarkerIconDataBlock>();
        if (blocks == null || blocks.Count == 0) return false;
        address = ScriptableData.GetPersistentAddress(blocks[0]);
        return ScriptableData.TryGetDataBlock<MapMarkerIconDataBlock>(address, out _);
    }

    private static float Dist2(float3 a, float3 b)
    {
        var dx = a.x - b.x; var dz = a.z - b.z;
        return dx * dx + dz * dz;
    }
}

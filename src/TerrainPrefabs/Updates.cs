using System;
using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    internal sealed class TerrainUpdateScheduler : MonoBehaviour
    {
        private static TerrainUpdateScheduler instance;
        private readonly List<TerrainPiece> pendingPieces = new List<TerrainPiece>();
        private readonly List<TerrainCollision> pendingCollisions = new List<TerrainCollision>();
        private readonly List<SculptTile> pendingSculpts = new List<SculptTile>();
        private readonly List<TerrainPiece> livePieces = new List<TerrainPiece>();
        private readonly List<TerrainPiece> liveWaterPieces = new List<TerrainPiece>();
        private readonly List<TerrainCollision> liveCollisions = new List<TerrainCollision>();
        private readonly List<SculptTile> liveSculpts = new List<SculptTile>();
        private int pieceCursor, waterCursor, collisionCursor, sculptCursor;
        private int pendingPieceCursor, pendingCollisionCursor, pendingSculptCursor;
        private readonly HashSet<TerrainPiece> registeredPieces = new HashSet<TerrainPiece>();
        private readonly HashSet<TerrainCollision> registeredCollisions = new HashSet<TerrainCollision>();
        private readonly HashSet<SculptTile> registeredSculpts = new HashSet<SculptTile>();
        private float pieceWork, waterWork, collisionWork, sculptWork;

        private const float GuideRadius = 26f;
        private const float GuideRadiusSquared = GuideRadius * GuideRadius;
        private const float GuidePeriod = 0.25f;
        private const float CellSize = 32f;
        private readonly Dictionary<long, List<TerrainPiece>> pieceCells =
            new Dictionary<long, List<TerrainPiece>>();
        private readonly Dictionary<TerrainPiece, long> indexedCells =
            new Dictionary<TerrainPiece, long>();
        private HashSet<TerrainPiece> nearbyPieces = new HashSet<TerrainPiece>();
        private HashSet<TerrainPiece> nextNearbyPieces = new HashSet<TerrainPiece>();
        private float nextGuideSweep;

        private const int MaxPendingPerFrame = 512;
        private const int MaxLivePerFrame = 1024;
        private const float PiecePeriod = 5.0f;
        private const float WaterPeriod = 1.0f;
        private const float CollisionPeriod = 5.0f;
        private const float SculptPollPeriod = 1.0f;

        private void Awake() { instance = this; }
        private void OnDestroy() { if (instance == this) instance = null; }

        internal static void Register(TerrainPiece p)
        {
            if (instance != null && p != null && instance.registeredPieces.Add(p))
                instance.pendingPieces.Add(p);
        }
        internal static void Register(TerrainCollision c)
        {
            if (instance != null && c != null && instance.registeredCollisions.Add(c))
                instance.pendingCollisions.Add(c);
        }
        internal static void Register(SculptTile s)
        {
            if (instance != null && s != null && instance.registeredSculpts.Add(s))
                instance.pendingSculpts.Add(s);
        }
        // A calibrated placed piece can cross a scheduler cell boundary.
        // Re-index it after committing the persistent ZDO position.
        internal static void NotifyPieceMoved(TerrainPiece piece)
        {
            if (instance != null && piece != null && instance.registeredPieces.Contains(piece))
                instance.IndexPiece(piece);
        }

        internal static void Unregister(TerrainPiece p)
        {
            if (instance == null) return;
            instance.registeredPieces.Remove(p);
            instance.pendingPieces.Remove(p);
            RemoveFromLive(instance.livePieces, p, ref instance.pieceCursor);
            RemoveFromLive(instance.liveWaterPieces, p, ref instance.waterCursor);
            instance.RemoveIndexedPiece(p);
            instance.nearbyPieces.Remove(p);
            instance.nextNearbyPieces.Remove(p);
        }
        internal static void Unregister(TerrainCollision c)
        {
            if (instance == null) return;
            instance.registeredCollisions.Remove(c);
            instance.pendingCollisions.Remove(c);
            RemoveFromLive(instance.liveCollisions, c, ref instance.collisionCursor);
        }
        internal static void Unregister(SculptTile s)
        {
            if (instance == null) return;
            instance.registeredSculpts.Remove(s);
            instance.pendingSculpts.Remove(s);
            RemoveFromLive(instance.liveSculpts, s, ref instance.sculptCursor);
        }

        private static void RemoveFromLive<T>(List<T> items, T item, ref int cursor)
        {
            int index = items.IndexOf(item);
            if (index < 0) return;
            items.RemoveAt(index);
            if (index < cursor) cursor--;
            if (cursor >= items.Count) cursor = 0;
        }

        private static void InitializePending<T>(List<T> pending, List<T> live,
            ref int cursor, Func<T, bool> tick, Action<T> onReady = null) where T : Component
        {
            int budget = Math.Min(MaxPendingPerFrame, pending.Count);
            for (int n = 0; n < budget && pending.Count > 0; n++)
            {
                if (cursor >= pending.Count) cursor = 0;
                T item = pending[cursor];
                if (item != null && (!item.gameObject.activeInHierarchy || !tick(item)))
                {
                    cursor++;
                    continue;
                }
                int last = pending.Count - 1;
                pending[cursor] = pending[last];
                pending.RemoveAt(last);
                if (item != null)
                {
                    if (onReady != null) onReady(item);
                    else live.Add(item);
                }
            }
        }

        private static void Poll<T>(List<T> items, ref int cursor, ref float work, float period,
            Action<T> tick) where T : Component
        {
            if (items.Count == 0) { cursor = 0; work = 0f; return; }
            work = Math.Min(items.Count,
                work + items.Count * Mathf.Min(Time.unscaledDeltaTime, 0.1f) / period);
            int steps = Mathf.Min(MaxLivePerFrame, (int)work);
            work -= steps;
            for (int n = 0; n < steps; n++)
            {
                if (cursor >= items.Count) cursor = 0;
                T item = items[cursor++];
                if (item != null && item.gameObject.activeInHierarchy) tick(item);
            }
        }

        private static long GetCellKey(Vector3 position)
        {
            int x = Mathf.FloorToInt(position.x / CellSize);
            int z = Mathf.FloorToInt(position.z / CellSize);
            return ((long)x << 32) | (uint)z;
        }

        private void IndexPiece(TerrainPiece piece)
        {
            if (piece == null) return;
            long key = GetCellKey(piece.transform.position);
            long oldKey;
            if (indexedCells.TryGetValue(piece, out oldKey))
            {
                if (oldKey == key) return;
                List<TerrainPiece> oldCell;
                if (pieceCells.TryGetValue(oldKey, out oldCell))
                {
                    oldCell.Remove(piece);
                    if (oldCell.Count == 0) pieceCells.Remove(oldKey);
                }
            }
            List<TerrainPiece> cell;
            if (!pieceCells.TryGetValue(key, out cell))
            {
                cell = new List<TerrainPiece>();
                pieceCells.Add(key, cell);
            }
            cell.Add(piece);
            indexedCells[piece] = key;
        }

        private void RemoveIndexedPiece(TerrainPiece piece)
        {
            long key;
            if (!indexedCells.TryGetValue(piece, out key)) return;
            indexedCells.Remove(piece);
            List<TerrainPiece> cell;
            if (pieceCells.TryGetValue(key, out cell))
            {
                cell.Remove(piece);
                if (cell.Count == 0) pieceCells.Remove(key);
            }
        }

        private void RefreshNearbyGuides()
        {
            if (Time.time < nextGuideSweep) return;
            nextGuideSweep = Time.time + GuidePeriod;
            Player player = Player.m_localPlayer;
            if (player == null || !TerrainPiece.IsHammerEquipped())
            {
                // The editor outline is not visible without a hammer. Hide
                // any existing nearby outlines once, then skip cell scanning.
                foreach (TerrainPiece p in nearbyPieces)
                    if (p != null) p.ScheduledNearbyGuideUpdate();
                nearbyPieces.Clear();
                nextNearbyPieces.Clear();
                return;
            }
            Vector3 playerPosition = player.transform.position;
            nextNearbyPieces.Clear();
            int minX = Mathf.FloorToInt((playerPosition.x - GuideRadius) / CellSize);
            int maxX = Mathf.FloorToInt((playerPosition.x + GuideRadius) / CellSize);
            int minZ = Mathf.FloorToInt((playerPosition.z - GuideRadius) / CellSize);
            int maxZ = Mathf.FloorToInt((playerPosition.z + GuideRadius) / CellSize);

            for (int x = minX; x <= maxX; x++)
            for (int z = minZ; z <= maxZ; z++)
            {
                List<TerrainPiece> cell;
                if (!pieceCells.TryGetValue(((long)x << 32) | (uint)z, out cell)) continue;
                for (int i = 0; i < cell.Count; i++)
                {
                    TerrainPiece p = cell[i];
                    if (p == null || !p.gameObject.activeInHierarchy) continue;
                    if ((p.transform.position - playerPosition).sqrMagnitude >= GuideRadiusSquared) continue;
                    nextNearbyPieces.Add(p);
                    p.ScheduledNearbyGuideUpdate();
                    p.ScheduledLateUpdate();
                }
            }
            foreach (TerrainPiece p in nearbyPieces)
                if (p != null && !nextNearbyPieces.Contains(p))
                    p.ScheduledNearbyGuideUpdate();

            HashSet<TerrainPiece> previous = nearbyPieces;
            nearbyPieces = nextNearbyPieces;
            nextNearbyPieces = previous;
        }

        private void Update()
        {
            InitializePending(pendingPieces, livePieces, ref pendingPieceCursor, p =>
            {
                p.ScheduledUpdate();
                return p.SculptReady;
            }, p =>
            {
                if (p.NeedsFrequentVisualMaintenance) liveWaterPieces.Add(p);
                else livePieces.Add(p);
                IndexPiece(p);
            });
            InitializePending(pendingCollisions, liveCollisions, ref pendingCollisionCursor, c =>
            {
                c.ScheduledUpdate();
                return c.IsInitialized;
            });
            InitializePending(pendingSculpts, liveSculpts, ref pendingSculptCursor, s =>
            {
                s.ScheduledUpdate();
                return s.IsInitialized;
            });
            Poll(livePieces, ref pieceCursor, ref pieceWork, PiecePeriod, p =>
            {
                p.ScheduledUpdate();
                p.ScheduledLateUpdate();
                IndexPiece(p);
            });
            Poll(liveWaterPieces, ref waterCursor, ref waterWork, WaterPeriod, p =>
            {
                p.ScheduledUpdate();
                p.ScheduledLateUpdate();
                IndexPiece(p);
            });
            RefreshNearbyGuides();
            Poll(liveCollisions, ref collisionCursor, ref collisionWork, CollisionPeriod,
                c => c.ScheduledLateUpdate());
            Poll(liveSculpts, ref sculptCursor, ref sculptWork, SculptPollPeriod,
                s => s.ScheduledUpdate());
        }
    }
}

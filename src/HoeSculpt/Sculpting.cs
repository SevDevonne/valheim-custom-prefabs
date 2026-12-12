using System;
using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    public sealed partial class SculptTile : MonoBehaviour
    {
        public static bool ApplyHoeOperation(SculptTile target, Vector3 centre, TerrainOp op)
        {
            if (target == null || !target.initialized || op == null) return false;
            var settings = op.m_settings;
            if (!settings.m_level && !settings.m_raise && !settings.m_smooth) return false;
            float radius = Mathf.Max(settings.m_level ? settings.m_levelRadius : 0f,
                settings.m_raise ? settings.m_raiseRadius : 0f,
                settings.m_smooth ? settings.m_smoothRadius : 0f);
            radius = Mathf.Clamp(radius, 0.1f, 12f);
            var nearby = new List<SculptTile>();
            foreach (var tile in liveTiles)
                if (tile != null && tile.gameObject.activeInHierarchy &&
                    tile.initialized && tile.terrain != null && tile.terrain.SculptReady &&
                    tile.netView != null && tile.netView.IsValid() && tile.netView.GetZDO() != null &&
                    Vector2.Distance(new Vector2(tile.transform.position.x, tile.transform.position.z),
                        new Vector2(centre.x, centre.z)) < radius + tile.terrain.footprint + 1f)
                    nearby.Add(tile);
            var connected = new List<SculptTile> { target };
            var connectedSet = new HashSet<SculptTile> { target };
            for (int i = 0; i < connected.Count; i++)
                foreach (SculptTile candidate in nearby)
                    if (!connectedSet.Contains(candidate) &&
                        connected[i].CompatibleNeighbour(candidate))
                    {
                        connectedSet.Add(candidate);
                        connected.Add(candidate);
                    }
            var grouped = new Dictionary<long, List<GridPoint>>();
            foreach (var tile in connected)
                for (int idx = 0; idx < tile.VertexCount; idx++)
                {
                    Vector3 pos = tile.GetWorldVertex(idx);
                    float dx = pos.x - centre.x, dz = pos.z - centre.z;
                    if (settings.m_square ? Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz)) > radius : dx * dx + dz * dz > radius * radius)
                        continue;
                    long key = SculptColumnKey(tile, idx, connected);
                    List<GridPoint> group;
                    if (!grouped.TryGetValue(key, out group)) grouped[key] = group = new List<GridPoint>();
                    group.Add(new GridPoint { tile = tile, index = idx, world = pos,
                        referenceHeight = tile.BaseNominalHeight(idx) });
                }
            var changed = new HashSet<SculptTile>();
            foreach (var group in SplitHeightLayers(grouped))
            {
                Vector3 pos = GroupPosition(group);
                float oldY = GroupNominalHeight(group);
                float dist = Vector2.Distance(new Vector2(pos.x, pos.z), new Vector2(centre.x, centre.z));
                float wanted = oldY;
                if (settings.m_level && dist <= settings.m_levelRadius)
                    wanted = centre.y - target.terrain.renderOffsetY + settings.m_levelOffset;
                if (settings.m_raise && dist <= settings.m_raiseRadius)
                {
                    float t = settings.m_square ? 1f : Mathf.Clamp01(1f - dist / Mathf.Max(0.01f, settings.m_raiseRadius));
                    wanted += settings.m_raiseDelta * Mathf.Pow(t, Mathf.Max(0.01f, settings.m_raisePower));
                }
                if (settings.m_smooth && dist <= settings.m_smoothRadius)
                {
                    float t = settings.m_square ? 1f : Mathf.Clamp01(1f - dist / Mathf.Max(0.01f, settings.m_smoothRadius));
                    wanted = Mathf.Lerp(wanted,
                        centre.y - target.terrain.renderOffsetY + settings.m_levelOffset,
                        Mathf.Pow(t, Mathf.Max(0.01f, settings.m_smoothPower)));
                }
                foreach (var point in group)
                {
                    var tile = point.tile;
                    // Retain the wall/floor junction's existing Y separation.
                    float vertexWorldY = point.world.y + (wanted - oldY);
                    Vector3 local = tile.terrain.SculptTransform.InverseTransformPoint(
                        new Vector3(point.world.x, vertexWorldY, point.world.z));
                    float height = tile.IsRotatedWaterWall
                        ? vertexWorldY - tile.GetBaseWorldVertex(point.index).y
                        : local.y;
                    tile.heights[point.index] = Mathf.Clamp(height,
                        tile.baseHeights[point.index] - 1.5f,
                        tile.baseHeights[point.index] + 2.5f);
                    changed.Add(tile);
                }
            }
            CommitChanges(changed);
            return changed.Count != 0;
        }

        private static void CommitChanges(HashSet<SculptTile> changed)
        {
            foreach (var tile in changed)
            {
                tile.netView.ClaimOwnership();
                string encoded = tile.Encode();
                tile.netView.GetZDO().Set(DataKey, encoded);
                tile.lastData = encoded;
                tile.ApplyMesh();
            }
            if (changed.Count > 0) RefreshSharedSeamNormals();
        }

        internal static void RefreshSharedSeamNormals()
        {
            var tiles = new List<SculptTile>();
            foreach (var tile in liveTiles)
                if (tile != null && tile.gameObject.activeInHierarchy &&
                    tile.initialized && tile.terrain != null && tile.terrain.SculptReady &&
                    tile.boundary != null && tile.boundary.Count > 0)
                    tiles.Add(tile);
            if (tiles.Count < 2) { RefreshRenderSeamEdges(tiles); return; }

            var groups = new Dictionary<long, List<GridPoint>>();
            foreach (var tile in tiles)
                foreach (int index in tile.boundary)
                {
                    Vector3 p = tile.GetWorldVertex(index);
                    long key = VertexKey(p);
                    List<GridPoint> group;
                    if (!groups.TryGetValue(key, out group))
                        groups[key] = group = new List<GridPoint>();
                    group.Add(new GridPoint { tile = tile, index = index, world = p });
                }

            var sourceNormals = new Dictionary<SculptTile, Vector3[]>();
            var altered = new Dictionary<SculptTile, Vector3[]>();
            foreach (var pair in groups)
            {
                List<GridPoint> group = pair.Value;
                if (group.Count < 2) continue;
                bool joinsDifferentTiles = false;
                for (int n = 1; n < group.Count; n++)
                    if (group[n].tile != group[0].tile) { joinsDifferentTiles = true; break; }
                if (!joinsDifferentTiles) continue;
                float minY = float.MaxValue, maxY = float.MinValue;
                foreach (var pt in group)
                {
                    float nominalY = pt.world.y - pt.tile.terrain.renderOffsetY;
                    minY = Mathf.Min(minY, nominalY);
                    maxY = Mathf.Max(maxY, nominalY);
                }
                if (maxY - minY > 0.015f) continue;

                Vector3 sum = Vector3.zero;
                foreach (var pt in group)
                {
                    Vector3[] normals;
                    if (!sourceNormals.TryGetValue(pt.tile, out normals))
                    {
                        normals = pt.tile.terrain.SculptMesh.normals;
                        sourceNormals.Add(pt.tile, normals);
                    }
                    if (pt.index >= normals.Length) continue;
                    sum += pt.tile.sculptFrame.TransformDirection(normals[pt.index]);
                }
                if (sum.sqrMagnitude < 0.00001f) continue;
                Vector3 average = sum.normalized;
                bool compatible = true;
                foreach (var pt in group)
                {
                    Vector3[] original;
                    if (!sourceNormals.TryGetValue(pt.tile, out original) ||
                        pt.index >= original.Length) continue;
                    Vector3 n = pt.tile.sculptFrame.TransformDirection(original[pt.index]).normalized;
                    if (Vector3.Dot(n, average) < 0.80f) { compatible = false; break; }
                }
                if (!compatible) continue;
                foreach (var pt in group)
                {
                    Vector3[] normals;
                    if (!altered.TryGetValue(pt.tile, out normals))
                    {
                        Vector3[] original;
                        if (!sourceNormals.TryGetValue(pt.tile, out original))
                        {
                            original = pt.tile.terrain.SculptMesh.normals;
                            sourceNormals.Add(pt.tile, original);
                        }
                        normals = (Vector3[])original.Clone();
                        altered.Add(pt.tile, normals);
                    }
                    normals[pt.index] = pt.tile.sculptFrame.InverseTransformDirection(average).normalized;
                }
            }
            // Adjacent boundary normals are shared only when their source orientations are compatible (the gate above rejects sharp corners).
            foreach (var pair in altered)
            {
                // Floor normals are now smoothed exclusively on the display mesh by RefreshRenderSeamEdges().
                if (!pair.Key.terrain.IsVerticalWall) continue;
                pair.Key.terrain.SculptMesh.normals = pair.Value;
                pair.Key.terrain.UpdateWall();
                pair.Key.terrain.RefreshTerrainShell();
            }
            RefreshRenderSeamEdges(tiles);
        }
    }
}

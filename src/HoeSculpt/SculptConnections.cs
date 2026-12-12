using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    public sealed partial class SculptTile : MonoBehaviour
    {
        private struct GridPoint
        {
            public SculptTile tile;
            public int index;
            public Vector3 world;
            public float referenceHeight;
        }

        private static long CellKey(int x, int z)
        {
            return ((long)x << 32) | (uint)z;
        }

        private static long VertexKey(Vector3 world)
        {
            long x = (long)Math.Round(world.x * 1000.0);
            long z = (long)Math.Round(world.z * 1000.0);
            return (x << 32) ^ (z & 0xffffffffL);
        }

        private static float NominalHeight(GridPoint point) =>
            point.tile.terrain.NominalWorldHeight(point.world.y);

        private static Vector3 GroupPosition(List<GridPoint> points)
        {
            foreach (GridPoint point in points)
                if (!point.tile.terrain.IsVerticalWall) return point.world;
            return points[0].world;
        }

        private static float GroupNominalHeight(List<GridPoint> points)
        {
            bool hasFloor = false;
            foreach (GridPoint point in points)
                if (!point.tile.terrain.IsVerticalWall) { hasFloor = true; break; }
            float total = 0f;
            int count = 0;
            foreach (GridPoint point in points)
            {
                if (hasFloor && point.tile.terrain.IsVerticalWall) continue;
                total += NominalHeight(point);
                count++;
            }
            return total / count;
        }

        private static List<List<GridPoint>> SplitHeightLayers(Dictionary<long, List<GridPoint>> columns)
        {
            var layers = new List<List<GridPoint>>();
            foreach (List<GridPoint> column in columns.Values)
            {
                column.Sort((a, b) => a.referenceHeight.CompareTo(b.referenceHeight));
                bool hasWall = false;
                foreach (GridPoint point in column)
                    if (point.tile.terrain.IsVerticalWall) { hasWall = true; break; }
                float tolerance = hasWall ? 0.35f : 0.20f;
                List<GridPoint> layer = null;
                float previousHeight = 0f;
                foreach (GridPoint point in column)
                {
                    float height = point.referenceHeight;
                    if (layer == null || height - previousHeight > tolerance)
                    {
                        layer = new List<GridPoint>();
                        layers.Add(layer);
                    }
                    layer.Add(point);
                    previousHeight = height;
                }
            }
            return layers;
        }

        private bool IsRotatedWaterWall => terrain != null && terrain.mode == "water" &&
            terrain.IsVerticalWall && terrain.geometry == "wall90";

        private Vector3 LocalSculptVertex(int index)
        {
            Vector3 local = baseVertices[index];
            if (IsRotatedWaterWall)
                return local + wallVerticalLocal * (heights[index] - baseHeights[index]);
            float delta = heights[index] - baseHeights[index];
            local.y = heights[index];
            if (terrain.IsVerticalWall && terrain.mode == "terrain" &&
                Mathf.Abs(wallVerticalLocal.y) > 0.0001f)
            {
                float ratio = delta / wallVerticalLocal.y;
                local.x += wallVerticalLocal.x * ratio;
                local.z += wallVerticalLocal.z * ratio;
            }
            return local;
        }

        private Vector3 GetWorldVertex(int index) =>
            sculptFrame.TransformPoint(LocalSculptVertex(index));

        private Vector3 GetBaseWorldVertex(int index) =>
            sculptFrame.TransformPoint(baseVertices[index]);

        private float BaseNominalHeight(int index) =>
            terrain.NominalWorldHeight(GetBaseWorldVertex(index).y);

        private static bool TryMatchWallRim(SculptTile wall, int wallIndex,
            SculptTile floor, out int floorIndex)
        {
            floorIndex = -1;
            if (!wall.terrain.IsVerticalWall || floor.terrain.IsVerticalWall ||
                (wall.terrain.mode != "terrain" && wall.terrain.mode != "water") ||
                (floor.terrain.mode != "terrain" && floor.terrain.mode != "water")) return false;
            Vector3 rim = wall.GetBaseWorldVertex(wallIndex);
            // The straight Water wall is a rotated grid, not a two-rim shell.
            // Only its lowest row can join a floor. The old 0.35 m window
            // also matched the next grid row, pulling interior vertices into
            // floor sculpt groups and over-deforming the Water wall.
            if (wall.IsRotatedWaterWall)
            {
                float bottom = float.PositiveInfinity;
                foreach (int i in wall.boundary)
                    bottom = Mathf.Min(bottom, wall.GetBaseWorldVertex(i).y);
                if (rim.y > bottom + 0.025f) return false;
            }
            float rimHeight = wall.terrain.NominalWorldHeight(rim.y);
            const float maxHorizontal = 0.16f;
            float maxHeight = wall.IsRotatedWaterWall ? 0.075f : 0.35f;
            float closest = maxHorizontal * maxHorizontal;
            foreach (int index in floor.boundary)
            {
                Vector3 edge = floor.GetBaseWorldVertex(index);
                float dx = rim.x - edge.x, dz = rim.z - edge.z;
                float distance = dx * dx + dz * dz;
                if (distance > closest ||
                    Mathf.Abs(rimHeight - (floor.terrain.NominalWorldHeight(edge.y))) > maxHeight)
                    continue;
                closest = distance;
                floorIndex = index;
            }
            return floorIndex >= 0;
        }

        private static bool WallTouchesFloor(SculptTile wall, SculptTile floor)
        {
            Vector3 first = Vector3.zero;
            bool foundFirst = false;
            foreach (int wallIndex in wall.boundary)
            {
                int floorIndex;
                if (!TryMatchWallRim(wall, wallIndex, floor, out floorIndex)) continue;
                Vector3 edge = floor.GetBaseWorldVertex(floorIndex);
                if (!foundFirst) { first = edge; foundFirst = true; }
                else
                {
                    float dx = edge.x - first.x, dz = edge.z - first.z;
                    if (dx * dx + dz * dz > 0.04f) return true;
                }
            }
            return false;
        }

        // Logical wall front/rear faces are 0.10 m apart. Match adjoining wall
        // columns by their original rim positions, not by exact millimetre keys.
        // Heights are separated later by SplitHeightLayers, so upper and lower
        // wall vertices remain independent.
        private static long SculptColumnKey(SculptTile tile, int index,
            List<SculptTile> connected)
        {
            Vector3 origin = tile.GetBaseWorldVertex(index);
            if (tile.terrain.IsVerticalWall &&
                (tile.terrain.mode == "terrain" || tile.terrain.mode == "water"))
            {
                foreach (SculptTile floor in connected)
                {
                    int floorIndex;
                    if (floor != tile && floor.boundary != null &&
                        TryMatchWallRim(tile, index, floor, out floorIndex))
                        return VertexKey(floor.GetBaseWorldVertex(floorIndex));
                }

                // Canonicalize neighbouring wall rims (including the two faces
                // of the same 0.10 m wall) to a common original column key.
                // Never join unrelated heights solely because X/Z is close.
                long best = VertexKey(origin);
                float referenceHeight = tile.BaseNominalHeight(index);
                const float maxHorizontalSq = 0.115f * 0.115f;
                foreach (SculptTile neighbour in connected)
                {
                    if (!neighbour.terrain.IsVerticalWall || neighbour.boundary == null)
                        continue;
                    foreach (int otherIndex in neighbour.boundary)
                    {
                        Vector3 other = neighbour.GetBaseWorldVertex(otherIndex);
                        float dx = origin.x - other.x, dz = origin.z - other.z;
                        if (dx * dx + dz * dz > maxHorizontalSq ||
                            Mathf.Abs(referenceHeight - neighbour.BaseNominalHeight(otherIndex)) > 0.08f)
                            continue;
                        long candidate = VertexKey(other);
                        if (candidate < best) best = candidate;
                    }
                }
                return best;
            }
            return VertexKey(origin);
        }

        private bool CompatibleNeighbour(SculptTile other)
        {
            if (other == null || other == this || !other.initialized ||
                !other.terrain.SculptReady || boundary == null || other.boundary == null) return false;
            if (terrain.IsVerticalWall ^ other.terrain.IsVerticalWall)
                return terrain.IsVerticalWall
                    ? WallTouchesFloor(this, other) : WallTouchesFloor(other, this);
            int matching = 0;
            foreach (int a in boundary)
            {
                Vector3 va = GetBaseWorldVertex(a);
                foreach (int b in other.boundary)
                {
                    Vector3 vb = other.GetBaseWorldVertex(b);
                    float horizontalTolerance = (terrain.IsVerticalWall && other.terrain.IsVerticalWall)
                        ? 0.115f * 0.115f : 0.000004f;
                    if ((new Vector2(va.x - vb.x, va.z - vb.z)).sqrMagnitude > horizontalTolerance) continue;
                    float nominalA = terrain.NominalWorldHeight(va.y);
                    float nominalB = other.terrain.NominalWorldHeight(vb.y);
                    if (Mathf.Abs(nominalA - nominalB) > 0.20f) continue;
                    if (++matching >= 2) return true;
                }
            }
            return false;
        }

        public static void SculptConnected(SculptTile target, Vector3 centre, float delta)
        {
            SculptConnected(target, centre, Mathf.Abs(delta), 0.9f,
                delta >= 0f ? SculptMode.Raise : SculptMode.Lower);
        }

        internal static bool SculptConnected(SculptTile target, Vector3 centre,
            float strength, float radius, SculptMode mode)
        {
            if (target == null || !target.initialized || !target.terrain.SculptReady) return false;
            radius = Mathf.Clamp(radius, 0.5f, 8f);
            strength = Mathf.Clamp(strength, 0.01f, 1f);
            var nearby = new List<SculptTile>();
            foreach (var tile in liveTiles)
            {
                if (tile == null || !tile.gameObject.activeInHierarchy ||
                    !tile.initialized || !tile.terrain.SculptReady || tile.netView == null ||
                    !tile.netView.IsValid() || tile.netView.GetZDO() == null) continue;
                float range = radius + tile.terrain.footprint + 1f;
                if ((new Vector2(tile.transform.position.x - centre.x,
                                 tile.transform.position.z - centre.z)).sqrMagnitude > range * range) continue;
                nearby.Add(tile);
            }
            var connected = new List<SculptTile> { target };
            for (int i = 0; i < connected.Count; i++)
                foreach (var candidate in nearby)
                    if (!connected.Contains(candidate) && connected[i].CompatibleNeighbour(candidate))
                        connected.Add(candidate);

            var grouped = new Dictionary<long, List<GridPoint>>();
            foreach (var tile in connected)
                for (int index = 0; index < tile.VertexCount; index++)
                {
                    Vector3 world = tile.GetWorldVertex(index);
                    if ((new Vector2(world.x - centre.x, world.z - centre.z)).sqrMagnitude > radius * radius)
                        continue;
                    long key = SculptColumnKey(tile, index, connected);
                    List<GridPoint> points;
                    if (!grouped.TryGetValue(key, out points))
                        grouped[key] = points = new List<GridPoint>();
                    points.Add(new GridPoint { tile = tile, index = index, world = world,
                        referenceHeight = tile.BaseNominalHeight(index) });
                }

            List<List<GridPoint>> layers = SplitHeightLayers(grouped);
            Dictionary<long, List<List<GridPoint>>> smoothCells = null;
            if (mode == SculptMode.Smooth)
            {
                smoothCells = new Dictionary<long, List<List<GridPoint>>>();
                foreach (var group in layers)
                {
                    Vector3 p = GroupPosition(group);
                    long cell = CellKey(Mathf.FloorToInt(p.x / 0.64f),
                                        Mathf.FloorToInt(p.z / 0.64f));
                    List<List<GridPoint>> bucket;
                    if (!smoothCells.TryGetValue(cell, out bucket))
                        smoothCells.Add(cell, bucket = new List<List<GridPoint>>());
                    bucket.Add(group);
                }
            }

            var modified = new HashSet<SculptTile>();
            foreach (var points in layers)
            {
                if (points.Count == 0) continue;
                Vector3 pos = GroupPosition(points);
                float distance = Vector2.Distance(new Vector2(pos.x, pos.z),
                                                  new Vector2(centre.x, centre.z));
                float weight = Mathf.Clamp01(1f - distance / radius);
                weight = weight * weight * (3f - 2f * weight);
                float baseline = GroupNominalHeight(points);
                float desiredY;
                if (mode == SculptMode.Smooth)
                {
                    float sum = 0f;
                    int count = 0;
                    int cellX = Mathf.FloorToInt(pos.x / 0.64f);
                    int cellZ = Mathf.FloorToInt(pos.z / 0.64f);
                    for (int x = cellX - 1; x <= cellX + 1; x++)
                    for (int z = cellZ - 1; z <= cellZ + 1; z++)
                    {
                        List<List<GridPoint>> bucket;
                        if (!smoothCells.TryGetValue(CellKey(x, z), out bucket)) continue;
                        foreach (var nearbyGroup in bucket)
                        {
                            Vector3 sample = GroupPosition(nearbyGroup);
                            float dx = sample.x - pos.x, dz = sample.z - pos.z;
                            if (dx * dx + dz * dz > 0.40f ||
                                Mathf.Abs(GroupNominalHeight(nearbyGroup) - baseline) > 0.75f)
                                continue;
                            sum += GroupNominalHeight(nearbyGroup);
                            count++;
                        }
                    }
                    float average = count > 0 ? sum / count : baseline;
                    desiredY = Mathf.Lerp(baseline, average,
                        weight * Mathf.Clamp01(strength / 0.25f));
                }
                else
                    desiredY = baseline + (mode == SculptMode.Lower ? -1f : 1f) * strength * weight;
                foreach (var point in points)
                {
                    var tile = point.tile;
                    // Apply the group's change, not one absolute Y to every
                    // connected wall/floor vertex. Preserve their original
                    // vertical separation (including Mountain render offsets).
                    float vertexWorldY = point.world.y + (desiredY - baseline);
                    Vector3 local = tile.terrain.SculptTransform.InverseTransformPoint(
                        new Vector3(point.world.x, vertexWorldY, point.world.z));
                    float height = tile.IsRotatedWaterWall
                        ? vertexWorldY - tile.GetBaseWorldVertex(point.index).y
                        : local.y;
                    tile.heights[point.index] = Mathf.Clamp(height,
                        tile.baseHeights[point.index] - 1.5f,
                        tile.baseHeights[point.index] + 2.5f);
                    modified.Add(tile);
                }
            }
            CommitChanges(modified);
            return modified.Count > 0;
        }

    }
}

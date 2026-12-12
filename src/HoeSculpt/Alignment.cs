using System;
using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    public sealed partial class SculptTile : MonoBehaviour
    {
        private static float LegacyBlendHeightOffset(SculptTile tile)
        {
            TerrainMaterialProfile profile = tile.terrain.MaterialProfile;
            return profile != null && profile.Biome == 4 && !tile.terrain.IsVerticalWall
                ? tile.terrain.renderOffsetY : 0f;
        }

        private static bool BlendHeightsMatch(SculptTile a, float nominalA,
            SculptTile b, float nominalB)
        {
            float legacy = nominalA + LegacyBlendHeightOffset(a) -
                nominalB - LegacyBlendHeightOffset(b);
            // Snow's calibrated shader offset is not a physical break between
            // tiles placed at the same nominal height. Keep legacy joins too.
            return Mathf.Abs(legacy) <= BlendNominalHeightTolerance ||
                (ModSettings.BiomeBlend &&
                 Mathf.Abs(nominalA - nominalB) <= BlendNominalHeightTolerance);
        }

        private static long BlendCellKey(Vector3 world)
        {
            return CellKey(Mathf.FloorToInt(world.x / BlendEdgeMatchCell),
                Mathf.FloorToInt(world.z / BlendEdgeMatchCell));
        }

        // Both piece interiors must lie on opposite sides of the shared edge.
        private static bool OppositeBlendEdgeSides(Vector3 a, Vector3 b,
            Vector3 centerA, Vector3 centerB)
        {
            float dx = b.x - a.x, dz = b.z - a.z;
            float first = dx * (centerA.z - a.z) - dz * (centerA.x - a.x);
            float second = dx * (centerB.z - a.z) - dz * (centerB.x - a.x);
            return first * second < -0.000001f;
        }

        private static void RecordBlendMatch(
            Dictionary<SculptTile, Dictionary<SculptTile, Dictionary<int, int>>> matches,
            SculptTile tile, SculptTile other, int index, int otherIndex)
        {
            Dictionary<SculptTile, Dictionary<int, int>> partners;
            if (!matches.TryGetValue(tile, out partners))
                matches[tile] = partners = new Dictionary<SculptTile, Dictionary<int, int>>();
            Dictionary<int, int> indices;
            if (!partners.TryGetValue(other, out indices))
                partners[other] = indices = new Dictionary<int, int>();
            // Select the closest vertex, not an arbitrary dictionary iteration hit.
            int previousIndex;
            if (indices.TryGetValue(index, out previousIndex))
            {
                Vector3 current = tile.GetWorldVertex(index);
                Vector3 previous = other.GetWorldVertex(previousIndex);
                Vector3 candidate = other.GetWorldVertex(otherIndex);
                float pdx = current.x - previous.x, pdz = current.z - previous.z;
                float ndx = current.x - candidate.x, ndz = current.z - candidate.z;
                if (pdx * pdx + pdz * pdz <= ndx * ndx + ndz * ndz)
                    return;
            }
            indices[index] = otherIndex;
        }

        // Fallback for sculpt-connected rim segments with different vertex spacing.
        private static bool TryOverlapLogicalRimEdges(
            SculptTile a, int ai, int aj, SculptTile b, int bi, int bj,
            out Vector3 aStart, out Vector3 aEnd,
            out Vector3 bStart, out Vector3 bEnd)
        {
            aStart = aEnd = bStart = bEnd = Vector3.zero;
            Vector3 a0 = a.GetBaseWorldVertex(ai);
            Vector3 a1 = a.GetBaseWorldVertex(aj);
            Vector3 b0 = b.GetBaseWorldVertex(bi);
            Vector3 b1 = b.GetBaseWorldVertex(bj);
            Vector2 ad = new Vector2(a1.x - a0.x, a1.z - a0.z);
            Vector2 bd = new Vector2(b1.x - b0.x, b1.z - b0.z);
            float al2 = ad.sqrMagnitude, bl2 = bd.sqrMagnitude;
            if (al2 < 0.0001f || bl2 < 0.0001f) return false;
            float al = Mathf.Sqrt(al2), bl = Mathf.Sqrt(bl2);
            float dot = Vector2.Dot(ad, bd) / (al * bl);
            if (Mathf.Abs(dot) < 0.995f) return false;
            Vector2 aToB0 = new Vector2(b0.x - a0.x, b0.z - a0.z);
            Vector2 aToB1 = new Vector2(b1.x - a0.x, b1.z - a0.z);
            float distance0 = Mathf.Abs(ad.x * aToB0.y - ad.y * aToB0.x) / al;
            float distance1 = Mathf.Abs(ad.x * aToB1.y - ad.y * aToB1.x) / al;
            if (distance0 > BlendEdgeMatchTolerance ||
                distance1 > BlendEdgeMatchTolerance) return false;
            float t0 = Vector2.Dot(aToB0, ad) / al2;
            float t1 = Vector2.Dot(aToB1, ad) / al2;
            float lo = Mathf.Max(0f, Mathf.Min(t0, t1));
            float hi = Mathf.Min(1f, Mathf.Max(t0, t1));
            // A shared corner or near-zero sliver is not a shared edge.
            if ((hi - lo) * al < 0.08f) return false;
            float u0 = Mathf.Clamp01((lo - t0) / (t1 - t0));
            float u1 = Mathf.Clamp01((hi - t0) / (t1 - t0));
            float ay0 = Mathf.Lerp(a.BaseNominalHeight(ai), a.BaseNominalHeight(aj), lo);
            float ay1 = Mathf.Lerp(a.BaseNominalHeight(ai), a.BaseNominalHeight(aj), hi);
            float by0 = Mathf.Lerp(b.BaseNominalHeight(bi), b.BaseNominalHeight(bj), u0);
            float by1 = Mathf.Lerp(b.BaseNominalHeight(bi), b.BaseNominalHeight(bj), u1);
            if (!BlendHeightsMatch(a, ay0, b, by0) ||
                !BlendHeightsMatch(a, ay1, b, by1)) return false;
            aStart = Vector3.Lerp(a.GetWorldVertex(ai), a.GetWorldVertex(aj), lo);
            aEnd = Vector3.Lerp(a.GetWorldVertex(ai), a.GetWorldVertex(aj), hi);
            bStart = Vector3.Lerp(b.GetWorldVertex(bi), b.GetWorldVertex(bj), u0);
            bEnd = Vector3.Lerp(b.GetWorldVertex(bi), b.GetWorldVertex(bj), u1);
            return true;
        }

        // Local-only shading adjustment. Values are accumulated from validated matching edges; world-space normals are averaged only for continuous surfaces. This.
        private static void AccumulateJoinedNormal(
            Dictionary<SculptTile, Dictionary<int, Vector4>> sums,
            SculptTile tile, int index, Vector3 neighbourNormal)
        {
            Dictionary<int, Vector4> entries;
            if (!sums.TryGetValue(tile, out entries))
                sums[tile] = entries = new Dictionary<int, Vector4>();
            Vector4 sum;
            entries.TryGetValue(index, out sum);
            entries[index] = sum + new Vector4(neighbourNormal.x,
                neighbourNormal.y, neighbourNormal.z, 1f);
        }

        // Correct small height differences only on the displayed mesh of genuinely joined, same-material floor corners.
        private static void AccumulateRenderRimHeight(
            Dictionary<SculptTile, Dictionary<int, Vector2>> sums,
            SculptTile tile, int index, float targetWorldY)
        {
            Dictionary<int, Vector2> entries;
            if (!sums.TryGetValue(tile, out entries))
                sums[tile] = entries = new Dictionary<int, Vector2>();
            Vector2 sum;
            entries.TryGetValue(index, out sum);
            entries[index] = sum + new Vector2(targetWorldY, 1f);
        }

        // Shape only the first interior row beside a VALIDATED shared edge.
        private static void EaseJoinedEdgeBand(
            Dictionary<SculptTile, Dictionary<int, Vector2>> sums,
            SculptTile tile, Vector3 edgeA, Vector3 edgeB, Vector3 sharedNormal)
        {
            if (tile == null || tile.terrain == null ||
                tile.terrain.IsVerticalWall || tile.terrain.mode != "terrain" ||
                sharedNormal.y < 0.20f) return;
            const float band = 0.50f;
            const float maximumCorrection = 0.12f;
            Vector2 direction = new Vector2(edgeB.x - edgeA.x, edgeB.z - edgeA.z);
            float lengthSq = direction.sqrMagnitude;
            if (lengthSq < 0.01f) return;
            Vector2 a = new Vector2(edgeA.x, edgeA.z);
            for (int i = 0; i < tile.VertexCount; ++i)
            {
                // Retain the rim itself. Matching rim heights are processed independently, so the edge cannot develop a new gap.
                if (tile.boundary.Contains(i)) continue;
                Vector3 world = tile.GetWorldVertex(i);
                Vector2 offset = new Vector2(world.x - edgeA.x, world.z - edgeA.z);
                float t = Vector2.Dot(offset, direction) / lengthSq;
                if (t < 0f || t > 1f) continue;
                Vector2 foot = a + direction * t;
                float distance = Vector2.Distance(new Vector2(world.x, world.z), foot);
                if (distance <= 0.001f || distance >= band) continue;
                float edgeY = Mathf.Lerp(edgeA.y, edgeB.y, t);
                float ideal = edgeY - (sharedNormal.x * (world.x - foot.x) +
                    sharedNormal.z * (world.z - foot.y)) / sharedNormal.y;
                float change = Mathf.Clamp(ideal - world.y,
                    -maximumCorrection, maximumCorrection);
                float falloff = 1f - Mathf.SmoothStep(0f, 1f, distance / band);
                if (Mathf.Abs(change * falloff) < 0.002f) continue;
                AccumulateRenderRimHeight(sums, tile, i, world.y + change * falloff);
            }
        }

        // Swamp and Ashlands Ground deliberately share a Color32 selector; colour equality alone does NOT prove compatible geometry/shading.
        private static bool SameNativeTerrainMaterial(SculptTile a, SculptTile b)
        {
            if (a.terrain.mode != "terrain" || b.terrain.mode != "terrain")
                return false;
            TerrainMaterialProfile ma = a.terrain.MaterialProfile;
            TerrainMaterialProfile mb = b.terrain.MaterialProfile;
            return ma != null && mb != null
                ? ReferenceEquals(ma, mb)
                : a.terrain.biome == b.terrain.biome &&
                  a.terrain.useAshlandsGroundVertexColours ==
                  b.terrain.useAshlandsGroundVertexColours;
        }

        private static Vector3[] CachedSculptNormals(
            Dictionary<SculptTile, Vector3[]> cache, SculptTile tile)
        {
            Vector3[] normals;
            if (!cache.TryGetValue(tile, out normals))
                cache[tile] = normals = tile.terrain.SculptMesh.normals;
            return normals;
        }

        private static void EaseMatchedSurfaceEdge(
            Dictionary<SculptTile, Vector3[]> normalCache,
            Dictionary<SculptTile, Dictionary<int, Vector4>> normalSums,
            Dictionary<SculptTile, Dictionary<int, Vector2>> rimSums,
            SculptTile a, int ai, int aj, SculptTile b, int bi, int bj)
        {
            if (!ModSettings.SmoothConnectedSurfaceNormals ||
                a.terrain.IsVerticalWall || b.terrain.IsVerticalWall) return;
            Vector3[] na = CachedSculptNormals(normalCache, a);
            Vector3[] nb = CachedSculptNormals(normalCache, b);
            if (ai >= na.Length || aj >= na.Length ||
                bi >= nb.Length || bj >= nb.Length) return;
            int[] aa = { ai, aj }, bb = { bi, bj };
            Vector3 combined = Vector3.zero;
            int count = 0;
            for (int k = 0; k < 2; ++k)
            {
                int ia = aa[k], ib = bb[k];
                Vector3 va = a.GetWorldVertex(ia), vb = b.GetWorldVertex(ib);
                if (Mathf.Abs(a.terrain.NominalWorldHeight(va.y) -
                    b.terrain.NominalWorldHeight(vb.y)) > 0.16f) continue;
                Vector3 nwa = a.sculptFrame.TransformDirection(na[ia]).normalized;
                Vector3 nwb = b.sculptFrame.TransformDirection(nb[ib]).normalized;
                // 0.20 accepts floor-to-steep-slope joins (~78 degrees), without treating opposing faces as one smooth surface.
                if (Vector3.Dot(nwa, nwb) < 0.20f) continue;
                // Native Lava and Snow shaders are sensitive to direction changes.
                TerrainMaterialProfile profile = a.terrain.MaterialProfile;
                if (profile != null && !profile.IsLava &&
                    Mathf.Approximately(profile.FloorSeamDropY, 0f))
                {
                    AccumulateJoinedNormal(normalSums, a, ia, nwb);
                    AccumulateJoinedNormal(normalSums, b, ib, nwa);
                }
                combined += (nwa + nwb).normalized;
                count++;
            }
            if (count == 0 || combined.sqrMagnitude < 0.001f) return;
            Vector3 shared = combined.normalized;
            // Apply the geometric ease only to joins involving a slope.
            bool slopeA = a.terrain.geometry.StartsWith("slope", StringComparison.Ordinal);
            bool slopeB = b.terrain.geometry.StartsWith("slope", StringComparison.Ordinal);
            if (!slopeA && !slopeB) return;
            // Keep adjacent flat floors planar.
            if (slopeA)
                EaseJoinedEdgeBand(rimSums, a, a.GetWorldVertex(ai), a.GetWorldVertex(aj), shared);
            if (slopeB)
                EaseJoinedEdgeBand(rimSums, b, b.GetWorldVertex(bi), b.GetWorldVertex(bj), shared);
        }

        // A wall's closed mesh has no exposed boundaryEdges; it cannot enter the regular floor/slope seam matcher.
        private static void SmoothSlopeWallEdges(
            List<SculptTile> tiles,
            Dictionary<SculptTile, Vector3[]> normalCache,
            Dictionary<SculptTile, Dictionary<int, Vector4>> normalSums,
            Dictionary<SculptTile, Dictionary<int, Vector2>> rimSums)
        {
            if (!ModSettings.SmoothConnectedSurfaceNormals) return;
            var walls = new List<SculptTile>();
            foreach (SculptTile candidate in tiles)
                if (candidate.terrain != null && candidate.terrain.IsVerticalWall &&
                    candidate.terrain.mode == "terrain") walls.Add(candidate);
            if (walls.Count == 0) return;
            foreach (SculptTile slope in tiles)
            {
                if (slope.terrain.IsVerticalWall || slope.terrain.mode != "terrain" ||
                    !slope.terrain.geometry.StartsWith("slope", StringComparison.Ordinal) ||
                    slope.boundaryEdges == null) continue;
                Vector3[] slopeNormals = CachedSculptNormals(normalCache, slope);
                Color32[] slopeColours = slope.terrain.SculptMesh.colors32;
                if (slopeColours.Length == 0) continue;
                Vector3 slopeCentre = slope.terrain.SculptTransform.TransformPoint(
                    slope.terrain.SculptMesh.bounds.center);
                foreach (SculptTile wall in walls)
                {
                    if (!SameNativeTerrainMaterial(slope, wall)) continue;
                    Vector3 wallCentre = wall.terrain.SculptTransform.TransformPoint(
                        wall.terrain.SculptMesh.bounds.center);
                    float reach = slope.terrain.footprint + wall.terrain.footprint + 0.25f;
                    if (Mathf.Abs(wallCentre.x - slopeCentre.x) > reach ||
                        Mathf.Abs(wallCentre.z - slopeCentre.z) > reach) continue;
                    Color32[] wallColours = wall.terrain.SculptMesh.colors32;
                    if (wallColours.Length == 0 ||
                        !SameColour(slopeColours[0], wallColours[0]) ||
                        !WallTouchesFloor(wall, slope)) continue;
                    // The wall is a sharp physical face.
                    var matching = new HashSet<int>();
                    foreach (int wi in wall.boundary)
                    {
                        int si;
                        if (TryMatchWallRim(wall, wi, slope, out si)) matching.Add(si);
                    }
                    foreach (KeyValuePair<int, int> edge in slope.boundaryEdges)
                    {
                        int ai = edge.Key, aj = edge.Value;
                        if (!matching.Contains(ai) || !matching.Contains(aj) ||
                            ai >= slopeNormals.Length || aj >= slopeNormals.Length) continue;
                        Vector3 p0 = slope.GetWorldVertex(ai), p1 = slope.GetWorldVertex(aj);
                        Vector3 tangent = p1 - p0;
                        tangent.y = 0f;
                        if (tangent.sqrMagnitude < 0.01f) continue;
                        tangent.Normalize();
                        Vector3 facing = new Vector3(-tangent.z, 0f, tangent.x);
                        Vector3 midpoint = (p0 + p1) * 0.5f;
                        if (Vector3.Dot(facing, slopeCentre - midpoint) < 0f) facing = -facing;
                        Vector3 blended = Vector3.zero;
                        int included = 0;
                        Vector3 surfaceMean = (slope.sculptFrame.TransformDirection(slopeNormals[ai]) +
                            slope.sculptFrame.TransformDirection(slopeNormals[aj])).normalized;
                        // Choose the wall face parallel to the slope normal, not an arbitrary front/back side of its 10 cm shell.
                        if (Vector3.Dot(surfaceMean, facing) < 0f) facing = -facing;
                        int[] ends = { ai, aj };
                        foreach (int index in ends)
                        {
                            Vector3 n = slope.sculptFrame.TransformDirection(slopeNormals[index]).normalized;
                            if (Vector3.Dot(n, facing) < 0.15f) continue;
                            TerrainMaterialProfile profile = slope.terrain.MaterialProfile;
                            if (profile != null && !profile.IsLava &&
                                Mathf.Approximately(profile.FloorSeamDropY, 0f))
                                AccumulateJoinedNormal(normalSums, slope, index, facing);
                            blended += (n + facing).normalized;
                            included++;
                        }
                        if (included > 0)
                            EaseJoinedEdgeBand(rimSums, slope, p0, p1, blended.normalized);
                    }
                }
            }
        }

        // A perimeter vertex is a genuine corner only if its two connected rim edges change direction.
        private static bool IsLogicalRimCorner(SculptTile tile, int index)
        {
            Vector3 at = tile.GetBaseWorldVertex(index);
            Vector2 first = Vector2.zero;
            bool haveFirst = false;
            foreach (KeyValuePair<int, int> edge in tile.boundaryEdges)
            {
                // The perimeter builder canonicalizes coincident positions, but different UV/normal seams may retain different vertex indices.
                Vector3 p0 = tile.GetBaseWorldVertex(edge.Key);
                Vector3 p1 = tile.GetBaseWorldVertex(edge.Value);
                int other = (p0 - at).sqrMagnitude < 0.000001f ? edge.Value :
                    (p1 - at).sqrMagnitude < 0.000001f ? edge.Key : -1;
                if (other < 0) continue;
                Vector3 end = tile.GetBaseWorldVertex(other);
                Vector2 direction = new Vector2(end.x - at.x, end.z - at.z);
                if (direction.sqrMagnitude < 0.0001f) continue;
                direction.Normalize();
                if (!haveFirst) { first = direction; haveFirst = true; }
                else if (Mathf.Abs(Vector2.Dot(first, direction)) < 0.92f)
                    return true;
            }
            return false;
        }

        // Accept point-only contacts when nominal height agrees and tile interiors lie nearly opposite across an actual rim CORNER.
        private static bool TryMatchDiagonalRimCorners(SculptTile a, SculptTile b,
            Vector3 centreA, Vector3 centreB,
            out Vector3 cornerA, out Vector3 cornerB,
            out int indexA, out int indexB)
        {
            cornerA = cornerB = Vector3.zero;
            indexA = indexB = -1;
            float bestSq = BlendEdgeMatchTolerance * BlendEdgeMatchTolerance;
            foreach (int ai in a.boundary)
            {
                if (!IsLogicalRimCorner(a, ai)) continue;
                Vector3 pa = a.GetBaseWorldVertex(ai);
                Vector2 va = new Vector2(centreA.x - pa.x, centreA.z - pa.z);
                if (va.sqrMagnitude < 0.04f) continue;
                foreach (int bi in b.boundary)
                {
                    if (!IsLogicalRimCorner(b, bi) ||
                        !BlendHeightsMatch(a, a.BaseNominalHeight(ai),
                            b, b.BaseNominalHeight(bi)))
                        continue;
                    Vector3 pb = b.GetBaseWorldVertex(bi);
                    float dx = pa.x - pb.x, dz = pa.z - pb.z;
                    float squareDistance = dx * dx + dz * dz;
                    if (squareDistance > bestSq) continue;
                    Vector2 vb = new Vector2(centreB.x - pb.x, centreB.z - pb.z);
                    if (vb.sqrMagnitude < 0.04f ||
                        Vector2.Dot(va.normalized, vb.normalized) > -0.90f)
                        continue;
                    bestSq = squareDistance;
                    indexA = ai;
                    indexB = bi;
                    cornerA = a.GetWorldVertex(ai);
                    cornerB = b.GetWorldVertex(bi);
                }
            }
            return indexA >= 0;
        }


    }
}

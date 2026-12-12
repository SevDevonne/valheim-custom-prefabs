using System;
using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    public sealed partial class SculptTile : MonoBehaviour
    {
        private static void RefreshRenderSeamEdges(List<SculptTile> tiles)
        {
            var blendStrips = new Dictionary<SculptTile, List<NativeBiomeBlendEdge>>();
            var waterTouchingLand = new HashSet<SculptTile>();
            var normalSums = new Dictionary<SculptTile, Dictionary<int, Vector4>>();
            var normalCache = new Dictionary<SculptTile, Vector3[]>();
            var rimHeightSums = new Dictionary<SculptTile, Dictionary<int, Vector2>>();
            // Visual-only horizontal closure of reciprocal, matched rim vertices.
            var visualRimXZ = new Dictionary<SculptTile, Dictionary<int, Vector2>>();
            bool diagnose = ModSettings.BiomeBlendDiagnostics;
            var pairCounts = diagnose ? new Dictionary<string, int[]>() : null;
            int candidates = 0, accepted = 0;
            int waterEdges = 0, softenedCorners = 0;
            int overlayEdges = 0, sensitiveEdgesPreserved = 0;
            int eligibleTiles = 0;

            if ((ModSettings.BiomeBlend || ModSettings.SmoothConnectedSurfaceNormals ||
                 ModSettings.WaterShoreFade) && tiles.Count > 1)
            {
                var buckets = new Dictionary<long, List<GridPoint>>();
                var colours = new Dictionary<SculptTile, Color32[]>();
                var centres = new Dictionary<SculptTile, Vector3>();
                var topology = new Dictionary<SculptTile, HashSet<long>>();
                var matches = new Dictionary<SculptTile,
                    Dictionary<SculptTile, Dictionary<int, int>>>();
                foreach (SculptTile tile in tiles)
                {
                    if (!CanBlendBiome(tile) || tile.boundaryEdges == null ||
                        tile.boundaryEdges.Count == 0) continue;
                    Color32[] baseColours = tile.terrain.SculptMesh.colors32;
                    if (baseColours.Length != tile.VertexCount) continue;
                    eligibleTiles++;
                    colours[tile] = baseColours;
                    centres[tile] = tile.terrain.SculptTransform.TransformPoint(
                        tile.terrain.SculptMesh.bounds.center);
                    var edges = new HashSet<long>();
                    foreach (KeyValuePair<int, int> edge in tile.boundaryEdges)
                        edges.Add(EdgeKey(edge.Key, edge.Value));
                    topology[tile] = edges;
                    foreach (int index in tile.boundary)
                    {
                        Vector3 pos = tile.GetBaseWorldVertex(index);
                        long key = BlendCellKey(pos);
                        List<GridPoint> group;
                        if (!buckets.TryGetValue(key, out group))
                            buckets[key] = group = new List<GridPoint>();
                        group.Add(new GridPoint { tile = tile, index = index, world = pos });
                    }
                }

                float matchSq = BlendEdgeMatchTolerance * BlendEdgeMatchTolerance;
                int searchRadius = Mathf.CeilToInt(
                    BlendEdgeMatchTolerance / BlendEdgeMatchCell);
                foreach (List<GridPoint> group in buckets.Values)
                foreach (GridPoint a in group)
                {
                    int cellX = Mathf.FloorToInt(a.world.x / BlendEdgeMatchCell);
                    int cellZ = Mathf.FloorToInt(a.world.z / BlendEdgeMatchCell);
                    for (int x = cellX - searchRadius; x <= cellX + searchRadius; ++x)
                    for (int z = cellZ - searchRadius; z <= cellZ + searchRadius; ++z)
                    {
                        List<GridPoint> nearby;
                        if (!buckets.TryGetValue(CellKey(x, z), out nearby)) continue;
                        foreach (GridPoint b in nearby)
                        {
                            if (a.tile == b.tile ||
                                a.tile.GetInstanceID() >= b.tile.GetInstanceID()) continue;
                            float dx = a.world.x - b.world.x;
                            float dz = a.world.z - b.world.z;
                            if (dx * dx + dz * dz > matchSq) continue;
                            // Do not use CompatibleNeighbour() as a blending gate: floor sculpting requires near-exact (2 mm) shared vertices, whereas render-only seams explicitly accept a small placement error (80 mm).
                            if (!BlendHeightsMatch(a.tile, a.tile.BaseNominalHeight(a.index),
                                b.tile, b.tile.BaseNominalHeight(b.index))) continue;
                            // Unlike colour blending, normal smoothing also matches two pieces with the same biome.
                            RecordBlendMatch(matches, a.tile, b.tile, a.index, b.index);
                            RecordBlendMatch(matches, b.tile, a.tile, b.index, a.index);
                        }
                    }
                }

                // Record exact matches for smoothing and corner-contact detection.
                var matchedEdgePairs = new HashSet<long>();
                var sharedLogicalEdgePairs = new HashSet<long>();
                foreach (KeyValuePair<SculptTile,
                    Dictionary<SculptTile, Dictionary<int, int>>> tileMatches in matches)
                {
                    SculptTile a = tileMatches.Key;
                    foreach (KeyValuePair<SculptTile, Dictionary<int, int>> neighbour in tileMatches.Value)
                    {
                        SculptTile b = neighbour.Key;
                        if (a.GetInstanceID() >= b.GetInstanceID()) continue;
                        Dictionary<int, int> paired = neighbour.Value;
                        Dictionary<int, int> reverse = matches[b][a];
                        HashSet<long> bEdges = topology[b];
                        string pairName = diagnose ? BlendPairName(a, b) : null;
                        int[] stats = null;
                        if (diagnose && !pairCounts.TryGetValue(pairName, out stats))
                            pairCounts[pairName] = stats = new int[2];
                        bool aWater = a.terrain.mode == "water";
                        bool bWater = b.terrain.mode == "water";
                        foreach (KeyValuePair<int, int> edge in a.boundaryEdges)
                        {
                            int bi, bj;
                            if (!paired.TryGetValue(edge.Key, out bi) ||
                                !paired.TryGetValue(edge.Value, out bj) || bi == bj ||
                                !bEdges.Contains(EdgeKey(bi, bj))) continue;
                            int ai, aj;
                            if (!reverse.TryGetValue(bi, out ai) || ai != edge.Key ||
                                !reverse.TryGetValue(bj, out aj) || aj != edge.Value)
                                continue;
                            Vector3 a0 = a.GetWorldVertex(edge.Key);
                            Vector3 a1 = a.GetWorldVertex(edge.Value);
                            // Topology is decided in the unedited frame.
                            if (!OppositeBlendEdgeSides(a.GetBaseWorldVertex(edge.Key),
                                a.GetBaseWorldVertex(edge.Value), centres[a], centres[b]))
                                continue;
                            candidates++;
                            if (stats != null) stats[0]++;
                            accepted++;
                            long acceptedPairKey = ((long)(uint)a.GetInstanceID() << 32) |
                                (uint)b.GetInstanceID();
                            matchedEdgePairs.Add(acceptedPairKey);
                            sharedLogicalEdgePairs.Add(acceptedPairKey);
                            if (stats != null) stats[1]++;

                            if (!aWater && !bWater)
                            {
                                // Match the actual displayed XZ boundaries, rather than only placing the alpha midpoint between two gaps.
                                int[] aEnds = { edge.Key, edge.Value };
                                int[] bEnds = { bi, bj };
                                for (int end = 0; end < 2; ++end)
                                {
                                    Vector3 wa = a.GetWorldVertex(aEnds[end]);
                                    Vector3 wb = b.GetWorldVertex(bEnds[end]);
                                    float xzGap = Vector2.Distance(
                                        new Vector2(wa.x, wa.z), new Vector2(wb.x, wb.z));
                                    if (xzGap <= 0.002f || xzGap > BlendEdgeMatchTolerance)
                                        continue;
                                    Vector2 midpoint = new Vector2(
                                        (wa.x + wb.x) * 0.5f, (wa.z + wb.z) * 0.5f);
                                    Dictionary<int, Vector2> aRim, bRim;
                                    if (!visualRimXZ.TryGetValue(a, out aRim))
                                        visualRimXZ[a] = aRim = new Dictionary<int, Vector2>();
                                    if (!visualRimXZ.TryGetValue(b, out bRim))
                                        visualRimXZ[b] = bRim = new Dictionary<int, Vector2>();
                                    if (!aRim.ContainsKey(aEnds[end])) aRim[aEnds[end]] = midpoint;
                                    if (!bRim.ContainsKey(bEnds[end])) bRim[bEnds[end]] = midpoint;

                                }
                            }

                            // Custom/Water cannot interpret Heightmap's biome vertex colours.
                            if (aWater || bWater)
                            {
                                if (aWater != bWater)
                                {
                                    waterTouchingLand.Add(aWater ? a : b);
                                    waterEdges++;
                                    // Water retains Custom/Water. Fade the adjoining LAND appearance onto the water top, never the reverse: capturing Custom/Water in a black offscreen camera would.
                                    if (ModSettings.BiomeBlend)
                                    {
                                        if (aWater)
                                            AddBlendSegment(blendStrips, a,
                                                (a0 + b.GetWorldVertex(bi)) * 0.5f,
                                                (a1 + b.GetWorldVertex(bj)) * 0.5f,
                                                colours[b][bi], b);
                                        else
                                            AddBlendSegment(blendStrips, b,
                                                (a0 + b.GetWorldVertex(bi)) * 0.5f,
                                                (a1 + b.GetWorldVertex(bj)) * 0.5f,
                                                colours[a][edge.Key], a);
                                    }
                                }
                                continue;
                            }

                            // Smoothing a shader-sensitive seam's normals also changes the vertex displacement direction.
                            if (SameColour(colours[a][edge.Key], colours[b][bi]) &&
                                SameNativeTerrainMaterial(a, b))
                            {
                                // Render-only agreement at the shared line; leave the original sculpt heights untouched.
                                int[] aIndices = { edge.Key, edge.Value };
                                int[] bIndices = { bi, bj };
                                for (int k = 0; k < 2; ++k)
                                {
                                    float ay = a.GetWorldVertex(aIndices[k]).y;
                                    float by = b.GetWorldVertex(bIndices[k]).y;
                                    float difference = Mathf.Abs(ay - by);
                                    if (difference <= 0.002f || difference > 0.16f) continue;
                                    float shared = (ay + by) * 0.5f;
                                    AccumulateRenderRimHeight(rimHeightSums, a, aIndices[k], shared);
                                    AccumulateRenderRimHeight(rimHeightSums, b, bIndices[k], shared);
                                }
                                EaseMatchedSurfaceEdge(normalCache, normalSums, rimHeightSums,
                                    a, edge.Key, edge.Value, b, bi, bj);
                            }

                            if (!ModSettings.BiomeBlend) continue;
                            Color32 colA = colours[a][edge.Key];
                            Color32 colB = colours[b][bi];
                            // Different materials may share the same biome selector encoding (for example AshlandsGround and Swamp).
                            if (SameColour(colA, colB) &&
                                SameNativeTerrainMaterial(a, b)) continue;
                            // One pixel-level reciprocal blend path for all land materials.
                            if (!ModSettings.BiomeBlendDifficultMaterials)
                            {
                                sensitiveEdgesPreserved++;
                                continue;
                            }
                            AddMutualLandBlend(blendStrips,
                                a, a0, a1, colA,
                                b, b.GetWorldVertex(bi), b.GetWorldVertex(bj), colB);
                            overlayEdges++;

                        }
                    }
                }

                // A connected edge can be split into different-length segments by the two pieces.
                if (ModSettings.BiomeBlend || ModSettings.SmoothConnectedSurfaceNormals ||
                    ModSettings.WaterShoreFade)
                {
                    var eligible = new List<SculptTile>(colours.Keys);
                    for (int i = 0; i < eligible.Count; ++i)
                    for (int j = i + 1; j < eligible.Count; ++j)
                    {
                        SculptTile a = eligible[i], b = eligible[j];
                        if (a.GetInstanceID() > b.GetInstanceID())
                        { SculptTile swap = a; a = b; b = swap; }
                        long pairKey = ((long)(uint)a.GetInstanceID() << 32) |
                            (uint)b.GetInstanceID();
                        // A primary match can cover just ONE of several edges between the same two pieces.
                        Vector3 ca = centres[a], cb = centres[b];
                        float reach = a.terrain.footprint + b.terrain.footprint + 0.5f;
                        if (Mathf.Abs(ca.x - cb.x) > reach ||
                            Mathf.Abs(ca.z - cb.z) > reach) continue;
                        // The fallback already validates collinearity, real segment overlap, nominal heights and opposite sides.
                        bool aWater = a.terrain.mode == "water";
                        bool bWater = b.terrain.mode == "water";
                        if (aWater && bWater) continue;
                        bool found = false;
                        foreach (KeyValuePair<int, int> ae in a.boundaryEdges)
                        {
                            Vector3 a0 = a.GetBaseWorldVertex(ae.Key);
                            Vector3 a1 = a.GetBaseWorldVertex(ae.Value);
                            if (!OppositeBlendEdgeSides(a0, a1, ca, cb)) continue;
                            foreach (KeyValuePair<int, int> be in b.boundaryEdges)
                            {
                                Vector3 av0, av1, bv0, bv1;
                                if (!TryOverlapLogicalRimEdges(a, ae.Key, ae.Value,
                                    b, be.Key, be.Value,
                                    out av0, out av1, out bv0, out bv1)) continue;
                                sharedLogicalEdgePairs.Add(pairKey);
                                bool sameMaterial = !aWater && !bWater &&
                                    SameColour(colours[a][ae.Key], colours[b][be.Key]) &&
                                    SameNativeTerrainMaterial(a, b);
                                if (sameMaterial)
                                {
                                    if (matchedEdgePairs.Contains(pairKey)) continue;
                                    // Fallback joins may have different vertex subdivisions.
                                    if ((a.GetBaseWorldVertex(ae.Key) -
                                         b.GetBaseWorldVertex(be.Key)).sqrMagnitude < 0.0256f &&
                                        (a.GetBaseWorldVertex(ae.Value) -
                                         b.GetBaseWorldVertex(be.Value)).sqrMagnitude < 0.0256f)
                                        EaseMatchedSurfaceEdge(normalCache, normalSums, rimHeightSums,
                                            a, ae.Key, ae.Value, b, be.Key, be.Value);
                                    else if ((a.GetBaseWorldVertex(ae.Key) -
                                              b.GetBaseWorldVertex(be.Value)).sqrMagnitude < 0.0256f &&
                                             (a.GetBaseWorldVertex(ae.Value) -
                                              b.GetBaseWorldVertex(be.Key)).sqrMagnitude < 0.0256f)
                                        EaseMatchedSurfaceEdge(normalCache, normalSums, rimHeightSums,
                                            a, ae.Key, ae.Value, b, be.Value, be.Key);
                                    continue;
                                }
                                found = true;
                                accepted++;
                                candidates++;
                                if (aWater || bWater)
                                {
                                    waterTouchingLand.Add(aWater ? a : b);
                                    waterEdges++;
                                    if (ModSettings.BiomeBlend && aWater != bWater)
                                    {
                                        if (aWater)
                                            AddBlendSegment(blendStrips, a,
                                                (av0 + bv0) * 0.5f,
                                                (av1 + bv1) * 0.5f,
                                                colours[b][be.Key], b);
                                        else
                                            AddBlendSegment(blendStrips, b,
                                                (av0 + bv0) * 0.5f,
                                                (av1 + bv1) * 0.5f,
                                                colours[a][ae.Key], a);
                                    }
                                }
                                else if (ModSettings.BiomeBlend && ModSettings.BiomeBlendDifficultMaterials)
                                {
                                    AddMutualLandBlend(blendStrips,
                                        a, av0, av1, colours[a][ae.Key],
                                        b, bv0, bv1, colours[b][be.Key]);
                                    overlayEdges++;
                                }
                                else sensitiveEdgesPreserved++;
                            }
                        }
                        // A true point-only diagonal contact has no edge segment.
                        if (ModSettings.BiomeBlend && !found && !matchedEdgePairs.Contains(pairKey) &&
                            !sharedLogicalEdgePairs.Contains(pairKey) &&
                            !aWater && !bWater && !SameNativeTerrainMaterial(a, b))
                        {
                            Vector3 aCorner, bCorner;
                            int ai, bi;
                            if (TryMatchDiagonalRimCorners(a, b, ca, cb,
                                out aCorner, out bCorner, out ai, out bi))
                            {
                                AddCornerBlend(blendStrips, a, aCorner,
                                    colours[b][bi], b);
                                AddCornerBlend(blendStrips, b, bCorner,
                                    colours[a][ai], a);
                            }
                        }
                        if (found && diagnose)
                        {
                            string pairName = BlendPairName(a, b);
                            int[] stats;
                            if (!pairCounts.TryGetValue(pairName, out stats))
                                pairCounts[pairName] = stats = new int[2];
                            stats[0]++;
                            stats[1]++;
                            Jotunn.Logger.LogInfo("[Valerius/BiomeBlend] " + pairName +
                                " matched by overlapping logical edges");
                        }
                    }
                }

            }

            // Wall/top-of-slope contacts do not belong to the open floor rim topology; process only actual shared wall/slope edge lengths.
            SmoothSlopeWallEdges(tiles, normalCache, normalSums, rimHeightSums);

            // Build normals for the render-mesh copy only.
            var normalOverrides = new Dictionary<SculptTile, Dictionary<int, Vector3>>();
            foreach (KeyValuePair<SculptTile, Dictionary<int, Vector4>> pair in normalSums)
            {
                Vector3[] normals = pair.Key.terrain.SculptMesh.normals;
                var overrides = new Dictionary<int, Vector3>();
                foreach (KeyValuePair<int, Vector4> entry in pair.Value)
                {
                    if (entry.Key < 0 || entry.Key >= normals.Length) continue;
                    Vector3 original = pair.Key.sculptFrame.TransformDirection(normals[entry.Key]);
                    Vector3 neighbourMean = new Vector3(entry.Value.x,
                        entry.Value.y, entry.Value.z) / Mathf.Max(1f, entry.Value.w);
                    Vector3 average = (original + neighbourMean).normalized;
                    if (average.sqrMagnitude < 0.000001f) continue;
                    overrides[entry.Key] = pair.Key.sculptFrame.InverseTransformDirection(average);
                    softenedCorners++;
                }
                if (overrides.Count > 0) normalOverrides[pair.Key] = overrides;
            }

            var rimHeights = new Dictionary<SculptTile, Dictionary<int, float>>();
            foreach (KeyValuePair<SculptTile, Dictionary<int, Vector2>> pair in rimHeightSums)
            {
                var overrides = new Dictionary<int, float>(pair.Value.Count);
                foreach (KeyValuePair<int, Vector2> entry in pair.Value)
                    if (entry.Value.y > 0f)
                        overrides[entry.Key] = entry.Value.x / entry.Value.y;
                if (overrides.Count > 0) rimHeights.Add(pair.Key, overrides);
            }

            float width = ModSettings.BiomeBlendWidth;
            foreach (SculptTile tile in tiles)
            {
                if (tile == null || tile.terrain == null || tile.terrain.IsVerticalWall)
                    continue;
                if (tile.terrain.mode == "water")
                {
                    tile.terrain.ApplyWaterShoreFade(waterTouchingLand.Contains(tile));
                    List<NativeBiomeBlendEdge> waterBlendEdges;
                    blendStrips.TryGetValue(tile, out waterBlendEdges);
                    tile.terrain.SetBiomeTransitionEdges(waterBlendEdges, width);
                    continue;
                }
                if (tile.terrain.mode != "terrain") continue;
                Dictionary<int, Vector3> blendedNormals;
                normalOverrides.TryGetValue(tile, out blendedNormals);
                List<NativeBiomeBlendEdge> blendForTile;
                blendStrips.TryGetValue(tile, out blendForTile);
                // The original-sized render mesh retains native Heightmap selector colours.
                Dictionary<int, float> heightOverrides;
                rimHeights.TryGetValue(tile, out heightOverrides);
                Dictionary<int, Vector2> rimXZ;
                visualRimXZ.TryGetValue(tile, out rimXZ);
                tile.terrain.SetRenderOnlySeamVertices(heightOverrides, null,
                    blendedNormals, rimXZ);
                tile.terrain.SetBiomeTransitionEdges(blendForTile, width);

            }
            if (diagnose)
            {
                Jotunn.Logger.LogInfo("[Valerius/BiomeBlend] surfaces=" + eligibleTiles +
                    " candidate-edges=" + candidates + " accepted=" + accepted +
                    " water-shore-edges=" + waterEdges +
                    " soft-overlay-edges=" + overlayEdges +
                    " shader-sensitive-preserved-edges=" + sensitiveEdgesPreserved +
                    " smooth-normal-vertices=" + softenedCorners);
                foreach (KeyValuePair<string, int[]> pair in pairCounts)
                    Jotunn.Logger.LogInfo("[Valerius/BiomeBlend] " + pair.Key +
                        " candidate=" + pair.Value[0] + " accepted=" + pair.Value[1]);
            }
        }
    }
}

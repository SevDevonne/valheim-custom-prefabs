using BepInEx;
using HarmonyLib;
using Jotunn.Managers;
using System.Collections.Generic;
using System;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    public sealed partial class TerrainPiece : MonoBehaviour, ISnapEdgeProvider
    {

        public void GetGuidelineSnapPositions(List<Vector3> result)
        {
            if (result == null) return;
            result.Clear();

            // Every Valerius piece exposes the same four named structural
            // corners. Automatic wall/surface joins use physical mesh faces
            // independently; they must not mutate the manual anchor contract.
            var lower = new Vector3[4];
            var upper = new Vector3[4];
            GetStructuralCorners(lower, upper);
            if (IsVerticalWall)
            {
                Vector3[] wallLower, wallUpper;
                GetWallShape(out wallLower, out wallUpper);
                AddSnapUnique(result, wallLower[0]);
                AddSnapUnique(result, wallUpper[0]);
                int last = wallLower.Length - 1;
                AddSnapUnique(result, wallLower[last]);
                AddSnapUnique(result, wallUpper[last]);
                return;
            }
            bool slope = !string.IsNullOrEmpty(geometry) &&
                geometry.StartsWith("slope", StringComparison.Ordinal);
            for (int i = 0; i < 4; i++)
            {
                AddSnapUnique(result, slope ? upper[i] : lower[i]);
            }

        }

        private static void AddSnapUnique(List<Vector3> output, Vector3 point)
        {
            for (int i = 0; i < output.Count; i++)
                if ((output[i] - point).sqrMagnitude < 0.000025f) return;
            output.Add(point);
        }

        public float SnapProfileHeight(float localX, float localZ)
        {
            return ProfileHeight(localX, localZ);
        }

        private static readonly int[,] FloorEdges = new int[,]
        {
            { 0, 1 }, { 1, 2 }, { 2, 3 }, { 3, 0 }
        };

        private static readonly int[,] WallEdges = new int[,]
        {
            { 0, 1 }, { 1, 3 }, { 3, 2 }, { 2, 0 }
        };

        private static float ScreenDistanceToEdge(Camera camera, Vector3 a, Vector3 b)
        {
            Vector3 pa = camera.WorldToViewportPoint(a);
            Vector3 pb = camera.WorldToViewportPoint(b);
            if (pa.z <= 0f || pb.z <= 0f) return float.PositiveInfinity;
            Vector2 va = new Vector2((pa.x - 0.5f) * camera.aspect, pa.y - 0.5f);
            Vector2 vb = new Vector2((pb.x - 0.5f) * camera.aspect, pb.y - 0.5f);
            Vector2 ab = vb - va;
            float len2 = ab.sqrMagnitude;
            float t = len2 > 0.000001f ? Mathf.Clamp01(-Vector2.Dot(va, ab) / len2) : 0f;
            return (va + ab * t).magnitude;
        }

        private static bool IsSlope(TerrainPiece piece)
        {
            return piece != null && !string.IsNullOrEmpty(piece.geometry) &&
                piece.geometry.StartsWith("slope", StringComparison.Ordinal);
        }

        public void TryEdgeSnaps(
            ISnapEdgeProvider targetProvider,
            List<Transform> sourcePoints, List<Transform> targetPoints,
            Camera camera, bool aimed, Vector3 aimHit,
            ref float best, ref Vector3 correction)
        {
            TerrainPiece sourceTerrain = this;
            TerrainPiece targetTerrain = targetProvider as TerrainPiece;
            if (targetTerrain == null) return;
            if (sourceTerrain.IsVerticalWall && targetTerrain.IsVerticalWall) return;
            if (sourcePoints.Count != 4 || targetPoints.Count != 4) return;

            // Straight wall / terrain edge: the wall's bottom span is [0, 2],
            // NOT one of its vertical end edges. Align it to the surface edge
            // using a rotation-independent centreline and half wall thickness.
            if ((sourceTerrain.IsVerticalWall && sourceTerrain.geometry == "wall90") ||
                (targetTerrain.IsVerticalWall && targetTerrain.geometry == "wall90"))
            {
                if (TryStraightWallSurfaceSnap(sourceTerrain, targetTerrain,
                    sourcePoints, targetPoints, camera, aimed, aimHit,
                    ref best, ref correction))
                    return;
                // Lava wall-to-flat-floor joins must not fall back to generic
                // edge snapping, which ignores the displaced floor renderer.
                // Straight wall/terrain joins must never fall back to the
                // generic vertical wall-end edges after the dedicated solver
                // rejects a candidate; those edges do not describe the join.
                if (IsLavaFlatWallFloorJoin(sourceTerrain, targetTerrain) ||
                    (sourceTerrain.IsVerticalWall ^ targetTerrain.IsVerticalWall))
                    return;
            }

            int[,] sourceEdges = sourceTerrain.IsVerticalWall ? WallEdges : FloorEdges;
            int[,] targetEdges = targetTerrain.IsVerticalWall ? WallEdges : FloorEdges;
            bool wallSurfaceJoin = sourceTerrain.IsVerticalWall ^ targetTerrain.IsVerticalWall;
            int targetStart = wallSurfaceJoin && targetTerrain.IsVerticalWall ? 3 : 0;
            for (int t = targetStart; t < 4; t++)
            {
                Vector3 ta = targetPoints[targetEdges[t, 0]].position;
                Vector3 tb = targetPoints[targetEdges[t, 1]].position;
                float aimDistance = ScreenDistanceToEdge(camera, ta, tb);
                if (aimDistance > (aimed ? 0.10f : 0.075f)) continue;

                int sourceStart = wallSurfaceJoin && sourceTerrain.IsVerticalWall ? 3 : 0;
                for (int a = sourceStart; a < 4; a++)
                {
                    Vector3 sa = sourcePoints[sourceEdges[a, 0]].position;
                    Vector3 sb = sourcePoints[sourceEdges[a, 1]].position;
                    if (!sourceTerrain.IsVerticalWall && !targetTerrain.IsVerticalWall)
                    {
                        Vector2 se = new Vector2(sb.x - sa.x, sb.z - sa.z);
                        Vector2 te = new Vector2(tb.x - ta.x, tb.z - ta.z);
                        if (se.sqrMagnitude < 0.0001f || te.sqrMagnitude < 0.0001f ||
                            Vector2.Dot(se.normalized, te.normalized) > -0.5f)
                            continue;
                    }
                    for (int reverse = 0; reverse < 2; reverse++)
                    {
                        Vector3 sourceVisual = sourceTerrain.IsVerticalWall
                            ? Vector3.zero : sourceTerrain.SnapToRenderWorldOffset;
                        Vector3 targetVisual = targetTerrain.IsVerticalWall
                            ? Vector3.zero : targetTerrain.SnapToRenderWorldOffset;
                        Vector3 deltaA = ((reverse == 0 ? ta : tb) + targetVisual)
                            - (sa + sourceVisual);
                        Vector3 deltaB = ((reverse == 0 ? tb : ta) + targetVisual)
                            - (sb + sourceVisual);
                        if ((deltaA - deltaB).sqrMagnitude > 0.000625f) continue;
                        Vector3 delta = (deltaA + deltaB) * 0.5f;
                        float horizontal = new Vector2(delta.x, delta.z).magnitude;
                        float vertical = Mathf.Abs(delta.y);
                        if (horizontal > 2.85f ||
                            vertical > 4.50f) continue;
                        float score = aimDistance * 5f + horizontal * 0.28f +
                            vertical * 0.055f + (aimed ? 0f : 0.20f) - 0.65f;
                        if (score >= best) continue;
                        best = score;
                        correction = delta;
                    }
                }
            }
        }

        // Placement-only adjustment for the Lava wall/floor junction.
        // This is the wall's desired downward displacement relative to the
        // rendered Lava floor, NOT a wall mesh or shader offset.
        private const float LavaWallFloorSnapDrop = 0.10f;
        // Only the wall-above-floor junction needs this additional adjustment.
        // Leave the already-correct wall-below-floor connection untouched.
        private const float LavaWallAboveFloorExtraDrop = 0.10f;
        // At a slope's low endpoint, move the slope downward relative to the wall.
        private const float SlopeLowEndSnapDrop = 0.05f;

        internal static bool IsLavaFlatWallFloorJoin(TerrainPiece a, TerrainPiece b)
        {
            if (a == null || b == null || a.IsVerticalWall == b.IsVerticalWall)
                return false;
            TerrainPiece wall = a.IsVerticalWall ? a : b;
            TerrainPiece floor = a.IsVerticalWall ? b : a;
            return wall.geometry == "wall90" && !IsSlope(floor) &&
                wall.mode == "terrain" && floor.mode == "terrain" &&
                wall.biome == 32 && floor.biome == 32 &&
                !wall.useAshlandsGroundVertexColours &&
                !floor.useAshlandsGroundVertexColours;
        }

        // Diagnostic only: no changes to snapping or rendering.

        // Align the actual CPU geometry of the surface rim to the wall's near
        // rendered face. No biome-dependent translation, wall drop, low-end
        // fudge, or hand-calibrated snapping offsets are applied here.
        // GPU terrain-shader displacement remains outside CPU mesh geometry;
        // preserve the legacy path for Lava and Water until it can be sampled.
    }
}

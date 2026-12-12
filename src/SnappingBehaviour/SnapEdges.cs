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

        // Constrained wall/surface geometry. For a straight slope there are
        // exactly FOUR permitted joints: low/high end x wall above/below.
        // There are no inclined-side, centreline, or intermediate-height joints.
        private static bool TryStraightWallSurfaceSnap(
            TerrainPiece source, TerrainPiece target,
            List<Transform> sourcePoints, List<Transform> targetPoints,
            Camera camera, bool aimed, Vector3 aimHit,
            ref float best, ref Vector3 correction)
        {
            if (source.IsVerticalWall == target.IsVerticalWall) return false;
            TerrainPiece wall = source.IsVerticalWall ? source : target;
            TerrainPiece surface = source.IsVerticalWall ? target : source;
            // Supported joints are exclusively handled by the physical
            // solver in PlacementPatch. Never re-enter the legacy Lava
            // centreline and +/-0.10 m correction path.
            if (IsConstrainedWallPair(source, target)) return false;
            if (wall.geometry != "wall90" ||
                wall.mode == "water" || surface.mode == "water" ||
                (wall.mode == "terrain" && wall.biome == 32 &&
                 !wall.useAshlandsGroundVertexColours) ||
                (surface.mode == "terrain" && surface.biome == 32 &&
                 !surface.useAshlandsGroundVertexColours))
                return TryLegacyWallSurfaceSnap(source, target, sourcePoints,
                    targetPoints, camera, aimed, ref best, ref correction);

            bool wallIsSource = source.IsVerticalWall;
            Vector3 bottomFrontA, bottomFrontB, bottomRearA, bottomRearB;
            Vector3 topFrontA, topFrontB, topRearA, topRearB;
            if (!GetWallGeometryEndpoints(wall,
                out bottomFrontA, out bottomFrontB,
                out bottomRearA, out bottomRearB,
                out topFrontA, out topFrontB,
                out topRearA, out topRearB)) return false;

            bool slope = IsSlope(surface);
            Vector3[] rim = new Vector3[4];
            float low = float.PositiveInfinity, high = float.NegativeInfinity;
            if (!TryGetSurfaceRimPoints(surface, rim)) return false;
            for (int i = 0; i < 4; i++)
            {
                low = Mathf.Min(low, rim[i].y);
                high = Mathf.Max(high, rim[i].y);
            }
            Vector3 surfaceCentre = (rim[0] + rim[1] + rim[2] + rim[3]) * 0.25f;
            bool found = false;

            for (int edge = 0; edge < 4; ++edge)
            {
                Vector3 sa = rim[FloorEdges[edge, 0]];
                Vector3 sb = rim[FloorEdges[edge, 1]];
                if (Mathf.Abs(sa.y - sb.y) > 0.015f) continue;
                float edgeY = (sa.y + sb.y) * 0.5f;
                // A straight slope only exposes its LOW and HIGH level ends.
                // Do not accept a levelled side of a corner/other profile as
                // an extra slope joint.
                if (slope && high - low > 0.05f &&
                    Mathf.Min(Mathf.Abs(edgeY - low), Mathf.Abs(edgeY - high)) > 0.015f)
                    continue;

                Vector3 midpoint = (sa + sb) * 0.5f;
                Vector3 outward = midpoint - surfaceCentre;
                outward.y = 0f;
                if (outward.sqrMagnitude < 0.0001f) continue;
                outward.Normalize();

                // Select the *inward* wall face using its orientation, not
                // the wall's incorrect initial position or nearest face.
                Vector3 frontOffset = (bottomFrontA + bottomFrontB) * 0.5f;
                Vector3 rearOffset = (bottomRearA + bottomRearB) * 0.5f;
                bool frontIsInner = Vector3.Dot(frontOffset - rearOffset, outward) < 0f;

                for (int joint = 0; joint < 2; ++joint)
                {
                    bool above = joint == 0;
                    if (Snapping.WallJointMode == 1 && !above) continue;
                    if (Snapping.WallJointMode == 2 && above) continue;
                    // Wall ABOVE: its bottom meets the 10 cm underside.
                    // Wall BELOW: its top meets the slope top surface.
                    Vector3 wa = above
                        ? (frontIsInner ? bottomFrontA : bottomRearA)
                        : (frontIsInner ? topFrontA : topRearA);
                    Vector3 wb = above
                        ? (frontIsInner ? bottomFrontB : bottomRearB)
                        : (frontIsInner ? topFrontB : topRearB);
                    Vector3 targetA = sa + (above ? Vector3.down * TerrainShellDepth : Vector3.zero);
                    Vector3 targetB = sb + (above ? Vector3.down * TerrainShellDepth : Vector3.zero);

                    Vector3 wallSpan = wb - wa;
                    Vector3 edgeSpan = targetB - targetA;
                    wallSpan.y = edgeSpan.y = 0f;
                    if (wallSpan.sqrMagnitude < 0.0001f || edgeSpan.sqrMagnitude < 0.0001f ||
                        Mathf.Abs(wallSpan.magnitude - edgeSpan.magnitude) > 0.12f ||
                        Mathf.Abs(Vector3.Dot(wallSpan.normalized, edgeSpan.normalized)) < 0.995f)
                        continue;
                    // Endpoint orientation is determined by the actual
                    // direction of the two spans; it is not another joint.
                    if (Vector3.Dot(wallSpan, edgeSpan) < 0f)
                    {
                        Vector3 tmp = wa;
                        wa = wb;
                        wb = tmp;
                    }
                    Vector3 dA = targetA - wa;
                    Vector3 dB = targetB - wb;
                    if ((dA - dB).sqrMagnitude > 0.000625f) continue;
                    Vector3 delta = (dA + dB) * 0.5f;
                    float horizontal = new Vector2(delta.x, delta.z).magnitude;
                    if (horizontal > 2.85f || Mathf.Abs(delta.y) > 4.5f) continue;

                    // Rank only the four mathematically permitted positions.
                    // There are no intermediate-height or wall-centre joints.
                    // The aim is a target-piece preference, not a constraint
                    // to hit a 10 cm wall rim with the crosshair.
                    float score = delta.sqrMagnitude - (aimed ? 100f : 0f);
                    if (score >= best) continue;
                    best = score;
                    correction = wallIsSource ? delta : -delta;
                    found = true;
                }
            }
            return found;
        }

        // Physical distance from the actual surface hit to an edge. Unlike a
        // viewport radius, this remains meaningful when aiming at the BODY of
        // a two-metre wall instead of its thin top/bottom outline.
        private static float DistanceToSegment(Vector3 point, Vector3 a, Vector3 b)
        {
            Vector3 ab = b - a;
            float lengthSquared = ab.sqrMagnitude;
            float t = lengthSquared > 0.000001f
                ? Mathf.Clamp01(Vector3.Dot(point - a, ab) / lengthSquared)
                : 0f;
            return Vector3.Distance(point, a + ab * t);
        }

        // Experimental cross-biome surface snapping: only matching physical
        // perimeter edges are eligible. This never moves vertices, changes
        // the 10 cm shell or alters any C175.23 calibrated wall joint.
        internal static bool TryCompatibleSurfaceEdgeSnap(
            TerrainPiece moving, TerrainPiece stationary, Vector3 aimedHit,
            ref float bestScore, ref Vector3 bestCorrection)
        {
            if (moving == null || stationary == null ||
                moving.IsVerticalWall || stationary.IsVerticalWall ||
                moving.mode != "terrain" || stationary.mode != "terrain")
                return false;
            Vector3[] source = new Vector3[4];
            Vector3[] target = new Vector3[4];
            if (!TryGetSurfaceRimPoints(moving, source) ||
                !TryGetSurfaceRimPoints(stationary, target)) return false;
            Vector3 sourceCentre = (source[0] + source[1] + source[2] + source[3]) * 0.25f;
            Vector3 targetCentre = (target[0] + target[1] + target[2] + target[3]) * 0.25f;
            bool found = false;
            for (int ti = 0; ti < 4; ++ti)
            {
                Vector3 ta = target[FloorEdges[ti, 0]];
                Vector3 tb = target[FloorEdges[ti, 1]];
                Vector2 tv = new Vector2(tb.x - ta.x, tb.z - ta.z);
                float len2 = tv.sqrMagnitude;
                if (len2 < 0.1f) continue;
                Vector2 hit = new Vector2(aimedHit.x - ta.x, aimedHit.z - ta.z);
                float t = Mathf.Clamp01(Vector2.Dot(hit, tv) / len2);
                Vector2 nearest = new Vector2(ta.x, ta.z) + tv * t;
                if ((nearest - new Vector2(aimedHit.x, aimedHit.z)).sqrMagnitude >
                    ModSettings.AutomaticSnapEdgeDistance * ModSettings.AutomaticSnapEdgeDistance)
                    continue;
                Vector3 outward = (ta + tb) * 0.5f - targetCentre;
                outward.y = 0f;
                if (outward.sqrMagnitude < 0.1f) continue;
                outward.Normalize();
                for (int si = 0; si < 4; ++si)
                {
                    Vector3 sa = source[FloorEdges[si, 0]];
                    Vector3 sb = source[FloorEdges[si, 1]];
                    Vector3 spanS = sb - sa, spanT = tb - ta;
                    if (Mathf.Abs(spanS.magnitude - spanT.magnitude) > 0.035f ||
                        spanS.sqrMagnitude < 0.1f || spanT.sqrMagnitude < 0.1f ||
                        Mathf.Abs(Vector3.Dot(spanS.normalized, spanT.normalized)) < 0.999f)
                        continue;
                    if (Vector3.Dot(spanS, spanT) < 0f)
                    { Vector3 swap = sa; sa = sb; sb = swap; }
                    Vector3 da = ta - sa, db = tb - sb;
                    if ((da - db).sqrMagnitude > 0.0009f) continue; // 3 cm
                    Vector3 delta = (da + db) * 0.5f;
                    Vector2 horizontal = new Vector2(delta.x, delta.z);
                    if (horizontal.magnitude > 2.85f || Mathf.Abs(delta.y) > 4.5f)
                        continue;
                    Vector3 positionedCentre = sourceCentre + delta;
                    Vector3 fromEdge = positionedCentre - (ta + tb) * 0.5f;
                    fromEdge.y = 0f;
                    if (Vector3.Dot(fromEdge, outward) < 0.25f) continue;
                    float score = delta.sqrMagnitude +
                        (hit - tv * t).sqrMagnitude * 4f;
                    if (score >= bestScore) continue;
                    bestScore = score;
                    bestCorrection = delta;
                    found = true;
                }
            }
            return found;
        }

        private static bool TryLegacyWallSurfaceSnap(
            TerrainPiece source, TerrainPiece target,
            List<Transform> sourcePoints, List<Transform> targetPoints,
            Camera camera, bool aimed, ref float best, ref Vector3 correction)
        {
            if (source.IsVerticalWall == target.IsVerticalWall) return false;
            TerrainPiece surface = source.IsVerticalWall ? target : source;
            bool wallIsSource = source.IsVerticalWall;
            List<Transform> surfacePoints = wallIsSource ? targetPoints : sourcePoints;
            List<Transform> wallPoints = wallIsSource ? sourcePoints : targetPoints;

            // The two lower wall guideline points are indices 0 and 2.
            Vector3 wa = wallPoints[0].position;
            Vector3 wb = wallPoints[2].position;
            Vector2 wallSpan = new Vector2(wb.x - wa.x, wb.z - wa.z);
            if (wallSpan.sqrMagnitude < 0.01f) return false;

            Vector3 surfaceCentre = Vector3.zero;
            for (int i = 0; i < 4; i++) surfaceCentre += surfacePoints[i].position;
            surfaceCentre *= 0.25f;

            bool found = false;
            bool lavaFlatJoin = IsLavaFlatWallFloorJoin(source, target);
            for (int edge = 0; edge < 4; ++edge)
            {
                Vector3 sa = surfacePoints[FloorEdges[edge, 0]].position;
                Vector3 sb = surfacePoints[FloorEdges[edge, 1]].position;
                Vector2 surfaceSpan = new Vector2(sb.x - sa.x, sb.z - sa.z);
                if (surfaceSpan.sqrMagnitude < 0.01f) continue;
                float spanDifference = Mathf.Abs(surfaceSpan.magnitude - wallSpan.magnitude);
                float parallel = Mathf.Abs(Vector2.Dot(surfaceSpan.normalized, wallSpan.normalized));
                if (spanDifference > 0.10f || parallel < 0.995f) continue;

                Vector3 targetEdgeA = wallIsSource ? sa : wa;
                Vector3 targetEdgeB = wallIsSource ? sb : wb;
                float aimDistance = ScreenDistanceToEdge(camera, targetEdgeA, targetEdgeB);
                // Aimed flat Lava floors should snap at their perimeter even
                // when the crosshair is on the surface instead of its edge.
                // The crosshair frequently hits the face of a wall or slope,
                // not the thin projected edge. Relax only for the directly
                // aimed piece; non-aimed neighbours retain the strict radius.
                if (aimDistance > (aimed ? 0.17f : 0.075f) &&
                    !(lavaFlatJoin && aimed)) continue;

                // The wall centreline belongs half its thickness *outside* the
                // terrain perimeter, irrespective of 0/180-degree wall rotation.
                Vector3 midpoint = (sa + sb) * 0.5f;
                Vector3 outward = midpoint - surfaceCentre;
                outward.y = 0f;
                if (outward.sqrMagnitude < 0.0001f) continue;
                outward.Normalize();
                Vector3 desiredWallOffset = outward * 0.05f;
                // Keep surface offsets consistent with its render anchor.
                Vector3 visual = surface.SnapToRenderWorldOffset;
                for (int reverse = 0; reverse < 2; reverse++)
                {
                    Vector3 surfaceA = reverse == 0 ? sa : sb;
                    Vector3 surfaceB = reverse == 0 ? sb : sa;
                    Vector3 moveA = surfaceA + visual + desiredWallOffset - wa;
                    Vector3 moveB = surfaceB + visual + desiredWallOffset - wb;
                    // Match the boundary in XZ, without requiring the vertical
                    // slope profile to equal the flat bottom of a wall.
                    Vector2 mismatch = new Vector2(moveA.x - moveB.x, moveA.z - moveB.z);
                    if (mismatch.sqrMagnitude > 0.0025f) continue;
                    // The two joins are geometrically different:
                    //   slope HIGH edge -> bottom of wall (wall above slope)
                    //   slope LOW edge  -> top of wall (slope above wall)
                    // Determine which end this is from the slope's full height
                    // range, not from which prefab is currently being placed.
                    Vector3 delta = (moveA + moveB) * 0.5f;
                    bool slope = IsSlope(surface);
                    bool lavaWallFloor = !slope && surface.mode == "terrain" &&
                        surface.biome == 32 && !surface.useAshlandsGroundVertexColours &&
                        (wallIsSource ? source : target).mode == "terrain" &&
                        (wallIsSource ? source : target).biome == 32 &&
                        !(wallIsSource ? source : target).useAshlandsGroundVertexColours;
                    float surfaceEdgeY = (sa.y + sb.y) * 0.5f;
                    float wallEdgeY;
                    if (slope)
                    {
                        float minY = float.PositiveInfinity;
                        float maxY = float.NegativeInfinity;
                        for (int i = 0; i < surfacePoints.Count; ++i)
                        {
                            float y = surfacePoints[i].position.y;
                            minY = Mathf.Min(minY, y);
                            maxY = Mathf.Max(maxY, y);
                        }
                        // The high end joins the bottom of a wall above it;
                        // the low end joins the top of a wall below it.
                        bool highEdge = Mathf.Abs(surfaceEdgeY - maxY) <=
                            Mathf.Abs(surfaceEdgeY - minY);
                        wallEdgeY = highEdge
                            ? (wa.y + wb.y) * 0.5f
                            : (wallPoints[1].position.y + wallPoints[3].position.y) * 0.5f;
                        // At the low slope end, shift the surface
                        // down relative to the wall. The correction below is
                        // wall-relative and inverted once if placing a slope.
                        // Increasing its wall-relative Y delta therefore moves
                        // a slope source DOWN, not up.
                        if (!highEdge)
                            surfaceEdgeY += SlopeLowEndSnapDrop;
                    }
                    else
                    {
                        surfaceEdgeY -= TerrainShellDepth;
                        wallEdgeY = (wa.y + wb.y) * 0.5f;
                    }
                    // Existing wall render proxies sit 0.03 m below their
                    // structural guides; account for that on visual joins.
                    if (lavaWallFloor || slope)
                        wallEdgeY -= 0.03f;
                    // This is the displacement needed by the WALL relative to
                    // the surface. Invert it ONCE when the surface is the source.
                    delta.y = surfaceEdgeY + visual.y - wallEdgeY;
                    // delta is always WALL-relative. Invert only when the floor
                    // is the moving source, so the relative drop stays correct.
                    if (lavaFlatJoin)
                    {
                        // Existing C133 correction stays unchanged for a wall
                        // BELOW a floor (the confirmed working junction).
                        delta.y -= LavaWallFloorSnapDrop;
                        // Use the wall's structural vertical midpoint to detect
                        // the ABOVE configuration, independent of its rotation
                        // and whether the wall or floor is the moving piece.
                        float wallBottomY = (wa.y + wb.y) * 0.5f;
                        float wallTopY = (wallPoints[1].position.y +
                            wallPoints[3].position.y) * 0.5f;
                        float wallMiddleY = (wallBottomY + wallTopY) * 0.5f;
                        float floorUndersideY = surfaceEdgeY + visual.y;
                        if (wallMiddleY > floorUndersideY)
                            delta.y -= LavaWallAboveFloorExtraDrop;
                    }
                    float horizontal = new Vector2(delta.x, delta.z).magnitude;
                    if (horizontal > (lavaFlatJoin ? 2.0f : 2.85f) ||
                        Mathf.Abs(delta.y) > 4.50f) continue;
                    float score = lavaFlatJoin
                        ? horizontal * 1.25f + aimDistance * (aimed ? 0.5f : 5f) +
                            Mathf.Abs(delta.y) * 0.055f + (aimed ? 0f : 0.20f) - 0.65f
                        : aimDistance * 5f + horizontal * 0.28f +
                            Mathf.Abs(delta.y) * 0.055f + (aimed ? 0f : 0.20f) - 0.65f;
                    if (score >= best) continue;
                    best = score;
                    correction = wallIsSource ? delta : -delta;
                    found = true;
                }
            }
            return found;
        }

    }
}

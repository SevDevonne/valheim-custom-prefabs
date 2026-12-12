using System;
using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    // The sole accepted wall/surface solution is the translation that places
    // both endpoints of a physical wall face on the same selected surface rim.
    // The wall is never stretched, rotated or snapped to a centre point.
    internal struct PhysicalWallJoint
    {
        internal TerrainPiece Target;
        internal Vector3 Correction;
        internal Vector3 SurfaceEdgeA;
        internal Vector3 SurfaceEdgeB;
        internal bool WallAbove;
        internal int Edge;
        internal bool Slope;
    }

    public sealed partial class TerrainPiece
    {
        internal static bool IsConstrainedWallPair(TerrainPiece moving, TerrainPiece target)
        {
            if (moving == null || target == null ||
                moving.IsVerticalWall == target.IsVerticalWall) return false;
            TerrainPiece wall = moving.IsVerticalWall ? moving : target;
            TerrainPiece surface = moving.IsVerticalWall ? target : moving;
            // Water uses the same four constrained physical joints. Its wall
            // endpoints come from the rotated native mesh, not the structural
            // snappoints. Mixed Water/terrain and mixed Lava/other terrain
            // retain the original behaviour.
            bool matchingWater = wall.mode == "water" && surface.mode == "water";
            bool matchingTerrain = wall.mode == "terrain" && surface.mode == "terrain" &&
                wall.IsLavaTerrain == surface.IsLavaTerrain;
            return wall.geometry == "wall90" &&
                (surface.geometry == "square" ||
                 surface.geometry.StartsWith("slopeRise", StringComparison.Ordinal)) &&
                (matchingWater || matchingTerrain);
        }

        // A translation cannot make two non-parallel 2 m endpoints meet.
        // The original calibrations include 0.5-degree yaw errors, equivalent
        // to 17.5 mm of drift over the edge. Rotate ONLY near-aligned pieces
        // and only during a valid automatic wall/surface placement.
        internal static bool TryConstrainedJointYaw(
            TerrainPiece moving, TerrainPiece stationary, out float yawCorrection)
        {
            yawCorrection = 0f;
            if (!IsConstrainedWallPair(moving, stationary)) return false;
            TerrainPiece surface = moving.IsVerticalWall ? stationary : moving;
            TerrainPiece wall = moving.IsVerticalWall ? moving : stationary;
            bool slope = surface.geometry.StartsWith("slopeRise", StringComparison.Ordinal);
            Vector3 movingAxis, fixedAxis;
            if (moving.IsVerticalWall)
            {
                movingAxis = moving.transform.right;
                if (slope) fixedAxis = surface.transform.forward;
                else
                {
                    Vector3 x = surface.transform.right;
                    Vector3 z = surface.transform.forward;
                    fixedAxis = Mathf.Abs(Vector3.Dot(movingAxis, x)) >
                        Mathf.Abs(Vector3.Dot(movingAxis, z)) ? x : z;
                }
            }
            else
            {
                fixedAxis = wall.transform.right;
                if (slope) movingAxis = surface.transform.forward;
                else
                {
                    Vector3 x = surface.transform.right;
                    Vector3 z = surface.transform.forward;
                    movingAxis = Mathf.Abs(Vector3.Dot(fixedAxis, x)) >
                        Mathf.Abs(Vector3.Dot(fixedAxis, z)) ? x : z;
                }
            }
            movingAxis.y = fixedAxis.y = 0f;
            if (movingAxis.sqrMagnitude < 0.01f || fixedAxis.sqrMagnitude < 0.01f)
                return false;
            yawCorrection = Vector3.SignedAngle(movingAxis, fixedAxis, Vector3.up);
            if (yawCorrection > 90f) yawCorrection -= 180f;
            else if (yawCorrection < -90f) yawCorrection += 180f;
            // Don't silently turn an intentionally differently oriented piece.
            return Mathf.Abs(yawCorrection) <= 6f;
        }

        internal static bool TryWallEndsForSnapping(TerrainPiece wall,
            out Vector3 bf0, out Vector3 bf1, out Vector3 br0, out Vector3 br1,
            out Vector3 tf0, out Vector3 tf1, out Vector3 tr0, out Vector3 tr1)
        {
            return GetWallGeometryEndpoints(wall, out bf0, out bf1,
                out br0, out br1, out tf0, out tf1, out tr0, out tr1);
        }

        // C175.23: Corrections measured by the placed-piece editor, in the
        // moving piece's local axes (with Y remaining world-vertical).
        // Apply at candidate construction, BEFORE the two-joint consistency
        // check and before the nearest-permitted-joint selection. This avoids
        // accepting a mathematically compatible but visually displaced joint.
        //
        // Only material/role/joint combinations supported by the calibration
        // data are corrected. In particular, do not infer a Mistlands offset
        // from the unrelated Mistlands->Mountain reference record.
        private static Vector3 CalibratedJointAdjustment(
            TerrainPiece moving, TerrainPiece stationary,
            bool wallAbove, int surfaceEdge)
        {
            if (moving == null || stationary == null ||
                !IsConstrainedWallPair(moving, stationary))
                return Vector3.zero;

            Vector3 local = Vector3.zero;
            if (moving.IsLavaTerrain && stationary.IsLavaTerrain)
            {
                if (moving.IsVerticalWall)
                {
                    // Both measured wall->Lava surface joints: local Z=-5 cm.
                    // Wall-facing shader compensation is independent of end height.
                    local.z = -0.05f;
                }
                else if (!wallAbove && moving.geometry == "square")
                {
                    // Measured Lava floor -> wall (wall below surface).
                    local.y = -0.10f;
                    local.z = 0.05f;
                }
                else if (!wallAbove && moving.geometry == "slopeRise1" &&
                         surfaceEdge == 3)
                {
                    // Measured Lava Rise1 LOW end -> wall below the surface.
                    local.x = -0.05f;
                    local.y = -0.15f;
                }
            }
            else if (!moving.IsVerticalWall && stationary.IsVerticalWall &&
                     moving.geometry == "square" && stationary.geometry == "wall90" &&
                     moving.mode == "terrain" && stationary.mode == "terrain" &&
                     moving.biome == 8 && stationary.biome == 8 && !wallAbove)
            {
                // Two independent 2026-11-22 placed calibrations: BF square
                // moved onto BF wall, yaw 202.5 and 292.5 degrees.
                // Both require ONLY +0.10 m world Y. Restrict to wall-below
                // relation; do not adjust the opposite physical joint.
                local.y = 0.10f;
            }
            else if (moving.IsVerticalWall && stationary.IsVerticalWall == false &&
                     moving.mode == "terrain" && stationary.mode == "terrain" &&
                     moving.biome == 4 && stationary.biome == 4)
            {
                // Three measured Mountain wall joints. Local wall-depth
                // correction is always +10 cm. Their distinct elevations
                // are selected by the physical above/below joint relation.
                local.z = 0.10f;
                local.y = wallAbove ? -0.20f : -0.05f;
            }
            if (local.sqrMagnitude < 0.0000001f) return Vector3.zero;
            return moving.transform.rotation * new Vector3(local.x, 0f, local.z) +
                   Vector3.up * local.y;
        }

        // Automatic placement should only own the intended physical END.
        // Aiming at a wall's centre or the middle of a floor must remain free.
        // The manual Corner 1-4 path is intentionally unaffected.
        internal static bool IsNearAutomaticSnapBoundary(
            TerrainPiece target, Vector3 hit, float tolerance)
        {
            if (target == null) return false;
            // Preserve the legacy auto-snapping for curved corners and other
            // unsupported shapes until they have a verified physical rim.
            if (target.geometry != "square" && target.geometry != "wall90" &&
                !target.geometry.StartsWith("slopeRise", StringComparison.Ordinal))
                return true;
            if (target.IsVerticalWall && target.geometry == "wall90")
            {
                Vector3 bf0, bf1, br0, br1, tf0, tf1, tr0, tr1;
                if (!GetWallGeometryEndpoints(target, out bf0, out bf1,
                    out br0, out br1, out tf0, out tf1, out tr0, out tr1))
                    return false;
                float bottom = (bf0.y + bf1.y + br0.y + br1.y) * 0.25f;
                float top = (tf0.y + tf1.y + tr0.y + tr1.y) * 0.25f;
                return Mathf.Min(Mathf.Abs(hit.y - bottom),
                    Mathf.Abs(hit.y - top)) <= tolerance;
            }
            Vector3[] rim = new Vector3[4];
            if (!TryGetSurfaceRimPoints(target, rim)) return false;
            float toleranceSq = tolerance * tolerance;
            Vector2 h = new Vector2(hit.x, hit.z);
            for (int edge = 0; edge < 4; ++edge)
            {
                Vector3 p = rim[FloorEdges[edge, 0]];
                Vector3 q = rim[FloorEdges[edge, 1]];
                Vector2 a = new Vector2(p.x, p.z);
                Vector2 v = new Vector2(q.x - p.x, q.z - p.z);
                float t = v.sqrMagnitude > 0.000001f
                    ? Mathf.Clamp01(Vector2.Dot(h - a, v) / v.sqrMagnitude) : 0f;
                if ((h - (a + v * t)).sqrMagnitude <= toleranceSq)
                    return true;
            }
            return false;
        }

        internal static void CollectConstrainedWallJoints(
            TerrainPiece moving, TerrainPiece stationary,
            List<PhysicalWallJoint> output)
        {
            if (!IsConstrainedWallPair(moving, stationary)) return;
            TerrainPiece wall = moving.IsVerticalWall ? moving : stationary;
            TerrainPiece surface = moving.IsVerticalWall ? stationary : moving;
            bool wallMoving = moving.IsVerticalWall;
            Vector3 bf0, bf1, br0, br1, tf0, tf1, tr0, tr1;
            if (!GetWallGeometryEndpoints(wall, out bf0, out bf1,
                out br0, out br1, out tf0, out tf1, out tr0, out tr1)) return;

            Vector3[] rim = new Vector3[4];
            if (!TryGetSurfaceRimPoints(surface, rim)) return;
            Vector3 centre = (rim[0] + rim[1] + rim[2] + rim[3]) * 0.25f;
            bool slope = surface.geometry.StartsWith("slopeRise", StringComparison.Ordinal);

            // Straight slopes: ONLY x=-half (low) and x=+half (high).
            // Floors: any of the four level perimeter edges.
            for (int edge = 0; edge < 4; ++edge)
            {
                int ia = FloorEdges[edge, 0];
                int ib = FloorEdges[edge, 1];
                Vector3 sa = rim[ia], sb = rim[ib];
                if (Mathf.Abs(sa.y - sb.y) > 0.005f) continue;
                if (slope && !(edge == 1 || edge == 3)) continue;
                Vector3 centreEdge = (sa + sb) * 0.5f;
                Vector3 outward = centreEdge - centre;
                outward.y = 0f;
                if (outward.sqrMagnitude < 0.01f) continue;
                outward.Normalize();

                // Pick the wall face pointing towards the surface interior.
                // Unlike the old solver, this is the actual end plane, not
                // the wall centreline or one arbitrary render vertex.
                Vector3 wallFront = (bf0 + bf1) * 0.5f;
                Vector3 wallRear = (br0 + br1) * 0.5f;
                bool frontIsInner = Vector3.Dot(wallFront - wallRear, outward) < 0f;
                for (int relation = 0; relation < 2; ++relation)
                {
                    bool above = relation == 0;
                    if (Snapping.WallJointMode == 1 && !above) continue;
                    if (Snapping.WallJointMode == 2 && above) continue;
                    Vector3 wa = above ? (frontIsInner ? bf0 : br0)
                        : (frontIsInner ? tf0 : tr0);
                    Vector3 wb = above ? (frontIsInner ? bf1 : br1)
                        : (frontIsInner ? tf1 : tr1);
                    Vector3 targetA = sa + (above ? Vector3.down * TerrainShellDepth : Vector3.zero);
                    Vector3 targetB = sb + (above ? Vector3.down * TerrainShellDepth : Vector3.zero);
                    Vector3 aw = wb - wa, at = targetB - targetA;
                    if (Mathf.Abs(aw.magnitude - at.magnitude) > 0.025f ||
                        aw.sqrMagnitude < 0.1f || at.sqrMagnitude < 0.1f ||
                        Mathf.Abs(Vector3.Dot(aw.normalized, at.normalized)) < 0.999f) continue;
                    if (Vector3.Dot(aw, at) < 0f)
                    {
                        Vector3 temp = wa; wa = wb; wb = temp;
                    }
                    Vector3 da = targetA - wa;
                    Vector3 db = targetB - wb;
                    if ((da - db).sqrMagnitude > 0.0001f) continue; // 1 cm
                    Vector3 translation = (da + db) * 0.5f;
                    Vector3 movingCorrection = wallMoving ? translation : -translation;
                    movingCorrection += CalibratedJointAdjustment(
                        moving, stationary, above, edge);
                    float horizontal = new Vector2(movingCorrection.x, movingCorrection.z).magnitude;
                    if (horizontal > 2.85f || Mathf.Abs(movingCorrection.y) > 4.5f) continue;

                    output.Add(new PhysicalWallJoint
                    {
                        Target = stationary,
                        Correction = movingCorrection,
                        SurfaceEdgeA = sa,
                        SurfaceEdgeB = sb,
                        WallAbove = above,
                        Edge = edge,
                        Slope = slope
                    });
                }
            }
        }
    }
}

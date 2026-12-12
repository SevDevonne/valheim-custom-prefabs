using System;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    // Canonical connection geometry. The piece root defines placement space;
    // biome-specific render transforms are converted back to that space here.
    // Moving these methods does not change their measured/calibrated results.
    public sealed partial class TerrainPiece
    {
        // Render offsets must not be subtracted differently by sculpting and
        // biome blending. Keep the historical world-Y convention unchanged.
        internal float NominalWorldHeight(float worldHeight) =>
            worldHeight - renderOffsetY;

        private Vector3 RenderAnchorLocal() =>
            previewAnchorLocal + Vector3.up * renderOffsetY;

        private Vector3 PlacementSurfaceAnchorLocal() =>
            mode == "terrain" && biome == 4 && IsVerticalWall
                ? previewAnchorLocal + Vector3.up * -0.1f
                : previewAnchorLocal;

        internal Vector3 SnapToRenderWorldOffset =>
            transform.TransformVector(RenderAnchorLocal() -
                (mode == "terrain" && biome == 4 && !IsVerticalWall
                    ? RenderAnchorLocal() : PlacementSurfaceAnchorLocal()));

        private void GetStructuralCorners(Vector3[] lower, Vector3[] upper)
        {
            float h = footprint * 0.5f;
            float hx = footprint * 0.5f;
            Vector3 anchor = mode == "terrain" && biome == 4 && !IsVerticalWall
                ? RenderAnchorLocal() : PlacementSurfaceAnchorLocal();
            float y = anchor.y + 0.025f;
            float cx = anchor.x, cz = anchor.z;
            for (int i = 0; i < 4; i++)
            {
                float x = (i == 1 || i == 2) ? hx : -hx;
                float z = i >= 2 ? h : -h;
                lower[i] = new Vector3(cx + x, y, cz + z);
                upper[i] = new Vector3(cx + x, y + ProfileHeight(x, z), cz + z);
            }
        }

        // Read the exact preview/live top mesh rather than reconstructing its
        // corners from footprint, pivot, render offset, and nominal rise.
        // This also respects sculpted vertices on existing placed surfaces.
        private static bool TryGetSurfaceRimPoints(TerrainPiece surface,
            Vector3[] worldRim)
        {
            if (surface == null || worldRim == null || worldRim.Length < 4 ||
                (surface.geometry != "square" &&
                 !surface.geometry.StartsWith("slopeRise", StringComparison.Ordinal)))
                return false;

            Transform frame = surface.realPiece
                ? (surface.child != null ? surface.child.transform : null)
                : (surface.ghostVisual != null ? surface.ghostVisual.transform : null);
            MeshFilter sourceFilter = surface.realPiece
                ? surface.filter
                : (surface.ghostVisual != null
                    ? surface.ghostVisual.GetComponent<MeshFilter>() : null);
            Mesh renderedMesh = sourceFilter != null ? sourceFilter.sharedMesh : null;
            if (frame == null || renderedMesh == null) return false;

            int cells = surface.footprint == 4 ? 16 : 8;
            Vector3[] vertices = renderedMesh.vertices;
            if (vertices.Length < (cells + 1) * (cells + 1)) return false;
            // A surface may be displayed in a material-specific render frame:
            // e.g. Lava's -0.90 m shader proxy, or Mountain's -0.30 m
            // render offset. Those translations are NOT placement geometry.
            // Use the exact displayed/preview mesh (including sculpt/seams),
            // but express its rim in the parent piece's placement frame.
            // This is equivalent to the nominal-height normalization already
            // used by SculptConnections, and is independent of biome names.
            Vector3 placementOrigin = surface.transform.TransformPoint(
                surface.PlacementSurfaceAnchorLocal());
            Vector3 visualFrameTranslation = frame.position - placementOrigin;
            for (int corner = 0; corner < 4; ++corner)
            {
                int x = (corner == 1 || corner == 2) ? cells : 0;
                int z = corner >= 2 ? cells : 0;
                worldRim[corner] = frame.TransformPoint(
                    vertices[z * (cells + 1) + x]) - visualFrameTranslation;
            }
            return true;
        }

        // Read the actual visible wall geometry for BOTH placement directions.
        // Live walls render through VH_WallRender, while ghosts render through
        // VH_GhostFilledShape. Their transforms differ: only the physical
        // renderer endpoints can be used to create a no-overlap butt joint.
        private static bool GetWallGeometryEndpoints(TerrainPiece wall,
            out Vector3 bottomFrontA, out Vector3 bottomFrontB,
            out Vector3 bottomRearA, out Vector3 bottomRearB,
            out Vector3 topFrontA, out Vector3 topFrontB,
            out Vector3 topRearA, out Vector3 topRearB)
        {
            bottomFrontA = bottomFrontB = bottomRearA = bottomRearB = Vector3.zero;
            topFrontA = topFrontB = topRearA = topRearB = Vector3.zero;
            if (wall == null || wall.geometry != "wall90") return false;

            if (wall.mode == "water" && wall.geometry == "wall90")
            {
                // Water walls use a 9x9 flat square turned -90 degrees,
                // unlike terrain walls which have front/rear vertex arrays.
                // Read the displayed quad from the actual placed/ghost mesh.
                // The water shell is extruded 10 cm from this plane, so build
                // its physical front/rear faces from the same transform.
                Transform waterFrame = wall.realPiece
                    ? (wall.child != null ? wall.child.transform : null)
                    : (wall.ghostVisual != null ? wall.ghostVisual.transform : null);
                MeshFilter waterSourceFilter = wall.realPiece ? wall.filter
                    : (wall.ghostVisual != null
                        ? wall.ghostVisual.GetComponent<MeshFilter>() : null);
                Mesh shown = waterSourceFilter != null ? waterSourceFilter.sharedMesh : null;
                if (waterFrame == null || shown == null) return false;
                int cells = wall.footprint == 4 ? 16 : 8;
                int side = cells + 1;
                Vector3[] v = shown.vertices;
                if (v.Length != side * side) return false;

                // local z=0 is the bottom after the -90 degree wall tilt;
                // local z=cells is its top. Use the actual shader-facing plane,
                // not the structural midpoint or wall guide points.
                bottomFrontA = waterFrame.TransformPoint(v[0]);
                bottomFrontB = waterFrame.TransformPoint(v[cells]);
                topFrontA = waterFrame.TransformPoint(v[cells * side]);
                topFrontB = waterFrame.TransformPoint(v[cells * side + cells]);
                Vector3 depth = waterFrame.TransformVector(Vector3.down * TerrainShellDepth);
                bottomRearA = bottomFrontA + depth;
                bottomRearB = bottomFrontB + depth;
                topRearA = topFrontA + depth;
                topRearB = topFrontB + depth;
                return true;
            }

            Transform frame = wall.realPiece
                ? (wall.wallObject != null ? wall.wallObject.transform : null)
                : (wall.ghostVisual != null ? wall.ghostVisual.transform : null);
            MeshFilter sourceFilter = wall.realPiece
                ? (wall.wallObject != null
                    ? wall.wallObject.GetComponent<MeshFilter>() : null)
                : (wall.ghostVisual != null
                    ? wall.ghostVisual.GetComponent<MeshFilter>() : null);
            Mesh visibleMesh = sourceFilter != null ? sourceFilter.sharedMesh : null;
            if (frame == null || visibleMesh == null) return false;

            Vector3[] vertices = visibleMesh.vertices;
            int frontCount = vertices.Length / 2;
            if (frontCount < 4 || (frontCount & 1) != 0 ||
                vertices.Length != frontCount * 2) return false;
            int lastBottom = frontCount - 2;
            int rear = frontCount;
            bottomFrontA = frame.TransformPoint(vertices[0]);
            topFrontA = frame.TransformPoint(vertices[1]);
            bottomFrontB = frame.TransformPoint(vertices[lastBottom]);
            topFrontB = frame.TransformPoint(vertices[lastBottom + 1]);
            bottomRearA = frame.TransformPoint(vertices[rear]);
            topRearA = frame.TransformPoint(vertices[rear + 1]);
            bottomRearB = frame.TransformPoint(vertices[rear + lastBottom]);
            topRearB = frame.TransformPoint(vertices[rear + lastBottom + 1]);

            if (wall.IsLavaTerrain && wall.realPiece)
            {
                // UpdateWall() renders through a +0.95 m child-local proxy
                // to compensate the Lava shader. It does NOT change the
                // physical wall position. Use the actual rendered endpoints,
                // like Meadows/Black Forest/Swamp, minus that proxy translation.
                if (wall.child == null) return false;
                Vector3 shaderProxy = wall.child.transform.TransformVector(
                    Vector3.forward * 0.95f);
                bottomFrontA -= shaderProxy;
                bottomFrontB -= shaderProxy;
                bottomRearA -= shaderProxy;
                bottomRearB -= shaderProxy;
                topFrontA -= shaderProxy;
                topFrontB -= shaderProxy;
                topRearA -= shaderProxy;
                topRearB -= shaderProxy;
            }
            return true;
        }


        internal bool HasStraightSurfaceRim => !IsVerticalWall &&
            (geometry == "square" ||
             (!string.IsNullOrEmpty(geometry) &&
              geometry.StartsWith("slopeRise", StringComparison.Ordinal)));

        // Automatic surface placement: both endpoints of a physical edge must
        // coincide. A single nearby corner cannot silently choose a different
        // edge or translate a 2m piece across the aimed surface.
        // The wall/surface path retains its C175.23 measured corrections.
        internal static bool TrySurfaceCornerEdgeSnap(
            TerrainPiece moving, TerrainPiece stationary, Vector3 aimedHit,
            float snapDistance, float aimDistance, out Vector3 correction)
        {
            correction = Vector3.zero;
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
            float maxSnapSquared = snapDistance * snapDistance;
            float maxAimSquared = aimDistance * aimDistance;
            float best = float.PositiveInfinity;
            bool found = false;
            // Both surfaces use the same four-corner ordering. Edge indices
            // are derived, not additional selectable snap-point names.
            for (int ti = 0; ti < 4; ++ti)
            {
                Vector3 ta = target[FloorEdges[ti, 0]];
                Vector3 tb = target[FloorEdges[ti, 1]];
                Vector3 tv = tb - ta;
                float targetLengthSquared = tv.sqrMagnitude;
                if (targetLengthSquared < 0.01f) continue;
                float hitT = Mathf.Clamp01(Vector3.Dot(aimedHit - ta, tv) / targetLengthSquared);
                Vector3 nearestHit = ta + tv * hitT;
                Vector2 aimDelta = new Vector2(aimedHit.x - nearestHit.x, aimedHit.z - nearestHit.z);
                if (aimDelta.sqrMagnitude > maxAimSquared) continue;
                Vector3 targetOutward = (ta + tb) * 0.5f - targetCentre;
                targetOutward.y = 0f;
                if (targetOutward.sqrMagnitude < 0.01f) continue;
                targetOutward.Normalize();
                for (int si = 0; si < 4; ++si)
                {
                    Vector3 sa = source[FloorEdges[si, 0]];
                    Vector3 sb = source[FloorEdges[si, 1]];
                    Vector3 sourceOutward = (sa + sb) * 0.5f - sourceCentre;
                    sourceOutward.y = 0f;
                    if (sourceOutward.sqrMagnitude < 0.01f ||
                        Vector3.Dot(sourceOutward.normalized, targetOutward) > -0.95f)
                        continue;
                    // Compare both endpoint orders. Both ends must yield the
                    // same translation; otherwise the edge cannot be flush.
                    for (int reversed = 0; reversed < 2; ++reversed)
                    {
                        Vector3 da = (reversed == 0 ? ta : tb) - sa;
                        Vector3 db = (reversed == 0 ? tb : ta) - sb;
                        if (da.sqrMagnitude > maxSnapSquared ||
                            (da - db).sqrMagnitude > 0.000625f) continue;
                        Vector3 candidate = (da + db) * 0.5f;
                        float score = candidate.sqrMagnitude + aimDelta.sqrMagnitude * 0.01f;
                        if (score >= best) continue;
                        best = score;
                        correction = candidate;
                        found = true;
                    }
                }
            }
            return found;
        }
    }
}

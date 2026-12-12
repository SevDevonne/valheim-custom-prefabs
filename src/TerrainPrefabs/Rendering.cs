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

        // Geometry is taken from the current rendered wall, never the snap/guide mesh.
        private Mesh wallTopCapMesh;
        private MeshRenderer wallTopCapRenderer;

        private void RefreshWallTopCap()
        {
            if (!IsVerticalWall || !realPiece || material == null || child == null) return;
            // The Lava wall uses a displaced shader-compensation proxy.
            // A separate cap built from that proxy can appear as a detached strip.
            // Keep the main wall intact and suppress only its auxiliary top cap.
            if (MaterialProfile != null && MaterialProfile.SuppressWallTopCap)
            {
                if (wallTopCapRenderer != null) wallTopCapRenderer.enabled = false;
                return;
            }
            Mesh visible = UseWallRenderProxy ? wallMesh : filter != null ? filter.sharedMesh : null;
            Transform visibleTransform = UseWallRenderProxy ?
                (wallObject != null ? wallObject.transform : null) : child.transform;
            if (visible == null || visibleTransform == null) return;
            Vector3[] vertices = visible.vertices;
            var points = new List<Vector3>();
            var pairs = new List<int>();
            if (UseWallRenderProxy)
            {
                int half = vertices.Length / 2;
                for (int i = 1; i < half; i += 2) pairs.Add(i);
                if (pairs.Count < 2) return;
                for (int i = 0; i < pairs.Count; i++)
                {
                    int idx = pairs[i];
                    points.Add(transform.InverseTransformPoint(visibleTransform.TransformPoint(vertices[idx])) + Vector3.up * 0.002f);
                    points.Add(transform.InverseTransformPoint(visibleTransform.TransformPoint(vertices[half + idx])) + Vector3.up * 0.002f);
                }
            }
            else
            {
                // Rotated Water wall: choose the highest vertex of each horizontal
                // column in world space, then build a narrow top strip.
                var columns = new SortedDictionary<int, Vector3>();
                for (int i = 0; i < vertices.Length; i++)
                {
                    Vector3 world = visibleTransform.TransformPoint(vertices[i]);
                    Vector3 local = transform.InverseTransformPoint(world);
                    int key = Mathf.RoundToInt(local.x * 1000f);
                    Vector3 previous;
                    if (!columns.TryGetValue(key, out previous) || local.y > previous.y)
                        columns[key] = local;
                }
                if (columns.Count < 2) return;
                foreach (Vector3 v in columns.Values)
                {
                    points.Add(v - Vector3.forward * 0.05f + Vector3.up * 0.002f);
                    points.Add(v + Vector3.forward * 0.05f + Vector3.up * 0.002f);
                }
            }
            int sections = points.Count / 2;
            if (sections < 2) return;
            int[] indices = new int[(sections - 1) * 6];
            for (int i = 0; i < sections - 1; i++)
            {
                int j = i * 6, k = i * 2;
                indices[j] = k; indices[j + 1] = k + 2; indices[j + 2] = k + 1;
                indices[j + 3] = k + 1; indices[j + 4] = k + 2; indices[j + 5] = k + 3;
            }
            if (wallTopCapRenderer == null)
            {
                var cap = new GameObject("VH_WallFloorOrientedTopCap");
                cap.transform.SetParent(transform, false);
                wallTopCapMesh = new Mesh { name = "VH_WallTopCap" };
                cap.AddComponent<MeshFilter>().sharedMesh = wallTopCapMesh;
                wallTopCapRenderer = cap.AddComponent<MeshRenderer>();
                wallTopCapRenderer.sharedMaterial = material;
                wallTopCapRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                wallTopCapRenderer.receiveShadows = false;
                if (surface != null)
                {
                    var block = new MaterialPropertyBlock();
                    surface.GetPropertyBlock(block);
                    if (!block.isEmpty) wallTopCapRenderer.SetPropertyBlock(block);
                }
            }
            wallTopCapRenderer.enabled = true;
            wallTopCapMesh.Clear();
            Quaternion capRotation = mode == "water" ? WallRenderTilt : Quaternion.identity;
            wallTopCapRenderer.transform.localRotation = capRotation;
            Quaternion capInverse = Quaternion.Inverse(capRotation);
            for (int i = 0; i < points.Count; ++i) points[i] = capInverse * points[i];
            wallTopCapMesh.vertices = points.ToArray();
            wallTopCapMesh.triangles = indices;
            var uvCap = new Vector2[points.Count];
            var normalsCap = new Vector3[points.Count];
            for (int i = 0; i < points.Count; ++i)
            {
                Vector3 world = wallTopCapRenderer.transform.TransformPoint(points[i]);
                uvCap[i] = new Vector2(world.x / Mathf.Max(1f, uvScale),
                    world.z / Mathf.Max(1f, uvScale));
                normalsCap[i] = capInverse * Vector3.up;
            }
            wallTopCapMesh.uv = uvCap;
            wallTopCapMesh.uv2 = uvCap;
            wallTopCapMesh.normals = normalsCap;
            wallTopCapMesh.RecalculateBounds();
        }

        private void RefreshFloorOrientedTerrainSides(Mesh source, Vector3[] top)
        {
            if (terrainSideMeshes == null || terrainSideFrames == null) return;
            Vector2[] uv = source.uv;
            Color32[] colors = source.colors32;
            Vector3 centre = Vector3.zero;
            for (int i = 0; i < top.Length; ++i) centre += top[i];
            centre /= Mathf.Max(1, top.Length);
            int count = Mathf.Min(shellRimA.Length, terrainSideMeshes.Length);
            for (int i = 0; i < count; ++i)
            {
                int ai = shellRimA[i], bi = shellRimB[i];
                Vector3 a = top[ai], b = top[bi];
                Vector3 edge = b - a;
                Vector3 outward = new Vector3(edge.z, 0f, -edge.x);
                Vector3 fromCentre = (a + b) * 0.5f - centre;
                fromCentre.y = 0f;
                if (Vector3.Dot(outward, fromCentre) < 0f) outward = -outward;
                if (outward.sqrMagnitude < 1e-10f) outward = Vector3.forward;
                outward.Normalize();

                // Match the Water wall's shader frame exactly: -90 degrees
                // around local X, with a Y-only heading for this perimeter edge.
                // FromToRotation(up, outward) is NOT equivalent: it selects a
                // different roll and can alter terrain shader sampling.
                float yaw = Mathf.Atan2(-outward.x, -outward.z) * Mathf.Rad2Deg;
                bool horizontalCap = IsStraightSlopeHighCap(a, b);
                // Straight slopes use the same floor-local shader frame as their
                // top surface on ALL shell faces. Rotating the longitudinal side
                // frames by -90 degrees makes local-Y shader displacement move
                // sideways instead of upward, separating the rendered strip from
                // the top rim even though their CPU mesh endpoints coincide.
                // Leave flat and corner terrain faces on their established path.
                bool straightSlope = geometry != null &&
                    geometry.StartsWith("slopeRise", StringComparison.Ordinal);
                // Snow's flat floor uses the same terrain shader coordinate frame
                // as its top surface. Rotating its separately rendered rim 90 degrees
                // changes the shader-space displacement direction and can detach
                // the rim visually despite matching CPU vertex coordinates.
                // Keep the existing side frame for other flat terrain materials.
                bool snowFlatFloor = MaterialProfile != null && MaterialProfile.PreserveFlatFloorSideFrame &&
                    geometry == "square" && !IsVerticalWall;
                Quaternion renderRotation = straightSlope || horizontalCap || snowFlatFloor
                    ? Quaternion.identity
                    : Quaternion.Euler(0f, yaw, 0f) * WallRenderTilt;
                Transform frame = terrainSideFrames[i];
                frame.localRotation = renderRotation;
                Quaternion inverse = Quaternion.Inverse(renderRotation);
                Vector3[] verts = {
                    inverse * a, inverse * (a + TerrainShellExtrusion(a)),
                    inverse * b, inverse * (b + TerrainShellExtrusion(b))
                };
                int[] faces = { 0, 1, 2, 2, 1, 3 };
                Vector3 faceNormal = Vector3.Cross(verts[1] - verts[0], verts[2] - verts[0]);
                if (Vector3.Dot(renderRotation * faceNormal,
                    horizontalCap ? Vector3.up : outward) < 0f)
                    faces = new[] { 0, 2, 1, 2, 3, 1 };

                Vector2 ua = uv.Length == top.Length ? uv[ai] : Vector2.zero;
                Vector2 ub = uv.Length == top.Length ? uv[bi] : Vector2.right;
                float uvDepth = TerrainShellDepth / Mathf.Max(1f, uvScale);
                Color32 ca = colors.Length == top.Length ? colors[ai] : SurfaceVertexColour();
                Color32 cb = colors.Length == top.Length ? colors[bi] : SurfaceVertexColour();

                Mesh sideMesh = terrainSideMeshes[i];
                sideMesh.Clear();
                sideMesh.vertices = verts;
                Vector2[] sideUv = WedgeSideUV(ua, ub, a, b, uvDepth);
                sideMesh.uv = sideUv;
                sideMesh.uv2 = sideUv;
                sideMesh.colors32 = new[] { ca, ca, cb, cb };
                sideMesh.triangles = faces;
                // The top two side vertices occupy exactly the same positions as
                // vertices in the sloped surface. Their normals must also match
                // that surface: terrain shaders can use the normal to displace
                // vertices, otherwise the side visually detaches at the seam.
                // Use the same source normal for each paired extrusion vertex
                // to avoid shearing the tiny side quad during displacement.
                Vector3[] topNormals = source.normals;
                Vector3 na = topNormals != null && topNormals.Length == top.Length
                    ? inverse * topNormals[ai] : inverse * Vector3.up;
                Vector3 nb = topNormals != null && topNormals.Length == top.Length
                    ? inverse * topNormals[bi] : inverse * Vector3.up;
                sideMesh.normals = new[] { na, na, nb, nb };
                sideMesh.RecalculateTangents();
                sideMesh.RecalculateBounds();
                Bounds bounds = sideMesh.bounds;
                bounds.Expand(16f);
                sideMesh.bounds = bounds;
            }
        }

        // Reuses the working wall's -90-degree shader frame for each boundary,
        // yawed around the piece so the renderer faces the exposed exterior.
        // Geometry stays in the same child-local coordinates as the top surface.
        private void RefreshWaterShellEdges(Mesh source, Vector3[] top)
        {
            if (waterShellEdgeMeshes == null || waterShellEdgeFrames == null) return;
            Vector2[] uv = source.uv;
            Color32[] colors = source.colors32;
            Vector3 centre = Vector3.zero;
            for (int i = 0; i < top.Length; ++i) centre += top[i];
            centre /= Mathf.Max(1, top.Length);
            int count = Mathf.Min(shellRimA.Length, waterShellEdgeMeshes.Length);
            for (int i = 0; i < count; ++i)
            {
                int ai = shellRimA[i], bi = shellRimB[i];
                Vector3 a = top[ai], b = top[bi];
                Vector3 edge = b - a;
                Vector3 outward = new Vector3(edge.z, 0f, -edge.x);
                Vector3 fromCentre = (a + b) * 0.5f - centre;
                fromCentre.y = 0f;
                if (Vector3.Dot(outward, fromCentre) < 0f) outward = -outward;
                if (outward.sqrMagnitude < 1e-10f) outward = Vector3.forward;
                outward.Normalize();

                // Put every side into the Water shader's known working
                // floor-facing frame: local +Y is the outward world normal.
                // This is the same renderer-rotation / inverse-vertex method
                // used by the working wall, adjusted for each edge heading.
                // Preserve the water wall renderer's fixed -90-degree X tilt.
                // FromToRotation(up, outward) aligns the normal but leaves the
                // shader-sensitive roll unspecified, causing mismatched sampling.
                float yaw = Mathf.Atan2(-outward.x, -outward.z) * Mathf.Rad2Deg;
                bool horizontalCap = IsStraightSlopeHighCap(a, b);
                Quaternion renderRotation = horizontalCap ? Quaternion.identity :
                    Quaternion.Euler(0f, yaw, 0f) * WallRenderTilt;
                Transform frame = waterShellEdgeFrames[i];
                frame.localRotation = renderRotation;
                Quaternion inverse = Quaternion.Inverse(renderRotation);
                Vector3[] verts = {
                    inverse * a, inverse * (a + TerrainShellExtrusion(a)),
                    inverse * b, inverse * (b + TerrainShellExtrusion(b))
                };
                int[] faces = { 0, 1, 2, 2, 1, 3 };
                Vector3 normal = Vector3.Cross(verts[1] - verts[0], verts[2] - verts[0]);
                if (Vector3.Dot(renderRotation * normal,
                    horizontalCap ? Vector3.up : outward) < 0f)
                    faces = new int[] { 0, 2, 1, 2, 3, 1 };
                Vector2 ua = uv.Length == top.Length ? uv[ai] : Vector2.zero;
                Vector2 ub = uv.Length == top.Length ? uv[bi] : Vector2.right;
                float depth = TerrainShellDepth / Mathf.Max(1f, footprint);
                Mesh edgeMesh = waterShellEdgeMeshes[i];
                edgeMesh.Clear();
                edgeMesh.vertices = verts;
                Vector2[] edgeUv = WedgeSideUV(ua, ub, a, b, depth);
                edgeMesh.uv = edgeUv;
                edgeMesh.uv2 = edgeUv;
                Color32 ca = colors.Length == top.Length ? colors[ai] : SurfaceVertexColour();
                Color32 cb = colors.Length == top.Length ? colors[bi] : SurfaceVertexColour();
                edgeMesh.colors32 = new Color32[] { ca, ca, cb, cb };
                edgeMesh.triangles = faces;
                // Water shader samples orientation from the mesh's local
                // normal. A floor-facing local normal maps to the outward
                // direction after the renderer transform.
                edgeMesh.normals = new Vector3[] {
                    Vector3.up, Vector3.up, Vector3.up, Vector3.up
                };
                edgeMesh.RecalculateTangents();
                edgeMesh.RecalculateBounds();
                Bounds bounds = edgeMesh.bounds;
                bounds.Expand(16f);
                edgeMesh.bounds = bounds;
            }
        }

    }
}

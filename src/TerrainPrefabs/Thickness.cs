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

        private struct ShellBoundaryEdge
        {
            internal int a, b, count;
        }

        // Every terrain/water tile shell has exactly 0.10 m VERTICAL depth.
        private const float TerrainShellDepth = 0.10f;

        private Vector3 TerrainShellExtrusion(Vector3 topVertex)
        {
            return Vector3.down * TerrainShellDepth;
        }

        // Legacy high-end horizontal-cap handling is only appropriate when the upper edge extrudes sideways.
        private bool IsStraightSlopeHighCap(Vector3 a, Vector3 b)
        {
            if (string.IsNullOrEmpty(geometry) ||
                !geometry.StartsWith("slopeRise", StringComparison.Ordinal)) return false;
            float highX = footprint * 0.5f;
            const float tolerance = 0.002f;
            return Mathf.Abs(a.x - highX) < tolerance &&
                Mathf.Abs(b.x - highX) < tolerance &&
                Mathf.Abs(TerrainShellExtrusion(a).y) < tolerance &&
                Mathf.Abs(TerrainShellExtrusion(b).y) < tolerance;
        }

        private Vector2[] WedgeSideUV(Vector2 ua, Vector2 ub,
            Vector3 a, Vector3 b, float ordinaryDepth)
        {
            if (IsStraightSlopeHighCap(a, b))
            {
                // The cap extends along +local X. Match the top mesh's local-X UV progression, instead of extending UVs along an arbitrary rim perpendicular (which gives the.
                float u = TerrainShellDepth / Mathf.Max(0.001f, footprint);
                Vector2 extension = new Vector2(u, 0f);
                return new[] { ua, ua + extension, ub, ub + extension };
            }
            Vector2 uvDirection = ub - ua;
            Vector2 perpendicular = uvDirection.sqrMagnitude > 1e-12f
                ? new Vector2(-uvDirection.y, uvDirection.x).normalized : Vector2.up;
            return new[] { ua, ua + perpendicular * ordinaryDepth,
                ub, ub + perpendicular * ordinaryDepth };
        }

        private Vector3[] shellVertices;
        private int[] shellRimA, shellRimB;
        // Water uses independent render frames for each exposed edge.
        private Mesh[] waterShellEdgeMeshes;
        private Transform[] waterShellEdgeFrames;
        // Non-Lava terrain sides render using a floor-oriented shader frame.
        private Mesh[] terrainSideMeshes;
        private Transform[] terrainSideFrames;

        private bool UseFloorOrientedTerrainSides
        {
            get
            {
                TerrainMaterialProfile profile = MaterialProfile;
                return profile != null ? profile.UseFloorOrientedSides
                    : mode == "terrain" && !IsLavaTerrain;
            }
        }

        private static long ShellEdgeKey(int a, int b)
        {
            int lo = Mathf.Min(a, b), hi = Mathf.Max(a, b);
            return ((long)lo << 32) | (uint)hi;
        }

        private static void CountShellEdge(Dictionary<long, ShellBoundaryEdge> edges,
            int a, int b, int[] canonical)
        {
            int ca = canonical[a], cb = canonical[b];
            if (ca == cb) return;
            long key = ShellEdgeKey(ca, cb);
            ShellBoundaryEdge edge;
            if (edges.TryGetValue(key, out edge)) edge.count++;
            else { edge.a = a; edge.b = b; edge.count = 1; }
            edges[key] = edge;
        }


        // Floor-oriented visual cap for the top of terrain/water walls.
        private void CreateTerrainShell()
        {
            if (IsVerticalWall && !IsRotatedStillWaterWall || child == null ||
                material == null || filter == null || shellRenderer != null) return;

            Mesh source = filter.sharedMesh;
            if (source == null) return;
            Vector3[] top = source.vertices;
            int[] triangles = source.triangles;
            Vector2[] uv = source.uv;
            Color32[] colors = source.colors32;
            if (top.Length == 0 || triangles.Length == 0) return;

            // Distinct mesh indices can represent the same radial boundary position.
            var ids = new Dictionary<Vector3Int, int>(top.Length);
            var canonical = new int[top.Length];
            for (int i = 0; i < top.Length; i++)
            {
                Vector3 p = top[i];
                var key = new Vector3Int(Mathf.RoundToInt(p.x * 10000f),
                    Mathf.RoundToInt(p.y * 10000f), Mathf.RoundToInt(p.z * 10000f));
                int id;
                if (!ids.TryGetValue(key, out id))
                { id = ids.Count; ids.Add(key, id); }
                canonical[i] = id;
            }
            var edges = new Dictionary<long, ShellBoundaryEdge>();
            for (int t = 0; t < triangles.Length; t += 3)
            {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                if (Vector3.Cross(top[b] - top[a], top[c] - top[a]).sqrMagnitude < 1e-12f)
                    continue;
                CountShellEdge(edges, a, b, canonical);
                CountShellEdge(edges, b, c, canonical);
                CountShellEdge(edges, c, a, canonical);
            }
            var rim = new List<ShellBoundaryEdge>();
            foreach (ShellBoundaryEdge edge in edges.Values)
                if (edge.count == 1) rim.Add(edge);

            int count = top.Length;
            shellRimA = new int[rim.Count];
            shellRimB = new int[rim.Count];
            shellVertices = new Vector3[count + rim.Count * 4];
            var shellUV = new Vector2[shellVertices.Length];
            var shellColors = new Color32[shellVertices.Length];
            var shellTriangles = new int[triangles.Length +
                ((mode == "water" || UseFloorOrientedTerrainSides) ? 0 : rim.Count * 6)];
            for (int i = 0; i < count; i++)
            {
                shellUV[i] = uv.Length == count ? uv[i] : Vector2.zero;
                shellColors[i] = colors.Length == count ? colors[i] : SurfaceVertexColour();
            }
            for (int t = 0; t < triangles.Length; t += 3)
            {
                shellTriangles[t] = triangles[t];
                shellTriangles[t + 1] = triangles[t + 2];
                shellTriangles[t + 2] = triangles[t + 1];
            }
            for (int i = 0; i < rim.Count; i++)
            {
                int a = rim[i].a, b = rim[i].b;
                shellRimA[i] = a;
                shellRimB[i] = b;
                int v = count + i * 4, t = triangles.Length + i * 6;
                Vector2 ua = uv.Length == count ? uv[a] : Vector2.zero;
                Vector2 ub = uv.Length == count ? uv[b] : Vector2.zero;
                float uvDepth = TerrainShellDepth / (mode == "terrain"
                    ? Mathf.Max(1f, uvScale) : Mathf.Max(1f, footprint));
                Vector2[] mapped = WedgeSideUV(ua, ub, top[a], top[b], uvDepth);
                shellUV[v] = mapped[0];
                shellUV[v + 1] = mapped[1];
                shellUV[v + 2] = mapped[2];
                shellUV[v + 3] = mapped[3];
                shellColors[v] = shellColors[v + 1] = shellColors[a];
                shellColors[v + 2] = shellColors[v + 3] = shellColors[b];
                if (mode != "water" && !UseFloorOrientedTerrainSides)
                {
                    shellTriangles[t] = v;
                    shellTriangles[t + 1] = v + 1;
                    shellTriangles[t + 2] = v + 2;
                    shellTriangles[t + 3] = v + 2;
                    shellTriangles[t + 4] = v + 1;
                    shellTriangles[t + 5] = v + 3;
                }
            }
            shellMesh = new Mesh();
            shellMesh.name = "VH_RenderSurfaceUnderside";
            shellMesh.vertices = shellVertices;
            shellMesh.uv = shellUV;
            shellMesh.uv2 = shellUV;
            shellMesh.colors32 = shellColors;
            shellMesh.triangles = shellTriangles;
            var shell = new GameObject("VH_RenderSurfaceShell");
            shell.transform.SetParent(child.transform, false);
            // Match the 90-degree renderer orientation used by vertical water/ terrain surfaces.
            shell.transform.localRotation = TerrainShellRenderRotation();
            shell.AddComponent<MeshFilter>().sharedMesh = shellMesh;
            shellRenderer = shell.AddComponent<MeshRenderer>();
            shellRenderer.sharedMaterial = material;
            shellRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            shellRenderer.receiveShadows = false;
            var block = new MaterialPropertyBlock();
            surface.GetPropertyBlock(block);
            if (!block.isEmpty) shellRenderer.SetPropertyBlock(block);
            if (mode == "water" && rim.Count > 0)
            {
                waterShellEdgeMeshes = new Mesh[rim.Count];
                waterShellEdgeFrames = new Transform[rim.Count];
                for (int i = 0; i < rim.Count; ++i)
                {
                    var edgeObject = new GameObject("VH_WaterShellEdge_" + i);
                    edgeObject.transform.SetParent(child.transform, false);
                    waterShellEdgeFrames[i] = edgeObject.transform;
                    Mesh edgeMesh = new Mesh();
                    edgeMesh.name = "VH_WaterShellEdgeMesh_" + i;
                    waterShellEdgeMeshes[i] = edgeMesh;
                    edgeObject.AddComponent<MeshFilter>().sharedMesh = edgeMesh;
                    var renderer = edgeObject.AddComponent<MeshRenderer>();
                    renderer.sharedMaterial = material;
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    renderer.receiveShadows = false;
                    if (!block.isEmpty) renderer.SetPropertyBlock(block);
                }
            }
            if (UseFloorOrientedTerrainSides && rim.Count > 0)
            {
                terrainSideMeshes = new Mesh[rim.Count];
                terrainSideFrames = new Transform[rim.Count];
                for (int i = 0; i < rim.Count; ++i)
                {
                    var sideObject = new GameObject("VH_FloorOrientedTerrainSide_" + i);
                    sideObject.transform.SetParent(child.transform, false);
                    terrainSideFrames[i] = sideObject.transform;
                    var sideMesh = new Mesh { name = "VH_FloorOrientedTerrainSideMesh_" + i };
                    terrainSideMeshes[i] = sideMesh;
                    sideObject.AddComponent<MeshFilter>().sharedMesh = sideMesh;
                    var renderer = sideObject.AddComponent<MeshRenderer>();
                    renderer.sharedMaterial = material;
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    renderer.receiveShadows = false;
                    if (!block.isEmpty) renderer.SetPropertyBlock(block);
                }
            }
            RefreshTerrainShell();
        }

        // Terrain shells retain their original orientation.
        private Quaternion TerrainShellRenderRotation()
        {
            return mode == "water" ? Quaternion.Euler(180f, 0f, 0f) : Quaternion.identity;
        }

        internal void RefreshTerrainShell()
        {
            if (shellMesh == null || shellVertices == null || filter == null)
                return;
            // Always follow the visible mesh, not the collision/sculpt mesh.
            Mesh source = CurrentShellSourceMesh(filter.sharedMesh);
            if (source == null) return;
            Vector3[] top = source.vertices;
            int count = top.Length;
            if (shellVertices.Length != count + shellRimA.Length * 4) return;
            // Build the shell from the same live surface vertices as the top.
            for (int i = 0; i < count; i++)
                shellVertices[i] = top[i] + TerrainShellExtrusion(top[i]);
            for (int i = 0; i < shellRimA.Length; i++)
            {
                int v = count + i * 4;
                Vector3 a = top[shellRimA[i]], b = top[shellRimB[i]];
                shellVertices[v] = a;
                shellVertices[v + 1] = a + TerrainShellExtrusion(a);
                shellVertices[v + 2] = b;
                shellVertices[v + 3] = b + TerrainShellExtrusion(b);
            }
            // The top mesh may be a render-only biome-blended copy.
            Color32[] visibleColours = source.colors32;
            if (visibleColours.Length == count)
            {
                Color32[] shellColours = shellMesh.colors32;
                if (shellColours.Length == shellVertices.Length)
                {
                    Array.Copy(visibleColours, 0, shellColours, 0, count);
                    for (int i = 0; i < shellRimA.Length; ++i)
                    {
                        int v = count + i * 4;
                        Color32 a = visibleColours[shellRimA[i]];
                        Color32 b = visibleColours[shellRimB[i]];
                        shellColours[v] = shellColours[v + 1] = a;
                        shellColours[v + 2] = shellColours[v + 3] = b;
                    }
                    shellMesh.colors32 = shellColours;
                }
            }
            // The shell renderer is tilted; store its vertices in the inverse local space so its world-space outline still follows the top mesh.
            Quaternion inverseShellRotation = Quaternion.Inverse(TerrainShellRenderRotation());
            Vector3[] rotatedShell = new Vector3[shellVertices.Length];
            for (int i = 0; i < rotatedShell.Length; ++i)
                rotatedShell[i] = inverseShellRotation * shellVertices[i];
            shellMesh.vertices = rotatedShell;
            // Terrain UVs can be regenerated by the terrain renderer after initialization (and following sculpt).
            Vector2[] surfaceUv = source.uv;
            if (surfaceUv != null && surfaceUv.Length == count)
            {
                Vector2[] shellUv = shellMesh.uv;
                float uvDepth = TerrainShellDepth / (mode == "terrain"
                    ? Mathf.Max(1f, uvScale) : Mathf.Max(1f, footprint));
                for (int i = 0; i < count; ++i) shellUv[i] = surfaceUv[i];
                for (int i = 0; i < shellRimA.Length; ++i)
                {
                    int v = count + i * 4;
                    Vector2 a = surfaceUv[shellRimA[i]];
                    Vector2 b = surfaceUv[shellRimB[i]];
                    Vector2[] mapped = WedgeSideUV(a, b,
                        top[shellRimA[i]], top[shellRimB[i]], uvDepth);
                    shellUv[v] = mapped[0];
                    shellUv[v + 1] = mapped[1];
                    shellUv[v + 2] = mapped[2];
                    shellUv[v + 3] = mapped[3];
                }
                shellMesh.uv = shellUv;
                shellMesh.uv2 = shellUv;
            }
            shellMesh.RecalculateNormals();
            if (mode == "water") RefreshWaterShellEdges(source, top);
            else if (UseFloorOrientedTerrainSides) RefreshFloorOrientedTerrainSides(source, top);
            // The downward winding keeps the underside visible from below, but down-facing normals produce nearly black terrain lighting.
            Vector3[] shellNormals = shellMesh.normals;
            int undersideCount = top.Length;
            // Render Water undersides with the same upward LOCAL shader normal as their working top surfaces.
            Vector3[] sourceNormals = source.normals;
            for (int i = 0; i < undersideCount; ++i)
                shellNormals[i] = mode == "water" ? Vector3.up : inverseShellRotation *
                    (sourceNormals.Length == undersideCount ? sourceNormals[i] : Vector3.up);
            // Keep real edge normals on vertical strips.
            for (int i = undersideCount; i < shellNormals.Length; ++i)
            {
                Vector3 edgeNormal = shellNormals[i];
                if (edgeNormal.sqrMagnitude < 0.000001f)
                    edgeNormal = inverseShellRotation * Vector3.forward;
                shellNormals[i] = edgeNormal.normalized;
            }
            shellMesh.normals = shellNormals;
            shellMesh.RecalculateTangents();
            shellMesh.RecalculateBounds();
            Bounds bounds = shellMesh.bounds;
            bounds.Expand(new Vector3(0f, 16f, 0f));
            shellMesh.bounds = bounds;
            InvalidateBiomeOverlays();
        }

        // Render terrain side strips through a floor-oriented local frame.
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    public sealed partial class TerrainPiece
    {
        private static Vector3Int SurfaceKey(Vector3 vertex)
        {
            return new Vector3Int(Mathf.RoundToInt(vertex.x * 1000f),
                Mathf.RoundToInt(vertex.y * 1000f),
                Mathf.RoundToInt(vertex.z * 1000f));
        }

        private static void AddTopNormal(Dictionary<Vector3Int, Vector3> normals,
            Vector3 position, Vector3 normal)
        {
            Vector3Int key = SurfaceKey(position);
            Vector3 previous;
            normals.TryGetValue(key, out previous);
            normals[key] = previous + normal;
        }

        private static void BuildTopNormals(OverlayLayer layer, List<Vector3> vertices,
            List<int> triangles)
        {
            Dictionary<Vector3Int, Vector3> normals = layer.topNormals;
            normals.Clear();
            for (int i = 0; i + 2 < triangles.Count; i += 3)
            {
                Vector3 a = vertices[triangles[i]];
                Vector3 b = vertices[triangles[i + 1]];
                Vector3 c = vertices[triangles[i + 2]];
                Vector3 normal = Vector3.Cross(b - a, c - a);
                if (normal.sqrMagnitude < 0.00000001f) continue;
                if (normal.y < 0f) normal = -normal;
                AddTopNormal(normals, a, normal);
                AddTopNormal(normals, b, normal);
                AddTopNormal(normals, c, normal);
            }
        }

        private static Vector3 TopClearance(OverlayLayer layer, Vector3 position,
            Vector3 fallback)
        {
            Vector3 normal;
            if (!layer.topNormals.TryGetValue(SurfaceKey(position), out normal) ||
                normal.sqrMagnitude < 0.00000001f)
                return fallback;
            return normal.normalized * OverlayFaceClearance;
        }

        private bool AppendOverlayFace(OverlayLayer layer, Vector3 a, Vector3 b,
            Vector3 c, bool topFace, bool undersideFace, float stripWidth, float renderBias,
            Transform overlayFrame,
            List<Vector3> positions, List<Vector2> uvs, List<int> triangles, int layerIndex)
        {
            float triangleMinX = Mathf.Min(a.x, Mathf.Min(b.x, c.x));
            float triangleMaxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
            float triangleMinZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z));
            float triangleMaxZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
            bool nearSeam = false;
            foreach (NativeBiomeBlendEdge edge in layer.surfaceEdges)
            {
                float minX = Mathf.Min(edge.a.x, edge.b.x) - stripWidth;
                float maxX = Mathf.Max(edge.a.x, edge.b.x) + stripWidth;
                float minZ = Mathf.Min(edge.a.z, edge.b.z) - stripWidth;
                float maxZ = Mathf.Max(edge.a.z, edge.b.z) + stripWidth;
                if (triangleMaxX >= minX && triangleMinX <= maxX &&
                    triangleMaxZ >= minZ && triangleMinZ <= maxZ)
                {
                    nearSeam = true;
                    break;
                }
            }
            if (!nearSeam) return true;
            // Three uniform subdivisions avoid mismatched alpha samples along
            // shared triangle edges. Vertices are indexed within each triangle.
            const int divisions = 3;
            const int vertexCount = (divisions + 1) * (divisions + 2) / 2;
            if (positions.Count + vertexCount > MaxStripVerticesPerLayer) return false;

            Vector3 faceNormal = Vector3.Cross(b - a, c - a);
            if (faceNormal.sqrMagnitude < 0.000001f) return true;
            faceNormal.Normalize();
            if (topFace && faceNormal.y < 0f) faceNormal = -faceNormal;
            Vector3 centre = (a + b + c) / 3f;
            if (!topFace && !undersideFace)
            {
                Vector3 outward = centre - transform.position;
                outward.y = 0f;
                if (Vector3.Dot(faceNormal, outward) < 0f)
                    faceNormal = -faceNormal;
            }
            Vector3 faceClearance = faceNormal * OverlayFaceClearance;
            Vector3 renderA = OverlayRenderPoint(layer, a,
                topFace, undersideFace, faceClearance, renderBias);
            Vector3 renderB = OverlayRenderPoint(layer, b,
                topFace, undersideFace, faceClearance, renderBias);
            Vector3 renderC = OverlayRenderPoint(layer, c,
                topFace, undersideFace, faceClearance, renderBias);
            int first = positions.Count;
            int visibleBefore = layer.visibleVertices;
            for (int i = 0; i <= divisions; ++i)
            for (int j = 0; j <= divisions - i; ++j)
            {
                float u = i / (float)divisions, v = j / (float)divisions;
                Vector3 world = a + (b - a) * u + (c - a) * v;
                Vector3 renderPoint = renderA + (renderB - renderA) * u + (renderC - renderA) * v;
                byte alpha = SurfaceAlpha(world, topFace, undersideFace, layerIndex);
                if (alpha != 0) ++layer.visibleVertices;
                positions.Add(overlayFrame.InverseTransformPoint(renderPoint));
                uvs.Add(SurfaceProjection(world, topFace, undersideFace, layer));
                layer.colours.Add(new Color32(255, 255, 255, alpha));
            }
            if (visibleBefore == layer.visibleVertices)
            {
                positions.RemoveRange(first, vertexCount);
                uvs.RemoveRange(first, vertexCount);
                layer.colours.RemoveRange(first, vertexCount);
                return true;
            }
            for (int i = 0; i < divisions; ++i)
            for (int j = 0; j < divisions - i; ++j)
            {
                int row = first + i * (divisions + 1) - i * (i - 1) / 2;
                int next = row + divisions + 1 - i;
                triangles.Add(row + j);
                triangles.Add(next + j);
                triangles.Add(row + j + 1);
                if (j < divisions - i - 1)
                {
                    triangles.Add(row + j + 1);
                    triangles.Add(next + j);
                    triangles.Add(next + j + 1);
                }
            }
            return true;
        }

        private static Vector3 OverlayRenderPoint(OverlayLayer layer, Vector3 vertex,
            bool topFace, bool undersideFace,
            Vector3 faceClearance, float renderBias)
        {
            // Keep each overlay on its receiving face. Extending it onto the
            // adjacent tile double-blends the shared edge and creates halos.
            Vector3 clearance = topFace
                ? TopClearance(layer, vertex, Vector3.up * OverlayFaceClearance)
                : undersideFace ? Vector3.down * OverlayFaceClearance : faceClearance;
            return vertex + clearance + Vector3.up * renderBias;
        }

        private static void ReadWorldMesh(Mesh mesh, Transform frame,
            List<Vector3> local, List<int> indices, List<Vector3> world)
        {
            mesh.GetVertices(local);
            mesh.GetTriangles(indices, 0);
            world.Clear();
            if (world.Capacity < local.Count) world.Capacity = local.Count;
            for (int i = 0; i < local.Count; ++i)
                world.Add(frame.TransformPoint(local[i]));
        }

        private void BuildEdgeStripMesh(OverlayLayer layer, Mesh target, float stripWidth, int layerIndex)
        {
            Transform overlayFrame = child.transform;
            List<Vector3> positions = layer.vertices;
            List<Vector2> uvs = layer.uv;
            List<int> triangleIndices = layer.triangles;
            positions.Clear();
            uvs.Clear();
            triangleIndices.Clear();
            layer.colours.Clear();
            layer.visibleVertices = 0;
            float renderBias = ReceiverOverlayHeightCompensation();
            bool overBudget = false;

            List<Vector3> world = layer.meshWorld;
            List<int> indices = layer.meshIndices;
            ReadWorldMesh(target, overlayFrame, layer.meshLocal, indices, world);
            BuildTopNormals(layer, world, indices);
            int topVertexCount = world.Count;
            for (int i = 0; i + 2 < indices.Count; i += 3)
            {
                if (!AppendOverlayFace(layer,
                    world[indices[i]], world[indices[i + 1]],
                    world[indices[i + 2]], true, false, stripWidth, renderBias,
                    overlayFrame, positions, uvs, triangleIndices, layerIndex))
                {
                    overBudget = true;
                    break;
                }
            }

            if (!overBudget && mode == "terrain")
            {
                // Non-Lava pieces draw the exposed rim as individual meshes.
                if (UseFloorOrientedTerrainSides && terrainSideMeshes != null &&
                    terrainSideFrames != null)
                {
                    int sideCount = Mathf.Min(terrainSideMeshes.Length,
                        terrainSideFrames.Length);
                    for (int side = 0; side < sideCount && !overBudget; ++side)
                    {
                        Mesh sideMesh = terrainSideMeshes[side];
                        Transform sideFrame = terrainSideFrames[side];
                        if (sideMesh == null || sideFrame == null) continue;
                        ReadWorldMesh(sideMesh, sideFrame, layer.meshLocal,
                            indices, world);
                        for (int j = 0; j + 2 < indices.Count; j += 3)
                        {
                            if (!AppendOverlayFace(layer, world[indices[j]],
                                world[indices[j + 1]], world[indices[j + 2]],
                                false, false, stripWidth, renderBias,
                                overlayFrame, positions, uvs, triangleIndices, layerIndex))
                            {
                                overBudget = true;
                                break;
                            }
                        }
                    }
                }
            }

            if (!overBudget && shellMesh != null && shellRenderer != null)
            {
                Mesh undersideMesh = shellMesh;
                Transform shellFrame = shellRenderer.transform;
                ReadWorldMesh(undersideMesh, shellFrame, layer.meshLocal,
                    indices, world);
                int undersideVertexCount = Mathf.Min(topVertexCount, world.Count);
                for (int j = 0; j + 2 < indices.Count; j += 3)
                {
                    int ia = indices[j], ib = indices[j + 1],
                        ic = indices[j + 2];
                    if (ia >= undersideVertexCount || ib >= undersideVertexCount ||
                        ic >= undersideVertexCount || ia < 0 || ib < 0 || ic < 0)
                        continue;
                    if (!AppendOverlayFace(layer, world[ia], world[ib],
                        world[ic], false, true, stripWidth, renderBias,
                        overlayFrame, positions, uvs,
                        triangleIndices, layerIndex))
                    {
                        overBudget = true;
                        break;
                    }
                }
            }

            layer.overlayMesh.Clear();
            if (overBudget)
            {
                layer.visibleVertices = 0;
                if (!layer.warnedBudget)
                {
                    layer.warnedBudget = true;
                    Jotunn.Logger.LogWarning("[Valerius/BiomeOverlay] Seam strip exceeded " +
                        MaxStripVerticesPerLayer + " vertices on " + name +
                        "; leaving this seam unblended for performance.");
                }
                return;
            }
            layer.warnedBudget = false;
            if (positions.Count == 0) return;
            layer.overlayMesh.SetVertices(positions);
            layer.overlayMesh.SetUVs(0, uvs);
            layer.overlayMesh.SetColors(layer.colours);
            layer.overlayMesh.SetTriangles(triangleIndices, 0);
            layer.overlayMesh.RecalculateBounds();
        }
    }
}

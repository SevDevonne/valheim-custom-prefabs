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

        private int RiseSteps()
        {
            int i = geometry.IndexOf("Rise", StringComparison.Ordinal);
            if (i < 0) return 0;
            int value;
            return int.TryParse(geometry.Substring(i + 4), out value) ? value : 0;
        }

        private float ProfileHeight(float x, float z)
        {
            int rise = RiseSteps();
            if (rise <= 0) return 0f;
            float half = footprint * 0.5f;
            float u = Mathf.Clamp(x + half, 0f, footprint);
            float v = Mathf.Clamp(z + half, 0f, footprint);
            float travel = geometry.StartsWith("slopeInner", StringComparison.Ordinal) ? Mathf.Min(u, v) :
                geometry.StartsWith("slopeOuter", StringComparison.Ordinal) ? Mathf.Max(u, v) : u;
            return travel * rise * 0.5f;
        }

        private float SmoothCornerCentre(float x, float z, float height)
        {
            float rise = RiseSteps() * footprint * 0.5f;
            if (rise <= 0f) return height;
            float half = footprint * 0.5f;
            float u = Mathf.Clamp01((x + half) / footprint);
            float v = Mathf.Clamp01((z + half) / footprint);
            float boundaryFade = Mathf.Clamp01(Mathf.Min(u, 1f - u, v, 1f - v) * 6f);
            if (boundaryFade <= 0f) return height;
            float k = 0.20f; // stronger interior smoothing, zero at the perimeter
            float diff = Mathf.Abs(u - v);
            if (diff >= k) return height;
            float blend = (k - diff) * (k - diff) / (4f * k);
            float correction = (geometry.StartsWith("slopeInner", StringComparison.Ordinal) ? -blend : blend) * rise;
            return height + correction * boundaryFade;
        }

        private void BuildVerticalWall(out Vector3[] vertices, out Vector2[] uv, out int[] triangles)
        {
            bool curved = geometry != "wall90";
            int segments = footprint == 4 ? 16 : 8;
            float half = footprint * 0.5f;
            const float thickness = 0.10f;
            int frontCount = (segments + 1) * 2;
            vertices = new Vector3[frontCount * 2];
            uv = new Vector2[vertices.Length];
            triangles = new int[segments * 24 + 12];
            float a85 = 5f * Mathf.Deg2Rad;
            float co85 = Mathf.Cos(a85), si85 = Mathf.Sin(a85);
            for (int i = 0; i <= segments; ++i)
            {
                float t = i / (float)segments;
                float x, z;
                if (!curved) { x = -half + footprint * t; z = 0f; }
                else
                {
                    float a = t * Mathf.PI * 0.5f;
                    x = (geometry == "wall90Outer" ? -half : half) + half * Mathf.Cos(a);
                    z = -half + half * Mathf.Sin(a);
                }
                int f = i * 2;
                // C160's 5-degree lean skewed even straight wall90 pieces.
                // Keep curved wall shapes unchanged.
                if (!curved)
                {
                    vertices[f] = new Vector3(x, 0f, z);
                    vertices[f + 1] = new Vector3(x, footprint, z);
                }
                else
                {
                    vertices[f] = new Vector3(x * co85, -x * si85, z);
                    vertices[f + 1] = new Vector3(x * co85 + footprint * si85,
                        footprint * co85 - x * si85, z);
                }
                uv[f] = new Vector2(t, 0f);
                uv[f + 1] = new Vector2(t, 1f);
            }
            for (int i = 0; i <= segments; ++i)
            {
                int previous = Mathf.Max(0, i - 1) * 2;
                int next = Mathf.Min(segments, i + 1) * 2;
                Vector3 tangent = vertices[next] - vertices[previous];
                tangent.y = 0f;
                if (tangent.sqrMagnitude < 0.000001f) tangent = Vector3.right;
                tangent.Normalize();
                Vector3 normal = new Vector3(-tangent.z, 0f, tangent.x);
                int f = i * 2, b = frontCount + f;
                Vector3 displacement = normal * thickness;
                vertices[b] = vertices[f] + displacement;
                vertices[b + 1] = vertices[f + 1] + displacement;
                uv[b] = uv[f];
                uv[b + 1] = uv[f + 1];
            }
            int q = 0;
            for (int i = 0; i < segments; ++i)
            {
                int f = i * 2, b = frontCount + f;
                triangles[q++] = f; triangles[q++] = f + 1; triangles[q++] = f + 2;
                triangles[q++] = f + 1; triangles[q++] = f + 3; triangles[q++] = f + 2;
                triangles[q++] = b + 2; triangles[q++] = b + 1; triangles[q++] = b;
                triangles[q++] = b + 2; triangles[q++] = b + 3; triangles[q++] = b + 1;
                triangles[q++] = f + 1; triangles[q++] = b + 1; triangles[q++] = f + 3;
                triangles[q++] = f + 3; triangles[q++] = b + 1; triangles[q++] = b + 3;
                triangles[q++] = f + 2; triangles[q++] = b; triangles[q++] = f;
                triangles[q++] = f + 2; triangles[q++] = b + 2; triangles[q++] = b;
            }
            int last = segments * 2, rear = frontCount;
            triangles[q++] = 0; triangles[q++] = rear; triangles[q++] = 1;
            triangles[q++] = 1; triangles[q++] = rear; triangles[q++] = rear + 1;
            triangles[q++] = last + 1; triangles[q++] = rear + last; triangles[q++] = last;
            triangles[q++] = rear + last + 1; triangles[q++] = rear + last; triangles[q++] = last + 1;
        }

        private void BuildMesh()
        {
            
            {
            int cells = footprint == 4 ? 16 : 8;
            int side = cells + 1;
            var vertices = new Vector3[side * side];
            var normals = new Vector3[vertices.Length];
            var tangents = new Vector4[vertices.Length];
            var uv = new Vector2[vertices.Length];
            var colors = new Color32[vertices.Length];
            var triangles = new int[cells * cells * 6];
            int ti = 0;
            for (int z = 0; z <= cells; z++)
                for (int x = 0; x <= cells; x++)
                {
                    int i = z * side + x;
                    vertices[i] = new Vector3(footprint * x / (float)cells - footprint / 2f, 0f, footprint * z / (float)cells - footprint / 2f);
                    normals[i] = Vector3.up;
                    tangents[i] = new Vector4(1f, 0f, 0f, 1f);
                    colors[i] = SurfaceVertexColour();
                    uv[i] = new Vector2(x / (float)cells, z / (float)cells);
                    if (x == cells || z == cells) continue;
                    int a = i, b = i + 1, c = i + side, d = c + 1;
                    triangles[ti++] = a; triangles[ti++] = c; triangles[ti++] = b;
                    triangles[ti++] = b; triangles[ti++] = c; triangles[ti++] = d;
                }
            if (geometry == "outer" || geometry == "inner" ||
                geometry.StartsWith("slopeOuter", StringComparison.Ordinal) ||
                geometry.StartsWith("slopeInner", StringComparison.Ordinal))
            {
                int radial = cells;
                int angular = cells * 2;
                int stride = radial + 1;
                int zoneVertices = (angular + 1) * stride;
                bool flatQuarter = geometry == "inner" || geometry == "outer";
                int zoneCount = flatQuarter ? 1 : 2;
                vertices = new Vector3[zoneVertices * zoneCount];
                normals = new Vector3[vertices.Length];
                tangents = new Vector4[vertices.Length];
                uv = new Vector2[vertices.Length];
                colors = new Color32[vertices.Length];
                triangles = new int[angular * radial * 6 * zoneCount];
                ti = 0;
                for (int zone = 0; zone < zoneCount; zone++)
                {
                    for (int a = 0; a <= angular; a++)
                    {
                        float edgeX, edgeZ;
                        if (a <= angular / 2)
                        {
                            edgeX = footprint;
                            edgeZ = footprint * a / (float)(angular / 2);
                        }
                        else
                        {
                            edgeX = footprint * (angular - a) / (float)(angular / 2);
                            edgeZ = footprint;
                        }
                        float maxRadius = Mathf.Sqrt(edgeX * edgeX + edgeZ * edgeZ);
                        float co = edgeX / maxRadius, si = edgeZ / maxRadius;
                        for (int r = 0; r <= radial; r++)
                        {
                            int i = zone * zoneVertices + a * stride + r;
                            int region = flatQuarter && geometry == "inner" ? 1 : zone;
                            float distance = region == 0
                                ? footprint * r / (float)radial
                                : footprint + (maxRadius - footprint) * r / radial;
                            float px = -footprint * 0.5f + distance * co;
                            float pz = -footprint * 0.5f + distance * si;
                            vertices[i] = new Vector3(px, 0f, pz);
                            normals[i] = Vector3.up;
                            tangents[i] = new Vector4(1f, 0f, 0f, 1f);
                            colors[i] = SurfaceVertexColour();
                            uv[i] = new Vector2(px / footprint + 0.5f, pz / footprint + 0.5f);
                            if (a == angular || r == radial) continue;
                            int v = i, next = i + 1, row = i + stride, diag = row + 1;
                            triangles[ti++] = v; triangles[ti++] = row; triangles[ti++] = next;
                            triangles[ti++] = next; triangles[ti++] = row; triangles[ti++] = diag;
                        }
                    }
                }
            }
            if (RiseSteps() > 0)
                for (int i = 0; i < vertices.Length; i++)
                {
                    Vector3 v = vertices[i];
                    v.y = ProfileHeight(v.x, v.z);
                    if (geometry.StartsWith("slopeInner", StringComparison.Ordinal) ||
                        geometry.StartsWith("slopeOuter", StringComparison.Ordinal))
                        v.y = SmoothCornerCentre(v.x, v.z, v.y);
                    vertices[i] = v;
                }
            else if (geometry.StartsWith("wall90", StringComparison.Ordinal) &&
                     !IsRotatedStillWaterWall)
            {
                BuildVerticalWall(out vertices, out uv, out triangles);
                normals = new Vector3[vertices.Length];
                tangents = new Vector4[vertices.Length];
                colors = new Color32[vertices.Length];
                for (int i = 0; i < vertices.Length; i++)
                {
                    normals[i] = Vector3.forward;
                    tangents[i] = new Vector4(1, 0, 0, 1);
                    colors[i] = SurfaceVertexColour();
                }
            }
            mesh = new Mesh();
            mesh.name = "VH_NativeSurfaceMesh_" + biome + "_" + mode;
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.tangents = tangents;
            mesh.uv = uv;
            mesh.uv2 = uv;
            if (mode == "water" && IsVerticalWall && !IsRotatedStillWaterWall)
            {
                for (int i = 0; i < colors.Length; i++)
                    colors[i] = new Color32(255, 255, 255, 255);
            }
            mesh.colors32 = colors;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            RestoreDisplacedBounds();
            filter.sharedMesh = mesh;
        
            }
        }

        internal void RestoreDisplacedBounds()
        {
            if (mesh == null) return;
            mesh.RecalculateBounds();
            Bounds bounds = mesh.bounds;
            bounds.Expand(new Vector3(0f, 16f, 0f));
            mesh.bounds = bounds;
        }
    }
}

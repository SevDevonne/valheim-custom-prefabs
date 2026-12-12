using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    internal enum SculptMode { Raise, Lower, Smooth }

    public sealed partial class SculptTile : MonoBehaviour
    {
        private Vector3[] vertexBuffer;
        private Vector3[] baseVertices;
        private Vector3 wallVerticalLocal;
        private Transform sculptFrame;
        private int VertexCount { get { return vertexBuffer != null ? vertexBuffer.Length : 0; } }

        private static readonly HashSet<SculptTile> liveTiles = new HashSet<SculptTile>();
        private HashSet<int> boundary;
        private List<KeyValuePair<int, int>> boundaryEdges;
        private static long EdgeKey(int a, int b)
        {
            int low = Math.Min(a, b), high = Math.Max(a, b);
            return ((long)low << 32) | (uint)high;
        }
        // Identify topological perimeter edges by position, not raw vertex ID.
        private void BuildBoundary()
        {
            boundary = new HashSet<int>();
            boundaryEdges = new List<KeyValuePair<int, int>>();
            Mesh sculpt = terrain.SculptMesh;
            Vector3[] verts = sculpt.vertices;
            int[] tris = sculpt.triangles;
            var canonicalIds = new Dictionary<Vector3Int, int>(verts.Length);
            int[] canonical = new int[verts.Length];
            for (int i = 0; i < verts.Length; ++i)
            {
                Vector3 p = verts[i];
                var key = new Vector3Int(Mathf.RoundToInt(p.x * 10000f),
                    Mathf.RoundToInt(p.y * 10000f),
                    Mathf.RoundToInt(p.z * 10000f));
                int id;
                if (!canonicalIds.TryGetValue(key, out id))
                {
                    id = canonicalIds.Count;
                    canonicalIds.Add(key, id);
                }
                canonical[i] = id;
            }
            var occurrences = new Dictionary<long, int>();
            var representatives = new Dictionary<long, KeyValuePair<int, int>>();
            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                if (Vector3.Cross(verts[b] - verts[a], verts[c] - verts[a]).sqrMagnitude < 1e-12f)
                    continue;
                for (int k = 0; k < 3; ++k)
                {
                    int va = tris[i + k], vb = tris[i + (k + 1) % 3];
                    if (canonical[va] == canonical[vb]) continue;
                    long key = EdgeKey(canonical[va], canonical[vb]);
                    int count;
                    occurrences.TryGetValue(key, out count);
                    occurrences[key] = count + 1;
                    if (count == 0)
                        representatives[key] = new KeyValuePair<int, int>(va, vb);
                }
            }
            foreach (var pair in occurrences)
            {
                if (pair.Value != 1) continue;
                KeyValuePair<int, int> edge = representatives[pair.Key];
                boundary.Add(edge.Key);
                boundary.Add(edge.Value);
                boundaryEdges.Add(edge);
            }
            // Closed wall meshes have no open triangle edges; expose their rim to neighbour sculpting without altering their render geometry.
            if (terrain.IsVerticalWall)
                for (int i = 0; i < sculpt.vertexCount; ++i)
                    boundary.Add(i);
        }
        private const string DataKey = "VH_EditableHeights_v1";
        private TerrainPiece terrain;
        private ZNetView netView;
        private TerrainCollision collision;
        private float[] heights;
        private float[] baseHeights;
        private string lastData;
        private float nextPoll;
        private bool initialized;
        internal bool IsInitialized { get { return initialized; } }

        private void Awake()
        {
            terrain = GetComponent<TerrainPiece>();
            netView = GetComponent<ZNetView>();
            collision = GetComponent<TerrainCollision>();
            liveTiles.Add(this);
            TerrainUpdateScheduler.Register(this);
            enabled = false; // ZDO data is polled centrally.
        }

        private void OnDestroy()
        {
            liveTiles.Remove(this);
            TerrainUpdateScheduler.Unregister(this);
            SeamRefresh.Request();
        }

        internal void ScheduledUpdate()
        {
            
            if (netView == null || !netView.IsValid() || netView.GetZDO() == null ||
                terrain == null || !terrain.SculptReady) return;
            if (!initialized)
            {
                vertexBuffer = terrain.SculptMesh.vertices;
                baseVertices = (Vector3[])vertexBuffer.Clone();
                sculptFrame = terrain.SculptTransform;
                wallVerticalLocal = sculptFrame.InverseTransformVector(Vector3.up);
                heights = new float[VertexCount];
                baseHeights = new float[VertexCount];
                for (int i = 0; i < heights.Length; ++i)
                    heights[i] = baseHeights[i] = IsRotatedWaterWall ? 0f : vertexBuffer[i].y;
                BuildBoundary();
                initialized = true;
                SeamRefresh.Request();

            }
            if (Time.time < nextPoll) return;
            nextPoll = Time.time + 0.25f;
            string data = netView.GetZDO().GetString(DataKey, "");
            if (data != lastData)
            {
                lastData = data;
                if (!string.IsNullOrEmpty(data))
                {
                    Decode(data);
                    ApplyMesh();
                    SeamRefresh.Request();
                }
                else if (heights != null && baseHeights != null && lastData != null)
                {
                    bool changed = false;
                    for (int i = 0; i < heights.Length; i++)
                        if (Mathf.Abs(heights[i] - baseHeights[i]) > 0.00001f) { changed = true; break; }
                    if (changed)
                    {
                        Decode(data);
                        ApplyMesh();
                        SeamRefresh.Request();
                    }
                }
            }

        }

        public void Sculpt(Vector3 worldPoint, float delta)
        {
            SculptConnected(this, worldPoint, delta);
        }

        private string Encode()
        {
            string[] parts = new string[heights.Length];
            for (int i = 0; i < heights.Length; i++)
                parts[i] = heights[i].ToString("R", CultureInfo.InvariantCulture);
            return string.Join(",", parts);
        }

        private void Decode(string encoded)
        {
            for (int i = 0; i < heights.Length; i++) heights[i] = baseHeights[i];
            if (string.IsNullOrEmpty(encoded)) return;
            string[] parts = encoded.Split(',');
            if (parts.Length == 8 && terrain.IsVerticalWall && terrain.geometry == "wall90" &&
                heights.Length > 8 && heights.Length % 4 == 0)
            {
                float[] legacy = new float[8];
                for (int i = 0; i < legacy.Length; i++)
                    if (!float.TryParse(parts[i], NumberStyles.Float,
                        CultureInfo.InvariantCulture, out legacy[i])) return;
                int segments = heights.Length / 4 - 1;
                int backStart = 2 * (segments + 1);
                float half = terrain.footprint * 0.5f;
                float sine = Mathf.Sin(5f * Mathf.Deg2Rad);
                float cosine = Mathf.Cos(5f * Mathf.Deg2Rad);
                for (int side = 0; side < 2; side++)
                for (int top = 0; top < 2; top++)
                {
                    int left = side * 4 + top;
                    int right = left + 2;
                    float leftBase = half * sine + top * terrain.footprint * cosine;
                    float rightBase = -half * sine + top * terrain.footprint * cosine;
                    float leftDelta = legacy[left] - leftBase;
                    float rightDelta = legacy[right] - rightBase;
                    for (int i = 0; i <= segments; i++)
                    {
                        int index = side * backStart + i * 2 + top;
                        heights[index] = baseHeights[index] +
                            Mathf.Lerp(leftDelta, rightDelta, i / (float)segments);
                    }
                }
                return;
            }
            if (parts.Length != heights.Length) return;
            for (int i = 0; i < parts.Length; i++)
                float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out heights[i]);
        }

        private void ApplyMesh()
        {
            
            if (!terrain.SculptReady) return;
            Mesh m = terrain.SculptMesh;
            if (vertexBuffer == null || m.vertexCount != heights.Length ||
                vertexBuffer.Length != heights.Length) return;
            for (int i = 0; i < vertexBuffer.Length; i++)
                vertexBuffer[i] = LocalSculptVertex(i);
            m.vertices = vertexBuffer;
            m.RecalculateNormals();
            terrain.UpdateWall();
            terrain.UpdateSculptedWaterWall();
            terrain.RestoreDisplacedBounds();
            // If a render-only gradient copy is active, sync its sculpted positions now.
            terrain.RefreshRenderOnlySculptGeometry();
            terrain.InvalidateBiomeOverlays();
            if (collision != null) collision.RefreshMesh(m);

        }
    }
}

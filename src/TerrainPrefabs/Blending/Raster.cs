using System;
using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    internal sealed partial class BiomeOverlayCaptureScheduler
    {
        private int[] nearest, queue;
        private bool[] geometryCoverage;
        private float[] projectedX, projectedZ;
        private readonly List<Vector3> rasterVertices = new List<Vector3>(256);
        private readonly List<int> rasterIndices = new List<int>(384);

        private void RasterizeNativeCoverage(Mesh mesh, Transform frame,
            Vector3 centre, float halfSize)
        {
            int size = TerrainPiece.OverlayCaptureResolution;
            Array.Clear(geometryCoverage, 0, geometryCoverage.Length);
            mesh.GetVertices(rasterVertices);
            mesh.GetTriangles(rasterIndices, 0);
            int vertexCount = rasterVertices.Count;
            float scale = size / (2f * halfSize);
            if (projectedX == null || projectedX.Length < vertexCount)
            {
                projectedX = new float[vertexCount];
                projectedZ = new float[vertexCount];
            }
            float[] xs = projectedX;
            float[] ys = projectedZ;
            for (int i = 0; i < vertexCount; ++i)
            {
                Vector3 world = frame.TransformPoint(rasterVertices[i]);
                xs[i] = (world.x - centre.x) * scale + size * 0.5f;
                ys[i] = (world.z - centre.z) * scale + size * 0.5f;
            }
            for (int i = 0; i + 2 < rasterIndices.Count; i += 3)
            {
                int ia = rasterIndices[i], ib = rasterIndices[i + 1], ic = rasterIndices[i + 2];
                if ((uint)ia >= (uint)vertexCount ||
                    (uint)ib >= (uint)vertexCount ||
                    (uint)ic >= (uint)vertexCount) continue;
                float ax = xs[ia], ay = ys[ia];
                float bx = xs[ib], by = ys[ib];
                float cx = xs[ic], cy = ys[ic];
                float area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
                if (Mathf.Abs(area) < 0.00001f) continue;
                float minX = Mathf.Min(ax, Mathf.Min(bx, cx));
                float maxX = Mathf.Max(ax, Mathf.Max(bx, cx));
                float minY = Mathf.Min(ay, Mathf.Min(by, cy));
                float maxY = Mathf.Max(ay, Mathf.Max(by, cy));
                int x0 = Mathf.Max(0, Mathf.FloorToInt(minX));
                int x1 = Mathf.Min(size - 1, Mathf.CeilToInt(maxX));
                int y0 = Mathf.Max(0, Mathf.FloorToInt(minY));
                int y1 = Mathf.Min(size - 1, Mathf.CeilToInt(maxY));
                for (int y = y0; y <= y1; ++y)
                {
                    float py = y + 0.5f;
                    for (int x = x0; x <= x1; ++x)
                    {
                        float px = x + 0.5f;
                        float w0 = (bx - ax) * (py - ay) - (by - ay) * (px - ax);
                        float w1 = (cx - bx) * (py - by) - (cy - by) * (px - bx);
                        float w2 = (ax - cx) * (py - cy) - (ay - cy) * (px - cx);
                        if (area > 0f
                            ? w0 >= -0.0001f && w1 >= -0.0001f && w2 >= -0.0001f
                            : w0 <= 0.0001f && w1 <= 0.0001f && w2 <= 0.0001f)
                            geometryCoverage[y * size + x] = true;
                    }
                }
            }
        }

        private int PopulateNearestCoverage(int count, int size)
        {
            int tail = 0;
            for (int i = 0; i < count; ++i)
            {
                nearest[i] = -1;
                if (!geometryCoverage[i]) continue;
                nearest[i] = i;
                queue[tail++] = i;
            }
            if (tail == 0) return 0;
            int head = 0;
            while (head < tail)
            {
                int current = queue[head++], valid = nearest[current];
                int x = current % size, y = current / size;
                if (x > 0 && nearest[current - 1] < 0)
                { nearest[current - 1] = valid; queue[tail++] = current - 1; }
                if (x + 1 < size && nearest[current + 1] < 0)
                { nearest[current + 1] = valid; queue[tail++] = current + 1; }
                if (y > 0 && nearest[current - size] < 0)
                { nearest[current - size] = valid; queue[tail++] = current - size; }
                if (y + 1 < size && nearest[current + size] < 0)
                { nearest[current + size] = valid; queue[tail++] = current + size; }
            }
            return tail;
        }

    }
}

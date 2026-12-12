using System;
using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    public sealed partial class TerrainPiece
    {
        private struct BlendRimSegment
        {
            internal Vector3 a, b;
        }

        private readonly List<BlendRimSegment> blendRim = new List<BlendRimSegment>();
        private readonly List<Vector3> blendTopVertices = new List<Vector3>();
        private readonly Dictionary<string, int> blendMaterialGroups = new Dictionary<string, int>();
        private float[] blendWeights, blendGroupMaximum, blendGroupTotal;
        private Vector3 blendShellStep;
        private Vector3 blendCentre;
        private Dictionary<Vector3Int, int> blendSampleOffsets;
        private List<byte> blendSampleAlphas;
        private readonly List<Vector3> blendSourceVertices = new List<Vector3>();

        private void PrepareSurfaceField(Mesh target)
        {
            blendSampleOffsets = new Dictionary<Vector3Int, int>();
            blendSampleAlphas = new List<byte>();
            target.GetVertices(blendTopVertices);
            for (int i = 0; i < blendTopVertices.Count; ++i)
                blendTopVertices[i] = child.transform.TransformPoint(blendTopVertices[i]);
            blendRim.Clear();
            blendCentre = child.transform.TransformPoint(target.bounds.center);
            if (shellRimA != null && shellRimB != null)
            {
                int count = Mathf.Min(shellRimA.Length, shellRimB.Length);
                for (int i = 0; i < count; ++i)
                {
                    int a = shellRimA[i], b = shellRimB[i];
                    if ((uint)a >= (uint)blendTopVertices.Count ||
                        (uint)b >= (uint)blendTopVertices.Count) continue;
                    blendRim.Add(new BlendRimSegment
                    {
                        a = blendTopVertices[a], b = blendTopVertices[b]
                    });
                }
            }
            // The shell is extruded in the receiver's local frame, not along
            // its surface normal. Use precisely that displacement for the fold.
            blendShellStep = child.transform.TransformVector(Vector3.up * TerrainShellDepth);
            blendMaterialGroups.Clear();
            int layerCount = biomeOverlays.Count;
            if (blendWeights == null || blendWeights.Length < layerCount)
            {
                blendWeights = new float[layerCount];
                blendGroupMaximum = new float[layerCount];
                blendGroupTotal = new float[layerCount];
            }
            foreach (OverlayLayer layer in biomeOverlays)
            {
                TerrainPiece neighbour = layer.source;
                layer.sourceAvailable = neighbour != null && neighbour.filter != null &&
                    neighbour.child != null && neighbour.material != null &&
                    neighbour.filter.sharedMesh != null && neighbour.filter.sharedMesh.vertexCount > 0;
                TerrainMaterialProfile source = neighbour != null ? neighbour.MaterialProfile : null;
                string key = source != null ? source.Prefix : layer.key.ToString();
                int group;
                if (!blendMaterialGroups.TryGetValue(key, out group))
                {
                    group = blendMaterialGroups.Count;
                    blendMaterialGroups.Add(key, group);
                }
                layer.materialGroup = group;
                layer.sourceRim.Clear();
                if (layer.sourceAvailable && neighbour.shellRimA != null && neighbour.shellRimB != null)
                {
                    neighbour.filter.sharedMesh.GetVertices(blendSourceVertices);
                    int count = Mathf.Min(neighbour.shellRimA.Length, neighbour.shellRimB.Length);
                    for (int i = 0; i < count; i++)
                    {
                        int a = neighbour.shellRimA[i], b = neighbour.shellRimB[i];
                        if ((uint)a >= (uint)blendSourceVertices.Count || (uint)b >= (uint)blendSourceVertices.Count) continue;
                        layer.sourceRim.Add(new BlendRimSegment
                        {
                            a = neighbour.child.transform.TransformPoint(blendSourceVertices[a]),
                            b = neighbour.child.transform.TransformPoint(blendSourceVertices[b])
                        });
                    }
                }
                layer.surfaceEdges.Clear();
                foreach (NativeBiomeBlendEdge logical in layer.edges)
                {
                    // Seam detection works in logical placement coordinates. The
                    // displayed rim can be lower (snow/lava) or slightly shifted.
                    // Anchor the falloff to the actual receiver, retaining the
                    // original logical seam for mirrored native-colour sampling.
                    NativeBiomeBlendEdge aligned = logical;
                    aligned.a = NearestRimTop(logical.a);
                    aligned.b = logical.corner ? aligned.a : NearestRimTop(logical.b);
                    layer.surfaceEdges.Add(aligned);
                }
            }
        }

        private Vector3 NearestRimTop(Vector3 point)
        {
            // Work perpendicular to the shell extrusion so that the same
            // rim position is recovered at the top and bottom of a side.
            Vector3 up = blendShellStep.sqrMagnitude > 0.000001f
                ? blendShellStep.normalized : Vector3.up;
            float closest = float.PositiveInfinity;
            Vector3 result = point;
            foreach (BlendRimSegment rim in blendRim)
            {
                Vector3 edge = rim.b - rim.a;
                Vector3 flatEdge = edge - up * Vector3.Dot(edge, up);
                Vector3 relative = point - rim.a;
                Vector3 flatRelative = relative - up * Vector3.Dot(relative, up);
                float lengthSq = flatEdge.sqrMagnitude;
                float t = lengthSq > 0.000001f
                    ? Mathf.Clamp01(Vector3.Dot(flatRelative, flatEdge) / lengthSq) : 0f;
                float distance = (flatRelative - flatEdge * t).sqrMagnitude;
                if (distance >= closest) continue;
                closest = distance;
                result = rim.a + edge * t;
            }
            return result;
        }

        private void GetSurfaceSample(Vector3 world, bool topFace, bool undersideFace,
            out Vector3 topPoint, out float foldedDepth)
        {
            // Top: measure in actual 3D sculpt coordinates. Side: unfold the
            // exposed rim down its depth. Bottom: measure in the translated
            // underside plane, with the full side traversal already included.
            // A shared point on either rim therefore has exactly the same
            // coordinate/depth pair, regardless of which face evaluates it.
            if (topFace)
            {
                topPoint = world;
                foldedDepth = 0f;
            }
            else if (undersideFace)
            {
                topPoint = world + blendShellStep;
                foldedDepth = blendShellStep.magnitude;
            }
            else
            {
                topPoint = NearestRimTop(world);
                foldedDepth = Mathf.Min(Vector3.Distance(world, topPoint), blendShellStep.magnitude);
            }
        }

        private static float ProjectedDistance(Vector3 point, Vector3 a, Vector3 b)
        {
            float dx = b.x - a.x, dz = b.z - a.z;
            float x = point.x - a.x, z = point.z - a.z;
            float length = dx * dx + dz * dz;
            float t = length > 0.000001f ? Mathf.Clamp01((x * dx + z * dz) / length) : 0f;
            x -= dx * t; z -= dz * t;
            return x * x + z * z;
        }

        private static float SurfaceInfluence(Vector3 topPoint, float foldedDepth,
            OverlayLayer layer)
        {
            if (!layer.sourceAvailable || layer.source == null || layer.blendWidth <= 0f) return 0f;
            float distanceSq = float.PositiveInfinity;
            bool inside = false;
            // A material's field is defined by its own footprint, not the
            // receiver's seam list. At a shared world position it is identical
            // on both sides of an edge or four-way junction.
            foreach (BlendRimSegment rim in layer.sourceRim)
            {
                distanceSq = Mathf.Min(distanceSq, ProjectedDistance(topPoint, rim.a, rim.b));
                if ((rim.a.z > topPoint.z) != (rim.b.z > topPoint.z) &&
                    topPoint.x < rim.a.x + (rim.b.x - rim.a.x) *
                    (topPoint.z - rim.a.z) / (rim.b.z - rim.a.z)) inside = !inside;
            }
            if (layer.sourceRim.Count == 0)
                foreach (NativeBiomeBlendEdge edge in layer.edges)
                    distanceSq = Mathf.Min(distanceSq, ProjectedDistance(topPoint, edge.a, edge.b));
            float distance = inside ? 0f : Mathf.Sqrt(distanceSq);
            float t = Mathf.Clamp01((distance + foldedDepth) / layer.blendWidth);
            return Mathf.Clamp01(1f - t * t * t * (t * (t * 6f - 15f) + 10f));
        }

        private Vector2 SurfaceProjection(Vector3 world, bool topFace, bool undersideFace,
            OverlayLayer layer)
        {
            Vector3 point;
            float depth;
            GetSurfaceSample(world, topFace, undersideFace, out point, out depth);
            // Unfold the shell into the same source-space image instead of
            // sampling one texel down an entire vertical face. Bottom and side
            // use the same depth at their common rim.
            Vector3 inward = blendCentre - point;
            inward.y = 0f;
            if (inward.sqrMagnitude > 0.000001f) point += inward.normalized * depth;
            float extent = 2f * layer.captureHalfSize;
            return new Vector2((point.x - layer.captureCentre.x) / extent + 0.5f,
                (point.z - layer.captureCentre.z) / extent + 0.5f);
        }

        private byte SurfaceAlpha(Vector3 world, bool topFace, bool undersideFace, int layerIndex)
        {
            Vector3 topPoint;
            float foldedDepth;
            GetSurfaceSample(world, topFace, undersideFace, out topPoint, out foldedDepth);
            // The field uses XZ and unfolded depth, so neighbouring triangles
            // and all material layers can reuse the same calculated weights.
            var sampleKey = new Vector3Int(Mathf.RoundToInt(topPoint.x * 1000f),
                Mathf.RoundToInt(topPoint.z * 1000f), Mathf.RoundToInt(foldedDepth * 1000f));
            int offset;
            if (blendSampleOffsets.TryGetValue(sampleKey, out offset))
                return blendSampleAlphas[offset + layerIndex];
            offset = blendSampleAlphas.Count;
            blendSampleOffsets.Add(sampleKey, offset);
            int groupCount = blendMaterialGroups.Count;
            Array.Clear(blendGroupMaximum, 0, groupCount);
            Array.Clear(blendGroupTotal, 0, groupCount);
            for (int i = 0; i < biomeOverlays.Count; ++i)
            {
                OverlayLayer candidate = biomeOverlays[i];
                float weight = SurfaceInfluence(topPoint, foldedDepth, candidate);
                blendWeights[i] = weight;
                int group = candidate.materialGroup;
                blendGroupMaximum[group] = Mathf.Max(blendGroupMaximum[group], weight);
                blendGroupTotal[group] += weight;
            }
            // Multiple tiles of the same material must not dominate a corner.
            // Split each material's strongest influence between its sources.
            float previous = 1f; // native receiver material
            for (int i = 0; i < biomeOverlays.Count; ++i)
            {
                int group = biomeOverlays[i].materialGroup;
                float total = blendGroupTotal[group];
                float weight = total > 0f
                    ? blendWeights[i] * blendGroupMaximum[group] / total : 0f;
                // Convert normalized weights to sequential alpha composition.
                previous += weight;
                blendSampleAlphas.Add((byte)Mathf.RoundToInt(Mathf.Clamp01(weight / previous) * 255f));
            }
            return blendSampleAlphas[offset + layerIndex];
        }

        private void ReleaseSurfaceFieldCache()
        {
            blendSampleOffsets = null;
            blendSampleAlphas = null;
        }
    }
}

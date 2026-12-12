using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    public sealed partial class SculptTile
    {
        // Add only the currently uncovered portion of this visual rim segment.
        static partial void AddBlendSegment(
            Dictionary<SculptTile, List<NativeBiomeBlendEdge>> all,
            SculptTile tile, Vector3 a, Vector3 b, Color32 colour, SculptTile neighbour)
        {
            if (neighbour == null || neighbour.terrain == null || tile == null || tile.terrain == null ||
                tile.terrain.mode != "terrain" || neighbour.terrain.mode != "terrain" ||
                tile.terrain.IsLavaTerrain || neighbour.terrain.IsLavaTerrain) return;
            Vector2 direction = new Vector2(b.x - a.x, b.z - a.z);
            float lengthSq = direction.sqrMagnitude;
            if (lengthSq < 0.0016f) return;
            float length = Mathf.Sqrt(lengthSq);
            List<NativeBiomeBlendEdge> segments;
            if (!all.TryGetValue(tile, out segments))
                all[tile] = segments = new List<NativeBiomeBlendEdge>();

            // Start with the full 0..1 interval and subtract collinear spans already rendered from this exact source material.
            var uncovered = new List<Vector2>(1) { new Vector2(0f, 1f) };
            foreach (NativeBiomeBlendEdge existing in segments)
            {
                if (existing.corner || existing.source != neighbour.terrain)
                    continue;
                Vector2 e0 = new Vector2(existing.a.x - a.x,
                    existing.a.z - a.z);
                Vector2 e1 = new Vector2(existing.b.x - a.x,
                    existing.b.z - a.z);
                if (Mathf.Abs(direction.x * e0.y - direction.y * e0.x) / length > 0.02f ||
                    Mathf.Abs(direction.x * e1.y - direction.y * e1.x) / length > 0.02f)
                    continue;
                float first = Vector2.Dot(e0, direction) / lengthSq;
                float second = Vector2.Dot(e1, direction) / lengthSq;
                float start = Mathf.Max(0f, Mathf.Min(first, second));
                float end = Mathf.Min(1f, Mathf.Max(first, second));
                if (end <= start) continue;
                for (int i = uncovered.Count - 1; i >= 0; --i)
                {
                    Vector2 span = uncovered[i];
                    if (end <= span.x || start >= span.y) continue;
                    uncovered.RemoveAt(i);
                    if (start > span.x)
                        uncovered.Insert(i, new Vector2(span.x, start));
                    if (end < span.y)
                        uncovered.Insert(i, new Vector2(end, span.y));
                }
                if (uncovered.Count == 0) return;
            }
            foreach (Vector2 span in uncovered)
            {
                if ((span.y - span.x) * length < 0.04f) continue;
                segments.Add(new NativeBiomeBlendEdge
                {
                    a = Vector3.Lerp(a, b, span.x),
                    b = Vector3.Lerp(a, b, span.y),
                    otherColour = colour, source = neighbour.terrain
                });
            }
        }

        // Both land materials must receive the other surface along a shared edge.
        static partial void AddMutualLandBlend(
            Dictionary<SculptTile, List<NativeBiomeBlendEdge>> strips,
            SculptTile a, Vector3 a0, Vector3 a1, Color32 aColour,
            SculptTile b, Vector3 b0, Vector3 b1, Color32 bColour)
        {
            // Both receiving meshes must measure their gradient from the SAME physical joint.
            Vector3 seam0 = (a0 + b0) * 0.5f;
            Vector3 seam1 = (a1 + b1) * 0.5f;

            AddBlendSegment(strips, a, seam0, seam1, bColour, b);
            AddBlendSegment(strips, b, seam0, seam1, aColour, a);
        }

        static partial void AddCornerBlend(
            Dictionary<SculptTile, List<NativeBiomeBlendEdge>> all,
            SculptTile tile, Vector3 corner, Color32 colour, SculptTile neighbour)
        {
            List<NativeBiomeBlendEdge> segments;
            if (neighbour == null || neighbour.terrain == null || tile == null || tile.terrain == null ||
                tile.terrain.mode != "terrain" || neighbour.terrain.mode != "terrain" ||
                tile.terrain.IsLavaTerrain || neighbour.terrain.IsLavaTerrain) return;
            if (!all.TryGetValue(tile, out segments))
                all[tile] = segments = new List<NativeBiomeBlendEdge>();
            segments.Add(new NativeBiomeBlendEdge
            {
                a = corner, b = corner, corner = true,
                otherColour = colour,
                source = neighbour.terrain
            });
        }
    }
}

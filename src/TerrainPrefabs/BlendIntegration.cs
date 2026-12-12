using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    // A validated shared perimeter edge with the neighbouring native Heightmap vertex colour.
    internal struct NativeBiomeBlendEdge
    {
        internal Vector3 a, b;
        internal bool corner; // Small visual-only diagonal contact; never sculpt/connect.
        internal Color32 otherColour;
        // Neighbour whose native material supplies the seam appearance.
        internal TerrainPiece source;
    }

    public sealed partial class TerrainPiece
    {
        // Optional implementation lives entirely in TerrainPrefabs/Blending.
        // Removing that folder leaves the core hooks as compile-time no-ops.
        internal static readonly bool BiomeBlendingAvailable = HasBiomeBlending();

        private static bool HasBiomeBlending()
        {
            bool available = false;
            EnableBiomeBlending(ref available);
            return available;
        }

        static partial void EnableBiomeBlending(ref bool available);
        partial void SetBiomeTransitionEdgesCore(List<NativeBiomeBlendEdge> edges, float width);
        partial void InvalidateBiomeOverlaysCore();
        partial void ReleaseBiomeTransitionOverlaysCore();

        internal void SetBiomeTransitionEdges(List<NativeBiomeBlendEdge> edges, float width)
        {
            SetBiomeTransitionEdgesCore(edges, width);
        }

        internal void InvalidateBiomeOverlays() { InvalidateBiomeOverlaysCore(); }
        internal void ReleaseBiomeTransitionOverlays() { ReleaseBiomeTransitionOverlaysCore(); }
    }
    public sealed partial class SculptTile
    {
        static partial void AddBlendSegment(
            Dictionary<SculptTile, List<NativeBiomeBlendEdge>> all,
            SculptTile tile, Vector3 a, Vector3 b, Color32 colour, SculptTile neighbour);

        static partial void AddMutualLandBlend(
            Dictionary<SculptTile, List<NativeBiomeBlendEdge>> strips,
            SculptTile a, Vector3 a0, Vector3 a1, Color32 aColour,
            SculptTile b, Vector3 b0, Vector3 b1, Color32 bColour);

        static partial void AddCornerBlend(
            Dictionary<SculptTile, List<NativeBiomeBlendEdge>> all,
            SculptTile tile, Vector3 corner, Color32 colour, SculptTile neighbour);
    }
}

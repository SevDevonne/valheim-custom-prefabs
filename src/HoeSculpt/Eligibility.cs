using System;
using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    public sealed partial class SculptTile : MonoBehaviour
    {
        private static bool CanBlendBiome(SculptTile tile)
        {
            if (tile == null || tile.terrain == null ||
                tile.terrain.IsVerticalWall ||
                (tile.terrain.mode != "terrain" && tile.terrain.mode != "water"))
                return false;
            // The registered terrain profile, not the scene renderer's exact shader name, defines whether this piece participates in seams.
            TerrainMaterialProfile profile = tile.terrain.MaterialProfile;
            if (profile == null || (!profile.IsTerrain && !profile.IsWater))
                return false;
            return tile.terrain.SculptMesh != null &&
                tile.terrain.SculptTransform != null;
        }

        private static bool SameColour(Color32 a, Color32 b) =>
            a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;

        private static string BlendSurfaceName(TerrainPiece piece)
        {
            TerrainMaterialProfile profile = piece.MaterialProfile;
            if (profile == null) return piece.biome.ToString();
            return profile.IsLava ? "Lava" : profile.AshlandsGround
                ? "AshlandsGround" : profile.DisplayName.Replace(" ", "");
        }

        private static string BlendPairName(SculptTile a, SculptTile b)
        {
            string left = BlendSurfaceName(a.terrain);
            string right = BlendSurfaceName(b.terrain);
            return string.CompareOrdinal(left, right) <= 0
                ? left + " / " + right : right + " / " + left;
        }

        // A spatial bucket allows a small, calibrated X/Z seam tolerance without matching every tile against every other tile in the world.
        private const float BlendEdgeMatchTolerance = 0.25f;
        private const float BlendEdgeMatchCell = 0.125f;
        private const float BlendNominalHeightTolerance = 0.20f;

        // Mountain's surface is intentionally rendered 0.30 m below its placement frame.
    }
}

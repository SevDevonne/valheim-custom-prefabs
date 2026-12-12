using BepInEx;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using System.Collections.Generic;
using System.IO;
using System;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    internal static class TerrainRegistry
    {
        internal static void Register()
        {
            PrefabManager.OnVanillaPrefabsAvailable -= Register;

            foreach (TerrainMaterialProfile profile in TerrainMaterialProfiles.All)
                RegisterTerrainSet(profile);
        }

        // Display angles are shared with the Hammer menu. Prefab rise IDs stay unchanged.
        internal static string SlopeAngle(int rise)
        {
            return rise == 1 ? "26°" : rise == 2 ? "45°" :
                rise == 3 ? "56°" : "63°";
        }

        private static void RegisterTerrainSet(TerrainMaterialProfile profile)
        {
            string id = profile.Prefix;
            string name = profile.DisplayName;
            RegisterTerrainPiece(id, name + " Floor", profile);

            foreach (string curve in new[] { "Outer", "Inner" })
                RegisterTerrainPiece(
                    id + "_Quarter" + curve,
                    name + " " + curve + " Corner",
                    profile, curve.ToLowerInvariant());

            for (int rise = 1; rise <= 4; rise++)
            {
                foreach (string curve in new[] { "", "Inner", "Outer" })
                {
                    string suffix = "_Rise" + rise +
                        (curve == "" ? "" : "_Quarter" + curve);

                    string geometry = "slope" + curve + "Rise" + rise;

                    RegisterTerrainPiece(
                        id + suffix,
                        name + " " + (curve == "" ? "Slope" : curve) + " " + SlopeAngle(rise),
                        profile, geometry);
                }
            }

            RegisterTerrainPiece(
                id + "_Wall",
                name + " Wall",
                profile, "wall90");

            foreach (string curve in new[] { "Outer", "Inner" })
                RegisterTerrainPiece(
                    id + "_Wall_" + curve,
                    name + " " + curve + " Wall",
                    profile, "wall90" + curve);
        }

        private static void RegisterTerrainPiece(
            string id, string name, TerrainMaterialProfile profile,
            string geometry = "square")
        {
            try
            {
                bool isWall = geometry.StartsWith("wall", StringComparison.Ordinal);
                string template = isWall ? "woodwall" : "wood_floor";

                string shapeDescription = geometry.StartsWith("wall", StringComparison.Ordinal)
                    ? "Vertical wall."
                    : geometry.StartsWith("slope", StringComparison.Ordinal)
                        ? "Inclined surface."
                        : geometry == "square" ? "Flat surface." : "Curved corner.";
                string details = string.IsNullOrEmpty(profile.Description) ? "" : "\n" + profile.Description;
                var config = new PieceConfig
                {
                    Name = name,
                    Description = shapeDescription + details + "\nPrefab ID: " + id,
                    PieceTable = "Hammer",
                    Category = "Terrain",
                    Icon = TerrainIcons.Get(id, name)
                };

                var piece = new CustomPiece(id, template, config);
                var prefab = piece.PiecePrefab
                    ?? throw new InvalidOperationException($"Missing template: {template}");

                prefab.transform.localScale = Vector3.one;

                foreach (var wear in prefab.GetComponentsInChildren<WearNTear>(true))
                    UnityEngine.Object.DestroyImmediate(wear);

                if (prefab.GetComponent<HoverText>() == null)
                {
                    var hover = prefab.AddComponent<HoverText>();
                    hover.m_text = "";
                }

                var visual = prefab.AddComponent<TerrainPiece>();
                visual.biome = profile.Biome;
                visual.useAshlandsGroundVertexColours = profile.AshlandsGround;
                visual.mode = profile.Mode;
                visual.footprint = 2;
                visual.geometry = geometry;
                visual.renderOffsetY = isWall ? profile.WallOffsetY : profile.FloorOffsetY;
                visual.PrepareTemplateGhost();

                var snapPositions = new List<Vector3>();
                visual.GetGuidelineSnapPositions(snapPositions);
                Snapping.CreatePoints(prefab, snapPositions);

                prefab.AddComponent<TerrainCollision>();
                prefab.AddComponent<SculptTile>();

                if (profile.Damages)
                    prefab.AddComponent<HazardVolume>();

                PieceManager.Instance.AddPiece(piece);
            }
            catch (Exception e)
            {
                Jotunn.Logger.LogError($"[Valerius/Terrain] Could not register {id}: {e}");
            }
        }

    }
}

namespace ValeriusCustomPrefabs
{
    internal static class TerrainIcons
    {
        private static readonly Dictionary<string, Sprite> Cache = new Dictionary<string, Sprite>();
        private static readonly Dictionary<char, string[]> Glyphs = new Dictionary<char, string[]>
        {
            {'A', new[]{"01110","10001","10001","11111","10001","10001","10001"}},
            {'B', new[]{"11110","10001","10001","11110","10001","10001","11110"}},
            {'D', new[]{"11110","10001","10001","10001","10001","10001","11110"}},
            {'E', new[]{"11111","10000","10000","11110","10000","10000","11111"}},
            {'F', new[]{"11111","10000","10000","11110","10000","10000","10000"}},
            {'G', new[]{"01111","10000","10000","10111","10001","10001","01110"}},
            {'H', new[]{"10001","10001","10001","11111","10001","10001","10001"}},
            {'I', new[]{"11111","00100","00100","00100","00100","00100","11111"}},
            {'K', new[]{"10001","10010","10100","11000","10100","10010","10001"}},
            {'L', new[]{"10000","10000","10000","10000","10000","10000","11111"}},
            {'M', new[]{"10001","11011","10101","10101","10001","10001","10001"}},
            {'N', new[]{"10001","11001","10101","10011","10001","10001","10001"}},
            {'O', new[]{"01110","10001","10001","10001","10001","10001","01110"}},
            {'P', new[]{"11110","10001","10001","11110","10000","10000","10000"}},
            {'R', new[]{"11110","10001","10001","11110","10100","10010","10001"}},
            {'S', new[]{"01111","10000","10000","01110","00001","00001","11110"}},
            {'T', new[]{"11111","00100","00100","00100","00100","00100","00100"}},
            {'U', new[]{"10001","10001","10001","10001","10001","10001","01110"}},
            {'V', new[]{"10001","10001","10001","10001","10001","01010","00100"}},
            {'W', new[]{"10001","10001","10001","10101","10101","10101","01010"}}
        };
        public static Sprite Get(string id, string displayName)
        {
            string label = "??";
            if (id.StartsWith("ValeriusLava")) label = "LA";
            else if (id.StartsWith("ValeriusWater")) label = "WA";
            else if (id.StartsWith("ValeriusMountain") || id.StartsWith("ValeriusDeepNorth")) label = "SN";
            else if (id.StartsWith("ValeriusSwamp")) label = "SW";
            else if (id.StartsWith("ValeriusAshlands")) label = "AS";
            else if (id.StartsWith("ValeriusBlackForest")) label = "BL";
            else if (id.StartsWith("ValeriusMeadows")) label = "ME";
            else if (id.StartsWith("ValeriusMistlands")) label = "MI";
            else if (id.StartsWith("ValeriusPlains")) label = "PL";
            if (Cache.TryGetValue(label, out Sprite sprite)) return sprite;

            string iconName = null;
            if (id.StartsWith("ValeriusLava", StringComparison.Ordinal)) iconName = "Lava";
            else if (id.StartsWith("ValeriusWater", StringComparison.Ordinal)) iconName = "Water";
            else if (id.StartsWith("ValeriusMeadows", StringComparison.Ordinal)) iconName = "Meadows";
            else if (id.StartsWith("ValeriusBlackForest", StringComparison.Ordinal)) iconName = "BlackForest";
            else if (id.StartsWith("ValeriusSwamp", StringComparison.Ordinal)) iconName = "Swamp";
            else if (id.StartsWith("ValeriusPlains", StringComparison.Ordinal)) iconName = "Plains";
            else if (id.StartsWith("ValeriusMountain", StringComparison.Ordinal)) iconName = "Snow";
            else if (id.StartsWith("ValeriusMistlands", StringComparison.Ordinal)) iconName = "Mistlands";
            else if (id.StartsWith("ValeriusAshlandsGround", StringComparison.Ordinal)) iconName = "Ashlands";

            if (iconName != null)
            {
                string iconPath = Path.Combine(Paths.PluginPath,
                    "ValeriusCustomPrefabs", "icons", iconName + ".png");
                if (!File.Exists(iconPath))
                    Jotunn.Logger.LogWarning("[Valerius/Icons] Icon not found: " + iconPath);
                if (File.Exists(iconPath))
                {
                    Texture2D iconTexture = null;
                    try
                    {
                        iconTexture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                        System.Reflection.Assembly imageAssembly = System.Reflection.Assembly.Load("UnityEngine.ImageConversionModule");
                        Type decoder = imageAssembly.GetType("UnityEngine.ImageConversion", true);
                        var loadImage = decoder.GetMethod("LoadImage",
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                            null, new[] { typeof(Texture2D), typeof(byte[]), typeof(bool) }, null);
                        if (loadImage == null)
                            throw new MissingMethodException("UnityEngine.ImageConversion.LoadImage");
                        if ((bool)loadImage.Invoke(null,
                            new object[] { iconTexture, File.ReadAllBytes(iconPath), false }))
                        {
                            iconTexture.name = "VH_TerrainIcon_" + iconName;
                            iconTexture.filterMode = FilterMode.Bilinear;
                            sprite = Sprite.Create(iconTexture,
                                new Rect(0, 0, iconTexture.width, iconTexture.height),
                                new Vector2(0.5f, 0.5f), 100f);
                            Cache[label] = sprite;
                            return sprite;
                        }
                    }
                    catch (Exception exception)
                    {
                        Jotunn.Logger.LogWarning("[Valerius/Icons] Could not load icon: " +
                            iconPath + ": " + exception.Message);
                    }
                    if (iconTexture != null) UnityEngine.Object.Destroy(iconTexture);
                }
            }
            const int res = 96;
            Texture2D texture = new Texture2D(res, res, TextureFormat.RGBA32, false);
            var background = new Color(0.19f, 0.19f, 0.19f, 1f);
            var border = new Color(0.49f, 0.44f, 0.35f, 1f);
            var foreground = new Color(1f, 0.78f, 0.30f, 1f);
            for (int y = 0; y < res; y++) for (int x = 0; x < res; x++)
                texture.SetPixel(x, y, x < 3 || y < 3 || x >= res - 3 || y >= res - 3 ? border : background);
            for (int i = 0; i < 2; i++)
            {
                if (!Glyphs.TryGetValue(label[i], out string[] rows)) continue;
                int startX = 13 + i * 38, startY = 26;
                for (int row = 0; row < 7; row++) for (int column = 0; column < 5; column++)
                    if (rows[row][column] == '1')
                        for (int dx = 0; dx < 6; dx++) for (int dy = 0; dy < 6; dy++)
                            texture.SetPixel(startX + column * 6 + dx, startY + (6 - row) * 6 + dy, foreground);
            }
            texture.filterMode = FilterMode.Point;
            texture.Apply(false, false);
            sprite = Sprite.Create(texture, new Rect(0, 0, res, res), new Vector2(0.5f, 0.5f), 100f);
            Cache[label] = sprite;
            return sprite;
        }
    }
}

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

    // Authoritative, immutable visual definitions. They do not replace the serialized
    // TerrainPiece fields (mode/biome/renderOffsetY) or change sculpt/snap coordinates.
    internal sealed class TerrainMaterialProfile
    {
        internal readonly string Prefix, DisplayName, Description, Mode;
        internal readonly int Biome;
        internal readonly bool Damages, AshlandsGround;
        internal readonly Color32 VertexColour;
        internal readonly float FloorOffsetY, WallOffsetY;
        internal readonly float WallDepthOffset, WallVertexDepthShift;
        internal readonly float FloorSeamDropY, WallShaderProxyDepth;
        internal readonly bool UseMistlandsWallTilt;

        internal bool IsWater => Mode == "water";
        internal bool IsTerrain => Mode == "terrain";
        internal bool IsLava => Prefix == "ValeriusLava";
        internal bool UseFloorOrientedSides => IsTerrain && !IsLava;
        internal bool SuppressWallTopCap => IsLava;
        internal bool SkipWallCentering => IsLava;
        internal bool PreserveFlatFloorSideFrame => FloorSeamDropY != 0f;

        internal TerrainMaterialProfile(string prefix, string name, string description,
            int biome, string mode, bool damages, Color32 colour,
            float floorOffsetY = 0f, float wallOffsetY = 0f,
            float wallDepthOffset = 0f, float wallVertexDepthShift = 0f,
            float floorSeamDropY = 0f, float wallShaderProxyDepth = 0f,
            bool ashlandsGround = false, bool useMistlandsWallTilt = false)
        {
            Prefix = prefix;
            DisplayName = name;
            Description = description;
            Biome = biome;
            Mode = mode;
            Damages = damages;
            VertexColour = colour;
            FloorOffsetY = floorOffsetY;
            WallOffsetY = wallOffsetY;
            WallDepthOffset = wallDepthOffset;
            WallVertexDepthShift = wallVertexDepthShift;
            FloorSeamDropY = floorSeamDropY;
            WallShaderProxyDepth = wallShaderProxyDepth;
            AshlandsGround = ashlandsGround;
            UseMistlandsWallTilt = useMistlandsWallTilt;
        }
    }

    internal static class TerrainMaterialProfiles
    {
        internal const string HeightmapShader = "Custom/Heightmap";
        internal const string WaterShader = "Custom/Water";
        internal const string TarShader = "Custom/Tar";
        internal const float LiveWallDropY = 0.03f;
        internal const float WaterWallAnchorDepth = 0.05f;
        internal const float WaterFloorAnchorDrop = 0.10f;

        // Keep the registration order and prefab IDs unchanged.
        internal static readonly TerrainMaterialProfile[] All =
        {
            new TerrainMaterialProfile("ValeriusLava", "Lava", "Deals fire damage.",
                32, "terrain", true, new Color32(255, 0, 0, 255),
                floorOffsetY: -0.90f, wallDepthOffset: -0.05f,
                wallShaderProxyDepth: 0.95f),
            new TerrainMaterialProfile("ValeriusWater", "Water", "Native water surface.",
                0, "water", false, new Color32(0, 0, 0, 0),
                floorOffsetY: 0.10f, wallOffsetY: -0.05f, wallDepthOffset: 0.01f),
            new TerrainMaterialProfile("ValeriusMeadows", "Meadows", "",
                1, "terrain", false, new Color32(0, 0, 0, 0),
                wallVertexDepthShift: -0.05f),
            new TerrainMaterialProfile("ValeriusBlackForest", "Black Forest", "",
                8, "terrain", false, new Color32(0, 0, 255, 0)),
            new TerrainMaterialProfile("ValeriusSwamp", "Swamp", "",
                2, "terrain", false, new Color32(255, 0, 0, 0),
                wallVertexDepthShift: -0.05f),
            new TerrainMaterialProfile("ValeriusPlains", "Plains", "",
                16, "terrain", false, new Color32(0, 0, 0, 255),
                wallVertexDepthShift: -0.05f),
            new TerrainMaterialProfile("ValeriusMountain", "Snow", "",
                4, "terrain", false, new Color32(0, 255, 0, 0),
                floorOffsetY: -0.30f, wallOffsetY: -0.10f,
                wallDepthOffset: 0.09f, wallVertexDepthShift: 0.01f,
                floorSeamDropY: 0.10f),
            new TerrainMaterialProfile("ValeriusMistlands", "Mistlands", "",
                512, "terrain", false, new Color32(0, 0, 255, 255),
                wallDepthOffset: -0.01f, wallVertexDepthShift: -0.05f,
                useMistlandsWallTilt: true),
            new TerrainMaterialProfile("ValeriusAshlandsGround", "Ashlands", "",
                32, "terrain", false, new Color32(255, 0, 0, 0),
                wallVertexDepthShift: -0.05f, ashlandsGround: true)
        };

        internal static TerrainMaterialProfile Resolve(string mode, int biome, bool ashlandsGround)
        {
            for (int i = 0; i < All.Length; ++i)
            {
                TerrainMaterialProfile profile = All[i];
                if (profile.Mode == mode && profile.Biome == biome &&
                    profile.AshlandsGround == ashlandsGround)
                    return profile;
            }
            return null; // Preserve legacy handling for unknown/custom modes.
        }
    }

    public sealed partial class TerrainPiece : MonoBehaviour
    {

        private Color32 SurfaceVertexColour()
        {
            TerrainMaterialProfile profile = MaterialProfile;
            return profile != null ? profile.VertexColour
                : (useAshlandsGroundVertexColours
                    ? new Color32(255, 0, 0, 0) : ColorForBiome(biome));
        }

        private static Color32 ColorForBiome(int value)
        {
            switch (value)
            {
                case 2: return new Color32(255, 0, 0, 0);
                case 4: case 64: return new Color32(0, 255, 0, 0);
                case 8: return new Color32(0, 0, 255, 0);
                case 16: return new Color32(0, 0, 0, 255);
                case 32: return new Color32(255, 0, 0, 255);
                case 512: return new Color32(0, 0, 255, 255);
                default: return new Color32(0, 0, 0, 0);
            }
        }

        private static MeshRenderer FindTerrain(Vector3 position, int requestedBiome)
        {
            MeshRenderer found = null;
            float best = float.MaxValue;
            bool bestMatches = false;
            Heightmap local = Heightmap.FindHeightmap(position);
            if (local != null)
            {
                MeshRenderer localRenderer = local.GetComponentInChildren<MeshRenderer>();
                if (localRenderer != null && localRenderer.sharedMaterial != null &&
                    localRenderer.sharedMaterial.shader != null &&
                    localRenderer.sharedMaterial.shader.name == TerrainMaterialProfiles.HeightmapShader)
                    return localRenderer;
            }
            foreach (Heightmap h in UnityEngine.Object.FindObjectsOfType<Heightmap>())
            {
                if (h == null) continue;
                MeshRenderer r = h.GetComponentInChildren<MeshRenderer>();
                if (r == null || r.sharedMaterial == null || r.sharedMaterial.shader == null ||
                    r.sharedMaterial.shader.name != TerrainMaterialProfiles.HeightmapShader) continue;
                Bounds b = r.bounds;
                float dx = Mathf.Max(b.min.x - position.x, 0f, position.x - b.max.x);
                float dz = Mathf.Max(b.min.z - position.z, 0f, position.z - b.max.z);
                float distance = dx * dx + dz * dz;
                bool matches = requestedBiome != 0 && NativeHeightmapBiomeMatches(h, requestedBiome);
                if (found == null || distance < best - 0.001f ||
                    (Mathf.Abs(distance - best) <= 0.001f && matches && !bestMatches))
                {
                    best = distance;
                    bestMatches = matches;
                    found = r;
                }
            }
            return found;
        }

        private static bool NativeHeightmapBiomeMatches(Heightmap heightmap, int requestedBiome)
        {
            try
            {
                var method = typeof(Heightmap).GetMethod("GetBiome",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static,
                    null, new[] { typeof(Vector3) }, null);
                if (method == null) return false;
                object value = method.Invoke(heightmap, new object[] { heightmap.transform.position });
                return value != null && (Convert.ToInt32(value) & requestedBiome) != 0;
            }
            catch { return false; }
        }

        private static Material cachedSceneWaterMaterial;

        private static Material FindSceneWaterSurfaceMaterial()
        {
            if (cachedSceneWaterMaterial != null) return cachedSceneWaterMaterial;

            foreach (MeshRenderer r in Resources.FindObjectsOfTypeAll<MeshRenderer>())
            {
                if (r == null || r.gameObject == null ||
                    !r.gameObject.scene.IsValid() ||
                    r.gameObject.name != "WaterSurface") continue;

                foreach (Material candidate in r.sharedMaterials)
                {
                    if (candidate == null || candidate.shader == null ||
                        candidate.shader.name != TerrainMaterialProfiles.WaterShader) continue;

                    cachedSceneWaterMaterial = candidate;
                    return candidate;
                }
            }
            return null;
        }

        private static Material FindNativeMaterial(string shader, params string[] prefabs)
        {
            foreach (string name in prefabs)
            {
                GameObject original = PrefabManager.Instance.GetPrefab(name);
                if (original == null) continue;
                foreach (Renderer r in original.GetComponentsInChildren<Renderer>(true))
                    foreach (Material m in r.sharedMaterials)
                        if (m != null && m.shader != null && m.shader.name == shader) return m;
            }
            return null;
        }
    }
}


namespace ValeriusCustomPrefabs
{
    public sealed partial class TerrainPiece
    {
        private float uvScale = 1f;
        private float nativeWaterShoreFade;
        private bool nativeWaterShoreFadeCaptured;

        internal void ApplyWaterShoreFade(bool touchesTerrain)
        {
            if (mode != "water" || IsVerticalWall || material == null ||
                !material.HasProperty("_ShoreFade")) return;
            if (!nativeWaterShoreFadeCaptured)
            {
                nativeWaterShoreFade = material.GetFloat("_ShoreFade");
                nativeWaterShoreFadeCaptured = true;
            }
            float target = nativeWaterShoreFade;
            if (touchesTerrain && ModSettings.WaterShoreFade)
                target *= ModSettings.WaterShoreFadeMultiplier;
            if (!Mathf.Approximately(material.GetFloat("_ShoreFade"), target))
                material.SetFloat("_ShoreFade", target);
        }

        private bool TryInitializeSurfaceRendering()
        {
            if (mode == "terrain") PrepareStandaloneTerrain();
            if (mesh == null) BuildMesh();
            Material sourceMaterial = null;
            MeshRenderer terrain = null;
            if (mode == "terrain")
            {
                terrain = FindTerrain(child.transform.position, biome);
                if (terrain != null) sourceMaterial = terrain.sharedMaterial;
            }
            else if (mode == "tar")
                sourceMaterial = FindNativeMaterial(TerrainMaterialProfiles.TarShader, "TarLiquid", "TarPit1", "TarPit2", "TarPit3");
            else if (mode == "water")
            {
                sourceMaterial = FindSceneWaterSurfaceMaterial();
                if (sourceMaterial == null)
                {
                    return false;
                }
            }

            if (sourceMaterial == null)
            {
                return false;
            }
            material = new Material(sourceMaterial);
            if (material == null) return false;
            material.name = "VH_Native_" + mode + "_" + biome;

            // These are placed BUILDING meshes, not world heightmap terrain.
            // Prevent native terrain shader displacement from bending their
            // flat top / straight wall geometry after the CPU mesh is built.
            // Water surfaces keep their animated water shader behaviour.
            bool fixedSurface = mode == "terrain" || (mode == "water" && IsVerticalWall);
            bool hasDisplacement = fixedSurface && material.HasProperty("_Displacement");
            bool hasTessellation = fixedSurface && material.HasProperty("_Tess");
            if (hasDisplacement) material.SetFloat("_Displacement", 0f);
            if (hasTessellation) material.SetFloat("_Tess", 1f);

            if (terrain != null)
            {
                var pb = new MaterialPropertyBlock();
                terrain.GetPropertyBlock(pb);
                if (hasDisplacement) pb.SetFloat("_Displacement", 0f);
                if (hasTessellation) pb.SetFloat("_Tess", 1f);
                if (!pb.isEmpty) surface.SetPropertyBlock(pb);

                uvScale = Mathf.Max(1f, terrain.bounds.size.x);
                MatchSurfaceUVsToUnderlyingTerrain(terrain);
            }
            surface.sharedMaterial = material;
            surface.enabled = !(mode == "water" && IsVerticalWall && geometry != "wall90");
            InitializeWall();
            CreateTerrainShell();
            ready = true;
            // Initial geometry debug is emitted once the live piece is ready.
            if (shellMesh != null) RefreshTerrainShell();
            if (IsVerticalWall) RefreshWallTopCap();
            if (MaterialProfile != null && MaterialProfile.FloorSeamDropY != 0f && !IsVerticalWall)
                SetRenderOnlySeamVertices(null);

            return true;
        }

        private static Vector2 WorldTerrainUV(Vector3 world, Bounds bounds)
        {
            return new Vector2(world.x / Mathf.Max(1f, bounds.size.x),
                world.z / Mathf.Max(1f, bounds.size.z));
        }

        private void MatchSurfaceUVsToUnderlyingTerrain(MeshRenderer sourceTerrainRenderer)
        {
            Bounds terrainWorldBounds = sourceTerrainRenderer.bounds;
            Vector3[] surfaceVertices = mesh.vertices;
            Vector2[] terrainAlignedUVs = new Vector2[surfaceVertices.Length];

            for (int vertexIndex = 0; vertexIndex < surfaceVertices.Length; vertexIndex++)
            {
                Vector3 worldVertex = child.transform.TransformPoint(surfaceVertices[vertexIndex]);
                terrainAlignedUVs[vertexIndex] = WorldTerrainUV(worldVertex, terrainWorldBounds);
            }

            mesh.uv = terrainAlignedUVs;
            mesh.uv2 = terrainAlignedUVs;
        }
    }
}

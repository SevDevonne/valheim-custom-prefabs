using System;
using System.IO;
using BepInEx;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    internal static class DungeonEntranceRegistry
    {
        public static void Register()
        {
            PrefabManager.OnVanillaPrefabsAvailable -= Register;

            string bundlePath = Path.Combine(
                Paths.PluginPath,
                "ValeriusCustomPrefabs",
                "dungeonentrance"
            );

            if (!File.Exists(bundlePath))
            {
                Debug.LogError(
                    "[Valerius/Dungeon] Asset bundle not found: " + bundlePath
                );
                return;
            }

            AssetBundle bundle = AssetBundle.LoadFromFile(bundlePath);

            if (bundle == null)
            {
                Debug.LogError(
                    "[Valerius/Dungeon] Could not load DungeonEntrance asset bundle."
                );
                return;
            }

            GameObject prefab = bundle.LoadAsset<GameObject>("DungeonEntrance");

            if (prefab == null)
            {
                Debug.LogError(
                    "[Valerius/Dungeon] DungeonEntrance prefab not found in asset bundle."
                );
                return;
            }

            prefab.name = "DungeonEntrance";

            float heightOffset = 1.25f;

            foreach (Transform child in prefab.transform)
            {
                child.localPosition += Vector3.up * heightOffset;
            }

            BoxCollider trigger = prefab.GetComponent<BoxCollider>();

            if (trigger != null)
            {
                trigger.center += Vector3.up * heightOffset;
            }

            if (prefab.GetComponent<ZNetView>() == null)
            {
                prefab.AddComponent<ZNetView>();

            }

            Piece piece = prefab.GetComponent<Piece>();

            if (piece == null)
            {
                piece = prefab.AddComponent<Piece>();
            }

            piece.m_name = "Dungeon Entrance";
            piece.m_description = "Reusable dungeon entrance portal";

            Texture2D texture = new Texture2D(
                64,
                64,
                TextureFormat.RGBA32,
                false
            );

            Color[] pixels = new Color[64 * 64];

            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = Color.black;
            }

            texture.SetPixels(pixels);
            texture.Apply();

            Sprite icon = Sprite.Create(
                texture,
                new Rect(0, 0, 64, 64),
                new Vector2(0.5f, 0.5f)
            );

            AddSnapPoints(prefab);

            PieceConfig pieceConfig = new PieceConfig
            {
                Name = "Dungeon Entrance",
                Description = "Reusable dungeon entrance portal",
                PieceTable = "Hammer",
                Category = "Misc",
                Icon = icon
            };

            try
            {
                CustomPiece customPiece = new CustomPiece(
                    prefab,
                    false,
                    pieceConfig
                );

                if (!PieceManager.Instance.AddPiece(customPiece))
                    Debug.LogError("[Valerius/Dungeon] Could not register Dungeon Entrance.");
            }
            catch (Exception e)
            {
                Debug.LogError(
                    "[Valerius/Dungeon] Could not register Dungeon Entrance: " + e
                );
            }
        }

        private static void AddSnapPoints(GameObject prefab)
        {
            Renderer[] renderers =
                prefab.GetComponentsInChildren<Renderer>(true);

            if (renderers.Length == 0)
            {
                Debug.LogError(
                    "[Valerius/Dungeon] No renderer found for entrance snap points."
                );
                return;
            }

            Bounds bounds = new Bounds();
            bool initialized = false;

            foreach (Renderer renderer in renderers)
            {
                if (renderer is ParticleSystemRenderer) continue;

                Bounds worldBounds = renderer.bounds;

                Vector3 min = worldBounds.min;
                Vector3 max = worldBounds.max;

                for (int x = 0; x < 2; x++)
                {
                    for (int y = 0; y < 2; y++)
                    {
                        for (int z = 0; z < 2; z++)
                        {
                            Vector3 worldPoint = new Vector3(
                                x == 0 ? min.x : max.x,
                                y == 0 ? min.y : max.y,
                                z == 0 ? min.z : max.z
                            );

                            Vector3 localPoint =
                                prefab.transform.InverseTransformPoint(worldPoint);

                            if (!initialized)
                            {
                                bounds = new Bounds(localPoint, Vector3.zero);
                                initialized = true;
                            }
                            else
                            {
                                bounds.Encapsulate(localPoint);
                            }
                        }
                    }
                }
            }

            if (!initialized)
            {
                Debug.LogError(
                    "[Valerius/Dungeon] Could not calculate entrance bounds."
                );
                return;
            }

            float left = bounds.min.x;
            float right = bounds.max.x;
            float bottom = bounds.min.y;
            float top = bounds.max.y;

            float centerX = bounds.center.x;
            float centerY = bounds.center.y;
            float centerZ = bounds.center.z;

            Vector3[] positions =
            {
                new Vector3(left, bottom, centerZ),
                new Vector3(right, bottom, centerZ),
                new Vector3(right, top, centerZ),
                new Vector3(left, top, centerZ),

                new Vector3(centerX, bottom, centerZ),
                new Vector3(right, centerY, centerZ),
                new Vector3(centerX, top, centerZ),
                new Vector3(left, centerY, centerZ),

                new Vector3(centerX, centerY, centerZ)
            };

            string[] names =
            {
                "corner 1",
                "corner 2",
                "corner 3",
                "corner 4",
                "bottom",
                "right",
                "top",
                "left",
                "center"
            };

            Snapping.CreatePoints(prefab, positions, names);

        }
    }
}

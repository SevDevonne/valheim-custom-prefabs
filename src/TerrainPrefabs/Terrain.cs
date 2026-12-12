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
    public sealed partial class TerrainPiece : MonoBehaviour
    {
        public int biome = 32;
        public bool useAshlandsGroundVertexColours;
        public string mode = "terrain";
        public int footprint = 2;
        public string geometry = "square";
        public float renderOffsetY = 0f;
        private Mesh mesh;
        private Mesh shellMesh;
        private MeshRenderer shellRenderer;
        private Material material;
        private MeshRenderer surface;
        private MeshFilter filter;
        private GameObject child;
        private Renderer[] previewRenderers;
        private GameObject ghostVisual;
        private MeshRenderer ghostRenderer;
        private Material ghostMaterial;
        private bool realPiece;
        private float nextTry;
        private bool ready;
        private bool standaloneTerrain;
        private Vector3 previewAnchorLocal;
        private bool previewAnchorMeasured;
        public bool HasLivePiece { get { return realPiece; } }
        internal bool NeedsFrequentVisualMaintenance { get { return mode == "water"; } }
        public bool IsVerticalWall { get { return !string.IsNullOrEmpty(geometry) && geometry.StartsWith("wall90", StringComparison.Ordinal); } }
        internal TerrainMaterialProfile MaterialProfile =>
            TerrainMaterialProfiles.Resolve(mode, biome, useAshlandsGroundVertexColours);
        internal bool IsLavaTerrain
        {
            get
            {
                TerrainMaterialProfile profile = MaterialProfile;
                return profile != null ? profile.IsLava
                    : mode == "terrain" && biome == 32 && !useAshlandsGroundVertexColours;
            }
        }
        private bool IsRotatedStillWaterWall { get { return mode == "water" && geometry == "wall90"; } }
        private Vector3 WaterRenderAnchorLocal() => RenderAnchorLocal() +
            (IsRotatedStillWaterWall
                ? Vector3.up * (footprint * 0.5f) - Vector3.forward * TerrainMaterialProfiles.WaterWallAnchorDepth
                : Vector3.zero) +
            (mode == "water" && !IsVerticalWall
                ? transform.InverseTransformVector(Vector3.down * TerrainMaterialProfiles.WaterFloorAnchorDrop)
                : Vector3.zero);
        private Quaternion WaterRenderRotation() => IsRotatedStillWaterWall
            ? Quaternion.Euler(-90f, 0f, 0f) : Quaternion.identity;

        public Vector3 FrameCentreLocal
        {
            get
            {
                if (!previewAnchorMeasured) MeasurePreviewAnchor();
                return previewAnchorLocal;
            }
        }
        private LineRenderer frameLine;
        private LineRenderer crestLine;
        private LineRenderer cornerGuides;
        private LineRenderer[] cornerUprights;
        private Material frameMaterial;
        private GameObject guideFaces;
        private MeshFilter guideFaceFilter;
        private MeshRenderer guideFaceRenderer;
        private Mesh guideFaceMesh;
        private bool guideFaceGeometryBuilt;
        private Vector3[] cachedWallLower, cachedWallUpper;
        private Material guideFaceMaterial;
        private float nextFrameCheck;
        private float nextDistantGuideCheck;
        private float nextLiveRefresh;
        private float nextDetachedSync;
        private TerrainCollision cachedCollision;
        private const float WallOutlineLift = 0f;
        public bool SculptReady { get { return ready && mesh != null && child != null; } }
        public Mesh SculptMesh { get { return mesh; } }
        public Transform SculptTransform { get { return child != null ? child.transform : null; } }

        private void Awake()
        {
            Transform native = transform.Find("VH_NativeSurface");
            if (native == null)
            {
                child = new GameObject("VH_NativeSurface");
                child.transform.SetParent(transform, false);
            }
            else child = native.gameObject;
            filter = child.GetComponent<MeshFilter>();
            if (filter == null) filter = child.AddComponent<MeshFilter>();
            surface = child.GetComponent<MeshRenderer>();
            if (surface == null) surface = child.AddComponent<MeshRenderer>();
            surface.enabled = false;
            surface.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            surface.receiveShadows = false;
            cachedCollision = GetComponent<TerrainCollision>();

            Transform existingGhost = transform.Find("VH_GhostFilledShape");
            if (existingGhost != null)
            {
                ghostVisual = existingGhost.gameObject;
                ghostRenderer = ghostVisual.GetComponent<MeshRenderer>();
            }
            var originals = new List<Renderer>();
            foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
                if (r != null && r.name != "DEBUG_SnapMarker" &&
    r != surface && r != ghostRenderer &&
                    !r.transform.IsChildOf(child.transform) &&
                    (ghostVisual == null || !r.transform.IsChildOf(ghostVisual.transform)))
                    originals.Add(r);
            previewRenderers = originals.ToArray();
        }

        public void PrepareTemplateGhost()
        {
            if (child == null || filter == null || surface == null) Awake();
            MeasurePreviewAnchor();
            ShowGhostPreview();
            if (ghostRenderer == null || ghostRenderer.sharedMaterial == null)
                throw new InvalidOperationException("Failed to initialize Valerius placement ghost");
            foreach (Renderer r in previewRenderers)
                if (r != null) r.enabled = false;
        }

        private void PrepareStandaloneTerrain()
        {
            if (standaloneTerrain || mode != "terrain" || child == null) return;
            child.transform.SetParent(null, true);
            child.transform.position = transform.TransformPoint(RenderAnchorLocal());
            child.transform.rotation = transform.rotation *
                (geometry.StartsWith("wall90", StringComparison.Ordinal) && geometry != "wall90"
                    ? Quaternion.Euler(0f, 0f, 5f) : Quaternion.identity);
            child.transform.localScale = transform.lossyScale;
            standaloneTerrain = true;
        }

        private void LateUpdate()
        {
            if (!realPiece) ScheduledLateUpdate();
        }

        internal void ScheduledLateUpdate()
        {
            if (!standaloneTerrain || child == null || Time.time < nextDetachedSync) return;
            nextDetachedSync = Time.time + 0.25f;
            Vector3 position = transform.TransformPoint(RenderAnchorLocal());
            Quaternion rotation = transform.rotation *
                (IsVerticalWall && geometry != "wall90" && mode != "water"
                    ? Quaternion.Euler(0f, 0f, 5f) : Quaternion.identity);
            Vector3 scale = transform.lossyScale;
            Transform t = child.transform;
            bool moved = false;
            if ((t.position - position).sqrMagnitude > 0.000001f) { t.position = position; moved = true; }
            if (Quaternion.Angle(t.rotation, rotation) > 0.01f) { t.rotation = rotation; moved = true; }
            if ((t.localScale - scale).sqrMagnitude > 0.000001f) { t.localScale = scale; moved = true; }
            if (moved) NotifyCollisionSurfaceMoved();
        }

        // Immediately sync detached terrain visuals and their collision to a
        // temporarily moved placed-piece root. The ordinary scheduler only
        // updates this at 0.25 s intervals, which is too slow for calibration.
        internal void RefreshCalibrationTransform()
        {
            if (standaloneTerrain && child != null)
            {
                Transform t = child.transform;
                t.position = transform.TransformPoint(RenderAnchorLocal());
                t.rotation = transform.rotation *
                    (IsVerticalWall && geometry != "wall90" && mode != "water"
                        ? Quaternion.Euler(0f, 0f, 5f) : Quaternion.identity);
                t.localScale = transform.lossyScale;
            }
            NotifyCollisionSurfaceMoved();
        }

        private void NotifyCollisionSurfaceMoved()
        {
            if (cachedCollision == null) cachedCollision = GetComponent<TerrainCollision>();
            if (cachedCollision != null) cachedCollision.NotifySurfaceTransformChanged();
        }

        private void Update()
        {
            if (!realPiece) ScheduledUpdate();
        }

        internal void ScheduledNearbyGuideUpdate()
        {
            if (!realPiece || !ready) return;
            UpdateFootprintFrame();
            if (guideFaceRenderer != null) guideFaceRenderer.enabled = false;
        }

        internal void ScheduledUpdate()
        {
            if (realPiece && ready && Time.time < nextLiveRefresh) return;
            
            {
            if (!realPiece)
            {
                ZNetView liveView = GetComponent<ZNetView>();
                if (liveView == null || !liveView.IsValid() || liveView.GetZDO() == null)
                {
                    MeasurePreviewAnchor();
                    if (name.EndsWith("(Clone)", StringComparison.Ordinal) &&
                        (ghostVisual == null || ghostRenderer == null || ghostRenderer.sharedMaterial == null))
                        ShowGhostPreview();
                    if (name.EndsWith("(Clone)", StringComparison.Ordinal))
                        TryUseNativeLavaPlacementGhost();
                    UpdateFootprintFrame();
                    return;
                }
                MeasurePreviewAnchor();
                if (child != null) child.transform.localPosition = WaterRenderAnchorLocal();
                realPiece = true;
                TerrainUpdateScheduler.Register(this);
                enabled = false; // native Update/LateUpdate no longer scheduled for live pieces
                if (ghostRenderer != null) ghostRenderer.enabled = false;
                if (ghostVisual != null) ghostVisual.SetActive(false);
                if (previewRenderers != null)
                {
                    foreach (Renderer r in previewRenderers)
                        if (r != null)
                        {
                            r.enabled = false;
                            Destroy(r);
                        }
                    previewRenderers = null;
                }
            }
            if (realPiece && ready)
                nextLiveRefresh = Time.time + 0.25f;
            Player guidePlayer = Player.m_localPlayer;
            bool nearGuide = guidePlayer != null &&
                (guidePlayer.transform.position - transform.position).sqrMagnitude < 676f;
            if (nearGuide || Time.time >= nextDistantGuideCheck)
            {
                if (!nearGuide) nextDistantGuideCheck = Time.time + 2f;
                UpdateFootprintFrame();
            }
            if (guideFaceRenderer != null) guideFaceRenderer.enabled = false;
            if (realPiece && mode == "water" && child != null)
            {
                Vector3 wanted = WaterRenderAnchorLocal();
                bool waterMoved = false;
                if ((child.transform.localPosition - wanted).sqrMagnitude > 0.000001f)
                { child.transform.localPosition = wanted; waterMoved = true; }
                Quaternion wantedRotation = WaterRenderRotation();
                if (Quaternion.Angle(child.transform.localRotation, wantedRotation) > 0.01f)
                { child.transform.localRotation = wantedRotation; waterMoved = true; }
                if (waterMoved) NotifyCollisionSurfaceMoved();
            }
            if (ready)
            {
                if (realPiece && surface != null && !surface.enabled && !UseWallRenderProxy &&
                    mode != "water")
                    surface.enabled = true;
                return;
            }
            if (Time.time < nextTry || filter == null || surface == null) return;
            nextTry = Time.time + 5f;
            ZNetView netView = GetComponent<ZNetView>();
            if (netView == null || !netView.IsValid() || netView.GetZDO() == null) return;
            try
            {
                 TryInitializeSurfaceRendering();
            }
            catch (Exception exception)
            {
                Jotunn.Logger.LogError("[Valerius/Terrain] Could not initialize " + name + ": " + exception);
            }
        
            }
        }

        private void OnDestroy()
        {
            ReleaseBiomeTransitionOverlays();
            TerrainUpdateScheduler.Unregister(this);
            if (ownedGhostPreviewMesh != null) Destroy(ownedGhostPreviewMesh);
            if (ghostMaterial != null) Destroy(ghostMaterial);
            if (frameMaterial != null) Destroy(frameMaterial);
            if (guideFaceMaterial != null) Destroy(guideFaceMaterial);
            if (guideFaceMesh != null) Destroy(guideFaceMesh);
            if (shellMesh != null) Destroy(shellMesh);
            if (waterShellEdgeMeshes != null)
                foreach (Mesh edgeMesh in waterShellEdgeMeshes)
                    if (edgeMesh != null) Destroy(edgeMesh);
            if (terrainSideMeshes != null)
                foreach (Mesh sideMesh in terrainSideMeshes)
                    if (sideMesh != null) Destroy(sideMesh);
            if (wallTopCapMesh != null) Destroy(wallTopCapMesh);
            if (standaloneTerrain && child != null) Destroy(child);
            if (material != null) Destroy(material);
            if (mesh != null) Destroy(mesh);
            if (wallMesh != null) Destroy(wallMesh);
            if (waterWallMesh != null) Destroy(waterWallMesh);
            if (seamMesh != null) Destroy(seamMesh);
            if (seamShellSource != null) Destroy(seamShellSource);
        }
    }
}


namespace ValeriusCustomPrefabs
{
    [HarmonyPatch(typeof(HoverText), nameof(HoverText.GetHoverText))]
    internal static class TerrainHoverCompatibility
    {
        private static bool Prefix(HoverText __instance, ref string __result)
        {
            if (__instance == null) return true;
            TerrainPiece terrain = __instance.GetComponent<TerrainPiece>();
            if (terrain == null) return true;

            // All terrain prefabs already have HoverText, but the previous
            // compatibility patch suppressed it unconditionally. In particular
            // that prevented placed Lava from displaying its prefab identifier
            // through Valheim's native hover interface. Do not change any
            // collider, shader offset or interaction behaviour here.
            if (terrain.IsLavaTerrain && terrain.HasLivePiece)
            {
                string id = terrain.gameObject.name;
                const string cloneSuffix = "(Clone)";
                if (id.EndsWith(cloneSuffix, StringComparison.Ordinal))
                    id = id.Substring(0, id.Length - cloneSuffix.Length);
                __result = "Id: " + id;
                return false;
            }

            // Preserve the established blank native hover for other terrain
            // pieces; external inspection mods can still show their own data.
            __result = string.Empty;
            return false;
        }
    }
}

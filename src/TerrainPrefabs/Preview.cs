using System;
using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    public sealed partial class TerrainPiece : MonoBehaviour
    {
        private Mesh ownedGhostPreviewMesh;
        private bool lavaGhostUsesNativeMaterial;
        private float nextLavaGhostShaderAttempt;
        private readonly Vector3[] guideLowerCorners = new Vector3[4];
        private readonly Vector3[] guideUpperCorners = new Vector3[4];

        private void MeasurePreviewAnchor()
        {
            if (previewAnchorMeasured) return;
            previewAnchorMeasured = true;
            previewAnchorLocal = Vector3.zero;
            if (IsVerticalWall)
            {
                float bottom = float.PositiveInfinity;
                if (previewRenderers != null)
                    foreach (Renderer r in previewRenderers)
                    {
                        if (r == null) continue;
                        MeshFilter mf = r.GetComponent<MeshFilter>();
                        if (mf == null || mf.sharedMesh == null) continue;
                        Bounds bounds = mf.sharedMesh.bounds;
                        for (int x = -1; x <= 1; x += 2)
                            for (int y = -1; y <= 1; y += 2)
                                for (int z = -1; z <= 1; z += 2)
                                {
                                    Vector3 v = bounds.center + Vector3.Scale(bounds.extents, new Vector3(x, y, z));
                                    float rootY = transform.InverseTransformPoint(r.transform.TransformPoint(v)).y;
                                    bottom = Mathf.Min(bottom, rootY);
                                }
                    }
                if (!float.IsPositiveInfinity(bottom)) previewAnchorLocal = new Vector3(0f, bottom, 0f);
                return;
            }
            float highest = float.NegativeInfinity;
            if (previewRenderers == null) return;
            foreach (Renderer r in previewRenderers)
            {
                if (r == null) continue;
                MeshFilter mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                Bounds b = mf.sharedMesh.bounds;
                Vector3 point = r.transform.TransformPoint(new Vector3(b.center.x, b.max.y, b.center.z));
                Vector3 rootLocal = transform.InverseTransformPoint(point);
                if (rootLocal.y > highest)
                {
                    highest = rootLocal.y;
                    previewAnchorLocal = rootLocal;
                }
            }
        }

        private static int hammerCheckFrame = -1;
        private static bool hammerEquipped;
        // GetRightItem is protected on Humanoid; cache the reflection lookup.
        private static readonly System.Reflection.MethodInfo RightItemMethod =
            HarmonyLib.AccessTools.Method(typeof(Humanoid), "GetRightItem");

        internal static bool IsHammerEquipped()
        {
            if (hammerCheckFrame == Time.frameCount) return hammerEquipped;
            hammerCheckFrame = Time.frameCount;
            hammerEquipped = false;
            Player player = Player.m_localPlayer;
            if (player == null) return false;
            try
            {
                var item = RightItemMethod != null
                    ? RightItemMethod.Invoke(player, null) as ItemDrop.ItemData : null;
                hammerEquipped = item != null && item.m_dropPrefab != null &&
                    item.m_dropPrefab.name.IndexOf("Hammer", StringComparison.OrdinalIgnoreCase) >= 0;
                return hammerEquipped;
            }
            catch { return false; }
        }

        private static int hoverRayFrame = -1;
        private static TerrainPiece hoveredTerrain;
        private static readonly RaycastHit[] HoverRayHits = new RaycastHit[64];

        private static TerrainPiece GetHoveredTerrain()
        {
            if (hoverRayFrame == Time.frameCount) return hoveredTerrain;
            hoverRayFrame = Time.frameCount;
            hoveredTerrain = null;
            if (Player.m_localPlayer == null || Camera.main == null) return null;
            Ray ray = Camera.main.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            int count = Physics.RaycastNonAlloc(ray, HoverRayHits, 12f);
            RaycastHit[] hits = count == HoverRayHits.Length
                ? Physics.RaycastAll(ray, 12f) : HoverRayHits;
            if (count == HoverRayHits.Length) count = hits.Length;
            float nearest = float.MaxValue;
            for (int i = 0; i < count; ++i)
            {
                RaycastHit hit = hits[i];
                if (hit.collider == null || hit.distance >= nearest) continue;
                TerrainPiece candidate = hit.collider.GetComponentInParent<TerrainPiece>();
                if (candidate == null)
                {
                    SculptColliderLink link = hit.collider.GetComponent<SculptColliderLink>();
                    if (link != null && link.owner != null)
                        candidate = link.owner.GetComponent<TerrainPiece>();
                }
                if (candidate == null || !candidate.HasLivePiece) continue;
                nearest = hit.distance;
                hoveredTerrain = candidate;
            }
            return hoveredTerrain;
        }

        private static void SetLineTint(LineRenderer line, Color tint)
        {
            if (line == null) return;
            line.startColor = tint;
            line.endColor = tint;
        }

        private void ApplyHoverTint(bool hovered)
        {
            Color tint = hovered ? new Color(1f, 1f, 1f, 0.95f) :
                new Color(0.08f, 0.48f, 0.70f, 0.38f);
            SetLineTint(frameLine, tint);
            SetLineTint(crestLine, tint);
            SetLineTint(cornerGuides, tint);
            if (cornerUprights != null)
                foreach (LineRenderer line in cornerUprights) SetLineTint(line, tint);
        }

        private void UpdateFootprintFrame()
        {
            if (Time.time < nextFrameCheck) return;
            nextFrameCheck = Time.time + 0.16f;
            bool isPlacementGhost = !realPiece && name.EndsWith("(Clone)", StringComparison.Ordinal);
            Player player = Player.m_localPlayer;
            bool inRange = player != null &&
                (player.transform.position - transform.position).sqrMagnitude < 625f;
            bool hammerActive = inRange && IsHammerEquipped();
            bool hovered = realPiece && hammerActive && GetHoveredTerrain() == this;
            bool show = (realPiece || isPlacementGhost) && hammerActive;
            if (!show)
            {
                if (guideFaces != null) guideFaces.SetActive(false);
                if (frameLine != null) frameLine.enabled = false;
                if (crestLine != null) crestLine.enabled = false;
                if (cornerGuides != null) cornerGuides.enabled = false;
                if (cornerUprights != null) foreach (var guide in cornerUprights) if (guide != null) guide.enabled = false;
                return;
            }
            if (frameLine == null)
            {
                var o = new GameObject("VH_FixedPlacementOutline");
                o.transform.SetParent(transform, false);
                frameLine = o.AddComponent<LineRenderer>();
                frameLine.useWorldSpace = false;
                frameLine.loop = true;
                frameLine.positionCount = 0;
                frameLine.widthMultiplier = 0.028f;
                frameLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                frameLine.receiveShadows = false;
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null) shader = Shader.Find("Unlit/Color");
                if (shader != null)
                {
                    frameMaterial = new Material(shader);
                    frameLine.sharedMaterial = frameMaterial;
                }
                frameLine.startColor = new Color(0.08f, 0.48f, 0.70f, 0.38f);
                frameLine.endColor = frameLine.startColor;
            }
            if (IsVerticalWall)
            {
                UpdateWallGuide();
                ApplyHoverTint(hovered);
                return;
            }
            float h = footprint * 0.5f;
            float hx = footprint * 0.5f;
            Vector3 anchor = (mode == "terrain" && biome == 4 && !IsVerticalWall)
                ? RenderAnchorLocal() : PlacementSurfaceAnchorLocal();
            float y = anchor.y + 0.025f;
            Vector3 c = new Vector3(anchor.x, 0f, anchor.z);
            int segments = footprint == 4 ? 16 : 8;
            frameLine.positionCount = 4 * segments;
            for (int i = 0; i < 4 * segments; ++i)
            {
                int edge = i / segments;
                float t = (i % segments) / (float)segments;
                float x = edge == 0 ? -hx + footprint * t : edge == 1 ? hx :
                          edge == 2 ? hx - footprint * t : -hx;
                float z = edge == 0 ? -h : edge == 1 ? -h + footprint * t :
                          edge == 2 ? h : h - footprint * t;
                Vector3 profile = new Vector3(x, y + ProfileHeight(x, z), z);
                frameLine.SetPosition(i, c + profile);
            }
            frameLine.enabled = true;
            bool isCornerSlope = geometry.StartsWith("slopeInner", StringComparison.Ordinal) ||
                geometry.StartsWith("slopeOuter", StringComparison.Ordinal);
            bool isStraightSlope = geometry.StartsWith("slope", StringComparison.Ordinal) && !isCornerSlope;
            if (isCornerSlope)
            {
                if (crestLine == null)
                {
                    GameObject o = new GameObject("VH_ProfileDiagonal");
                    o.transform.SetParent(transform, false);
                    crestLine = o.AddComponent<LineRenderer>();
                    crestLine.useWorldSpace = false;
                    crestLine.loop = false;
                    crestLine.widthMultiplier = 0.022f;
                    crestLine.sharedMaterial = frameMaterial;
                    crestLine.startColor = new Color(0.08f, 0.48f, 0.70f, 0.38f);
                    crestLine.endColor = crestLine.startColor;
                    crestLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                }
                crestLine.positionCount = segments + 1;
                for (int i = 0; i <= segments; ++i)
                {
                    float t = i / (float)segments;
                    float x = -hx + footprint * t;
                    float z = -h + footprint * t;
                    crestLine.SetPosition(i, c + new Vector3(x, y + ProfileHeight(x, z), z));
                }
                crestLine.enabled = true;
            }
            else if (crestLine != null) crestLine.enabled = false;
            if (isCornerSlope || isStraightSlope)
            {
                if (cornerGuides == null)
                {
                    var guide = new GameObject("VH_PrismBaseOutline");
                    guide.transform.SetParent(transform, false);
                    cornerGuides = guide.AddComponent<LineRenderer>();
                    cornerGuides.useWorldSpace = false;
                    cornerGuides.loop = true;
                    cornerGuides.widthMultiplier = 0.024f;
                    cornerGuides.sharedMaterial = frameMaterial;
                    cornerGuides.startColor = frameLine.startColor;
                    cornerGuides.endColor = frameLine.endColor;
                    cornerGuides.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                }
                Vector3[] lower = guideLowerCorners;
                Vector3[] upper = guideUpperCorners;
                GetStructuralCorners(lower, upper);
                cornerGuides.positionCount = 4;
                for (int i = 0; i < 4; i++) cornerGuides.SetPosition(i, lower[i]);
                cornerGuides.enabled = true;
                if (cornerUprights == null)
                {
                    cornerUprights = new LineRenderer[4];
                    for (int i = 0; i < 4; i++)
                    {
                        var obj = new GameObject("VH_PrismVertical_" + i);
                        obj.transform.SetParent(transform, false);
                        var line = obj.AddComponent<LineRenderer>();
                        line.useWorldSpace = false;
                        line.widthMultiplier = 0.024f;
                        line.sharedMaterial = frameMaterial;
                        line.startColor = frameLine.startColor;
                        line.endColor = frameLine.endColor;
                        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                        line.positionCount = 2;
                        cornerUprights[i] = line;
                    }
                }
                for (int i = 0; i < 4; i++)
                {
                    cornerUprights[i].SetPosition(0, lower[i]);
                    cornerUprights[i].SetPosition(1, upper[i]);
                    cornerUprights[i].enabled = true;
                }
                UpdateGuideFaces(lower, upper);
            }
            else
            {
                if (guideFaces != null) guideFaces.SetActive(false);
                if (cornerGuides != null) cornerGuides.enabled = false;
                if (cornerUprights != null)
                    foreach (var guide in cornerUprights) if (guide != null) guide.enabled = false;
            }
            ApplyHoverTint(hovered);
        }

        internal void GetWallShape(out Vector3[] lower, out Vector3[] upper)
        {
            if (cachedWallLower == null || cachedWallUpper == null)
            {
                if (mode == "water" && geometry == "wall90")
                {
                    float h = footprint * 0.5f;
                    cachedWallLower = new[]
                    {
                        previewAnchorLocal + new Vector3(-h, 0f, 0f),
                        previewAnchorLocal + new Vector3(h, 0f, 0f)
                    };
                    cachedWallUpper = new[]
                    {
                        previewAnchorLocal + new Vector3(-h, footprint, 0f),
                        previewAnchorLocal + new Vector3(h, footprint, 0f)
                    };
                    lower = cachedWallLower;
                    upper = cachedWallUpper;
                    return;
                }
                Vector3[] vertices;
                Vector2[] uv;
                int[] triangles;
                BuildVerticalWall(out vertices, out uv, out triangles);
                int count = (footprint == 4 ? 16 : 8) + 1;
                cachedWallLower = new Vector3[count];
                cachedWallUpper = new Vector3[count];
                // Straight-wall guides use the same unrotated vertices as the mesh.
                Quaternion tilt = geometry == "wall90" || mode == "water"
                    ? Quaternion.identity : Quaternion.Euler(0f, 0f, 5f);
                Vector3 origin = IsVerticalWall ? PlacementSurfaceAnchorLocal() : RenderAnchorLocal();
                for (int i = 0; i < count; ++i)
                {
                    cachedWallLower[i] = origin + tilt * vertices[i * 2];
                    cachedWallUpper[i] = origin + tilt * vertices[i * 2 + 1];
                }
            }
            lower = cachedWallLower;
            upper = cachedWallUpper;
        }

        private void UpdateWallGuide()
        {
            Vector3[] lower, upper;
            GetWallShape(out lower, out upper);
            int count = lower.Length;
            Vector3 lift = Vector3.up * WallOutlineLift;
            frameLine.loop = false;
            frameLine.positionCount = count;
            for (int i = 0; i < count; ++i) frameLine.SetPosition(i, upper[i] + lift);
            frameLine.enabled = true;
            if (cornerGuides == null)
            {
                var obj = new GameObject("VH_WallBottomOutline");
                obj.transform.SetParent(transform, false);
                cornerGuides = obj.AddComponent<LineRenderer>();
                cornerGuides.useWorldSpace = false;
                cornerGuides.widthMultiplier = 0.024f;
                cornerGuides.sharedMaterial = frameMaterial;
                cornerGuides.startColor = frameLine.startColor;
                cornerGuides.endColor = frameLine.endColor;
            }
            cornerGuides.loop = false;
            cornerGuides.positionCount = count;
            for (int i = 0; i < count; ++i) cornerGuides.SetPosition(i, lower[i] + lift);
            cornerGuides.enabled = true;
            if (cornerUprights == null)
            {
                cornerUprights = new LineRenderer[2];
                for (int i = 0; i < 2; ++i)
                {
                    var obj = new GameObject("VH_WallEnd_" + i);
                    obj.transform.SetParent(transform, false);
                    var line = obj.AddComponent<LineRenderer>();
                    line.useWorldSpace = false;
                    line.positionCount = 2;
                    line.widthMultiplier = 0.024f;
                    line.sharedMaterial = frameMaterial;
                    line.startColor = frameLine.startColor;
                    line.endColor = frameLine.endColor;
                    cornerUprights[i] = line;
                }
            }
            for (int i = 0; i < 2; ++i)
            {
                int index = i == 0 ? 0 : count - 1;
                cornerUprights[i].SetPosition(0, lower[index] + lift);
                cornerUprights[i].SetPosition(1, upper[index] + lift);
                cornerUprights[i].enabled = true;
            }
            if (crestLine != null) crestLine.enabled = false;
            if (guideFaces != null) guideFaces.SetActive(false);
        }

        private void UpdateGuideFaces(Vector3[] lower, Vector3[] upper)
        {
            if (guideFaces == null)
            {
                guideFaces = new GameObject("VH_GuideFaces");
                guideFaces.transform.SetParent(transform, false);
                guideFaceFilter = guideFaces.AddComponent<MeshFilter>();
                guideFaceRenderer = guideFaces.AddComponent<MeshRenderer>();
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null) shader = Shader.Find("Unlit/Transparent");
                if (shader != null)
                {
                    guideFaceMaterial = new Material(shader);
                    guideFaceMaterial.color = new Color(0.06f, 0.40f, 0.64f, 0.24f);
                    guideFaceRenderer.sharedMaterial = guideFaceMaterial;
                }
                guideFaceRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                guideFaceRenderer.receiveShadows = false;
                guideFaceMesh = new Mesh();
                guideFaceMesh.name = "VH_GuideFaceMesh";
                guideFaceFilter.sharedMesh = guideFaceMesh;
            }
            if (guideFaceGeometryBuilt)
            {
                guideFaces.SetActive(true);
                return;
            }
            guideFaceGeometryBuilt = true;
            var verts = new List<Vector3>();
            var triangles = new List<int>();
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4;
                if ((upper[i] - lower[i]).sqrMagnitude < 0.0001f &&
                    (upper[j] - lower[j]).sqrMagnitude < 0.0001f) continue;
                int k = verts.Count;
                verts.Add(lower[i]); verts.Add(lower[j]);
                verts.Add(upper[j]); verts.Add(upper[i]);
                triangles.Add(k); triangles.Add(k + 1); triangles.Add(k + 2);
                triangles.Add(k); triangles.Add(k + 2); triangles.Add(k + 3);
                triangles.Add(k + 2); triangles.Add(k + 1); triangles.Add(k);
                triangles.Add(k + 3); triangles.Add(k + 2); triangles.Add(k);
            }
            guideFaceMesh.Clear();
            guideFaceMesh.SetVertices(verts);
            guideFaceMesh.SetTriangles(triangles, 0);
            guideFaceMesh.RecalculateBounds();
            if (guideFaceRenderer != null) guideFaceRenderer.enabled = verts.Count > 0;
            guideFaces.SetActive(verts.Count > 0);
        }

        // Lava's Custom/Heightmap shader renders at a different visible height
        // from Sprites/Default. Do not try to calibrate two unrelated shaders
        // with a guessed vertical offset. Use the SAME native shader, original
        // biome selectors and render frame as the eventual placed surface.
        // The translucent outline is retained, but the Lava body is opaque.
        private void TryUseNativeLavaPlacementGhost()
        {
            if (lavaGhostUsesNativeMaterial || realPiece || !IsLavaTerrain ||
                IsVerticalWall || mode != "terrain" ||
                ghostVisual == null || ghostRenderer == null ||
                ownedGhostPreviewMesh == null || Time.time < nextLavaGhostShaderAttempt)
                return;
            nextLavaGhostShaderAttempt = Time.time + 1f;
            MeshRenderer native = FindTerrain(transform.position, biome);
            if (native == null || native.sharedMaterial == null ||
                native.sharedMaterial.shader == null ||
                native.sharedMaterial.shader.name != TerrainMaterialProfiles.HeightmapShader)
                return;

            Material newMaterial = new Material(native.sharedMaterial);
            newMaterial.name = "VH_LavaGhost_NativeHeightmap";
            if (newMaterial.HasProperty("_Displacement"))
                newMaterial.SetFloat("_Displacement", 0f);
            if (newMaterial.HasProperty("_Tess"))
                newMaterial.SetFloat("_Tess", 1f);

            var selectors = new Color32[ownedGhostPreviewMesh.vertexCount];
            Color32 colour = SurfaceVertexColour();
            for (int i = 0; i < selectors.Length; ++i) selectors[i] = colour;
            ownedGhostPreviewMesh.colors32 = selectors;
            ghostRenderer.sharedMaterial = newMaterial;
            var pb = new MaterialPropertyBlock();
            native.GetPropertyBlock(pb);
            if (newMaterial.HasProperty("_Displacement"))
                pb.SetFloat("_Displacement", 0f);
            if (newMaterial.HasProperty("_Tess"))
                pb.SetFloat("_Tess", 1f);
            ghostRenderer.SetPropertyBlock(pb);
            if (ghostMaterial != null) Destroy(ghostMaterial);
            ghostMaterial = newMaterial;
            lavaGhostUsesNativeMaterial = true;
            ghostVisual.transform.localPosition = RenderAnchorLocal();
        }

        private void ShowGhostPreview()
        {
            if (mesh == null) BuildMesh();
            if (ghostVisual == null)
            {
                ghostVisual = new GameObject("VH_GhostFilledShape");
                ghostVisual.transform.SetParent(transform, false);
            }
            MeshFilter mf = ghostVisual.GetComponent<MeshFilter>();
            if (mf == null) mf = ghostVisual.AddComponent<MeshFilter>();
            if (mf.sharedMesh == null || mf.sharedMesh.name != "VH_OpaquePlacementPreview_" + biome + "_" + mode + "_" + geometry)
            {
                if (ownedGhostPreviewMesh != null) Destroy(ownedGhostPreviewMesh);
                Mesh previewMesh = UnityEngine.Object.Instantiate(mesh);
                ownedGhostPreviewMesh = previewMesh;
                previewMesh.name = "VH_OpaquePlacementPreview_" + biome + "_" + mode + "_" + geometry;
                var opaque = new Color32[previewMesh.vertexCount];
                for (int i = 0; i < opaque.Length; i++) opaque[i] = new Color32(255, 255, 255, 255);
                previewMesh.colors32 = opaque;
                mf.sharedMesh = previewMesh;
            }
            if (ghostRenderer == null) ghostRenderer = ghostVisual.GetComponent<MeshRenderer>();
            if (ghostRenderer == null) ghostRenderer = ghostVisual.AddComponent<MeshRenderer>();
            if (ghostRenderer.sharedMaterial == null)
            {
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null) shader = Shader.Find("Unlit/Transparent");
                if (shader == null) return;
                ghostMaterial = new Material(shader);
                ghostMaterial.name = "VH_Ghost_Transparent";
                ghostMaterial.color = new Color(0.22f, 0.86f, 0.92f, 0.32f);
                ghostRenderer.sharedMaterial = ghostMaterial;
            }
            // The live terrain wall is rendered with its 0.10 m depth centred
            // on the guideline and its visible mesh lowered by 0.03 m.
            // Apply the SAME geometry to the placement preview so the ghost
            // doesn't advertise the centreline as the physical joining face.
            // The transparent ghost uses an ordinary shader, not the placed
            // Lava wall's shader-compensation proxy. Centre its 10 cm shell
            // on the SAME physical snap plane as the live wall and include
            // the visible 3 cm drop. Apply the permanent biome depth offset
            // to all wall ghosts, including Lava, so the visible face agrees
            // with the physical wall endpoint calculations.
            bool proxyStyleWallGhost = UseWallRenderProxy;
            // Terrain ghosts keep their calibrated preview anchoring: Snow
            // uses the existing render anchor and preview-only mesh correction;
            // Lava initially uses its placement-space anchor with the
            // transparent shader; once the real native material is resolved,
            // it switches to the same shader/render anchor as the live tile.
            // Wall ghosts keep their separately calibrated face alignment.
            // The opaque live Lava floor uses a native Heightmap shader and its
            // calibrated render translation. The transparent Sprites/Default
            // placement ghost does not get the native shader displacement.
            // Keep the historical placement-space anchor for Lava ghosts;
            // using RenderAnchorLocal() here would apply the live-only -0.90 m
            // translation to the preview. No geometry/snap/material offset changes.
            ghostVisual.transform.localPosition = mode == "terrain" && !IsVerticalWall
                ? (IsLavaTerrain && !lavaGhostUsesNativeMaterial
                    ? PlacementSurfaceAnchorLocal() : RenderAnchorLocal())
                : proxyStyleWallGhost
                ? PlacementSurfaceAnchorLocal() +
                    Vector3.forward * (PermanentWallRenderOffset -
                        TerrainShellDepth * 0.5f) +
                    Vector3.down * TerrainMaterialProfiles.LiveWallDropY
                : IsRotatedStillWaterWall
                // The placed Water wall receives these same visual-only
                // translations in UpdateWaterWall(). Match them in its ghost.
                ? WaterRenderAnchorLocal() -
                    Vector3.forward * PermanentWallRenderOffset +
                    transform.InverseTransformVector(Vector3.down * TerrainMaterialProfiles.LiveWallDropY)
                : (mode == "terrain" && (biome == 4 || biome == 512) &&
                    IsVerticalWall && geometry == "wall90")
                ? PlacementSurfaceAnchorLocal()
                : (mode == "terrain" && biome == 4
                    ? (IsVerticalWall
                        ? PlacementSurfaceAnchorLocal() + Vector3.forward * 0.05f
                        : PlacementSurfaceAnchorLocal())
                    : (IsVerticalWall && mode == "terrain"
                        ? previewAnchorLocal + Vector3.forward *
                            (biome == 32 && !useAshlandsGroundVertexColours ? 0.05f :
                             biome == 512 ? 0f : -0.05f)
                        : previewAnchorLocal));
            ghostVisual.transform.localRotation = IsRotatedStillWaterWall
                ? WaterRenderRotation()
                : (IsVerticalWall && geometry != "wall90"
                    ? Quaternion.Euler(0f, 0f, 5f) : Quaternion.identity);
            // Match the renderer-only mesh adjustments used by placed pieces.
            // Never change the sculpt/collision mesh. Mountain floors receive
            // an additional -0.10 m in Seams.SetRenderOnlySeamVertices();
            // without the same ghost offset they snap 10 cm from the visible rim.
            // Mountain and Mistlands straight-wall ghosts must use exactly the
            // same centred 10 cm shell, biome depth offsets and 3 cm drop as
            // the placed wall (UpdateWall), not approximate guide positions.
            if (ownedGhostPreviewMesh != null && mf.sharedMesh == ownedGhostPreviewMesh)
            {
                Vector3[] preview = mesh.vertices;
                if (mode == "terrain" && biome == 4 && !IsVerticalWall &&
                    (geometry == "square" || geometry.StartsWith("slopeRise", StringComparison.Ordinal)))
                {
                    for (int i = 0; i < preview.Length; i++)
                        preview[i].y -= MaterialProfile != null ? MaterialProfile.FloorSeamDropY : 0.10f;
                    ownedGhostPreviewMesh.vertices = preview;
                    ownedGhostPreviewMesh.RecalculateBounds();
                }
                else if (mode == "terrain" && geometry == "wall90" &&
                         (biome == 4 || biome == 512))
                {
                    int front = preview.Length / 2;
                    if (front >= 4 && preview.Length == front * 2)
                    {
                        for (int i = 0; i < preview.Length; ++i)
                        {
                            int pair = (i % front) & ~1;
                            Vector3 thickness = preview[front + pair] - preview[pair];
                            preview[i] -= thickness * 0.5f;
                            if (biome == 512) preview[i] -= Vector3.forward * 0.05f;
                            else preview[i] += Vector3.forward * 0.01f;
                        }
                        AlignWall(preview, ghostVisual.transform);
                        // The ghost transform already carries the 0.03 m drop.
                        // UpdateWall applies it in wall-mesh vertices instead.
                        // Do not apply it a second time here.
                        for (int i = 0; i < preview.Length; ++i)
                            preview[i] += Vector3.forward * PermanentWallRenderOffset;
                        ownedGhostPreviewMesh.vertices = preview;
                        ownedGhostPreviewMesh.RecalculateBounds();
                    }
                }
            }
            ghostRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            ghostRenderer.receiveShadows = false;
            if (surface != null) surface.enabled = false;
            ghostVisual.SetActive(true);
            ghostRenderer.enabled = true;
            if (previewRenderers != null)
                foreach (Renderer r in previewRenderers)
                    if (r != null) r.enabled = false;
        }
    }
}

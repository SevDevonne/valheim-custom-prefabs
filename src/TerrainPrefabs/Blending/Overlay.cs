using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ValeriusCustomPrefabs
{
    public sealed partial class TerrainPiece
    {
        private sealed class OverlayLayer
        {
            internal readonly uint key;
            internal readonly TerrainPiece source;
            internal readonly List<NativeBiomeBlendEdge> edges =
                new List<NativeBiomeBlendEdge>();
            internal GameObject gameObject;
            internal Mesh overlayMesh;
            internal readonly List<Vector3> vertices = new List<Vector3>(256);
            internal readonly List<Vector2> uv = new List<Vector2>(256);
            internal readonly List<int> triangles = new List<int>(384);
            internal readonly List<Color32> colours = new List<Color32>(256);
            internal readonly List<Vector3> meshLocal = new List<Vector3>(256);
            internal readonly List<Vector3> meshWorld = new List<Vector3>(256);
            internal readonly List<int> meshIndices = new List<int>(384);
            internal readonly Dictionary<Vector3Int, Vector3> topNormals =
                new Dictionary<Vector3Int, Vector3>(256);
            internal MeshRenderer renderer;
            internal Material fadeMaterial;
            internal Mesh captureMesh; // BORROWED from the neighbour; never destroy it.
            internal Transform captureFrame;
            internal Material captureMaterial;
            internal BiomeOverlayCaptureScheduler.NativeCapture capture;
            internal int visibleVertices;
            internal readonly List<NativeBiomeBlendEdge> surfaceEdges = new List<NativeBiomeBlendEdge>();
            internal int materialGroup;
            internal bool sourceAvailable;
            internal readonly List<BlendRimSegment> sourceRim = new List<BlendRimSegment>();
            internal Vector3 captureCentre;
            internal float captureHalfSize;
            internal float captureTopY;
            internal float nextCapture;
            internal float lastVisibleTime;
            internal bool dirty = true;
            internal bool captureReady;
            internal bool warnedBudget;
            internal int sourceSignature;
            internal int receiverSignature;
            internal int sourceRevision;
            internal int receiverRevision;
            internal Vector3 sourcePosition, receiverPosition, sourceScale, receiverScale;
            internal Quaternion sourceRotation, receiverRotation;
            internal float blendWidth;

            internal OverlayLayer(uint key, TerrainPiece source)
            {
                this.key = key;
                this.source = source;
            }
        }

        private readonly List<OverlayLayer> biomeOverlays = new List<OverlayLayer>();
        private int overlayVisualRevision;

        partial void InvalidateBiomeOverlaysCore()
        {
            unchecked { overlayVisualRevision++; }
            foreach (OverlayLayer layer in biomeOverlays) layer.dirty = true;
        }
        static partial void EnableBiomeBlending(ref bool available) { available = true; }
        private static Shader softBlendShader;
        private static bool warnedEmptyStrip;
        private const float OverlayRenderBias = 0f;
        private const float OverlayFaceClearance = 0.008f; // Constant render-only clearance along the receiving triangle plane.

        private float ReceiverOverlayHeightCompensation()
        {
            TerrainMaterialProfile profile = MaterialProfile;
            if (profile == null) return OverlayRenderBias;
            if (profile.Biome == 4) return profile.FloorSeamDropY;
            return OverlayRenderBias;
        }
        private const int SpecialOverlayRenderQueue = 3100;
        private const float OverlayActiveRangeSquared = 40f * 40f;
        internal const int OverlayCaptureResolution = 256;
        // A defensive bound against pathological high-poly or duplicated seams.
        private const int MaxStripVerticesPerLayer = 12000;

        private static bool EqualEdges(List<NativeBiomeBlendEdge> existing,
            List<NativeBiomeBlendEdge> incoming)
        {
            if (existing.Count != incoming.Count) return false;
            for (int i = 0; i < existing.Count; ++i)
            {
                NativeBiomeBlendEdge a = existing[i], b = incoming[i];
                if (a.a != b.a || a.b != b.b || a.corner != b.corner ||
                    a.source != b.source ||
                    a.otherColour.r != b.otherColour.r ||
                    a.otherColour.g != b.otherColour.g ||
                    a.otherColour.b != b.otherColour.b ||
                    a.otherColour.a != b.otherColour.a) return false;
            }
            return true;
        }

        // All sculpt/shell updates invalidate the visual revision. Avoid reading
        // the entire mesh on every scheduler poll.
        private static int VisualMeshSignature(Mesh source)
        {
            if (source == null) return 0;
            unchecked
            {
                int hash = source.GetInstanceID() * 31 + source.vertexCount;
                hash = hash * 31 + source.bounds.center.GetHashCode();
                hash = hash * 31 + source.bounds.size.GetHashCode();
                return hash;
            }
        }

        partial void SetBiomeTransitionEdgesCore(List<NativeBiomeBlendEdge> edges, float width)
        {
            if (!SculptReady || IsVerticalWall ||
                mode != "terrain" || IsLavaTerrain ||
                edges == null || edges.Count == 0 || width <= 0f)
            {
                ReleaseBiomeTransitionOverlays();
                return;
            }

            var grouped = new Dictionary<uint, List<NativeBiomeBlendEdge>>();
            foreach (NativeBiomeBlendEdge edge in edges)
            {
                if (edge.source == null || edge.source.mode != "terrain" || edge.source.IsLavaTerrain) continue;
                uint key = unchecked((uint)edge.source.GetInstanceID());
                List<NativeBiomeBlendEdge> list;
                if (!grouped.TryGetValue(key, out list))
                    grouped[key] = list = new List<NativeBiomeBlendEdge>();
                list.Add(edge);
            }
            bool anyLayerChanged = false;
            for (int i = biomeOverlays.Count - 1; i >= 0; --i)
                if (!grouped.ContainsKey(biomeOverlays[i].key))
                {
                    anyLayerChanged = true;
                    DisposeOverlayLayer(biomeOverlays[i]);
                    biomeOverlays.RemoveAt(i);
                }

            foreach (KeyValuePair<uint, List<NativeBiomeBlendEdge>> pair in grouped)
            {
                OverlayLayer layer = biomeOverlays.Find(l => l.key == pair.Key);
                if (layer == null)
                {
                    layer = new OverlayLayer(pair.Key, pair.Value[0].source);
                    biomeOverlays.Add(layer);
                    anyLayerChanged = true;
                }
                if (!EqualEdges(layer.edges, pair.Value) ||
                    !Mathf.Approximately(layer.blendWidth, width))
                {
                    layer.edges.Clear();
                    layer.edges.AddRange(pair.Value);
                    layer.blendWidth = width;
                    layer.dirty = true;
                    anyLayerChanged = true;
                }
            }
            if (biomeOverlays.Count == 0)
            {
                BiomeOverlayCaptureScheduler.Untrack(this);
                return;
            }
            biomeOverlays.Sort((a, b) => a.key.CompareTo(b.key));
            if (anyLayerChanged)
                foreach (OverlayLayer layer in biomeOverlays) layer.dirty = true;
            BiomeOverlayCaptureScheduler.Track(this);
        }

        private bool RebuildBiomeOverlays()
        {
            if (filter == null || child == null || biomeOverlays.Count == 0)
                return false;
            Mesh target = filter.sharedMesh;
            if (target == null || target.subMeshCount != 1) return false;
            if (target.vertexCount == 0 || target.GetIndexCount(0) < 3) return false;
            if (softBlendShader == null) softBlendShader = Shader.Find("Sprites/Default");
            if (softBlendShader == null)
            {
                Jotunn.Logger.LogWarning("[Valerius/BiomeOverlay] Sprites/Default unavailable; seam strips cannot render.");
                return false;
            }
            int targetSignature = VisualMeshSignature(target);
            bool rebuild = false;
            // Alpha normalization depends on every source. Rebuild all layers
            // together if even one source changes, rather than mixing revisions.
            foreach (OverlayLayer layer in biomeOverlays)
            {
                TerrainPiece neighbour = layer.source;
                if (neighbour == null || neighbour.filter == null ||
                    neighbour.child == null || neighbour.material == null ||
                    neighbour.filter.sharedMesh == null || neighbour.filter.sharedMesh.vertexCount == 0)
                {
                    foreach (OverlayLayer pending in biomeOverlays)
                        if (pending.renderer != null) pending.renderer.enabled = false;
                    return false;
                }
                Mesh native = neighbour.filter.sharedMesh;
                if (layer.dirty || layer.overlayMesh == null ||
                    layer.receiverSignature != targetSignature ||
                    layer.sourceSignature != VisualMeshSignature(native) ||
                    layer.receiverRevision != overlayVisualRevision ||
                    layer.sourceRevision != neighbour.overlayVisualRevision ||
                    layer.receiverPosition != child.transform.position ||
                    layer.sourcePosition != neighbour.child.transform.position ||
                    layer.receiverRotation != child.transform.rotation ||
                    layer.sourceRotation != neighbour.child.transform.rotation ||
                    layer.sourceScale != neighbour.child.transform.lossyScale ||
                    layer.receiverScale != child.transform.lossyScale ||
                    layer.captureMesh != native || layer.captureMaterial != neighbour.material)
                    rebuild = true;
            }
            if (!rebuild) return true;
            PrepareSurfaceField(target);
            for (int layerIndex = 0; layerIndex < biomeOverlays.Count; ++layerIndex)
            {
                OverlayLayer layer = biomeOverlays[layerIndex];
                TerrainPiece neighbour = layer.source;
                Mesh native = neighbour.filter.sharedMesh;
                int sourceSignature = VisualMeshSignature(native);
                layer.receiverSignature = targetSignature;
                layer.sourceSignature = sourceSignature;
                layer.receiverRevision = overlayVisualRevision;
                layer.sourceRevision = neighbour.overlayVisualRevision;
                layer.receiverPosition = child.transform.position;
                layer.sourcePosition = neighbour.child.transform.position;
                layer.receiverRotation = child.transform.rotation;
                layer.sourceRotation = neighbour.child.transform.rotation;
                layer.sourceScale = neighbour.child.transform.lossyScale;
                layer.receiverScale = child.transform.lossyScale;
                layer.captureFrame = neighbour.child.transform;
                layer.captureMaterial = neighbour.material;
                layer.captureMesh = native;

                float minX = float.MaxValue, minZ = float.MaxValue;
                float maxX = float.MinValue, maxZ = float.MinValue, maxY = float.MinValue;
                Bounds sourceBounds = native.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 vertex = new Vector3(
                        (i & 1) == 0 ? sourceBounds.min.x : sourceBounds.max.x,
                        (i & 2) == 0 ? sourceBounds.min.y : sourceBounds.max.y,
                        (i & 4) == 0 ? sourceBounds.min.z : sourceBounds.max.z);
                    Vector3 world = layer.captureFrame.TransformPoint(vertex);
                    minX = Mathf.Min(minX, world.x); maxX = Mathf.Max(maxX, world.x);
                    minZ = Mathf.Min(minZ, world.z); maxZ = Mathf.Max(maxZ, world.z);
                    maxY = Mathf.Max(maxY, world.y);
                }
                // Source bounds must not depend on the receiver or seam order.
                float reach = ModSettings.BiomeBlendWidth + TerrainShellDepth;
                minX -= reach; maxX += reach;
                minZ -= reach; maxZ += reach;
                layer.captureCentre = new Vector3((minX + maxX) * 0.5f,
                    maxY, (minZ + maxZ) * 0.5f);
                layer.captureHalfSize = Mathf.Max(maxX - minX, maxZ - minZ) * 0.5f + 0.10f;
                layer.captureTopY = maxY + 25f;

                if (layer.gameObject == null)
                {
                    layer.gameObject = new GameObject("VH_BiomeEdgeStrip_" + layer.key);
                    layer.gameObject.transform.SetParent(child.transform, false);
                    layer.gameObject.hideFlags = HideFlags.DontSave;
                    layer.gameObject.AddComponent<MeshFilter>();
                    layer.renderer = layer.gameObject.AddComponent<MeshRenderer>();
                    layer.renderer.enabled = false;
                    layer.renderer.shadowCastingMode = ShadowCastingMode.Off;
                    layer.renderer.receiveShadows = false;
                    layer.fadeMaterial = new Material(softBlendShader) { name = "VH_BiomeSeamMask" };
                    layer.renderer.sharedMaterial = layer.fadeMaterial;
                    layer.overlayMesh = new Mesh { name = "VH_BiomeClippedSeamStrip" };
                    layer.gameObject.GetComponent<MeshFilter>().sharedMesh = layer.overlayMesh;
                }
                TerrainMaterialProfile receiverProfileForQueue = MaterialProfile;
                bool specialReceiver = receiverProfileForQueue != null &&
                    (receiverProfileForQueue.IsWater || receiverProfileForQueue.IsLava ||
                     receiverProfileForQueue.Biome == 4);
                int receiverQueue = material != null
                    ? (material.renderQueue >= 0 ? material.renderQueue :
                        (material.shader != null ? material.shader.renderQueue : 2000))
                    : 2000;
                int desiredQueue = specialReceiver
                    ? Mathf.Max(SpecialOverlayRenderQueue, receiverQueue + 1)
                    : softBlendShader.renderQueue;
                if (layer.fadeMaterial.renderQueue != desiredQueue)
                    layer.fadeMaterial.renderQueue = desiredQueue;
                // Alpha composition assumes this exact, stable back-to-front order.
                layer.renderer.sortingOrder = layerIndex + 1;
                float stripWidth = layer.blendWidth;
                BuildEdgeStripMesh(layer, target, stripWidth, layerIndex);
                if (!warnedEmptyStrip && layer.overlayMesh.vertexCount == 0 &&
                    layer.edges.Count > 0)
                {
                    warnedEmptyStrip = true;
                    Jotunn.Logger.LogWarning("[Valerius/BiomeOverlay] An accepted seam has no visible triangles on " + name);
                }
                layer.dirty = false;
                if (layer.overlayMesh.vertexCount == 0 || layer.visibleVertices == 0 ||
                    layer.capture == null || !layer.capture.Matches(native, neighbour.material,
                        layer.captureFrame, sourceSignature, layer.sourceRevision,
                        layer.captureCentre, layer.captureHalfSize))
                    ReleaseOverlayCaptureResources(layer);
                if (layer.renderer != null) layer.renderer.enabled = false;
            }
            ReleaseSurfaceFieldCache();
            return true;
        }

        internal bool RefreshBiomeOverlayCapture(BiomeOverlayCaptureScheduler scheduler)
        {
            if (biomeOverlays.Count == 0 || child == null ||
                !gameObject.activeInHierarchy) return false;
            Player player = Player.m_localPlayer;
            if (player == null ||
                (player.transform.position - transform.position).sqrMagnitude >
                OverlayActiveRangeSquared)
            {
                foreach (OverlayLayer layer in biomeOverlays)
                {
                    if (layer.renderer != null) layer.renderer.enabled = false;
                    if (Time.unscaledTime - layer.lastVisibleTime > 20f &&
                        (layer.capture != null || layer.visibleVertices != 0))
                        ReleaseOverlayCaptureResources(layer, true);
                }
                return false;
            }

            foreach (OverlayLayer layer in biomeOverlays) layer.lastVisibleTime = Time.unscaledTime;
            if (!RebuildBiomeOverlays()) return false;

            foreach (OverlayLayer layer in biomeOverlays)
            {
                if (layer.overlayMesh == null || layer.overlayMesh.vertexCount == 0 ||
                    layer.visibleVertices == 0 || layer.captureFrame == null ||
                    layer.captureMaterial == null)
                    continue;
                if (layer.captureReady && layer.capture != null && layer.capture.texture != null)
                {
                    continue;
                }
                if (Time.unscaledTime < layer.nextCapture) continue;
                bool rendered;
                if (!scheduler.TryAcquire(layer.source, layer.captureMesh, layer.captureMaterial,
                    layer.captureFrame, layer.sourceSignature, layer.sourceRevision,
                    layer.captureCentre, layer.captureHalfSize, layer.captureTopY,
                    out layer.capture, out rendered))
                {
                    layer.renderer.enabled = false;
                    layer.nextCapture = Time.unscaledTime + 3f;
                    if (rendered) { ShowCompleteOverlaySet(); return true; }
                    continue;
                }
                layer.fadeMaterial.mainTexture = layer.capture.texture;
                layer.captureReady = true;
                // Captures are immutable until a source revision or transform changes.
                // Cache hits need not consume the scheduler's camera-render budget.
                if (rendered)
                {
                    ShowCompleteOverlaySet();
                    return true;
                }
            }
            ShowCompleteOverlaySet();
            return false;
        }

        private void ShowCompleteOverlaySet()
        {
            bool ready = true;
            foreach (OverlayLayer layer in biomeOverlays)
                if (layer.warnedBudget || (layer.visibleVertices > 0 && (!layer.captureReady || layer.capture == null || layer.capture.texture == null)))
                { ready = false; break; }
            foreach (OverlayLayer layer in biomeOverlays)
                if (layer.renderer != null)
                    layer.renderer.enabled = ready && layer.visibleVertices > 0 && layer.captureReady;
        }

        partial void ReleaseBiomeTransitionOverlaysCore()
        {
            BiomeOverlayCaptureScheduler.Untrack(this);
            foreach (OverlayLayer layer in biomeOverlays)
                DisposeOverlayLayer(layer);
            biomeOverlays.Clear();
            blendRim.Clear();
            blendTopVertices.Clear();
            blendMaterialGroups.Clear();
            ReleaseSurfaceFieldCache();
        }

        private static void ReleaseOverlayCaptureResources(OverlayLayer layer,
            bool discardField = false)
        {
            if (layer.fadeMaterial != null) layer.fadeMaterial.mainTexture = null;
            BiomeOverlayCaptureScheduler.Release(layer.capture);
            layer.capture = null;
            layer.nextCapture = 0f;
            layer.captureReady = false;
            if (!discardField) return;
            layer.visibleVertices = 0;
            layer.topNormals.Clear();
            layer.surfaceEdges.Clear();
            layer.sourceRim.Clear();
            layer.dirty = true;
        }

        private static void DisposeOverlayLayer(OverlayLayer layer)
        {
            if (layer.renderer != null) layer.renderer.enabled = false;
            ReleaseOverlayCaptureResources(layer);
            if (layer.fadeMaterial != null) Destroy(layer.fadeMaterial);
            if (layer.overlayMesh != null) Destroy(layer.overlayMesh);
            if (layer.gameObject != null) Destroy(layer.gameObject);
            // The native captureMesh belongs to the neighbour's TerrainPiece.
            layer.captureMesh = null;
            layer.topNormals.Clear();
            layer.surfaceEdges.Clear();
            layer.sourceRim.Clear();
        }
    }
}

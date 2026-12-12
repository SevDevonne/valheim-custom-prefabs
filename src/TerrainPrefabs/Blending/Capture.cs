using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ValeriusCustomPrefabs
{
    // Share native texture captures across nearby terrain pieces.
    internal sealed partial class BiomeOverlayCaptureScheduler : MonoBehaviour
    {
        private static BiomeOverlayCaptureScheduler instance;
        private readonly List<TerrainPiece> tracked = new List<TerrainPiece>();
        private readonly HashSet<TerrainPiece> trackedSet = new HashSet<TerrainPiece>();
        private int cursor;
        private float nextCapture;
        private Camera captureCamera;
        private GameObject proxy;
        private MeshFilter proxyFilter;
        private MeshRenderer proxyRenderer;
        private RenderTexture colourBuffer;
        private Texture2D colourPixels;
        private Color32[] composedPixels;
        private bool warnedEmptyCoverage;
        private bool warnedCaptureError;
        private readonly MaterialPropertyBlock captureProperties = new MaterialPropertyBlock();

        internal static void Track(TerrainPiece piece)
        {
            if (piece == null || ValeriusCustomPrefabs.Instance == null) return;
            if (instance == null)
            {
                instance = ValeriusCustomPrefabs.Instance.gameObject
                    .GetComponent<BiomeOverlayCaptureScheduler>();
                if (instance == null)
                    instance = ValeriusCustomPrefabs.Instance.gameObject
                        .AddComponent<BiomeOverlayCaptureScheduler>();
            }
            if (instance.trackedSet.Add(piece)) instance.tracked.Add(piece);
        }

        internal static void Untrack(TerrainPiece piece)
        {
            if (instance == null || piece == null) return;
            if (!instance.trackedSet.Remove(piece)) return;
            int index = instance.tracked.IndexOf(piece);
            if (index < 0) return;
            instance.tracked.RemoveAt(index);
            if (index < instance.cursor) instance.cursor--;
            if (instance.cursor >= instance.tracked.Count) instance.cursor = 0;
        }

        private void Update()
        {
            if (Time.unscaledTime < nextCapture || tracked.Count == 0 ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return;
            int attempts = Mathf.Min(tracked.Count, 16);
            while (attempts-- > 0 && tracked.Count > 0)
            {
                if (cursor >= tracked.Count) cursor = 0;
                int index = cursor++;
                TerrainPiece tile = tracked[index];
                if (tile == null)
                {
                    tracked.RemoveAt(index);
                    trackedSet.Remove(tile);
                    cursor--;
                    continue;
                }
                if (tile.RefreshBiomeOverlayCapture(this))
                {
                    nextCapture = Time.unscaledTime + 0.15f;
                    return;
                }
            }
            nextCapture = Time.unscaledTime + (tracked.Count <= 16 ? 0.10f : 0.03f);
        }

        private void EnsureCaptureObjects()
        {
            if (proxy == null)
            {
                proxy = new GameObject("VH_BiomeCaptureProxy");
                proxy.hideFlags = HideFlags.HideAndDontSave;
                proxy.layer = 31;
                proxyFilter = proxy.AddComponent<MeshFilter>();
                proxyRenderer = proxy.AddComponent<MeshRenderer>();
                proxyRenderer.enabled = false;
                proxyRenderer.shadowCastingMode = ShadowCastingMode.Off;
                proxyRenderer.receiveShadows = false;
            }
            if (captureCamera == null)
            {
                var cameraObject = new GameObject("VH_BiomeCaptureCamera");
                cameraObject.hideFlags = HideFlags.HideAndDontSave;
                captureCamera = cameraObject.AddComponent<Camera>();
                captureCamera.enabled = false;
                captureCamera.orthographic = true;
                captureCamera.aspect = 1f;
                captureCamera.clearFlags = CameraClearFlags.SolidColor;
                captureCamera.backgroundColor = Color.black;
                captureCamera.cullingMask = 1 << 31;
                captureCamera.allowHDR = false;
                captureCamera.allowMSAA = false;
                captureCamera.nearClipPlane = 0.01f;
                captureCamera.farClipPlane = 120f;
                captureCamera.depthTextureMode = DepthTextureMode.None;
            }
            if (colourBuffer == null)
            {
                int n = TerrainPiece.OverlayCaptureResolution;
                colourBuffer = new RenderTexture(n, n, 24, RenderTextureFormat.ARGB32);
                colourBuffer.name = "VH_BiomeSharedNativeColour";
                colourBuffer.Create();
                colourPixels = new Texture2D(n, n, TextureFormat.RGBA32, false);
                nearest = new int[n * n];
                queue = new int[n * n];
                geometryCoverage = new bool[n * n];
                composedPixels = new Color32[n * n];
            }
        }

        internal bool Capture(Mesh sourceMesh, Material nativeMaterial, Transform frame,
            Vector3 centre, float halfSize, float cameraY,
            Texture2D composite)
        {
            int size = TerrainPiece.OverlayCaptureResolution;
            if (sourceMesh == null || nativeMaterial == null || frame == null ||
                composite == null ||
                halfSize < 0.01f)
                return false;
            RenderTexture previous = RenderTexture.active;
            try
            {
                EnsureCaptureObjects();
                proxy.transform.position = frame.position;
                proxy.transform.rotation = frame.rotation;
                proxy.transform.localScale = frame.lossyScale;
                proxyFilter.sharedMesh = sourceMesh;
                proxyRenderer.sharedMaterial = nativeMaterial;
                captureProperties.Clear();
                MeshRenderer sourceRenderer = frame.GetComponent<MeshRenderer>();
                if (sourceRenderer != null) sourceRenderer.GetPropertyBlock(captureProperties);
                proxyRenderer.SetPropertyBlock(captureProperties);
                captureCamera.transform.position = new Vector3(centre.x, cameraY, centre.z);
                captureCamera.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                captureCamera.orthographicSize = halfSize;
                proxyRenderer.enabled = true;
                captureCamera.targetTexture = colourBuffer;
                captureCamera.Render();
                RenderTexture.active = colourBuffer;
                colourPixels.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                var pixels = colourPixels.GetRawTextureData<Color32>();
                RasterizeNativeCoverage(sourceMesh, frame, centre, halfSize);
                if (PopulateNearestCoverage(pixels.Length, size) == 0)
                {
                    if (!warnedEmptyCoverage)
                    {
                        warnedEmptyCoverage = true;
                        Jotunn.Logger.LogWarning("[Valerius/BiomeOverlay] Source mesh has no XZ coverage in native capture; no seam colour available.");
                    }
                    return false;
                }
                // Extend the native source image by reflecting across its actual
                // projected boundary. Every receiver uses exactly the same image.
                for (int i = 0; i < pixels.Length; ++i)
                {
                    int covered = nearest[i];
                    Color32 colour;
                    if (covered == i) colour = pixels[i];
                    else
                    {
                        int x = i % size, y = i / size;
                        int mirrorX = 2 * (covered % size) - x;
                        int mirrorY = 2 * (covered / size) - y;
                        if (mirrorX >= 0 && mirrorX < size && mirrorY >= 0 && mirrorY < size &&
                            geometryCoverage[mirrorY * size + mirrorX])
                            colour = pixels[mirrorY * size + mirrorX];
                        else colour = pixels[covered];
                    }
                    colour.a = 255;
                    composedPixels[i] = colour;
                }
                composite.SetPixels32(composedPixels);
                composite.Apply(false, false);
                warnedCaptureError = false;
                return true;
            }
            catch (Exception exception)
            {
                if (!warnedCaptureError)
                {
                    warnedCaptureError = true;
                    Jotunn.Logger.LogWarning("[Valerius/BiomeOverlay] Native seam capture failed: " + exception);
                }
                return false;
            }
            finally
            {
                if (proxyRenderer != null) proxyRenderer.enabled = false;
                if (captureCamera != null) captureCamera.targetTexture = null;
                RenderTexture.active = previous;
                if (proxyFilter != null) proxyFilter.sharedMesh = null;
                if (proxyRenderer != null)
                {
                    proxyRenderer.sharedMaterial = null;
                    proxyRenderer.SetPropertyBlock(null);
                }
            }
        }

        private void OnDestroy()
        {
            if (proxy != null) Destroy(proxy);
            if (captureCamera != null) Destroy(captureCamera.gameObject);
            if (colourBuffer != null) { colourBuffer.Release(); Destroy(colourBuffer); }
            if (colourPixels != null) Destroy(colourPixels);
            tracked.Clear();
            trackedSet.Clear();
            if (instance == this) instance = null;
        }
    }
}

using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    internal sealed partial class BiomeOverlayCaptureScheduler
    {
        internal sealed class NativeCapture
        {
            internal TerrainPiece source;
            internal Mesh mesh;
            internal Material material;
            internal Vector3 position, centre, scale;
            internal Quaternion rotation;
            internal int signature, revision, users;
            internal float halfSize;
            internal Texture2D texture;

            internal bool Matches(Mesh mesh, Material material, Transform frame,
                int signature, int revision, Vector3 centre, float halfSize)
            {
                return texture != null && this.mesh == mesh && this.material == material &&
                    this.signature == signature && this.revision == revision &&
                    position == frame.position && rotation == frame.rotation &&
                    scale == frame.lossyScale && this.centre == centre &&
                    Mathf.Approximately(this.halfSize, halfSize);
            }
        }

        private static readonly Dictionary<TerrainPiece, NativeCapture> captures =
            new Dictionary<TerrainPiece, NativeCapture>();

        internal bool TryAcquire(TerrainPiece source, Mesh mesh, Material material,
            Transform frame, int signature, int revision, Vector3 centre,
            float halfSize, float cameraY, out NativeCapture capture, out bool rendered)
        {
            rendered = false;
            if (captures.TryGetValue(source, out capture) &&
                capture.Matches(mesh, material, frame, signature, revision, centre, halfSize))
            {
                capture.users++;
                return true;
            }
            capture = null;
            var texture = new Texture2D(TerrainPiece.OverlayCaptureResolution,
                TerrainPiece.OverlayCaptureResolution, TextureFormat.RGBA32, false);
            texture.name = "VH_BiomeSharedSource_" + source.GetInstanceID();
            texture.filterMode = FilterMode.Bilinear;
            texture.wrapMode = TextureWrapMode.Clamp;
            rendered = true;
            if (!Capture(mesh, material, frame, centre, halfSize, cameraY, texture))
            {
                Destroy(texture);
                return false;
            }
            capture = new NativeCapture
            {
                source = source, mesh = mesh, material = material,
                signature = signature, revision = revision, position = frame.position,
                rotation = frame.rotation, scale = frame.lossyScale, centre = centre,
                halfSize = halfSize, texture = texture, users = 1
            };
            captures[source] = capture;
            return true;
        }

        internal static void Release(NativeCapture capture)
        {
            if (capture == null || --capture.users > 0) return;
            NativeCapture current;
            // A retired capture must not evict its replacement.
            if (!ReferenceEquals(capture.source, null) &&
                captures.TryGetValue(capture.source, out current) && ReferenceEquals(current, capture))
                captures.Remove(capture.source);
            if (capture.texture != null) Destroy(capture.texture);
        }
    }
}

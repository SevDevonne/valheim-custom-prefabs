using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    public sealed partial class TerrainPiece
    {
        private Mesh seamMesh;
        private Dictionary<int, float> seamLastHeights;
        private Dictionary<int, Vector2> seamLastRimXZ;
        // Shell and perimeter keep native biome colours: shader-dependent surface colour interpolation must not create detached side strips.
        private Mesh seamShellSource;

        internal void SetRenderOnlySeamVertices(Dictionary<int, float> worldHeights)
        {
            SetRenderOnlySeamVertices(worldHeights, null);
        }

        internal void SetRenderOnlySeamVertices(
            Dictionary<int, float> worldHeights, Dictionary<int, Color32> blendedColors)
        {
            SetRenderOnlySeamVertices(worldHeights, blendedColors, null);
        }

        // Cache the ORIGINAL sculpt mesh positions.
        private Vector3[] seamSourceVertices;
        private Dictionary<int, Vector3> seamAppliedNormals;
        // Retain render-only overrides while sculpt changes the source vertices.
        private Dictionary<int, Color32> seamLastColours;
        private Dictionary<int, Vector3> seamLastNormals;

        private static bool SameRimXZ(Dictionary<int, Vector2> a,
            Dictionary<int, Vector2> b)
        {
            int ac = a != null ? a.Count : 0;
            int bc = b != null ? b.Count : 0;
            if (ac != bc) return false;
            if (ac == 0) return true;
            foreach (KeyValuePair<int, Vector2> pair in a)
            {
                Vector2 value;
                if (!b.TryGetValue(pair.Key, out value) || value != pair.Value)
                    return false;
            }
            return true;
        }

        internal void RefreshRenderOnlySculptGeometry()
        {
            if (filter != null && filter.sharedMesh == seamMesh)
                SetRenderOnlySeamVertices(seamLastHeights, seamLastColours, seamLastNormals,
                    seamLastRimXZ);
            else RefreshTerrainShell();
        }

        internal void SetRenderOnlySeamVertices(
            Dictionary<int, float> worldHeights, Dictionary<int, Color32> blendedColors,
            Dictionary<int, Vector3> blendedNormals, Dictionary<int, Vector2> rimXZ = null)
        {
            if (!SculptReady || IsVerticalWall || mode != "terrain") return;
            MeshFilter renderFilter = child.GetComponent<MeshFilter>();
            if (renderFilter == null) return;

            float floorSeamDrop = MaterialProfile != null ? MaterialProfile.FloorSeamDropY : 0f;
            bool snowSurface = !Mathf.Approximately(floorSeamDrop, 0f);
            bool colourBlend = blendedColors != null && blendedColors.Count > 0;
            bool normalBlend = blendedNormals != null && blendedNormals.Count > 0;
            bool adjustHeight = worldHeights != null && worldHeights.Count > 0;
            bool adjustRimXZ = rimXZ != null && rimXZ.Count > 0;
            bool heightOverridesChanged = !SameHeightOverrides(seamLastHeights, worldHeights);
            bool rimXZChanged = !SameRimXZ(seamLastRimXZ, rimXZ);
            if (rimXZChanged)
                seamLastRimXZ = rimXZ != null && rimXZ.Count > 0
                    ? new Dictionary<int, Vector2>(rimXZ) : null;
            seamLastColours = blendedColors;
            seamLastNormals = blendedNormals;
            if (heightOverridesChanged)
                seamLastHeights = adjustHeight
                    ? new Dictionary<int, float>(worldHeights) : null;

            // With no render-only correction, use the ORIGINAL mesh and shell.
            if (!adjustHeight && !adjustRimXZ && !colourBlend && !normalBlend && !snowSurface)
            {
                bool wasUsingCopy = seamMesh != null && renderFilter.sharedMesh == seamMesh;
                if (wasUsingCopy) renderFilter.sharedMesh = mesh;
                ReleaseSeamShellSource();
                seamAppliedNormals = null;
                if (wasUsingCopy) RefreshTerrainShell();
                return;
            }

            bool created = seamMesh == null;
            if (created)
            {
                // Instantiate preserves every channel, triangle/submesh layout, UV set, tangent and other data on the original sculpt mesh.
                seamMesh = Instantiate(mesh);
                seamMesh.name = "VH_RenderOnly_NativeBiomeGradient";
                seamMesh.MarkDynamic();
            }

            Vector3[] sourceVertices = mesh.vertices;
            bool geometryChanged = created || seamSourceVertices == null ||
                seamSourceVertices.Length != sourceVertices.Length ||
                heightOverridesChanged || rimXZChanged;
            if (!geometryChanged)
                for (int i = 0; i < sourceVertices.Length; ++i)
                {
                    // Exact comparison avoids missing small sculpt edits.
                    Vector3 old = seamSourceVertices[i];
                    Vector3 current = sourceVertices[i];
                    if (old.x != current.x || old.y != current.y || old.z != current.z)
                    {
                        geometryChanged = true;
                        break;
                    }
                }

            if (geometryChanged)
            {
                // ONLY changes in the sculpt source (or explicit seam-height overrides) may update the render copy's vertex positions.
                seamSourceVertices = (Vector3[])sourceVertices.Clone();
                Vector3[] visibleVertices = sourceVertices;
                Transform frame = child.transform;
                if (snowSurface)
                    for (int i = 0; i < visibleVertices.Length; ++i)
                    {
                        Vector3 world = frame.TransformPoint(visibleVertices[i]);
                        world.y -= floorSeamDrop;
                        visibleVertices[i] = frame.InverseTransformPoint(world);
                    }
                if (adjustHeight)
                    foreach (KeyValuePair<int, float> entry in worldHeights)
                    {
                        if (entry.Key < 0 || entry.Key >= visibleVertices.Length) continue;
                        Vector3 world = frame.TransformPoint(visibleVertices[entry.Key]);
                        // Overrides are logical sculpt-world heights.
                        world.y = entry.Value - floorSeamDrop;
                        visibleVertices[entry.Key] = frame.InverseTransformPoint(world);
                    }

                if (adjustRimXZ)
                    foreach (KeyValuePair<int, Vector2> entry in rimXZ)
                    {
                        if (entry.Key < 0 || entry.Key >= visibleVertices.Length) continue;
                        Vector3 world = frame.TransformPoint(visibleVertices[entry.Key]);
                        world.x = entry.Value.x;
                        world.z = entry.Value.y;
                        visibleVertices[entry.Key] = frame.InverseTransformPoint(world);
                    }

                // This is NOT executed for a colour-only seam refresh.
                seamMesh.vertices = visibleVertices;
                if (!created)
                {
                    // Sculpting can also regenerate source UV coordinates.
                    seamMesh.uv = mesh.uv;
                    seamMesh.uv2 = mesh.uv2;
                }
                if (adjustHeight || adjustRimXZ) seamMesh.RecalculateNormals();
                else seamMesh.normals = mesh.normals;
                seamMesh.RecalculateBounds();
                Bounds bounds = mesh.bounds;
                bounds.Encapsulate(seamMesh.bounds);
                seamMesh.bounds = bounds;
            }

            // Colour updates are intentionally restricted to the colour stream.
            Color32[] nativeColours = mesh.colors32;
            Color32[] wantedColours = nativeColours;
            if (colourBlend && nativeColours.Length == seamMesh.vertexCount)
            {
                wantedColours = (Color32[])nativeColours.Clone();
                foreach (KeyValuePair<int, Color32> entry in blendedColors)
                    if (entry.Key >= 0 && entry.Key < wantedColours.Length)
                        wantedColours[entry.Key] = entry.Value;
            }
            bool coloursChanged = !SameVertexColours(seamMesh.colors32, wantedColours);
            if (coloursChanged) seamMesh.colors32 = wantedColours;

            // The same shared normals may be requested repeatedly while the colour gradient changes.
            bool overridesChanged = !SameNormalOverrides(seamAppliedNormals, blendedNormals);
            // A new native-colour render copy does NOT need new tangents.
            bool normalsChanged = overridesChanged ||
                (geometryChanged && (adjustHeight || adjustRimXZ || normalBlend));
            if (normalsChanged)
            {
                Vector3[] normals = adjustHeight || adjustRimXZ
                    ? seamMesh.normals : mesh.normals;
                if (normalBlend)
                    foreach (KeyValuePair<int, Vector3> entry in blendedNormals)
                        if (entry.Key >= 0 && entry.Key < normals.Length)
                            normals[entry.Key] = entry.Value;
                seamMesh.normals = normals;
                // Regenerate tangents only when normals or geometry changed.
                seamMesh.RecalculateTangents();
            }
            else if (geometryChanged)
            {
                // Snow's calibrated uniform drop leaves the normal/tangent basis intact.
                Vector4[] sourceTangents = mesh.tangents;
                if (sourceTangents.Length == seamMesh.vertexCount)
                    seamMesh.tangents = sourceTangents;
            }
            if (overridesChanged)
                seamAppliedNormals = normalBlend
                    ? new Dictionary<int, Vector3>(blendedNormals) : null;

            bool shellSourceChanged = false;
            if (colourBlend)
            {
                if (seamShellSource == null)
                {
                    seamShellSource = Instantiate(mesh);
                    seamShellSource.name = "VH_RenderOnly_NativeColourShell";
                    shellSourceChanged = true;
                }
                // Preserve existing native-colour undersides/perimeters; they must track actual geometry edits, not colour-only refreshes.
                if (geometryChanged)
                {
                    seamShellSource.vertices = seamMesh.vertices;
                    seamShellSource.uv = mesh.uv;
                    seamShellSource.uv2 = mesh.uv2;
                    seamShellSource.RecalculateBounds();
                }
                if (normalsChanged)
                    seamShellSource.normals = seamMesh.normals;
            }
            else if (seamShellSource != null)
            {
                ReleaseSeamShellSource();
                shellSourceChanged = true;
            }

            renderFilter.sharedMesh = seamMesh;
            // Rebuilding shell vertices/triangles per colour refresh was unnecessary and allowed stale copies to influence the display.
            if (geometryChanged || normalsChanged || shellSourceChanged)
                RefreshTerrainShell();
            else if (coloursChanged)
                InvalidateBiomeOverlays();
        }

        private static bool SameVertexColours(Color32[] a, Color32[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; ++i)
                if (a[i].r != b[i].r || a[i].g != b[i].g ||
                    a[i].b != b[i].b || a[i].a != b[i].a) return false;
            return true;
        }

        private static bool SameHeightOverrides(Dictionary<int, float> a,
            Dictionary<int, float> b)
        {
            if (a == null || a.Count == 0) return b == null || b.Count == 0;
            if (b == null || a.Count != b.Count) return false;
            foreach (KeyValuePair<int, float> item in a)
            {
                float value;
                if (!b.TryGetValue(item.Key, out value) || value != item.Value)
                    return false;
            }
            return true;
        }

        private static bool SameNormalOverrides(Dictionary<int, Vector3> a,
            Dictionary<int, Vector3> b)
        {
            if (a == null || a.Count == 0) return b == null || b.Count == 0;
            if (b == null || a.Count != b.Count) return false;
            foreach (KeyValuePair<int, Vector3> entry in a)
            {
                Vector3 value;
                if (!b.TryGetValue(entry.Key, out value) ||
                    entry.Value.x != value.x || entry.Value.y != value.y ||
                    entry.Value.z != value.z) return false;
            }
            return true;
        }

        private void ReleaseSeamShellSource()
        {
            if (seamShellSource == null) return;
            Destroy(seamShellSource);
            seamShellSource = null;
        }

        private Mesh CurrentShellSourceMesh(Mesh displayedMesh)
        {
            return seamShellSource != null && displayedMesh == seamMesh
                ? seamShellSource : displayedMesh;
        }
    }
}

namespace ValeriusCustomPrefabs
{
    internal sealed class SeamRefresh : MonoBehaviour
    {
        private static SeamRefresh instance;
        private float lastRequest;
        private float firstRequest;
        private int pending;
        private bool busy;

        internal static void Request()
        {
            if (instance == null)
            {
                var owner = ValeriusCustomPrefabs.Instance;
                if (owner == null) return;
                instance = owner.gameObject.GetComponent<SeamRefresh>();
                if (instance == null) instance = owner.gameObject.AddComponent<SeamRefresh>();
            }
            if (instance.pending == 0) instance.firstRequest = Time.realtimeSinceStartup;
            instance.lastRequest = Time.realtimeSinceStartup;
            instance.pending++;
        }

        private void Update()
        {
            if (pending == 0 || busy) return;
            float now = Time.realtimeSinceStartup;
            if (now - lastRequest < 0.75f && now - firstRequest < 3f) return;
            pending = 0;
            busy = true;
            try { SculptTile.RefreshSharedSeamNormals(); }
            finally { busy = false; }
        }
        private void OnDestroy() { if (instance == this) instance = null; }
    }
}

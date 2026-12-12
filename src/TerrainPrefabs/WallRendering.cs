using UnityEngine;
namespace ValeriusCustomPrefabs
{
    public sealed partial class TerrainPiece : MonoBehaviour
    {
        private GameObject wallObject;
        private Mesh wallMesh;
        private Quaternion ActiveWallTilt => MaterialProfile != null && MaterialProfile.UseMistlandsWallTilt
            ? Quaternion.Euler(ModSettings.MistlandsWallTilt, 0f, 0f) : WallRenderTilt;
        // Tested visual-only wall offsets; keep these independent of snapping.
        // Stored as local-depth offsets, preserving the tested alignments.
        private float PermanentWallRenderOffset
        {
            get
            {
                TerrainMaterialProfile profile = MaterialProfile;
                return IsVerticalWall && profile != null ? profile.WallDepthOffset : 0f;
            }
        }
        private Mesh waterWallMesh;
        private MeshRenderer wallRenderer;
        private static readonly Quaternion WallRenderTilt = Quaternion.Euler(-90f, 0f, 0f);
        private bool UseWallRenderProxy { get { return mode == "terrain" && IsVerticalWall; } }

        internal void UpdateWall()
        {
            if (wallObject == null || wallMesh == null || mesh == null || child == null)
                return;
            Transform renderTransform = wallObject.transform;
            Quaternion tilt = ActiveWallTilt;
            Quaternion inverseTilt = Quaternion.Inverse(tilt);
            renderTransform.localRotation = tilt;
            Vector3[] source = mesh.vertices;
            TerrainMaterialProfile profile = MaterialProfile;
            Vector3[] transformed = new Vector3[source.Length];
            // Centre the render-only shell on the guide, leaving the source mesh
            // (collision, sculpting and snapping) unchanged.
            int frontCount = source.Length / 2;
            for (int i = 0; i < source.Length; i++)
            {
                Vector3 vertex = source[i];
                if (frontCount > 0)
                {
                    int pair = (i % frontCount) & ~1;
                    Vector3 depth = source[frontCount + pair] - source[pair];
                    vertex -= depth * 0.5f;
                }
                // Snow offset direction follows the tested in-game renderer frame.
                // Remove that shift (Snow forward 0.05 m relative to C88).
                // Mistlands still needs a 0.05 m forward render-only correction.
                // Do not change the logical mesh, guide, collider or Hammer ghost.
                // One tested visual shift per profile. Never modify the
                // original sculpt/guide/collision mesh.
                if (profile != null)
                    vertex += Vector3.forward * profile.WallVertexDepthShift;
                transformed[i] = inverseTilt * vertex;
            }
            // Match the visual wall's thickness midpoint to the fixed guide.
            // Lava uses a separate shader-compensation transform that must not
            // be recentered against CPU mesh coordinates.
            if (profile == null || !profile.SkipWallCentering)
                AlignWall(transformed, renderTransform);
            float visualOffset = PermanentWallRenderOffset;
            if (!Mathf.Approximately(visualOffset, 0f))
            {
                Vector3 step = inverseTilt *
                    (Vector3.forward * visualOffset);
                for (int i = 0; i < transformed.Length; ++i) transformed[i] += step;
            }
            // Lower only the visible wall shell, preserving its logical
            // geometry, snapping, collision, and existing horizontal calibration.
            Vector3 wallDropLocal = renderTransform.InverseTransformVector(
                Vector3.down * TerrainMaterialProfiles.LiveWallDropY);
            for (int i = 0; i < transformed.Length; ++i)
                transformed[i] += wallDropLocal;
            wallMesh.vertices = transformed;
            Vector3[] sourceNormals = mesh.normals;
            if (sourceNormals.Length == transformed.Length)
            {
                Vector3[] transformedNormals = new Vector3[sourceNormals.Length];
                for (int i = 0; i < sourceNormals.Length; ++i)
                    transformedNormals[i] = (inverseTilt * sourceNormals[i]).normalized;
                wallMesh.normals = transformedNormals;
            }
            else wallMesh.RecalculateNormals();
            if (mode == "terrain")
            {
                float scale = Mathf.Max(1f, uvScale);
                Vector2[] proxyUv = new Vector2[source.Length];
                Vector3 axis = child.transform.TransformDirection(Vector3.right);
                bool alongX = Mathf.Abs(axis.x) >= Mathf.Abs(axis.z);
                // UVs follow the final visible proxy vertices.
                for (int i = 0; i < source.Length; ++i)
                {
                    Vector3 world = renderTransform.TransformPoint(transformed[i]);
                    proxyUv[i] = new Vector2((alongX ? world.x : world.z) / scale,
                        world.y / scale);
                }
                wallMesh.uv = proxyUv;
                wallMesh.uv2 = proxyUv;
            }
            wallMesh.RecalculateBounds();
            RefreshWallTopCap();
        }


        // Centre the rendered 0.10 m thickness on the existing
        // blue line, without moving the guideline, logical mesh, collider or snap.
        // Each front/rear pair is moved together, so wall thickness is preserved.
        private void AlignWall(Vector3[] visualVertices, Transform visualTransform)
        {
            if (!IsVerticalWall || visualTransform == null || visualVertices == null) return;
            int frontCount = visualVertices.Length / 2;
            if (frontCount < 4 || frontCount % 2 != 0) return;

            Vector3[] lower, upper;
            GetWallShape(out lower, out upper);
            int sections = frontCount / 2;
            if (lower.Length != sections || upper.Length != sections) return;

            // Only depth is corrected; shape, elevations and length are retained.
            Vector3 normal = transform.TransformDirection(Vector3.forward);
            normal.y = 0f;
            if (normal.sqrMagnitude < 0.000001f) return;
            normal.Normalize();
            for (int i = 0; i < sections; ++i)
            {
                int bottom = i * 2;
                for (int vertical = 0; vertical < 2; ++vertical)
                {
                    int front = bottom + vertical;
                    int rear = frontCount + front;
                    Vector3 guide = transform.TransformPoint(vertical == 0 ? lower[i] : upper[i]);
                    Vector3 center = visualTransform.TransformPoint(
                        (visualVertices[front] + visualVertices[rear]) * 0.5f);
                    float delta = Vector3.Dot(guide - center, normal);
                    Vector3 shiftLocal = visualTransform.InverseTransformVector(normal * delta);
                    visualVertices[front] += shiftLocal;
                    visualVertices[rear] += shiftLocal;
                }
            }
        }

        // Water walls render through the native surface MeshFilter instead of
        // VH_WallRender. Clone its mesh for visual-only calibration: the original
        // mesh field remains the sculpt/collision/outline source.
        internal void UpdateSculptedWaterWall()
        {
            if (mode == "water" && IsVerticalWall)
                UpdateWaterWall();
        }

        private void UpdateWaterWall()
        {
            if (mode != "water" || !IsVerticalWall || !realPiece ||
                mesh == null || filter == null || child == null) return;

            if (waterWallMesh == null)
            {
                waterWallMesh = Instantiate(mesh);
                waterWallMesh.name = "VH_WaterWall_CalibrationVisual";
            }
            // Refresh from the logical source to avoid cumulative vertex drift.
            Vector3[] vertices = mesh.vertices;
            // "Forward" follows the placed wall's normal in world space,
            // independent of the water renderer's -90-degree rotation.
            Vector3 worldForward = transform.TransformDirection(Vector3.forward);
            Vector3 localStep = child.transform.InverseTransformVector(worldForward) *
                -PermanentWallRenderOffset;
            for (int i = 0; i < vertices.Length; ++i)
                vertices[i] += localStep;
            // Preserve the existing 0.03 m render-only wall drop.
            Vector3 waterDropLocal = child.transform.InverseTransformVector(
                Vector3.down * TerrainMaterialProfiles.LiveWallDropY);
            for (int i = 0; i < vertices.Length; ++i)
            {
                vertices[i] += waterDropLocal;
            }
            waterWallMesh.vertices = vertices;
            waterWallMesh.RecalculateBounds();
            filter.sharedMesh = waterWallMesh;
            if (shellMesh != null) RefreshTerrainShell();
            RefreshWallTopCap();
        }

        private void InitializeWall()
        {
            if (!UseWallRenderProxy || child == null || mesh == null || surface == null || material == null) return;
            if (wallObject == null)
            {
                wallObject = new GameObject("VH_WallRender_OrientationTest");
                wallObject.transform.SetParent(child.transform, false);
                wallObject.transform.localRotation = ActiveWallTilt;
                // Render-only translation; do not move the logical wall or snap points.
                wallObject.transform.localPosition = Vector3.forward *
                    (MaterialProfile != null ? MaterialProfile.WallShaderProxyDepth : 0f);
                wallObject.transform.localScale = Vector3.one;
                wallMesh = Instantiate(mesh);
                wallMesh.name = "VH_WallRender_OrientationTest_Mesh";
                wallObject.AddComponent<MeshFilter>().sharedMesh = wallMesh;
                wallRenderer = wallObject.AddComponent<MeshRenderer>();
                wallRenderer.shadowCastingMode = surface.shadowCastingMode;
                wallRenderer.receiveShadows = surface.receiveShadows;
            }
            UpdateWall();
            wallRenderer.sharedMaterial = material;
            var block = new MaterialPropertyBlock();
            surface.GetPropertyBlock(block);
            if (!block.isEmpty) wallRenderer.SetPropertyBlock(block);
            wallRenderer.enabled = realPiece;
            surface.enabled = false;
        }
    }
}

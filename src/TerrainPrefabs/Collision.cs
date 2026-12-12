using UnityEngine;

namespace ValeriusCustomPrefabs
{
    public sealed class SculptColliderLink : MonoBehaviour
    {
        public SculptTile owner;
    }

    public sealed class TerrainCollision : MonoBehaviour
    {
        private TerrainPiece terrain;
        private MeshCollider meshCollider;
        private Transform colliderFrame;
        private ZNetView netView;
        private float nextFrameSync;
        internal bool IsInitialized { get { return meshCollider != null; } }

        private void Awake()
        {
            terrain = GetComponent<TerrainPiece>();
            netView = GetComponent<ZNetView>();
            TerrainUpdateScheduler.Register(this);
            enabled = false; // Scheduler invokes methods explicitly.
        }

        internal void ScheduledUpdate()
        {
            
            if (meshCollider != null || terrain == null || !terrain.SculptReady) return;
            if (netView == null || !netView.IsValid() || netView.GetZDO() == null) return;
            Initialize();

        }

        private void OnDestroy() => TerrainUpdateScheduler.Unregister(this);

        private void Initialize()
        {
            if (meshCollider != null || terrain == null) return;

            var go = new GameObject("VH_DeformableCollider");
            int pieceLayer = LayerMask.NameToLayer("piece");
            if (pieceLayer >= 0) go.layer = pieceLayer;
            go.transform.SetParent(transform, false);
            colliderFrame = go.transform;
            SyncColliderFrame();
            meshCollider = go.AddComponent<MeshCollider>();
            go.AddComponent<SculptColliderLink>().owner = GetComponent<SculptTile>();

            foreach (Collider old in GetComponentsInChildren<Collider>(true))
                if (old != meshCollider) old.enabled = false;
            RefreshMesh(terrain.SculptMesh);
        }

        internal void ScheduledLateUpdate()
        {
            
            if (colliderFrame != null && Time.time >= nextFrameSync)
            {
                nextFrameSync = Time.time + 0.25f;
                SyncColliderFrame();
            }

        }

        internal void NotifySurfaceTransformChanged()
        {
            if (colliderFrame == null) return;
            SyncColliderFrame();
            nextFrameSync = Time.time + 0.25f;
        }

        private void SyncColliderFrame()
        {
            if (colliderFrame == null || terrain == null || terrain.SculptTransform == null) return;
            Transform source = terrain.SculptTransform;
            if ((colliderFrame.position - source.position).sqrMagnitude > 0.000001f)
                colliderFrame.position = source.position;
            if (Quaternion.Angle(colliderFrame.rotation, source.rotation) > 0.01f)
                colliderFrame.rotation = source.rotation;
            Vector3 parentScale = transform.lossyScale;
            Vector3 sourceScale = source.lossyScale;
            Vector3 expectedScale = new Vector3(
                Mathf.Abs(parentScale.x) > 0.0001f ? sourceScale.x / parentScale.x : 1f,
                Mathf.Abs(parentScale.y) > 0.0001f ? sourceScale.y / parentScale.y : 1f,
                Mathf.Abs(parentScale.z) > 0.0001f ? sourceScale.z / parentScale.z : 1f);
            if ((colliderFrame.localScale - expectedScale).sqrMagnitude > 0.000001f)
                colliderFrame.localScale = expectedScale;
        }

        public void RefreshMesh(Mesh mesh)
        {
            
            if (meshCollider == null || mesh == null) return;
            meshCollider.sharedMesh = null;
            meshCollider.sharedMesh = mesh;

        }
    }
}

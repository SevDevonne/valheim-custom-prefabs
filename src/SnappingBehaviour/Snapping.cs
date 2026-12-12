using BepInEx;
using HarmonyLib;
using Jotunn.Managers;
using System.Collections.Generic;
using System;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    public interface ISnapEdgeProvider
    {
        void TryEdgeSnaps(ISnapEdgeProvider targetProvider,
            List<Transform> sourcePoints, List<Transform> targetPoints,
            Camera camera, bool aimed, Vector3 aimHit,
            ref float best, ref Vector3 correction);
    }

    internal sealed class SnapAnchor : MonoBehaviour { }

    internal static class Snapping
    {
        // 0: automatic closest physical joint, 1: wall above surface,
        // 2: wall below surface. Used only during automatic placement.
        internal static int WallJointMode;
        internal static void CreatePoints(
            GameObject prefab, IList<Vector3> positions, IList<string> names = null)
        {
            var inherited = new List<GameObject>();
            foreach (Transform t in prefab.GetComponentsInChildren<Transform>(true))
                if (t != prefab.transform && t.CompareTag("snappoint"))
                    inherited.Add(t.gameObject);
            foreach (GameObject item in inherited)
                UnityEngine.Object.DestroyImmediate(item);

            if (prefab.GetComponent<SnapAnchor>() == null)
                prefab.AddComponent<SnapAnchor>();

            for (int i = 0; i < positions.Count; i++)
            {
                string name = names != null && i < names.Count
                    ? names[i] : "Corner " + (i + 1);
                var snap = new GameObject(name);
                snap.transform.SetParent(prefab.transform, false);
                snap.transform.localPosition = positions[i];
                snap.transform.localRotation = Quaternion.identity;
                snap.transform.localScale = Vector3.one;
                snap.tag = "snappoint";
                snap.SetActive(false);
            }
        }

    }

    // Valheim's native FindClosestSnapPoints runs BEFORE our placement ghost
    // Postfix. Its points describe logical wall centrelines, not the real
    // rendered 10 cm wall faces. Reject only automatic native wall/surface
    // matches that our physical solver handles; preserve manual selection,
    // vanilla buildings, wall/wall, and legacy Water/Lava placement.
    [HarmonyPatch(typeof(Player), "FindClosestSnapPoints")]
    internal static class NativeWallSurfaceSnapPatch
    {
        private static readonly System.Reflection.FieldInfo ManualField =
            AccessTools.Field(typeof(Player), "m_manualSnapPoint");

        private static readonly RaycastHit[] AimedHits = new RaycastHit[64];

        private static TerrainPiece GetAimedTerrain()
        {
            Transform camera = GameCamera.instance != null
                ? GameCamera.instance.transform
                : Camera.main != null ? Camera.main.transform : null;
            if (camera == null) return null;
            int count = Physics.RaycastNonAlloc(
                new Ray(camera.position, camera.forward), AimedHits, 12f,
                ~0, QueryTriggerInteraction.Ignore);
            TerrainPiece nearest = null;
            float distance = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = AimedHits[i];
                if (hit.collider == null || hit.distance >= distance) continue;
                TerrainPiece candidate = hit.collider.GetComponentInParent<TerrainPiece>();
                if (candidate == null)
                {
                    SculptColliderLink link = hit.collider.GetComponentInParent<SculptColliderLink>();
                    if (link != null && link.owner != null)
                        candidate = link.owner.GetComponent<TerrainPiece>();
                }
                if (candidate == null || !candidate.HasLivePiece) continue;
                distance = hit.distance;
                nearest = candidate;
            }
            return nearest;
        }

        private static void Postfix(Player __instance, Transform ghost,
            ref Transform a, ref Transform b, ref bool __result)
        {
            if (!__result || ghost == null || ManualField == null ||
                (int)ManualField.GetValue(__instance) >= 0) return;
            TerrainPiece moving = ghost.GetComponent<TerrainPiece>();
            if (moving == null) return;

            // Shift is an explicit free-placement override for custom terrain.
            // The native Player snap must be cancelled BEFORE the ghost postfix.
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
            {
                __result = false;
                a = b = null;
                return;
            }

            // Valheim may choose a DIFFERENT native snap point from the wall
            // or slope the player is aiming at. Do not allow that snap to
            // displace the ghost before our physical-joint solver sees it.
            TerrainPiece aimed = GetAimedTerrain();
            TerrainPiece nativeTarget = b != null
                ? b.GetComponentInParent<TerrainPiece>() : null;
            // For custom-to-custom automatic snaps the controlled postfix is
            // authoritative. The vanilla solver otherwise grabs any nearby
            // snappoint even when the player is aiming at an empty centre.
            // Do not interfere with native-to-vanilla snaps merely because a
            // custom surface exists somewhere behind the aimed object.
            if (nativeTarget == null &&
                !TerrainPiece.IsConstrainedWallPair(moving, aimed)) return;

            __result = false;
            a = null;
            b = null;
        }
    }

    [HarmonyPatch(typeof(Player), "UpdatePlacementGhost")]
    internal static class PlacementPatch
    {
        private static readonly System.Reflection.FieldInfo GhostField =
            AccessTools.Field(typeof(Player), "m_placementGhost");
        private static readonly System.Reflection.FieldInfo ManualField =
            AccessTools.Field(typeof(Player), "m_manualSnapPoint");
        private static readonly Collider[] Nearby = new Collider[512];
        private static readonly List<Transform> NativeSourceSnapPoints = new List<Transform>(8);
        private static readonly List<Transform> SourcePoints = new List<Transform>(8);
        private static readonly List<Transform> ManualSourcePoints = new List<Transform>(1);
        private static readonly List<Transform> TargetPoints = new List<Transform>(8);
        private static readonly HashSet<Piece> VisitedPieces = new HashSet<Piece>();
        private static float nextWallSnapLog;
        private static float nextAutoSnapLog;
        private static string lastJointChoice = "unselected";

        private const float MaxHorizontalCorrection = 2.85f;
        private const float MaxHorizontalCorrectionAimed = 2.85f;
        private const float MaxVerticalCorrection = 4.50f;
        private const float AimedSnapScreenRadius = 0.09f;
        private const float AimRadiusOffPiece = 0.09f;

        private static int GetManualSnapIndex(Player player)
        {
            if (ManualField == null || ManualField.FieldType != typeof(int)) return -1;
            return (int)ManualField.GetValue(player);
        }

        private static void CollectPoints(Transform root, List<Transform> points)
        {
            points.Clear();
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
                if (child != root && child.CompareTag("snappoint")) points.Add(child);
        }

        private static float ScreenDistanceFromAim(Camera camera, Vector3 worldPoint)
        {
            Vector3 projected = camera.WorldToViewportPoint(worldPoint);
            if (projected.z <= 0f) return float.PositiveInfinity;
            float dx = (projected.x - 0.5f) * camera.aspect;
            float dy = projected.y - 0.5f;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }

        private static bool IsSlopePiece(TerrainPiece terrain) =>
            terrain != null && !string.IsNullOrEmpty(terrain.geometry) &&
            terrain.geometry.StartsWith("slope", StringComparison.Ordinal);

        private static bool IsWallSurfaceJoin(ISnapEdgeProvider source, ISnapEdgeProvider target)
        {
            TerrainPiece a = source as TerrainPiece;
            TerrainPiece b = target as TerrainPiece;
            return a != null && b != null && (a.IsVerticalWall ^ b.IsVerticalWall);
        }

        // Canonical automatic snap selection. Manual Corner 1-4 already uses
        // these native transforms; automatic placement must use the SAME points.
        // Aimed placement activates near a target corner. Empty-ground placement
        // requires two corners already within the configured snap distance.
        private static readonly int[,] AutomaticSurfaceEdges =
        {
            { 0, 1 }, { 1, 2 }, { 2, 3 }, { 3, 0 }
        };
        private static readonly int[,] AutomaticWallEdges =
        {
            { 0, 1 }, { 1, 3 }, { 3, 2 }, { 2, 0 }
        };

        private static bool IsCompatibleAutomaticEdge(
            TerrainPiece moving, TerrainPiece stationary,
            List<Transform> sourcePoints, List<Transform> targetPoints,
            int sourceCorner, int targetCorner, Vector3 correction)
        {
            if (moving == null || stationary == null ||
                sourcePoints.Count != 4 || targetPoints.Count != 4)
                return true;
            bool surfaces = moving.HasStraightSurfaceRim &&
                stationary.HasStraightSurfaceRim;
            bool walls = moving.IsVerticalWall && stationary.IsVerticalWall &&
                moving.geometry == "wall90" && stationary.geometry == "wall90";
            if (!surfaces && !walls) return true;

            int[,] edges = walls ? AutomaticWallEdges : AutomaticSurfaceEdges;
            Vector3 sourceCentre = Vector3.zero;
            Vector3 targetCentre = Vector3.zero;
            for (int i = 0; i < 4; ++i)
            {
                sourceCentre += sourcePoints[i].position;
                targetCentre += targetPoints[i].position;
            }
            sourceCentre *= 0.25f;
            targetCentre *= 0.25f;
            const float edgeToleranceSquared = 0.000625f; // 2.5 cm
            for (int si = 0; si < 4; ++si)
            {
                int sourceA = edges[si, 0], sourceB = edges[si, 1];
                if (sourceA != sourceCorner && sourceB != sourceCorner) continue;
                int sourceOther = sourceA == sourceCorner ? sourceB : sourceA;
                Vector3 sourceMid = (sourcePoints[sourceA].position +
                    sourcePoints[sourceB].position) * 0.5f;
                Vector3 sourceOutward = sourceMid - sourceCentre;
                for (int ti = 0; ti < 4; ++ti)
                {
                    int targetA = edges[ti, 0], targetB = edges[ti, 1];
                    if (targetA != targetCorner && targetB != targetCorner) continue;
                    int targetOther = targetA == targetCorner ? targetB : targetA;
                    if ((sourcePoints[sourceOther].position + correction -
                        targetPoints[targetOther].position).sqrMagnitude >
                        edgeToleranceSquared) continue;
                    Vector3 targetMid = (targetPoints[targetA].position +
                        targetPoints[targetB].position) * 0.5f;
                    Vector3 targetOutward = targetMid - targetCentre;
                    if (surfaces)
                    {
                        sourceOutward.y = 0f;
                        targetOutward.y = 0f;
                    }
                    if (sourceOutward.sqrMagnitude < 0.001f ||
                        targetOutward.sqrMagnitude < 0.001f) continue;
                    // The pieces must meet OUTSIDE one another. Simply
                    // aligning a corner can superimpose two entire tiles.
                    if (Vector3.Dot(sourceOutward.normalized,
                        targetOutward.normalized) > -0.95f) continue;
                    if (Vector3.Dot(sourceCentre + correction - targetCentre,
                        targetOutward.normalized) < 0.50f) continue;
                    return true;
                }
            }
            return false;
        }

        private static bool TryAutomaticCornerPlacement(
            GameObject ghost, Piece directlyAimed, Vector3 directlyAimedHit,
            List<Transform> sourcePoints, out Vector3 correction)
        {
            correction = Vector3.zero;
            TerrainPiece moving = ghost.GetComponent<TerrainPiece>();
            if (moving == null) return false;
            float radius = ModSettings.AutomaticSnapPointDistance;
            float radiusSquared = radius * radius;
            float best = float.PositiveInfinity;
            bool found = false;
            string selectedTarget = null;
            string selectedSourceCorner = null;
            string selectedTargetCorner = null;

            int count = 0;
            if (directlyAimed == null)
            {
                int pieceLayer = LayerMask.NameToLayer("piece");
                int nonSolidLayer = LayerMask.NameToLayer("piece_nonsolid");
                int mask = pieceLayer >= 0 ? 1 << pieceLayer : 0;
                if (nonSolidLayer >= 0) mask |= 1 << nonSolidLayer;
                if (mask != 0)
                    count = Physics.OverlapSphereNonAlloc(
                        ghost.transform.position, 4.5f, Nearby, mask,
                        QueryTriggerInteraction.Collide);
            }

            VisitedPieces.Clear();
            for (int index = -1; index < count; ++index)
            {
                if (index < 0 && directlyAimed == null) continue;
                Piece target = index < 0 ? directlyAimed :
                    FindTargetPiece(Nearby[index]);
                if (target == null || target.gameObject == ghost ||
                    !VisitedPieces.Add(target)) continue;
                TerrainPiece stationary = target.GetComponent<TerrainPiece>();
                if (stationary == null ||
                    target.GetComponent<SnapAnchor>() == null) continue;

                // Wall/surface joins must use the calibrated physical-face
                // solver above, never arbitrary centreline corner points.
                if (moving.IsVerticalWall != stationary.IsVerticalWall)
                    continue;
                CollectPoints(target.transform, TargetPoints);
                for (int ti = 0; ti < TargetPoints.Count; ++ti)
                {
                    Vector3 targetPoint = TargetPoints[ti].position;
                    float hitDistanceSquared = directlyAimed != null ?
                        (targetPoint - directlyAimedHit).sqrMagnitude : 0f;
                    if (directlyAimed != null &&
                        hitDistanceSquared > radiusSquared) continue;
                    for (int si = 0; si < sourcePoints.Count; ++si)
                    {
                        Vector3 delta = targetPoint - sourcePoints[si].position;
                        if (directlyAimed == null &&
                            delta.sqrMagnitude > radiusSquared) continue;
                        if (directlyAimed != null &&
                            (new Vector2(delta.x, delta.z).magnitude >
                                 MaxHorizontalCorrectionAimed ||
                             Mathf.Abs(delta.y) > MaxVerticalCorrection))
                            continue;
                        if (!IsCompatibleAutomaticEdge(moving, stationary,
                            sourcePoints, TargetPoints, si, ti, delta)) continue;
                        float score = (directlyAimed != null ?
                            hitDistanceSquared * 10f : 0f) +
                            delta.sqrMagnitude * (directlyAimed != null ? 0.01f : 1f);
                        if (score >= best) continue;
                        best = score;
                        correction = delta;
                        selectedTarget = target.name;
                        selectedSourceCorner = sourcePoints[si].name;
                        selectedTargetCorner = TargetPoints[ti].name;
                        found = true;
                    }
                }
            }
            if (found && Time.unscaledTime >= nextAutoSnapLog)
            {
                nextAutoSnapLog = Time.unscaledTime + 3f;
                UnityEngine.Debug.Log("[Valerius/Snapping] C175.27 AUTO " +
                    ghost.name + " " + selectedSourceCorner + " -> " +
                    selectedTarget + " " + selectedTargetCorner +
                    " delta=" + correction.ToString("F4") +
                    (directlyAimed != null ? " aimed" : " nearby"));
            }
            return found;
        }

        private static void ApplyMountainGroundPlacement(
            GameObject ghost, RaycastHit[] hits)
        {
            TerrainPiece snow = ghost.GetComponent<TerrainPiece>();
            if (snow == null || snow.mode != "terrain" || snow.biome != 4 ||
                snow.IsVerticalWall) return;
            // Preserve the pre-existing mountain ground-placement correction.
            foreach (RaycastHit hit in hits)
            {
                if (hit.collider == null ||
                    hit.collider.transform.IsChildOf(ghost.transform) ||
                    hit.collider.GetComponentInParent<Player>() != null)
                    continue;
                if (hit.collider.GetComponentInParent<Heightmap>() == null)
                    break;
                Vector3 anchor = snow.FrameCentreLocal +
                    Vector3.up * snow.renderOffsetY;
                float bottomY = ghost.transform.TransformPoint(anchor).y;
                ghost.transform.position += Vector3.up *
                    (hit.point.y + 0.1f - bottomY);
                break;
            }
        }

        private static Piece FindTargetPiece(Collider collider)
        {
            if (collider == null) return null;
            Piece piece = collider.GetComponentInParent<Piece>();
            if (piece != null) return piece;
            SculptColliderLink link = collider.GetComponentInParent<SculptColliderLink>();
            return link != null && link.owner != null
                ? link.owner.GetComponent<Piece>() : null;
        }

        private static ISnapEdgeProvider FindEdgeProvider(GameObject piece)
        {
            foreach (MonoBehaviour component in piece.GetComponents<MonoBehaviour>())
                if (component is ISnapEdgeProvider provider) return provider;
            return null;
        }

        private static void Postfix(Player __instance)
        {
            if (__instance == null || __instance != Player.m_localPlayer ||
                GhostField == null || Camera.main == null) return;
            GameObject ghost = GhostField.GetValue(__instance) as GameObject;
            if (ghost == null) return;
            if (ghost.GetComponent<SnapAnchor>() == null) return;
            if (Input.GetKeyDown(KeyCode.F6))
            {
                Snapping.WallJointMode = (Snapping.WallJointMode + 1) % 3;
                string selected = Snapping.WallJointMode == 0 ? "Auto"
                    : Snapping.WallJointMode == 1 ? "Wall above slope"
                    : "Wall below slope";
                UnityEngine.Debug.Log("[Valerius/Snapping] C175.24 constrained joint selection: " + selected);
            }
            ISnapEdgeProvider sourceEdges = FindEdgeProvider(ghost);

            List<Transform> sourcePoints = SourcePoints;
            CollectPoints(ghost.transform, sourcePoints);
            if (sourcePoints.Count == 0) return;

            int manualIndex = GetManualSnapIndex(__instance);
            bool manual = manualIndex >= 0;
            if (!manual && (Input.GetKey(KeyCode.LeftShift) ||
                            Input.GetKey(KeyCode.RightShift))) return;
            if (manual)
            {
                Piece ghostPiece = ghost.GetComponent<Piece>();
                if (ghostPiece == null) return;
                NativeSourceSnapPoints.Clear();
                ghostPiece.GetSnapPoints(NativeSourceSnapPoints);
                if (manualIndex >= NativeSourceSnapPoints.Count) return;
                // Manual selection applies to generic point snapping only.
                // The wall/surface solver requires all four structural corners.
                ManualSourcePoints.Clear();
                ManualSourcePoints.Add(NativeSourceSnapPoints[manualIndex]);
            }

            // Use Valheim Player.PieceRayTest's actual placement ray.
            // A separate Camera.main viewport ray can select a different
            // target than the point Valheim used to position the ghost.
            Ray aim = GameCamera.instance != null
                ? new Ray(GameCamera.instance.transform.position,
                    GameCamera.instance.transform.forward)
                : Camera.main.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            Piece directlyAimed = null;
            Vector3 directlyAimedHit = Vector3.zero;
            RaycastHit[] hits = Physics.RaycastAll(aim, 12f, ~0,
                QueryTriggerInteraction.Ignore);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (RaycastHit hit in hits)
            {
                Piece hitPiece = FindTargetPiece(hit.collider);
                if (hitPiece == null || hitPiece.gameObject == ghost) continue;
                directlyAimed = hitPiece;
                directlyAimedHit = hit.point;
                break;
            }

            // Automatic snaps are directed by the crosshair's actual hit.
            // When nothing is aimed, the generic target loop is empty, but
            // we must still reach the existing Mountain ground-placement path.
            TerrainPiece aimedTerrainForGate = directlyAimed != null
                ? directlyAimed.GetComponent<TerrainPiece>() : null;
            TerrainPiece movingForGate = ghost.GetComponent<TerrainPiece>();
            if (!manual &&
                TerrainPiece.IsConstrainedWallPair(movingForGate, aimedTerrainForGate) &&
                !TerrainPiece.IsNearAutomaticSnapBoundary(aimedTerrainForGate,
                    directlyAimedHit, ModSettings.AutomaticSnapEdgeDistance))
                return;

            // Resolve constrained joints before the generic point/edge search.
            // In a two-slope arrangement a valid shared wall position outranks
            // any single-joint guess. Standard wall/slope pairs never fall
            // through to structural centreline snapping.
            if (GetManualSnapIndex(__instance) < 0)
            {
                bool handled;
                Vector3 jointCorrection;
                if (TryPhysicalWallPlacement(ghost, directlyAimed,
                    directlyAimedHit, out handled, out jointCorrection))
                {
                    if (jointCorrection.sqrMagnitude > 0.000001f)
                        ghost.transform.position += jointCorrection;
                    if (Time.unscaledTime >= nextWallSnapLog)
                    {
                        nextWallSnapLog = Time.unscaledTime + 2f;
                        UnityEngine.Debug.Log("[Valerius/Snapping] C175.24 APPLY " +
                            ghost.name + " delta=" + jointCorrection.ToString("F4") +
                            " final=" + ghost.transform.position.ToString("F4") +
                            " yaw=" + ghost.transform.eulerAngles.y.ToString("F2") +
                            " joint=" + lastJointChoice);
                    }
                    return;
                }
                if (handled)
                {
                    if (Time.unscaledTime >= nextWallSnapLog)
                    {
                        nextWallSnapLog = Time.unscaledTime + 2f;
                        UnityEngine.Debug.LogWarning("[Valerius/Snapping] C175.24 NO-JOIN " +
                            ghost.name + " aimed=" +
                            (directlyAimed == null ? "none" : directlyAimed.name));
                    }
                    return;
                }
            }

            // All other custom-to-custom automatic joins now use the SAME
            // native Corner 1-4 points as manual mode. No competing generic
            // corner/edge fallback may override this decision. For aimed
            // pieces, 0.25 m measures proximity to the target anchor, not the
            // movement of the ghost root (which starts at the raycast hit).
            // Native-to-vanilla connections continue on the original path.
            if (!manual && ghost.GetComponent<TerrainPiece>() != null &&
                (directlyAimed == null ||
                 directlyAimed.GetComponent<TerrainPiece>() != null))
            {
                Vector3 cornerDelta;
                if (TryAutomaticCornerPlacement(ghost, directlyAimed,
                    directlyAimedHit, sourcePoints, out cornerDelta))
                    ghost.transform.position += cornerDelta;
                else if (directlyAimed == null)
                    ApplyMountainGroundPlacement(ghost, hits);
                return;
            }

            // A directly aimed standard wall/surface pair owns this placement.
            // Do not allow other nearby corner/edge candidates to displace its
            // exact physical joint, even when its joint is currently invalid.
            TerrainPiece aimedTerrain = directlyAimed != null
                ? directlyAimed.GetComponent<TerrainPiece>() : null;
            TerrainPiece movingTerrain = ghost.GetComponent<TerrainPiece>();
            bool exclusivePhysicalJoint = !manual &&
                TerrainPiece.IsConstrainedWallPair(movingTerrain, aimedTerrain);

            int pieceLayer = LayerMask.NameToLayer("piece");
            int nonSolid = LayerMask.NameToLayer("piece_nonsolid");
            int mask = pieceLayer >= 0 ? 1 << pieceLayer : 0;
            if (nonSolid >= 0) mask |= 1 << nonSolid;
            int defaultLayer = LayerMask.NameToLayer("Default");
            if (defaultLayer >= 0) mask |= 1 << defaultLayer;
            if (mask == 0) return;
            int count = Physics.OverlapSphereNonAlloc(ghost.transform.position,
                7.0f, Nearby, mask, QueryTriggerInteraction.Collide);
            float bestCornerAim = float.PositiveInfinity;
            float bestCornerMove = float.PositiveInfinity;
            Vector3 cornerCorrection = Vector3.zero;
            bool foundCorner = false;

            float bestEdge = float.PositiveInfinity;
            Vector3 edgeCorrection = Vector3.zero;
            float bestWallSlopeEdge = float.PositiveInfinity;
            Vector3 wallSlopeCorrection = Vector3.zero;
            HashSet<Piece> visited = VisitedPieces;
            visited.Clear();
            List<Transform> targetPoints = TargetPoints;
            // Always evaluate the directly raycast piece first. A dense build
            // can fill the 512-entry overlap buffer before its collider appears.
            for (int i = -1; i < count; i++)
            {
                Piece target = i < 0 ? directlyAimed : FindTargetPiece(Nearby[i]);
                if (!manual && target != directlyAimed)
                {
                    // Empty-ground aim: allow a nearby surface to receive a
                    // point-to-point snap, but ONLY within the configured
                    // 0.25m corner displacement. Never pull toward unrelated
                    // walls/vanilla pieces or an un-aimed surface behind an
                    // explicitly aimed target.
                    TerrainPiece nearSurface = target != null
                        ? target.GetComponent<TerrainPiece>() : null;
                    if (directlyAimed != null || movingTerrain == null ||
                        nearSurface == null ||
                        !movingTerrain.HasStraightSurfaceRim ||
                        !nearSurface.HasStraightSurfaceRim ||
                        movingTerrain.mode != "terrain" || nearSurface.mode != "terrain")
                        continue;
                }
                if (exclusivePhysicalJoint && target != directlyAimed) continue;
                if (target == null || target.gameObject == ghost || !visited.Add(target)) continue;
                CollectPoints(target.transform, targetPoints);
                bool aimed = target == directlyAimed;
                ISnapEdgeProvider targetEdges = FindEdgeProvider(target.gameObject);
                bool wallSurfaceJoin = sourceEdges != null && targetEdges != null &&
                    IsWallSurfaceJoin(sourceEdges, targetEdges);
                TerrainPiece movingSurface = sourceEdges as TerrainPiece;
                TerrainPiece fixedSurface = targetEdges as TerrainPiece;
                if (!manual && movingSurface != null && fixedSurface != null &&
                    movingSurface.HasStraightSurfaceRim && fixedSurface.HasStraightSurfaceRim &&
                    movingSurface.mode == "terrain" && fixedSurface.mode == "terrain")
                {
                    Vector3 surfaceCorrection;
                    if (TerrainPiece.TrySurfaceCornerEdgeSnap(
                        movingSurface, fixedSurface,
                        aimed ? directlyAimedHit : ghost.transform.position,
                        ModSettings.AutomaticSnapPointDistance,
                        aimed ? ModSettings.AutomaticSnapEdgeDistance : float.PositiveInfinity,
                        out surfaceCorrection))
                    {
                        // This branch owns surface-to-surface placement; do
                        // not fall through to the 2.85m generic/legacy solver.
                        ghost.transform.position += surfaceCorrection;
                    }
                    continue;
                }
                // A targeted wall/surface join must be evaluated even when
                // vanilla manual snap selection is active. Generic joins keep
                // their original manual-point behaviour.
                if (sourceEdges != null && targetEdges != null)
                {
                    if (wallSurfaceJoin && !manual)
                        sourceEdges.TryEdgeSnaps(targetEdges, sourcePoints,
                            targetPoints, Camera.main, aimed, directlyAimedHit,
                            ref bestWallSlopeEdge, ref wallSlopeCorrection);
                    else if (!manual && !wallSurfaceJoin &&
                             !(sourceEdges is TerrainPiece sourceTile &&
                               targetEdges is TerrainPiece targetTile &&
                               !sourceTile.IsVerticalWall && !targetTile.IsVerticalWall &&
                               (sourceTile.biome != targetTile.biome ||
                                sourceTile.mode != targetTile.mode ||
                                sourceTile.SnapToRenderWorldOffset !=
                                    targetTile.SnapToRenderWorldOffset)))
                        sourceEdges.TryEdgeSnaps(targetEdges, sourcePoints,
                            targetPoints, Camera.main, aimed, directlyAimedHit,
                            ref bestEdge, ref edgeCorrection);
                }

                TerrainPiece sourceTerrain = sourceEdges as TerrainPiece;
                TerrainPiece targetTerrain = targetEdges as TerrainPiece;
                // Allow normal and manual corner snaps for Lava wall/floor joins.
                // A successful dedicated wall/surface snap is still preferred
                // below, so corner snaps act only as a fallback.
                bool mixedSurface = !manual && sourceTerrain != null && targetTerrain != null &&
                    !sourceTerrain.IsVerticalWall && !targetTerrain.IsVerticalWall &&
                    (sourceTerrain.biome != targetTerrain.biome ||
                     sourceTerrain.mode != targetTerrain.mode ||
                     sourceTerrain.SnapToRenderWorldOffset != targetTerrain.SnapToRenderWorldOffset);
                if (mixedSurface)
                {
                    if (aimed)
                        TerrainPiece.TryCompatibleSurfaceEdgeSnap(sourceTerrain, targetTerrain,
                            directlyAimedHit, ref bestEdge, ref edgeCorrection);
                    continue;
                }

                // Do not fall back to structural corner snaps when a straight
                // wall/surface pair supports the physical-edge solver. Such a
                // fallback can place the logical guides together while leaving
                // the rendered wall and 10 cm surface shell visibly offset.
                // Manual snaps and legacy Water/Lava joins are unchanged.
                if (wallSurfaceJoin && !manual &&
                    sourceTerrain != null && targetTerrain != null)
                {
                    TerrainPiece wall = sourceTerrain.IsVerticalWall
                        ? sourceTerrain : targetTerrain;
                    TerrainPiece floor = sourceTerrain.IsVerticalWall
                        ? targetTerrain : sourceTerrain;
                    if (TerrainPiece.IsConstrainedWallPair(sourceTerrain, targetTerrain))
                        continue;
                }

                foreach (Transform dest in targetPoints)
                {
                    float aimDistance = ScreenDistanceFromAim(Camera.main, dest.position);
                    if (aimDistance > (aimed ? AimedSnapScreenRadius : AimRadiusOffPiece))
                        continue;

                    float sourceMove = float.PositiveInfinity;
                    Vector3 sourceCorrection = Vector3.zero;
                    foreach (Transform src in manual ? ManualSourcePoints : sourcePoints)
                    {
                        Vector3 delta = dest.position - src.position;
                        float horizontal = new Vector2(delta.x, delta.z).magnitude;
                        float vertical = Mathf.Abs(delta.y);
                        if (horizontal > (aimed ? MaxHorizontalCorrectionAimed : MaxHorizontalCorrection) ||
                            vertical > MaxVerticalCorrection) continue;
                        float move = delta.sqrMagnitude;
                        if (move >= sourceMove) continue;
                        sourceMove = move;
                        sourceCorrection = delta;
                    }
                    if (float.IsPositiveInfinity(sourceMove)) continue;

                    float targetAim = aimDistance + (aimed ? 0f : 0.20f);
                    if (foundCorner &&
                        (targetAim > bestCornerAim + 0.0001f ||
                         (Mathf.Abs(targetAim - bestCornerAim) <= 0.0001f &&
                          sourceMove >= bestCornerMove))) continue;
                    foundCorner = true;
                    bestCornerAim = targetAim;
                    bestCornerMove = sourceMove;
                    cornerCorrection = sourceCorrection;
                }
            }

            bool wallSlopeEdgeFound = !float.IsPositiveInfinity(bestWallSlopeEdge);
            bool surfaceEdgeFound = !float.IsPositiveInfinity(bestEdge);
            // For automatic wall/surface snaps, physical faces take priority
            // over structural guide corners. Manual snapping still selects the
            // requested corner; wall/wall and other legacy joins are unchanged.
            bool preferCorner = foundCorner &&
                (manual || (!wallSlopeEdgeFound &&
                            bestCornerAim <= AimedSnapScreenRadius));
            Vector3 correction = preferCorner ? cornerCorrection :
                wallSlopeEdgeFound ? wallSlopeCorrection :
                surfaceEdgeFound ? edgeCorrection :
                foundCorner ? cornerCorrection : Vector3.zero;
            bool hasSnap = foundCorner || wallSlopeEdgeFound || surfaceEdgeFound;
            if (exclusivePhysicalJoint)
            {
                // No fallback to structural corners/native snapping on a
                // supported aimed wall-to-surface pair. The four physical
                // joints are the entire legal set; otherwise free placement.
                hasSnap = wallSlopeEdgeFound;
                correction = wallSlopeCorrection;
            }
            // Throttled diagnostic when an aimed wall/slope pair reaches the
            // placement postfix but no physical edge candidate is accepted.
            if (!manual && !wallSlopeEdgeFound && directlyAimed != null &&
                Time.unscaledTime >= nextWallSnapLog)
            {
                TerrainPiece ghostTerrain = ghost.GetComponent<TerrainPiece>();
                if (ghostTerrain != null && aimedTerrain != null &&
                    ghostTerrain.IsVerticalWall != aimedTerrain.IsVerticalWall)
                {
                    nextWallSnapLog = Time.unscaledTime + 2f;
                    UnityEngine.Debug.LogWarning("[Valerius/Snapping] C175.24 NO-JOIN " +
                        ghost.name + " aimed=" + directlyAimed.name);
                }
            }
            if (hasSnap && correction.sqrMagnitude > 0.000001f)
            {
                ghost.transform.position += correction;
                if (wallSlopeEdgeFound && Time.unscaledTime >= nextWallSnapLog)
                {
                    nextWallSnapLog = Time.unscaledTime + 2f;
                    UnityEngine.Debug.Log("[Valerius/Snapping] C175.24 APPLY " +
                        ghost.name + " target=" + (directlyAimed != null
                            ? directlyAimed.name : "(proximity)") +
                        " delta=" + correction.ToString("F4"));
                }
            }
            else if (!hasSnap && !manual && directlyAimed == null)
            {
                TerrainPiece snow = ghost.GetComponent<TerrainPiece>();
                if (snow != null && snow.mode == "terrain" && snow.biome == 4 &&
                    !snow.IsVerticalWall)
                {
                    // Ground placement uses the rendered tile's bottom plane, not the wood-floor pivot.
                    foreach (RaycastHit hit in hits)
                    {
                        if (hit.collider == null ||
                            hit.collider.transform.IsChildOf(ghost.transform) ||
                            hit.collider.GetComponentInParent<Player>() != null)
                            continue;
                        if (hit.collider.GetComponentInParent<Heightmap>() == null)
                            break;
                        Vector3 anchor = snow.FrameCentreLocal + Vector3.up * snow.renderOffsetY;
                        float bottomY = ghost.transform.TransformPoint(anchor).y;
                        ghost.transform.position += Vector3.up * (hit.point.y + 0.1f - bottomY);
                        break;
                    }
                }
            }
            // Calibration edits placed pieces only; no ghost transform override.
        }

        // Two independent slope edges determine the same position if and only
        // if both can be joined by an unmodified 2 m wall. Prefer that unique
        // solution. A mismatch is not 'corrected' by nudging either mesh.
        private static bool TryPhysicalWallPlacement(GameObject ghost,
            Piece aimed, Vector3 hit, out bool handled, out Vector3 correction)
        {
            handled = false;
            correction = Vector3.zero;
            lastJointChoice = "no-candidate";
            TerrainPiece moving = ghost.GetComponent<TerrainPiece>();
            if (moving == null || (moving.mode != "terrain" && moving.mode != "water")) return false;

            TerrainPiece aimedTerrain = aimed != null
                ? aimed.GetComponent<TerrainPiece>() : null;
            bool aimedPair = TerrainPiece.IsConstrainedWallPair(moving, aimedTerrain);
            // No proximity-triggered wall joint when the player is not aiming
            // at a compatible wall/surface. Aimed pairs may still examine
            // neighbours to validate an exact TWO-joint solution.
            if (!aimedPair) return false;
            // Ignore unrelated pieces altogether unless the ghost is a
            // straight wall or a straight slope/floor targeting a wall.
            bool movingWall = moving.IsVerticalWall && moving.geometry == "wall90";
            bool movingSurface = !moving.IsVerticalWall &&
                (moving.mode == "terrain" || moving.mode == "water") &&
                (moving.geometry == "square" ||
                 moving.geometry.StartsWith("slopeRise", StringComparison.Ordinal));
            // If the player aims at another piece type, do not steal its
            // normal snapping (including wall-to-wall). When aiming at
            // empty terrain we may still find a matching nearby wall/slope.
            if (!aimedPair && aimed != null) return false;
            if (!movingWall && !aimedPair && !movingSurface) return false;

            var candidates = new List<PhysicalWallJoint>(32);
            var targets = new HashSet<TerrainPiece>();
            bool sawConstrainedTarget = aimedPair;
            if (aimedPair)
            {
                targets.Add(aimedTerrain);
                handled = true;
            }
            int layer = LayerMask.NameToLayer("piece");
            int extra = LayerMask.NameToLayer("piece_nonsolid");
            int mask = layer >= 0 ? 1 << layer : 0;
            if (extra >= 0) mask |= 1 << extra;
            if (mask == 0) return false;
            int count = Physics.OverlapSphereNonAlloc(ghost.transform.position,
                4.5f, Nearby, mask, QueryTriggerInteraction.Collide);
            for (int i = 0; i < count; ++i)
            {
                Piece other = FindTargetPiece(Nearby[i]);
                if (other == null || other.gameObject == ghost) continue;
                TerrainPiece target = other.GetComponent<TerrainPiece>();
                if (target == null || !targets.Add(target) ||
                    !TerrainPiece.IsConstrainedWallPair(moving, target)) continue;
                sawConstrainedTarget = true;
            }
            // A supported pair owns placement even when no valid joint is
            // available. Do not let legacy/native corner snaps sneak back in.
            if (sawConstrainedTarget) handled = true;
            if (!sawConstrainedTarget) return false;

            // First choose an orientation from the aimed surface (or the
            // nearest surface if none was aimed). Rotate the ghost by only a
            // few degrees; otherwise the two endpoints cannot both coincide.
            TerrainPiece orientationTarget = aimedPair ? aimedTerrain : null;
            if (orientationTarget == null)
            {
                float nearest = float.PositiveInfinity;
                foreach (TerrainPiece t in targets)
                {
                    Vector3 d = t.transform.position - ghost.transform.position;
                    float distance = d.x * d.x + d.z * d.z;
                    if (distance >= nearest) continue;
                    nearest = distance;
                    orientationTarget = t;
                }
            }
            Quaternion startingRotation = ghost.transform.rotation;
            float yaw;
            if (orientationTarget == null ||
                !TerrainPiece.TryConstrainedJointYaw(moving, orientationTarget, out yaw))
                return false;
            if (Mathf.Abs(yaw) > 0.0001f)
                ghost.transform.rotation = Quaternion.AngleAxis(yaw, Vector3.up) * startingRotation;
            foreach (TerrainPiece t in targets)
                TerrainPiece.CollectConstrainedWallJoints(moving, t, candidates);
            if (candidates.Count == 0)
            {
                ghost.transform.rotation = startingRotation;
                return false;
            }

            // First find a position jointly supported by two distinct
            // stationary surfaces. This uses both ENDPOINT constraints of
            // both connections; the wall cannot 'almost' span an invalid gap.
            if (movingWall)
            {
                float bestJoint = float.PositiveInfinity;
                bool foundJoint = false;
                for (int i = 0; i < candidates.Count; ++i)
                {
                    PhysicalWallJoint a = candidates[i];
                    for (int j = i + 1; j < candidates.Count; ++j)
                    {
                        PhysicalWallJoint b = candidates[j];
                        if (a.Target == b.Target) continue;
                        Vector3 difference = a.Correction - b.Correction;
                        if (difference.sqrMagnitude > 0.000025f) continue; // <= 5 mm
                        Vector3 result = (a.Correction + b.Correction) * 0.5f;
                        float score = result.sqrMagnitude;
                        if (aimedPair && a.Target != aimedTerrain && b.Target != aimedTerrain)
                            score += 100f;
                        if (score >= bestJoint) continue;
                        bestJoint = score;
                        correction = result;
                        lastJointChoice = "two targets: " + a.Target.name +
                            " [edge " + a.Edge + ", above=" + a.WallAbove + "] + " +
                            b.Target.name + " [edge " + b.Edge +
                            ", above=" + b.WallAbove + "]";
                        foundJoint = true;
                    }
                }
                if (foundJoint)
                {
                    handled = true;
                    return true;
                }
            }

            // A single target can still be joined exactly. Choose the
            // explicitly aimed physical END first, not the nearest wall
            // centreline/corner. Above/below is controlled by F6; Auto uses
            // the nearest of those two discrete, valid heights only.
            float best = float.PositiveInfinity;
            bool found = false;
            for (int i = 0; i < candidates.Count; ++i)
            {
                PhysicalWallJoint candidate = candidates[i];
                bool targetAimed = aimedPair && candidate.Target == aimedTerrain;
                if (aimedPair && !targetAimed) continue;

                // Compare horizontal target position to the physical edge.
                // For a wall target, use the wall face hit height to choose
                // top or bottom. For a slope target, XZ selects low/high.
                Vector3 point = targetAimed ? hit : ghost.transform.position;
                Vector3 a = candidate.SurfaceEdgeA, b = candidate.SurfaceEdgeB;
                Vector2 ab = new Vector2(b.x - a.x, b.z - a.z);
                Vector2 ap = new Vector2(point.x - a.x, point.z - a.z);
                float t = ab.sqrMagnitude > 0.00001f
                    ? Mathf.Clamp01(Vector2.Dot(ap, ab) / ab.sqrMagnitude) : 0f;
                Vector2 closest = new Vector2(a.x, a.z) + ab * t;
                float edgeDistance = (new Vector2(point.x, point.z) - closest).sqrMagnitude;
                float verticalHint = 0f;
                if (targetAimed && aimedTerrain.IsVerticalWall)
                {
                    // Hitting the wall body near its upper/lower half helps
                    // distinguish the two discrete wall-rim solutions.
                    Vector3 wallA0, wallA1, wallB0, wallB1;
                    Vector3 wallC0, wallC1, wallD0, wallD1;
                    if (TerrainPiece.TryWallEndsForSnapping(aimedTerrain,
                        out wallA0, out wallA1, out wallB0, out wallB1,
                        out wallC0, out wallC1, out wallD0, out wallD1))
                    {
                        float top = (wallC0.y + wallC1.y + wallD0.y + wallD1.y) * 0.25f;
                        float bottom = (wallA0.y + wallA1.y + wallB0.y + wallB1.y) * 0.25f;
                        verticalHint = candidate.WallAbove
                            ? Mathf.Abs(point.y - bottom) : Mathf.Abs(point.y - top);
                    }
                }
                float score = edgeDistance * 3f + verticalHint * verticalHint * 0.20f +
                    candidate.Correction.sqrMagnitude * 0.06f;
                if (score >= best) continue;
                best = score;
                correction = candidate.Correction;
                lastJointChoice = "one target: " + candidate.Target.name +
                    " [edge " + candidate.Edge +
                    ", above=" + candidate.WallAbove + "]";
                found = true;
            }
            if (found) handled = true;
            else ghost.transform.rotation = startingRotation;
            return found;
        }
    }

}

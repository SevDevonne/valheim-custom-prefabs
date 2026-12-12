using System;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    // Development calibration for pieces which already exist in the world.
    // Moving the piece is a local preview until F9 explicitly persists its ZDO position.
    internal static class SnapCalibration
    {
        private const float MaxOffset = 1.50f;
        private static readonly float[] NextRepeat = new float[6];

        private static TerrainPiece movingPiece;
        private static ZNetView movingView;
        private static TerrainPiece referencePiece;
        private static Vector3 originalPosition;
        private static Quaternion originalRotation;
        // X/Z in the moving piece's original local axes; Y is vertical in world space.
        private static Vector3 localOffset;
        private static bool active;

        internal static bool Active => active && movingPiece != null;
        internal static bool Available => Player.m_localPlayer != null &&
            (Hud.instance == null || !Hud.IsPieceSelectionVisible());

        private static string Number(float value) =>
            value.ToString("F5", CultureInfo.InvariantCulture);

        private static string Name(TerrainPiece piece) => piece != null
            ? piece.gameObject.name.Replace("(Clone)", "") : "(none)";

        private static Vector3 WorldOffset() =>
            originalRotation * new Vector3(localOffset.x, 0f, localOffset.z) +
            Vector3.up * localOffset.y;

        private static void Notify(string message)
        {
            Player player = Player.m_localPlayer;
            if (player != null)
                player.Message(MessageHud.MessageType.Center, "[Snap Cal] " + message);
        }

        // Raycast against placed world colliders, never an unplaced Hammer ghost.
        private static TerrainPiece AimedPlacedPiece()
        {
            Camera camera = Camera.main;
            if (camera == null) return null;
            Ray ray = GameCamera.instance != null
                ? new Ray(GameCamera.instance.transform.position,
                    GameCamera.instance.transform.forward)
                : camera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            RaycastHit[] hits = Physics.RaycastAll(ray, 30f, ~0,
                QueryTriggerInteraction.Ignore);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (RaycastHit hit in hits)
            {
                if (hit.collider == null) continue;
                TerrainPiece terrain = hit.collider.GetComponentInParent<TerrainPiece>();
                if (terrain == null)
                {
                    SculptColliderLink link = hit.collider.GetComponentInParent<SculptColliderLink>();
                    if (link != null && link.owner != null)
                        terrain = link.owner.GetComponent<TerrainPiece>();
                }
                if (terrain == null) continue;
                ZNetView view = terrain.GetComponent<ZNetView>();
                if (view == null || !view.IsValid() || view.GetZDO() == null)
                    continue; // an unplaced ghost has no valid ZDO
                return terrain;
            }
            return null;
        }

        // Optional explicit reference: aim at the stationary wall and press F7.
        internal static void CaptureReference()
        {
            if (!Available || Active) return;
            TerrainPiece candidate = AimedPlacedPiece();
            if (candidate == null)
            {
                Notify("Aim at a placed Valerius wall to select reference");
                return;
            }
            referencePiece = candidate;
            Notify("Reference: " + Name(referencePiece));
        }

        // When no reference was explicitly selected, use the nearest placed wall.
        private static TerrainPiece NearestWall(TerrainPiece selected)
        {
            TerrainPiece closest = null;
            float best = float.PositiveInfinity;
            Collider[] hits = Physics.OverlapSphere(selected.transform.position, 5f,
                ~0, QueryTriggerInteraction.Ignore);
            foreach (Collider collider in hits)
            {
                if (collider == null) continue;
                TerrainPiece terrain = collider.GetComponentInParent<TerrainPiece>();
                if (terrain == null || terrain == selected || !terrain.IsVerticalWall)
                    continue;
                ZNetView view = terrain.GetComponent<ZNetView>();
                if (view == null || !view.IsValid()) continue;
                float distance = (terrain.transform.position - selected.transform.position).sqrMagnitude;
                if (distance >= best) continue;
                best = distance;
                closest = terrain;
            }
            return closest;
        }

        internal static void Toggle()
        {
            if (Active)
            {
                Cancel(true);
                return;
            }
            if (!Available) return;

            TerrainPiece candidate = AimedPlacedPiece();
            if (candidate == null)
            {
                Notify("Aim at an ALREADY PLACED Valerius piece, then press F8");
                return;
            }
            ZNetView view = candidate.GetComponent<ZNetView>();
            if (view == null || !view.IsValid() || view.GetZDO() == null)
            {
                Notify("Selected piece has no persistent ZDO");
                return;
            }
            // Network-synced moving entities need a different relocation protocol.
            if (candidate.GetComponent<ZSyncTransform>() != null)
            {
                Notify("This piece uses ZSyncTransform; calibration not supported");
                return;
            }

            if (referencePiece == candidate)
                referencePiece = null;
            if (referencePiece == null)
                referencePiece = NearestWall(candidate);

            movingPiece = candidate;
            movingView = view;
            originalPosition = candidate.transform.position;
            originalRotation = candidate.transform.rotation;
            localOffset = Vector3.zero;
            active = true;
            UnityEngine.Debug.Log("[Valerius/SnapCalibration] PLACED SELECT " +
                Name(movingPiece) + " pos=" + originalPosition.ToString("F4") +
                " fixed=" + Name(referencePiece));
            Notify("Editing placed " + Name(movingPiece) + ". F9 commits, F8 cancels.");
        }

        // This deliberately does not write to the ZDO while previewing.
        private static void ApplyPreview(Vector3 position)
        {
            if (!Active) return;
            movingPiece.transform.SetPositionAndRotation(position, originalRotation);
            movingPiece.RefreshCalibrationTransform();
            Physics.SyncTransforms();
        }

        internal static void Nudge(float x, float y, float z)
        {
            if (!Active) return;
            localOffset += new Vector3(x, y, z);
            localOffset.x = Mathf.Clamp(localOffset.x, -MaxOffset, MaxOffset);
            localOffset.y = Mathf.Clamp(localOffset.y, -MaxOffset, MaxOffset);
            localOffset.z = Mathf.Clamp(localOffset.z, -MaxOffset, MaxOffset);
            ApplyPreview(originalPosition + WorldOffset());
        }

        internal static void ResetOffset()
        {
            if (!Active) return;
            localOffset = Vector3.zero;
            ApplyPreview(originalPosition);
        }

        internal static void Cancel(bool showMessage)
        {
            if (Active) ApplyPreview(originalPosition);
            active = false;
            movingPiece = null;
            movingView = null;
            localOffset = Vector3.zero;
            if (showMessage) Notify("Cancelled; original position restored");
        }

        private static float Step
        {
            get
            {
                bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                bool control = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
                return shift ? 0.01f : control ? 0.10f : 0.05f;
            }
        }

        private static bool Repeat(KeyCode primary, KeyCode alternative, int slot)
        {
            bool down = Input.GetKeyDown(primary) || Input.GetKeyDown(alternative);
            bool held = Input.GetKey(primary) || Input.GetKey(alternative);
            float now = Time.unscaledTime;
            if (down)
            {
                NextRepeat[slot] = now + 0.28f;
                return true;
            }
            if (!held)
            {
                NextRepeat[slot] = 0f;
                return false;
            }
            if (now < NextRepeat[slot]) return false;
            NextRepeat[slot] = now + 0.065f;
            return true;
        }

        internal static void Tick()
        {
            if (Active && (movingView == null || !movingView.IsValid() ||
                (Hud.instance != null && Hud.IsPieceSelectionVisible())))
                Cancel(false);

            if (Input.GetKeyDown(KeyCode.F7) && !Active) CaptureReference();
            if (Input.GetKeyDown(KeyCode.F8)) Toggle();
            if (!Active) return;

            if (Input.GetKeyDown(KeyCode.Escape)) { Cancel(true); return; }
            if (Input.GetKeyDown(KeyCode.F9)) { Commit(); return; }

            float step = Step;
            if (Repeat(KeyCode.LeftArrow, KeyCode.Keypad4, 0)) Nudge(-step, 0f, 0f);
            if (Repeat(KeyCode.RightArrow, KeyCode.Keypad6, 1)) Nudge(step, 0f, 0f);
            if (Repeat(KeyCode.UpArrow, KeyCode.Keypad8, 2)) Nudge(0f, 0f, step);
            if (Repeat(KeyCode.DownArrow, KeyCode.Keypad2, 3)) Nudge(0f, 0f, -step);
            if (Repeat(KeyCode.PageUp, KeyCode.Keypad9, 4)) Nudge(0f, step, 0f);
            if (Repeat(KeyCode.PageDown, KeyCode.Keypad3, 5)) Nudge(0f, -step, 0f);
            if (Input.GetKeyDown(KeyCode.Home) || Input.GetKeyDown(KeyCode.Keypad5))
                ResetOffset();

            // External systems can reapply saved positions between frames.
            ApplyPreview(originalPosition + WorldOffset());
        }

        private static string Csv(string value) =>
            "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";

        private static void Export(string kind, Vector3 finalPosition)
        {
            try
            {
                Vector3 delta = finalPosition - originalPosition;
                Vector3 referencePosition = referencePiece != null
                    ? referencePiece.transform.position : Vector3.zero;
                Quaternion referenceRotation = referencePiece != null
                    ? referencePiece.transform.rotation : Quaternion.identity;
                TerrainPiece moving = movingPiece;
                string dir = Path.Combine(Paths.ConfigPath, "ValeriusCustomPrefabs");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "placed-snap-calibration.csv");
                if (!File.Exists(file) || new FileInfo(file).Length == 0)
                {
                    File.AppendAllText(file,
                        "Time,Event,MovingPrefab,MovingGeometry,ReferencePrefab,ReferenceGeometry," +
                        "OriginalX,OriginalY,OriginalZ,CorrectedX,CorrectedY,CorrectedZ," +
                        "DeltaWorldX,DeltaWorldY,DeltaWorldZ," +
                        "DeltaLocalX,DeltaLocalY,DeltaLocalZ,MovingYaw," +
                        "ReferenceX,ReferenceY,ReferenceZ,ReferenceYaw" + Environment.NewLine,
                        Encoding.UTF8);
                }
                string[] row =
                {
                    Csv(DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)),
                    Csv(kind), Csv(Name(moving)), Csv(moving.geometry),
                    Csv(Name(referencePiece)),
                    Csv(referencePiece != null ? referencePiece.geometry : ""),
                    Number(originalPosition.x), Number(originalPosition.y), Number(originalPosition.z),
                    Number(finalPosition.x), Number(finalPosition.y), Number(finalPosition.z),
                    Number(delta.x), Number(delta.y), Number(delta.z),
                    Number(localOffset.x), Number(localOffset.y), Number(localOffset.z),
                    Number(originalRotation.eulerAngles.y),
                    Number(referencePosition.x), Number(referencePosition.y), Number(referencePosition.z),
                    Number(referenceRotation.eulerAngles.y)
                };
                File.AppendAllText(file, string.Join(",", row) + Environment.NewLine,
                    Encoding.UTF8);
                UnityEngine.Debug.Log("[Valerius/SnapCalibration] " + kind +
                    " " + Name(moving) + " delta=" + delta.ToString("F4") +
                    " csv=" + file);
                Notify("Saved placed-piece calibration CSV");
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError("[Valerius/SnapCalibration] CSV write failed: " + ex);
                Notify("Position saved; CSV FAILED (see log)");
            }
        }

        internal static void Commit()
        {
            if (!Active) return;
            if (movingView == null || !movingView.IsValid() || movingView.GetZDO() == null)
            {
                Cancel(true);
                return;
            }

            Vector3 finalPosition = originalPosition + WorldOffset();
            try
            {
                movingView.ClaimOwnership();
                if (!movingView.IsOwner())
                {
                    Notify("Cannot claim ownership; position NOT saved");
                    Cancel(false);
                    return;
                }
                movingView.GetZDO().SetPosition(finalPosition);
                ApplyPreview(finalPosition);
                TerrainUpdateScheduler.NotifyPieceMoved(movingPiece);
                Export("COMMITTED", finalPosition);
                active = false;
                movingPiece = null;
                movingView = null;
                localOffset = Vector3.zero;
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError("[Valerius/SnapCalibration] ZDO save failed: " + ex);
                Notify("Commit failed; see log");
                Cancel(false);
            }
        }
    }

    internal sealed class SnapCalibrationController : MonoBehaviour
    {
        private void Update() => SnapCalibration.Tick();
    }

}

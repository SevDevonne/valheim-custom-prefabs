using System;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using UnityEngine;
using HarmonyLib;

namespace ValeriusCustomPrefabs
{
internal static class SculptRegistry
    {
        internal static void Register()
        {
            PrefabManager.OnVanillaPrefabsAvailable -= Register;
            try
            {
                var config = new PieceConfig
                {
                    Name = "Valerius Sculpt",
                    Description = "<size=130%>Sculpt Valerius terrain.\n" +
                        "Scroll — Raise / Lower (or Smooth)\n" +
                        "Alt + Scroll — Brush Radius\n" +
                        "+ / - — Brush Strength\n" +
                        "Alt + S — Toggle Smoothing</size>",
                    PieceTable = "Hoe",
                    Category = "Misc",
                    Icon = PrefabManager.Instance.GetPrefab("wood_floor").GetComponent<Piece>().m_icon
                };
                var piece = new CustomPiece(SculptTool.PrefabId, "wood_floor", config);
                if (piece.PiecePrefab == null) throw new InvalidOperationException("Sculpt piece prefab missing.");
                Piece sculptPiece = piece.PiecePrefab.GetComponent<Piece>();
                if (sculptPiece != null)
                {
                    sculptPiece.m_resources = new Piece.Requirement[0];
                    sculptPiece.m_craftingStation = null;
                }
                foreach (Renderer renderer in piece.PiecePrefab.GetComponentsInChildren<Renderer>(true))
                    renderer.enabled = false;
                foreach (Collider collider in piece.PiecePrefab.GetComponentsInChildren<Collider>(true))
                    collider.enabled = false;
                foreach (WearNTear wear in piece.PiecePrefab.GetComponentsInChildren<WearNTear>(true))
                    UnityEngine.Object.DestroyImmediate(wear);
                if (!PieceManager.Instance.AddPiece(piece))
                    throw new InvalidOperationException("Could not register Valerius Sculpt in Hoe.");
            }
            catch (Exception e) { Jotunn.Logger.LogError("[Valerius/Sculpt] Could not register hoe tool: " + e); }
        }
    }

    internal sealed class SculptTool : MonoBehaviour
    {
        internal const string PrefabId = "ValeriusSculpt";
        private const string ClonePrefabId = "ValeriusSculpt(Clone)";
        internal static SculptMode Mode = SculptMode.Raise;
        private static float radius = 1.5f;
        private static float strength = 0.15f;

        internal static bool IsSelected(Piece piece)
        {
            return piece != null && piece.gameObject != null &&
                (piece.gameObject.name == PrefabId || piece.gameObject.name == ClonePrefabId);
        }

        internal static float Radius => radius;
        internal static float Strength => strength;

        private void Awake()
        {
            radius = Mathf.Clamp(LocalPreferences.GetFloat("Hoe Sculpt", "Brush Radius", 1.5f), 0.5f, 8f);
            strength = Mathf.Clamp(LocalPreferences.GetFloat("Hoe Sculpt", "Brush Strength", 0.15f), 0.01f, 1f);
        }

        private void Update()
        {
            Player player = Player.m_localPlayer;
            if (player == null || !IsSelected(player.GetSelectedPiece()) ||
                (Hud.instance != null && Hud.IsPieceSelectionVisible())) return;

            bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            if (alt)
            {
                float scroll = Input.mouseScrollDelta.y;
                if (Mathf.Abs(scroll) > 0.01f)
                {
                    radius = Mathf.Clamp(Mathf.Round((Radius + Mathf.Sign(scroll) * 0.25f) * 4f) / 4f, 0.5f, 8f);
                    LocalPreferences.SetFloat("Hoe Sculpt", "Brush Radius", radius);
                    LocalPreferences.Save();
                }
            }
            if (alt && Input.GetKeyDown(KeyCode.S))
                Mode = Mode == SculptMode.Smooth ? SculptMode.Raise : SculptMode.Smooth;
            if (!alt)
            {
                float wheel = Input.mouseScrollDelta.y;
                if (Mathf.Abs(wheel) > 0.01f)
                {
                    SculptTile tile;
                    Vector3 at;
                    if (HoeTarget.TryGetSculpt(player, player.GetSelectedPiece(), out tile, out at))
                    {
                        SculptMode editMode = Mode == SculptMode.Smooth
                            ? SculptMode.Smooth
                            : (wheel > 0f ? SculptMode.Raise : SculptMode.Lower);
                        SculptTile.SculptConnected(tile, at, Strength, Radius, editMode);
                    }
                }
            }
            float previousStrength = strength;
            if (Input.GetKeyDown(KeyCode.Equals) || Input.GetKeyDown(KeyCode.KeypadPlus))
                strength = Mathf.Min(1f, Mathf.Round((Strength + 0.01f) * 100f) / 100f);
            if (Input.GetKeyDown(KeyCode.Minus) || Input.GetKeyDown(KeyCode.KeypadMinus))
                strength = Mathf.Max(0.01f, Mathf.Round((Strength - 0.01f) * 100f) / 100f);
            if (!Mathf.Approximately(previousStrength, strength))
            {
                LocalPreferences.SetFloat("Hoe Sculpt", "Brush Strength", strength);
                LocalPreferences.Save();
            }
        }


    }

internal static class HoeTarget
    {
        // Unity physics returns unsorted hits; choose the nearest sculpt hit explicitly.
        // The overflow fallback keeps behaviour correct for very crowded scenes.
        private static readonly RaycastHit[] SculptRayHits = new RaycastHit[64];
        internal static bool TryGet(Player player, Piece selected, out SculptTile tile, out TerrainOp op, out Vector3 hitPosition)
        {
            tile = null; op = null; hitPosition = Vector3.zero;
            if (player == null || player != Player.m_localPlayer || selected == null || Camera.main == null) return false;
            op = selected.GetComponent<TerrainOp>();
            if (op == null || (!op.m_settings.m_level && !op.m_settings.m_raise && !op.m_settings.m_smooth)) return false;
            if (SculptTool.IsSelected(selected)) return false;
            return TryGetTile(player, out tile, out hitPosition);
        }

        internal static bool TryGetSculpt(Player player, Piece piece,
            out SculptTile tile, out Vector3 hitPosition)
        {
            tile = null; hitPosition = Vector3.zero;
            if (!SculptTool.IsSelected(piece)) return false;
            return TryGetTile(player, out tile, out hitPosition);
        }

        private static bool TryGetTile(Player player, out SculptTile tile, out Vector3 hitPosition)
        {
            tile = null; hitPosition = Vector3.zero;
            if (player == null || player != Player.m_localPlayer || Camera.main == null) return false;
            Ray ray = Camera.main.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            int count = Physics.RaycastNonAlloc(ray, SculptRayHits, 10f);
            RaycastHit[] hits = count == SculptRayHits.Length
                ? Physics.RaycastAll(ray, 10f) : SculptRayHits;
            if (count == SculptRayHits.Length) count = hits.Length;
            float nearest = float.MaxValue;
            for (int i = 0; i < count; ++i)
            {
                RaycastHit hit = hits[i];
                if (hit.collider == null || hit.distance >= nearest) continue;
                SculptTile found = hit.collider.GetComponentInParent<SculptTile>();
                if (found == null)
                {
                    SculptColliderLink link = hit.collider.GetComponent<SculptColliderLink>();
                    if (link != null) found = link.owner;
                }
                if (found == null) continue;
                nearest = hit.distance;
                tile = found;
                hitPosition = hit.point;
            }
            return tile != null;
        }
    }

    [HarmonyPatch(typeof(Player), "UpdatePlacementGhost")]
    internal static class HoeGhostPatch
    {
        private static readonly System.Reflection.FieldInfo PlacementStatus = AccessTools.Field(typeof(Player), "m_placementStatus");
        private static void Postfix(Player __instance)
        {
            if (PlacementStatus == null) return;
            SculptTile tile; TerrainOp op; Vector3 at;
            Piece selected = __instance.GetSelectedPiece();
            bool target = SculptTool.IsSelected(selected)
                ? HoeTarget.TryGetSculpt(__instance, selected, out tile, out at)
                : HoeTarget.TryGet(__instance, selected, out tile, out op, out at);
            if (target)
            {
                PlacementStatus.SetValue(__instance, Enum.ToObject(PlacementStatus.FieldType, 0));
            }
        }
    }

    [HarmonyPriority(Priority.Last)]
    [HarmonyPatch(typeof(Player), "TryPlacePiece")]
    internal static class HoePlacePatch
    {
        private static bool Prefix(Player __instance, Piece piece, ref bool __result)
        {
            SculptTile tile; TerrainOp op; Vector3 at;
            if (SculptTool.IsSelected(piece))
            {
                __result = false;
                return false;
            }
            if (!HoeTarget.TryGet(__instance, piece, out tile, out op, out at)) return true;
            __result = SculptTile.ApplyHoeOperation(tile, at, op);
            return false;
        }
    }
}

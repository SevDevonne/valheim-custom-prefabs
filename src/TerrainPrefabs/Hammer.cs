using BepInEx;
using HarmonyLib;
using Jotunn.Managers;
using System.Collections.Generic;
using System.Collections;
using System;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    internal sealed class TerrainMenu : MonoBehaviour
    {
        private static TerrainMenu current;
        private readonly Dictionary<string, GameObject> visibleSlots = new Dictionary<string, GameObject>();
        private readonly Dictionary<string, Piece> hiddenPieces = new Dictionary<string, Piece>();
        private readonly Dictionary<string, string> lastPieces = new Dictionary<string, string>();
        private readonly Dictionary<string, string> shapes = new Dictionary<string, string>();
        private readonly Dictionary<string, int> rises = new Dictionary<string, int>();
        private static readonly System.Reflection.FieldInfo hoveredField = AccessTools.Field(typeof(Hud), "m_hoveredPiece");
        private string openBase;
        private Rect iconRect;
        private Rect popupRect;
        private bool switching;
        private Coroutine pendingMenuClose;
        private GUIStyle buttonStyle;
        private GUIStyle selectedStyle;
        private GUIStyle panelStyle;
        private Texture2D uiPixel;
        private static readonly Color woodColor = new Color(0.20f, 0.13f, 0.075f, 0.98f);
        private static readonly Color buttonColor = new Color(0.30f, 0.29f, 0.28f, 1f);
        private static readonly Color goldColor = new Color(1f, 0.84f, 0.05f, 1f);

        private static bool TryGroup(Piece piece, out string baseId)
        {
            baseId = null;
            if (piece == null || piece.gameObject == null) return false;
            string prefabId = piece.gameObject.name.Replace("(Clone)", "").Trim();
            string found = BaseForVariant(prefabId);
            baseId = found;
            return found != null;
        }

        private static readonly string[] TerrainIds = {
            "ValeriusLava", "ValeriusWater", "ValeriusMeadows",
            "ValeriusBlackForest", "ValeriusSwamp", "ValeriusPlains",
            "ValeriusMountain", "ValeriusMistlands",
            "ValeriusAshlandsGround"
        };

        private static bool IsKnownTerrain(string name)
        {
            foreach (string id in TerrainIds)
                if (name == id || name.StartsWith(id + "_", StringComparison.Ordinal)) return true;
            return false;
        }

        private void Awake() { current = this; }
        private void OnDestroy()
        {
            if (current == this) current = null;
            if (uiPixel != null) Destroy(uiPixel);
        }

        private string Shape(string id)
        {
            if (!shapes.TryGetValue(id, out string shape))
            {
                shape = LocalPreferences.GetString("Hammer Terrain Shapes", id, "Flat");
                shapes[id] = shape;
            }
            return shape;
        }

        private int Rise(string id)
        {
            if (!rises.TryGetValue(id, out int rise))
            {
                rise = Mathf.Clamp(LocalPreferences.GetInt("Hammer Terrain Rise", id, 1), 1, 4);
                rises[id] = rise;
            }
            return rise;
        }

        private string LastPiece(string id)
        {
            if (!lastPieces.TryGetValue(id, out string piece))
            {
                piece = LocalPreferences.GetString("Hammer Terrain Last Equipped", id, id);
                if (BaseForVariant(piece) != id) piece = id;
                lastPieces[id] = piece;
            }
            return piece;
        }

        private void RememberSelection(string id, string shape, int rise, string prefabId)
        {
            shapes[id] = shape;
            rises[id] = rise;
            lastPieces[id] = prefabId;
            LocalPreferences.SetString("Hammer Terrain Shapes", id, shape);
            LocalPreferences.SetInt("Hammer Terrain Rise", id, rise);
            LocalPreferences.SetString("Hammer Terrain Last Equipped", id, prefabId);
            LocalPreferences.Save();
        }

        // Do not close the selection UI during the click that selects a piece.
        // If it disappears on MouseDown/MouseUp, the same physical click can
        // reach Player placement code and immediately place the chosen prefab.
        private void CloseBuildMenu()
        {
            openBase = null;
            if (pendingMenuClose != null) StopCoroutine(pendingMenuClose);
            pendingMenuClose = StartCoroutine(CloseBuildMenuAfterRelease());
        }

        private IEnumerator CloseBuildMenuAfterRelease()
        {
            while (Input.GetMouseButton(0)) yield return null;
            // Leave the build UI alive for one complete frame after release.
            yield return null;
            if (Hud.instance != null)
            {
                try
                {
                    var hide = AccessTools.Method(typeof(Hud), "HidePieceSelection");
                    if (hide != null && hide.GetParameters().Length == 0)
                        hide.Invoke(Hud.instance, null);
                }
                catch (Exception e)
                {
                    Jotunn.Logger.LogWarning("[Valerius/Hammer] Could not close build menu: " + e.Message);
                }
            }
            pendingMenuClose = null;
        }

        private bool SelectPiece(string id, string shape = null, int? rise = null)
        {
            if (Player.m_localPlayer == null) return false;
            string nextShape = shape ?? Shape(id);
            int nextRise = rise ?? Rise(id);
            string requested = VariantId(id, nextShape, nextRise);
            Piece target = FindPiece(requested);
            if (target == null)
            {
                Jotunn.Logger.LogWarning("[Valerius/Hammer] Prefab not found: " + requested);
                return false;
            }

            PieceTable table = Player.m_localPlayer.GetBuildTool();
            if (table == null) return false;
            GameObject previousSlot = null;
            int slot = -1;
            for (int i = 0; i < table.m_pieces.Count; ++i)
                if (table.m_pieces[i] != null && BaseForVariant(table.m_pieces[i].name) == id)
                { slot = i; previousSlot = table.m_pieces[i]; break; }

            ReplaceBiomeSlot(id, target);
            RefreshAvailablePieces(Player.m_localPlayer);
            bool accepted = false;
            switching = true;
            try
            {
                Player.m_localPlayer.SetSelectedPiece(target);
                Piece actual = Player.m_localPlayer.GetSelectedPiece();
                accepted = actual != null && actual.gameObject != null && actual.gameObject.name == target.gameObject.name;
            }
            catch (Exception e) { Jotunn.Logger.LogWarning("[Valerius/Hammer] Could not select " + requested + ": " + e); }
            finally { switching = false; }

            if (!accepted)
            {
                if (slot >= 0 && previousSlot != null)
                    ReplaceBiomeSlot(id, previousSlot.GetComponent<Piece>());
                else if (slot < 0)
                    table.m_pieces.Remove(target.gameObject);
                Jotunn.Logger.LogWarning("[Valerius/Hammer] Selection rejected by Valheim: " + requested);
                return false;
            }

            RememberSelection(id, nextShape, nextRise, target.gameObject.name);
            CloseBuildMenu();
            return true;
        }

        private static bool RefreshAvailablePieces(Player player)
        {
            if (player == null) return false;
            try
            {
                var method = AccessTools.Method(typeof(Player), "UpdateAvailablePiecesList", Type.EmptyTypes);
                if (method == null)
                {
                    Jotunn.Logger.LogWarning("[Valerius/Hammer] Valheim method UpdateAvailablePiecesList not found");
                    return false;
                }
                method.Invoke(player, null);
                return true;
            }
            catch (Exception e)
            {
                Jotunn.Logger.LogWarning("[Valerius/Hammer] Could not update available pieces: " + e);
                return false;
            }
        }

        private static string BaseForVariant(string prefabId)
        {
            if (string.IsNullOrEmpty(prefabId)) return null;
            foreach (string known in TerrainIds)
                if (prefabId == known || prefabId.StartsWith(known + "_", StringComparison.Ordinal))
                    return known;
            return null;
        }

        private string VariantId(string id)
        {
            return VariantId(id, Shape(id), Rise(id));
        }

        private static string VariantId(string id, string shape, int rise)
        {
            if (shape == "Inner" || shape == "Outer") return id + "_Quarter" + shape;
            if (shape == "Slope") return id + "_Rise" + rise;
            if (shape == "SlopeInner" || shape == "SlopeOuter")
                return id + "_Rise" + rise + "_Quarter" + shape.Substring(5);
            if (shape == "Wall") return id + "_Wall";
            if (shape == "WallInner" || shape == "WallOuter")
                return id + "_Wall_" + shape.Substring(4);
            return id;
        }

        // Decode a remembered prefab into the exact Hammer menu selection.
        // Never use stale Shape/Rise preferences as a substitute for the piece ID.
        private static bool TryVariantSelection(string baseId, string prefabId,
            out string shape, out int rise)
        {
            string[] options = { "Flat", "Inner", "Outer", "Slope",
                "SlopeInner", "SlopeOuter", "Wall", "WallInner", "WallOuter" };
            foreach (string option in options)
            {
                int lastRise = option.StartsWith("Slope", StringComparison.Ordinal) ? 4 : 1;
                for (int candidateRise = 1; candidateRise <= lastRise; ++candidateRise)
                    if (VariantId(baseId, option, candidateRise) == prefabId)
                    {
                        shape = option;
                        rise = candidateRise;
                        return true;
                    }
            }
            shape = "Flat";
            rise = 1;
            return false;
        }

        private static Piece FindPiece(string id)
        {
            Player player = Player.m_localPlayer;
            if (player == null) return null;
            PieceTable table = player.GetBuildTool();
            if (table == null) return null;
            foreach (GameObject prefab in table.m_pieces)
                if (prefab != null && prefab.name == id) return prefab.GetComponent<Piece>();
            Piece hidden;
            if (current != null && current.hiddenPieces.TryGetValue(id, out hidden) && hidden != null)
                return hidden;

            GameObject registered = PrefabManager.Instance.GetPrefab(id);
            if (registered != null)
            {
                Piece resolved = registered.GetComponent<Piece>();
                if (resolved != null)
                {
                    if (current != null) current.hiddenPieces[id] = resolved;
                    return resolved;
                }
                Jotunn.Logger.LogWarning("[Valerius/Hammer] Prefab missing Piece component: " + id);
            }
            return null;
        }

        private void ReplaceBiomeSlot(string baseId, Piece target)
        {
            Player player = Player.m_localPlayer;
            if (player == null || target == null) return;
            PieceTable table = player.GetBuildTool();
            if (table == null || table.m_pieces == null) return;
            int slot = -1;
            for (int i = 0; i < table.m_pieces.Count; ++i)
            {
                GameObject prefab = table.m_pieces[i];
                if (prefab != null && BaseForVariant(prefab.name) == baseId)
                {
                    slot = i;
                    break;
                }
            }
            if (slot < 0)
            {
                table.m_pieces.Add(target.gameObject);
            }
            else
            {
                GameObject previous = table.m_pieces[slot];
                if (previous != target.gameObject)
                {
                    if (previous != null) hiddenPieces[previous.name] = previous.GetComponent<Piece>();
                    table.m_pieces[slot] = target.gameObject;
                }
            }
            hiddenPieces[target.gameObject.name] = target;
            visibleSlots[baseId] = target.gameObject;
        }

        [HarmonyPatch(typeof(Player), "SetSelectedPiece", new Type[] { typeof(Piece) })]
        private static class RestoreSelectionPatch
        {
            private static void Prefix(Player __instance, ref Piece __0)
            {
                if (current == null || current.switching || __instance != Player.m_localPlayer) return;
                string id;
                if (!TryGroup(__0, out id)) return;
                // If there is no valid last-equipped variant, clicking the biome icon selects its Floor.
                Piece target = FindPiece(current.LastPiece(id));
                if (target == null) target = FindPiece(id);
                if (target != null)
                {
                    current.ReplaceBiomeSlot(id, target);
                    __0 = target;
                }
            }
        }

        private Texture2D GetPixel()
        {
            if (uiPixel == null)
            {
                uiPixel = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                uiPixel.SetPixel(0, 0, Color.white);
                uiPixel.Apply();
            }
            return uiPixel;
        }

        private void FillRect(Rect rect, Color color)
        {
            Color old = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, GetPixel());
            GUI.color = old;
        }

        private void DrawBorder(Rect r, Color c, float t)
        {
            FillRect(new Rect(r.x, r.y, r.width, t), c);
            FillRect(new Rect(r.x, r.yMax - t, r.width, t), c);
            FillRect(new Rect(r.x, r.y, t, r.height), c);
            FillRect(new Rect(r.xMax - t, r.y, t, r.height), c);
        }

        [HarmonyPatch(typeof(Player), "UpdateAvailablePiecesList")]
        [HarmonyPriority(Priority.First)]
        private static class FilterBeforeAvailabilityPatch
        {
            private static void Prefix(Player __instance)
            {
                if (current != null && __instance == Player.m_localPlayer)
                    current.FilterTerrainIcons();
            }
        }

        [HarmonyPatch(typeof(Hud), "Update")]
        [HarmonyPriority(Priority.First)]
        private static class FilterBeforeHudUpdatePatch
        {
            private static void Prefix()
            {
                if (current != null) current.FilterTerrainIcons();
            }
        }

        [HarmonyPatch(typeof(Hud), "UpdateBuild")]
        private static class FilterBeforeBuildPatch
        {
            private static void Prefix()
            {
                if (current != null) current.FilterTerrainIcons();
            }
        }

        private void FilterTerrainIcons()
        {
            Player player = Player.m_localPlayer;
            if (player == null) return;
            PieceTable table = player.GetBuildTool();
            if (table == null || table.m_pieces == null) return;

            var representatives = new Dictionary<string, GameObject>();
            foreach (GameObject prefab in table.m_pieces)
            {
                if (prefab == null) continue;
                string baseId = BaseForVariant(prefab.name);
                if (baseId == null) continue;
                GameObject selected;
                if (visibleSlots.TryGetValue(baseId, out selected) && selected != null)
                    representatives[baseId] = selected;
                else if (!representatives.ContainsKey(baseId) || prefab.name == baseId)
                    representatives[baseId] = prefab;
            }

            var seen = new HashSet<string>();
            for (int i = table.m_pieces.Count - 1; i >= 0; --i)
            {
                GameObject prefab = table.m_pieces[i];
                if (prefab == null) continue;
                if (!IsKnownTerrain(prefab.name)) continue;
                string baseId = BaseForVariant(prefab.name);
                if (baseId == null)
                {
                    hiddenPieces[prefab.name] = prefab.GetComponent<Piece>();
                    table.m_pieces.RemoveAt(i);
                    continue;
                }
                if (seen.Contains(baseId))
                {
                    hiddenPieces[prefab.name] = prefab.GetComponent<Piece>();
                    table.m_pieces.RemoveAt(i);
                }
                else
                {
                    seen.Add(baseId);
                    GameObject representative = representatives[baseId];
                    if (representative != prefab)
                    {
                        hiddenPieces[prefab.name] = prefab.GetComponent<Piece>();
                        table.m_pieces[i] = representative;
                    }
                    visibleSlots[baseId] = representative;
                }
            }
        }

        private static bool TryHoveredIconRect(Vector2 mouseGui, out Rect result)
        {
            result = new Rect();
            if (Hud.instance == null) return false;
            RectTransform best = null;
            float bestArea = float.MaxValue;
            Vector3[] corners = new Vector3[4];
            foreach (RectTransform rt in Hud.instance.GetComponentsInChildren<RectTransform>(true))
            {
                if (rt == null || !rt.gameObject.activeInHierarchy) continue;
                rt.GetWorldCorners(corners);
                Vector2 a = RectTransformUtility.WorldToScreenPoint(null, corners[0]);
                Vector2 b = RectTransformUtility.WorldToScreenPoint(null, corners[2]);
                Rect candidate = Rect.MinMaxRect(Mathf.Min(a.x, b.x), Screen.height - Mathf.Max(a.y, b.y),
                    Mathf.Max(a.x, b.x), Screen.height - Mathf.Min(a.y, b.y));
                if (candidate.width < 38f || candidate.width > 90f ||
                    candidate.height < 38f || candidate.height > 90f ||
                    !candidate.Contains(mouseGui)) continue;
                float area = candidate.width * candidate.height;
                if (area < bestArea) { bestArea = area; best = rt; result = candidate; }
            }
            return best != null;
        }

        private static Rect PositionPopup(Rect anchor)
        {
            const float width = 340f, height = 318f, gap = 2f;
            float x = Mathf.Clamp(anchor.xMin, 4f, Mathf.Max(4f, Screen.width - width - 4f));
            float y = anchor.yMax + gap;
            if (y + height > Screen.height - 4f)
                y = anchor.yMin - height - gap;
            return new Rect(x, Mathf.Clamp(y, 4f, Mathf.Max(4f, Screen.height - height - 4f)), width, height);
        }

        private void Update()
        {
            FilterTerrainIcons();
            if (Hud.instance == null || !Hud.IsPieceSelectionVisible() || Player.m_localPlayer == null)
            { openBase = null; return; }
            Vector2 mouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            if (openBase != null && popupRect.Contains(mouse)) return;
            Piece hovered = hoveredField == null ? null : hoveredField.GetValue(Hud.instance) as Piece;
            string id;
            if (TryGroup(hovered, out id))
            {
                if (openBase != id)
                {
                    openBase = id;
                    Rect actualIcon;
                    iconRect = TryHoveredIconRect(mouse, out actualIcon)
                        ? actualIcon : new Rect(mouse.x - 30f, mouse.y - 30f, 60f, 60f);
                    popupRect = PositionPopup(iconRect);
                }

                // Valheim does not necessarily call SetSelectedPiece when the
                // currently selected piece is null. Handle the release on
                // the biome icon explicitly, rather than relying on the patch.
                // Preserve the remembered variant when one exists; if none
                // exists, select the registered base (Floor) prefab.
                if (Input.GetMouseButtonUp(0) && iconRect.Contains(mouse) &&
                    !popupRect.Contains(mouse) && !switching)
                {
                    string remembered = LastPiece(id);
                    Piece rememberedPiece = FindPiece(remembered);
                    string requested = rememberedPiece != null ? remembered : id;
                    string nextShape;
                    int nextRise;
                    if (TryVariantSelection(id, requested, out nextShape, out nextRise))
                        SelectPiece(id, nextShape, nextRise);
                    else
                        SelectPiece(id, "Flat", 1);
                }
            }
            else if (openBase != null)
            {
                Rect corridor = Rect.MinMaxRect(
                    Mathf.Min(iconRect.xMin, popupRect.xMin) - 3f,
                    Mathf.Min(iconRect.yMin, popupRect.yMin) - 3f,
                    Mathf.Max(iconRect.xMax, popupRect.xMax) + 3f,
                    Mathf.Max(iconRect.yMax, popupRect.yMax) + 3f);
                if (!iconRect.Contains(mouse) && !popupRect.Contains(mouse) &&
                    !corridor.Contains(mouse)) openBase = null;
            }
        }

        private static readonly int[] SlopeRises = { 1, 2, 3, 4 };

        private static Font FindHudFont()
        {
            if (Hud.instance != null)
            {
                Component[] components = Hud.instance.GetComponentsInChildren<Component>(true);
                Font candidate = null;
                foreach (Component component in components)
                {
                    if (component == null) continue;
                    Type type = component.GetType();
                    if (type.Name != "Text") continue;
                    var property = type.GetProperty("font");
                    if (property == null || !typeof(Font).IsAssignableFrom(property.PropertyType)) continue;
                    Font font = property.GetValue(component, null) as Font;
                    if (font == null) continue;
                    string path = component.gameObject.name;
                    if (path.IndexOf("piece", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        path.IndexOf("build", StringComparison.OrdinalIgnoreCase) >= 0)
                        return font;
                    if (candidate == null) candidate = font;
                }
                if (candidate != null) return candidate;
            }
            foreach (Font font in Resources.FindObjectsOfTypeAll<Font>())
            {
                if (font != null && font.name.IndexOf("Averia", StringComparison.OrdinalIgnoreCase) >= 0)
                    return font;
            }
            return GUI.skin.label.font;
        }

        private void OnGUI()
        {
            if (openBase == null || Hud.instance == null || !Hud.IsPieceSelectionVisible()) return;
            if (panelStyle == null)
            {
                panelStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Normal };
                panelStyle.normal.textColor = goldColor;
                buttonStyle = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Normal };
                buttonStyle.normal.textColor = Color.white;
                selectedStyle = new GUIStyle(buttonStyle);
                selectedStyle.normal.textColor = goldColor;
                Font hudFont = FindHudFont();
                if (hudFont != null)
                {
                    panelStyle.font = hudFont;
                    buttonStyle.font = hudFont;
                    selectedStyle.font = hudFont;
                }
                panelStyle.fontStyle = FontStyle.Normal;
                buttonStyle.fontStyle = FontStyle.Normal;
                selectedStyle.fontStyle = FontStyle.Normal;
                panelStyle.normal.textColor = goldColor;
                buttonStyle.normal.textColor = Color.white;
                buttonStyle.hover.textColor = Color.white;
                buttonStyle.active.textColor = Color.white;
                selectedStyle.normal.textColor = goldColor;
                selectedStyle.hover.textColor = goldColor;
                selectedStyle.active.textColor = goldColor;
            }
            FillRect(popupRect, woodColor);
            DrawBorder(popupRect, new Color(0.55f, 0.36f, 0.10f, 1f), 2f);
            GUI.Label(new Rect(popupRect.x + 5f, popupRect.y + 4f, popupRect.width - 10f, 20f),
                "Terrain", panelStyle);
            const float gap = 4f;
            float colWidth = (popupRect.width - 16f - 2f * gap) / 3f;
            float originX = popupRect.x + 8f;
            float originY = popupRect.y + 30f;
            string id = openBase;
            for (int row = 0; row <= SlopeRises.Length + 1; row++)
            {
                int rise = row == 0 || row >= SlopeRises.Length + 1 ? 1 : SlopeRises[row - 1];
                for (int col = 0; col < 3; col++)
                {
                    string shape = row == 0 ? (col == 0 ? "Flat" : col == 1 ? "Inner" : "Outer") :
                        row == SlopeRises.Length + 1 ? (col == 0 ? "Wall" : col == 1 ? "WallInner" : "WallOuter") :
                        (col == 0 ? "Slope" : col == 1 ? "SlopeInner" : "SlopeOuter");
                    string label = row == 0 ? (col == 0 ? "Floor" : col == 1 ? "Inner Corner" : "Outer Corner") :
                        row == SlopeRises.Length + 1 ? (col == 0 ? "Wall" : col == 1 ? "Inner Wall" : "Outer Wall") :
                        (col == 0 ? "Slope " : col == 1 ? "Inner " : "Outer ") + TerrainRegistry.SlopeAngle(rise);
                    Rect cell = new Rect(originX + col * (colWidth + gap), originY + row * 36f,
                        colWidth, 32f);
                    MenuCell(id, shape, rise, label, cell);
                }
            }
        }

        private void MenuCell(string id, string shape, int rise, string label, Rect rect)
        {
            string requested = VariantId(id, shape, rise);
            bool available = FindPiece(requested) != null;
            if (!available) return;
            bool selected = Shape(id) == shape &&
                (!shape.StartsWith("Slope", StringComparison.Ordinal) || Rise(id) == rise);
            FillRect(rect, buttonColor);
            if (selected) DrawBorder(rect, goldColor, 2f);
            if (GUI.Button(rect, label, selected ? selectedStyle : buttonStyle))
                SelectPiece(id, shape, rise);
        }
    }
}

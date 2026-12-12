using System;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    internal static class DungeonMarkers
    {
        internal static void Register()
        {
            PrefabManager.OnVanillaPrefabsAvailable -= Register;
            try
            {
                var config = new PieceConfig
                {
                    Name = "Dungeon Marker",
                    Description = "An interactable, persistent tag for dungeon scripting.",
                    PieceTable = "Hammer",
                    Category = "Misc"
                };

                // Retain the existing prefab ID so already placed markers load unchanged.
                var piece = new CustomPiece("ValeriusDungeonMarker", "guard_stone", config);
                GameObject prefab = piece.PiecePrefab;
                if (prefab == null)
                    throw new InvalidOperationException("Failed to create Dungeon Marker.");

                // The marker is NOT a portal or a private area. Remove inherited/interim
                // components before installing the tag-only interaction behaviour.
                foreach (var portal in prefab.GetComponentsInChildren<TeleportWorld>(true))
                    UnityEngine.Object.DestroyImmediate(portal, true);
                foreach (var trigger in prefab.GetComponentsInChildren<TeleportWorldTrigger>(true))
                    UnityEngine.Object.DestroyImmediate(trigger, true);
                foreach (var privateArea in prefab.GetComponentsInChildren<PrivateArea>(true))
                    UnityEngine.Object.DestroyImmediate(privateArea, true);

                ZNetView view = prefab.GetComponent<ZNetView>();
                if (view == null)
                    throw new InvalidOperationException("Dungeon Marker source prefab has no ZNetView.");
                view.m_persistent = true;

                if (prefab.GetComponent<DungeonMarkerTag>() == null)
                    prefab.AddComponent<DungeonMarkerTag>();

                prefab.transform.localScale = Vector3.one * 0.5f;
                if (!PieceManager.Instance.AddPiece(piece))
                    Jotunn.Logger.LogError("[Valerius/Dungeon] Could not register Dungeon Marker piece.");
            }
            catch (Exception e)
            {
                Jotunn.Logger.LogError("[Valerius/Dungeon] Could not register Dungeon Marker: " + e);
            }
        }
    }

    /// <summary>
    /// Portal-style text input without portal connection, teleportation, or ward behaviour.
    /// The tag remains stored under vanilla ZDOVars.s_tag, preserving tags set by the
    /// earlier TeleportWorld-based marker and the ZDO field available to scripting mods.
    /// </summary>
    public sealed class DungeonMarkerTag : MonoBehaviour, Hoverable, Interactable, TextReceiver
    {
        private const int MaxTagLength = 64;
        private const string SetTagRpc = "Valerius_DungeonMarker_SetTag";
        private ZNetView m_nview;

        private void Awake()
        {
            m_nview = GetComponent<ZNetView>();
            if (m_nview == null)
            {
                Jotunn.Logger.LogError("[Valerius/Dungeon] Dungeon Marker has no ZNetView.");
                enabled = false;
                return;
            }

            m_nview.Register<string>(SetTagRpc, RPC_SetTag);
        }

        public string GetHoverName()
        {
            return "Dungeon Marker";
        }

        public string GetHoverText()
        {
            string tag = System.Text.RegularExpressions.Regex.Replace(GetText(), "<[^>]*>", string.Empty);
            return Localization.instance.Localize(
                "Dungeon Marker\nTag: \"" + tag + "\"\n" +
                "[<color=yellow><b>$KEY_Use</b></color>] Set tag");
        }

        public float GetHoverOffset()
        {
            return 0f;
        }

        public bool Interact(Humanoid user, bool hold, bool alt)
        {
            if (hold)
                return false;

            if (!PrivateArea.CheckAccess(transform.position))
            {
                user.Message(MessageHud.MessageType.Center, "$piece_noaccess");
                return true;
            }

            if (m_nview == null || !m_nview.IsValid() || TextInput.instance == null)
                return false;

            TextInput.instance.RequestText(this, "Dungeon Marker Tag", MaxTagLength);
            return true;
        }

        public bool UseItem(Humanoid user, ItemDrop.ItemData item)
        {
            return false;
        }

        public string GetText()
        {
            if (m_nview == null || !m_nview.IsValid())
                return string.Empty;
            return m_nview.GetZDO().GetString(ZDOVars.s_tag);
        }

        public void SetText(string text)
        {
            if (m_nview == null || !m_nview.IsValid())
                return;

            m_nview.InvokeRPC(SetTagRpc, NormalizeTag(text));
        }

        private void RPC_SetTag(long sender, string tag)
        {
            if (m_nview == null || !m_nview.IsValid() || !m_nview.IsOwner())
                return;

            string value = NormalizeTag(tag);
            ZDO zdo = m_nview.GetZDO();
            if (zdo.GetString(ZDOVars.s_tag) != value)
                zdo.Set(ZDOVars.s_tag, value);
        }

        private static string NormalizeTag(string tag)
        {
            string value = (tag ?? string.Empty).Trim();
            return value.Length > MaxTagLength ? value.Substring(0, MaxTagLength) : value;
        }
    }
}

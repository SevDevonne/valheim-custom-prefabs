using System;
using System.Collections.Generic;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    public sealed class HazardVolume : MonoBehaviour
    {
        internal const float TickSeconds = 1.5f;
        internal const bool AllowDamageToPlayers = true;
        internal const float FireDamage = 15f;
        internal const float PoisonDamage = 12f;
        internal const float FrostDamage = 12f;
        internal const float LightningDamage = 20f;
        internal const float PhysicalDamage = 16f;

        [SerializeField] private string kind = "lava";
        [SerializeField] private Vector3 size = new Vector3(4f, 0.65f, 4f);

        private ZNetView netView;
        private readonly HashSet<int> seenTargets = new HashSet<int>();
        private static readonly Collider[] hits = new Collider[256];

        private struct HitKey : IEquatable<HitKey>
        {
            internal readonly int targetId;
            internal readonly string kind;
            internal HitKey(int targetId, string kind)
            {
                this.targetId = targetId;
                this.kind = kind;
            }
            public bool Equals(HitKey other) =>
                targetId == other.targetId && StringComparer.Ordinal.Equals(kind, other.kind);
            public override bool Equals(object other) =>
                other is HitKey key && Equals(key);
            public override int GetHashCode() =>
                (targetId * 397) ^ StringComparer.Ordinal.GetHashCode(kind ?? string.Empty);
        }

        private static readonly Dictionary<HitKey, float> lastHitTimes =
            new Dictionary<HitKey, float>();
        private static readonly List<HitKey> expiredKeys = new List<HitKey>();
        private static float lastCleanup;

        private void Awake()
        {
            netView = GetComponent<ZNetView>();
            HazardUpdateScheduler.Register(this);
        }

        private void OnDestroy() { HazardUpdateScheduler.Unregister(this); }

        internal void ScheduledCheck()
        {
            var plugin = ValeriusCustomPrefabs.Instance;
            if (plugin == null) return;

            if (netView == null)
                netView = GetComponent<ZNetView>();
            if (netView == null || !netView.IsValid() || netView.GetZDO() == null)
                return;

            float interval = Mathf.Max(0.25f, TickSeconds);
            seenTargets.Clear();

            if (Time.time - lastCleanup > 60f)
            {
                lastCleanup = Time.time;
                expiredKeys.Clear();
                foreach (var entry in lastHitTimes)
                    if (Time.time - entry.Value > 120f) expiredKeys.Add(entry.Key);
                foreach (var key in expiredKeys) lastHitTimes.Remove(key);
            }

            int count = Physics.OverlapBoxNonAlloc(
                transform.position, size / 2f, hits, transform.rotation);

            for (int i = 0; i < count; i++)
            {
                Collider collider = hits[i];
                if (collider == null) continue;

                Character target = collider.GetComponentInParent<Character>();
                if (target == null || !seenTargets.Add(target.GetInstanceID())) continue;
                if (target is Player && !AllowDamageToPlayers) continue;

                ZNetView targetView = target.GetComponent<ZNetView>();
                if (targetView == null || !targetView.IsValid() || !targetView.IsOwner())
                    continue;

                HitKey key = new HitKey(target.GetInstanceID(), kind);
                float last;
                if (lastHitTimes.TryGetValue(key, out last) &&
                    Time.time - last < interval)
                    continue;

                var hit = new HitData();
                float amount;
                switch (kind)
                {
                    case "poison":
                        amount = PoisonDamage;
                        hit.m_damage.m_poison = amount;
                        break;
                    case "frost":
                        amount = FrostDamage;
                        hit.m_damage.m_frost = amount;
                        break;
                    case "lightning":
                        amount = LightningDamage;
                        hit.m_damage.m_lightning = amount;
                        break;
                    case "physical":
                        amount = PhysicalDamage;
                        hit.m_damage.m_pierce = amount;
                        break;
                    default:
                        amount = FireDamage;
                        hit.m_damage.m_fire = amount;
                        break;
                }

                if (amount <= 0f) continue;
                lastHitTimes[key] = Time.time;
                target.Damage(hit);
            }
        }
    }
}

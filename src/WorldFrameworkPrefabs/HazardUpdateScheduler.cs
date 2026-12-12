using System;
using System.Collections.Generic;
using UnityEngine;

namespace ValeriusCustomPrefabs
{
    internal sealed class HazardUpdateScheduler : MonoBehaviour
    {
        private static HazardUpdateScheduler instance;
        private readonly List<HazardVolume> volumes = new List<HazardVolume>();
        private readonly HashSet<HazardVolume> registered = new HashSet<HazardVolume>();
        private int cursor;
        private float work;
        private const int MaxChecksPerFrame = 256;

        private void Awake() { instance = this; }
        private void OnDestroy() { if (instance == this) instance = null; }

        internal static void Register(HazardVolume volume)
        {
            if (instance != null && volume != null && instance.registered.Add(volume))
                instance.volumes.Add(volume);
        }
        internal static void Unregister(HazardVolume volume)
        {
            if (instance == null) return;
            if (!instance.registered.Remove(volume)) return;
            int index = instance.volumes.IndexOf(volume);
            if (index < 0) return;
            instance.volumes.RemoveAt(index);
            if (instance.cursor > index) instance.cursor--;
            if (instance.cursor >= instance.volumes.Count) instance.cursor = 0;
        }
        private void Update()
        {
            int count = volumes.Count;
            if (count == 0) { cursor = 0; work = 0f; return; }
            work = Mathf.Min(count, work + count * Mathf.Min(Time.unscaledDeltaTime, 0.1f) /
                Mathf.Max(0.25f, HazardVolume.TickSeconds));
            int steps = Mathf.Min(MaxChecksPerFrame, (int)work);
            work -= steps;
            for (int i = 0; i < steps; i++)
            {
                if (cursor >= volumes.Count) cursor = 0;
                HazardVolume volume = volumes[cursor++];
                if (volume != null && volume.isActiveAndEnabled)
                    volume.ScheduledCheck();
            }
        }
    }
}

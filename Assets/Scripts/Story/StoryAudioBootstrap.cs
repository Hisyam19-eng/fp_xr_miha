using UnityEngine;

namespace XRFixIt.Story
{
    /// <summary>
    /// Ensures Story_Audio_System is spawned automatically after scene load when not already
    /// placed manually in the active scene, avoiding merge conflicts on Main_XR_FixIt.unity.
    /// </summary>
    public static class StoryAudioBootstrap
    {
        private const string PrefabResourcePath = "Story_Audio_System";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureStoryAudioSystem()
        {
            if (Object.FindFirstObjectByType<StorySequenceController>() != null)
            {
                return;
            }

            GameObject prefab = Resources.Load<GameObject>(PrefabResourcePath);
            if (prefab == null)
            {
                Debug.LogWarning("[StoryAudioBootstrap] Prefab Resources/Story_Audio_System tidak ditemukan.");
                return;
            }

            GameObject instance = Object.Instantiate(prefab);
            instance.name = prefab.name;
        }
    }
}

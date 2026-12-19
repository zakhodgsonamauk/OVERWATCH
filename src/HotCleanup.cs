using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace Overwatch
{
    /// <summary>Hot reload: removes every Unity object this copy of OVERWATCH put into the running game. The normal
    /// shutdown path (RadioRuntime.Shutdown) detaches and destroys what it tracks; this is the safety net for anything it
    /// lost track of, including objects parked under DontDestroyOnLoad and pieces added to the game's own menus. An old
    /// copy's MonoBehaviours would otherwise keep running their Update after the plugin object is gone.</summary>
    internal static class HotCleanup
    {
        // Names of the GameObjects this mod creates by hand (see grep of "new GameObject" in src).
        private static readonly string[] Prefixes =
        {
            "OVERWATCH", "Overwatch ", "Radio relay ", "Radio control area ", "Group role symbol", "Digital radial choices"
        };

        internal static bool IsOwnName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            foreach (var p in Prefixes) if (name.StartsWith(p, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>Returns how many objects it removed.</summary>
        internal static int Sweep(Assembly mine, GameObject keep)
        {
            int removed = 0;
            try
            {
                foreach (var c in UnityEngine.Object.FindObjectsByType<Component>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    if (c == null || c.GetType().Assembly != mine || c.gameObject == keep) continue;
                    // Immediate, not deferred: the next copy starts in the same frame and must not find these. Our graphics always sit on a GameObject of their own; our behaviours may sit on a game object.
                    UnityEngine.Object.DestroyImmediate(c is Graphic ? (UnityEngine.Object)c.gameObject : c);
                    removed++;
                }
                foreach (var t in UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    if (t == null || t.gameObject == keep || t.IsChildOf(keep.transform) || !IsOwnName(t.name)) continue;
                    UnityEngine.Object.DestroyImmediate(t.gameObject);
                    removed++;
                }
            }
            catch (Exception e) { Plugin.Log?.LogWarning("[overwatch] hot cleanup sweep failed: " + e.GetType().Name + ": " + e.Message); }
            return removed;
        }
    }
}

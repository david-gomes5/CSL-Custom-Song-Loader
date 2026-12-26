using System;
using System.Linq;
using HarmonyLib;
using RebirthClient.Common.Localization;
using RebirthClient.Common.Menu;
using RebirthClient.Common.Menu.Settings;
using RebirthClient.Menu.SettingsMenu;
using UnityEngine;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace StageTourCustomSongs
{
    /// <summary>Adds the switch for custom songs to the game's general settings, by copying one of the on/off rows there.</summary>
    internal static class SettingsRow
    {
        private const string Title = "[Custom] Show Custom Songs";

        public static void Apply(Harmony h)
        {
            try
            {
                // Start instead of Awake: by then the page's own rows have joined the controller navigation.
                var target = AccessTools.Method(typeof(SettingsMenu), "Start") ?? throw new MissingMethodException("method not found, the game may have updated");
                h.Patch(target, postfix: new HarmonyMethod(typeof(SettingsRow), nameof(MenuStart_Postfix)));
            }
            catch (Exception e) { NotAdded(e.Message); }
        }

        private static void MenuStart_Postfix(SettingsMenu __instance)
        {
            GameObject holder = null;
            try
            {
                var toggles = __instance._generalSettingsTab.GetComponentsInChildren<ToggleSettingField>(true);
                if (toggles.Length == 0) { NotAdded("the general page has no on/off row to copy"); return; }
                var source = toggles[0];
                var page = source.transform.parent;
                int index = toggles.Where(t => t.transform.parent == page).Max(t => t.transform.GetSiblingIndex()) + 1;

                // Copy into an inactive parent, so that the copy can't connect itself to the original setting before that link is removed.
                holder = new GameObject("StageTourCustomSongs");
                holder.SetActive(false);
                var row = Object.Instantiate(source.gameObject, holder.transform, false);
                row.name = Title;
                var localizer = row.GetComponentInChildren<SettingFieldLocalizer>(true);
                var label = localizer == null ? null : localizer._nameText;
                var toggle = row.GetComponentInChildren<ToggleField>(true);
                if (label == null || toggle == null) { NotAdded("the copied row has no label or switch"); return; }
                Object.DestroyImmediate(localizer);
                Object.DestroyImmediate(row.GetComponent<ToggleSettingField>());
                // These set their own text again a frame later.
                foreach (var text in row.GetComponentsInChildren<LocalizeText>(true)) Object.DestroyImmediate(text);

                float size = label.fontSize;
                label.enableAutoSizing = true; // shrinks the longer title to fit the row
                label.fontSizeMax = size;
                label.fontSizeMin = size * 0.5f;
                label.text = Title;
                toggle.Initialize(Plugin.ShowCustomSongs.Value, (UnityAction<bool>)SongListFilter.SetShown);
                row.SetActive(true);
                row.transform.SetParent(page, false);
                row.transform.SetSiblingIndex(index);
                Plugin.L.LogInfo($"Added '{Title}' to the general settings, copied from {source._setting?.Name}.");
            }
            catch (Exception e) { NotAdded(e.ToString()); }
            finally { if (holder != null) Object.Destroy(holder); } // also removes a copy that wasn't finished
        }

        private static void NotAdded(string reason) => Plugin.L.LogWarning(
            $"'{Title}' was not added to the settings menu. General.ShowCustomSongs in the config file still works. Reason: {reason}");
    }
}

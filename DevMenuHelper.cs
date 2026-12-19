using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using ProjectMage.gamestate;
using ProjectMage.player;
using ProjectMage.player.menu;

namespace SaS2DevTools;

public static class DevMenuHelper
{
    private static FieldInfo _levelField;

    /// Opens the menu over gameplay for the first player, or closes it. Other menus and dialogs keep it from opening.
    public static void Toggle()
    {
        _levelField ??= AccessTools.Field(typeof(PlayerMenu), "level");
        if (GameState.state != 1 || PlayerMgr.player == null) return;

        var player = PlayerMgr.player[0];
        if (player?.menu == null || _levelField?.GetValue(player.menu) is not List<LevelBase> levels) return;

        var open = levels.OfType<LevelDevMenu>().FirstOrDefault(l => l.IsActive());
        if (open != null)
        {
            if (!open.IsRebinding)
                open.Close();
            return;
        }

        if (player.dialog is { active: true } ||
            levels.Any(l => l.IsActive() && l.screen?.uiFlag != null && l.screen.uiFlag.Contains(9)))
            return;

        AddAndActivateScreen(player, new LevelDevMenu(player, returnToScreen: -1));
    }

    public static void AddAndActivateScreen(Player player, LevelDevMenu screen)
    {
        _levelField ??= AccessTools.Field(typeof(PlayerMenu), "level");
        if (_levelField == null)
        {
            SaS2DevTools.Instance.Log.LogError("PlayerMenu.level field not found.");
            return;
        }

        if (_levelField.GetValue(player.menu) is not List<LevelBase> levelList) return;
        
        // Remove any existing inactive DevMenu instances to prevent conflicts
        levelList.RemoveAll(l => l is LevelDevMenu && !l.IsActive());

        // Look for existing active instance
        var existing = levelList.OfType<LevelDevMenu>().FirstOrDefault();
        if (existing != null)
        {
            existing.Activate();
            return;
        }

        levelList.Add(screen);
        screen.Activate();
    }
}
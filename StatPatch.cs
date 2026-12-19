using System;
using HarmonyLib;
using ProjectMage.player;

namespace SaS2DevTools;

/// <summary>
///     Attribute bonuses. The game rebuilds attributes from the skill tree on load and after each
///     unlock, so the bonus is added after every rebuild and disappears when it is set back to 0.
/// </summary>
[HarmonyPatch]
internal static class StatPatch
{
    private static readonly AccessTools.FieldRef<PlayerStats, Player> StatsPlayer =
        AccessTools.FieldRefAccess<PlayerStats, Player>("p");

    /// <summary>A config reload can set this from another thread, so the rebuild waits for the next game update.</summary>
    internal static volatile bool Changed;

    internal static void Refresh()
    {
        if (!Changed) return;

        Changed = false;
        foreach (var player in PlayerMgr.player)
            if (player is { active: true, isLocal: true, stats: not null })
                player.stats.UpdateStats();
    }

    [HarmonyPatch(typeof(PlayerStats), nameof(PlayerStats.UpdateStats))]
    [HarmonyPostfix]
    [HarmonyPriority(Priority.Last)]
    // ReSharper disable once InconsistentNaming
    private static void UpdateStatsPostfix(PlayerStats __instance)
    {
        var player = StatsPlayer(__instance);
        if (player is not { isLocal: true }) return;

        var bonus = SaS2DevTools.Instance?.GetCheats(player.ID)?.StatBonus;
        if (bonus == null) return;

        for (var i = 0; i < bonus.Length && i < __instance.stat.Length; i++)
            if (bonus[i].Value != 0)
                __instance.stat[i] = Math.Max(1, __instance.stat[i] + bonus[i].Value);
    }
}

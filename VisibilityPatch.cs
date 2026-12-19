using Common;
using HarmonyLib;
using ProjectMage.gamestate;
using ProjectMage.map.entities;
using ProjectMage.map.pickups;
using ProjectMage.particles;
using ProjectMage.particles.particles.map;
using ProjectMage.texturesheet;
using SalmonMaps.map;

namespace SaS2DevTools;

/// Draw filters for world objects. Collision, pickup collection and every other piece of gameplay stay as they are.
[HarmonyPatch]
internal static class VisibilityPatch
{
    private static GlobalSettings Global => SaS2DevTools.Instance?.Global;

    private static bool Hidden(bool? shown) => shown == false && GameState.state == 1;

    [HarmonyPatch(typeof(MapPickups), "Draw")]
    [HarmonyPrefix]
    private static bool Pickups_Draw_Prefix() => !Hidden(Global?.ShowPickups.Value);

    // The glints around a pickup are particles of their own.
    [HarmonyPatch(typeof(Pickup), "Draw", typeof(Particle), typeof(float))]
    [HarmonyPrefix]
    private static bool PickupGlint_Draw_Prefix() => !Hidden(Global?.ShowPickups.Value);

    [HarmonyPatch(typeof(MapEntityMgr), "Draw", typeof(float))]
    [HarmonyPrefix]
    private static bool MapEntities_Draw_Prefix() => !Hidden(Global?.ShowMapEntities.Value);

    /// Smashables are map segments. The original runs first, because it is also what makes a smashable hittable.
    [HarmonyPatch(typeof(Map), "GetNoDraw")]
    [HarmonyPostfix]
    // ReSharper disable once InconsistentNaming
    private static void Map_GetNoDraw_Postfix(Seg seg, ref bool __result)
    {
        if (seg.segFlag is >= 128 and < 256 && Hidden(Global?.ShowSmashables.Value))
            __result = true;
    }
}

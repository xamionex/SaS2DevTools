using System;
using System.Collections.Generic;
using System.Reflection;
using Bestiary.monsters;
using Common;
using HarmonyLib;
using Menumancer.hud;
using ProjectMage.character;
using ProjectMage.config;
using ProjectMage.director;
using ProjectMage.gamestate;
using ProjectMage.player;
using System.Text;
using ButtonState = Common.ButtonState;
using Color = Common.Color;
using GamePadState = Common.GamePadState;
using KeyboardState = Common.KeyboardState;
using Keys = Common.Keys;

namespace SaS2DevTools;

[HarmonyPatch]
public static class CameraPatch
{
    private static readonly MethodInfo GetGamePadStateMethod =
        AccessTools.Method(typeof(GlobalInputMgr), "GetGamePadState", [typeof(int)]);

    private static GamePadState GetGamePadState(int playerIdx)
    {
        if (GetGamePadStateMethod == null) return default;
        // Guard against invalid indices
        if (playerIdx is < 0 or > 3) return default;
        try
        {
            return (GamePadState)GetGamePadStateMethod.Invoke(null, [playerIdx]);
        }
        catch
        {
            return default;
        }
    }

    // Input states
    private static readonly HashSet<Keys> KHeld = [];
    private static readonly GamePadState[] PrevPads = new GamePadState[4];

    // The game updates one input profile per player.
    // Keyboard and each gamepad must still count once per frame, or co-op would double the camera speed.
    private static bool _keyboardDone;
    private static readonly bool[] PadDone = new bool[4];

    [HarmonyPrefix]
    [HarmonyPatch(typeof(GlobalInputMgr), "Update")]
    private static void GlobalInputUpdatePrefix()
    {
        Array.Copy(GlobalInputMgr.gps, PrevPads, PrevPads.Length);
        Array.Clear(PadDone, 0, PadDone.Length);
        _keyboardDone = false;
    }

    private static bool KDown(KeyboardState ks, Keys k) => ks.IsKeyDown(k);

    private static bool KSingle(KeyboardState ks, Keys k)
    {
        if (ks.IsKeyDown(k)) return KHeld.Add(k);
        KHeld.Remove(k);
        return false;
    }

    private static bool GpSingle(int padIdx, Func<GamePadState, bool> pressed) =>
        pressed(GlobalInputMgr.gps[padIdx]) && !pressed(PrevPads[padIdx]);

    // Per-frame zoom step for the continuous (held) non-freecam zoom binds.
    private const float ZoomStep = 0.015f;

    // Rising-edge state for the four rebindable toggle combos.
    // Keyboard state is shared (dedupes across the per-player InputProfile.Update calls);
    // gamepad state is keyed by gamepad index so each controller fires independently.
    private static readonly bool[] DevKbHeld = new bool[4];
    private static readonly bool[,] DevPadHeld = new bool[4, 4];

    private static bool DevBindPressed(int idx, Keybind bind, KeyboardState ks, GamePadState gp, int padIdx)
    {
        if (bind == null) return false;
        var fired = false;

        var kb = bind.HeldKeyboard(ks);
        if (kb && !DevKbHeld[idx]) fired = true;
        DevKbHeld[idx] = kb;

        if (padIdx is >= 0 and < 4)
        {
            var pad = gp.IsConnected && bind.HeldGamepad(gp);
            if (pad && !DevPadHeld[idx, padIdx]) fired = true;
            DevPadHeld[idx, padIdx] = pad;
        }

        return fired;
    }

    // Block input when freecam is active
    [HarmonyPrefix]
    [HarmonyPatch(typeof(InputProfile), "Update", typeof(int))]
    // ReSharper disable once InconsistentNaming
    public static bool InputProfileUpdatePrefix(InputProfile __instance, int __0)
    {
        var global = SaS2DevTools.Instance?.Global;
        if (global == null) return true;
        GameState.hideHUD = !global.ShowHud.Value;

        if (global.FreeCamActive && global.BlockInputInFreecam.Value)
        {
            __instance.keysEnable = false;
            ProcessCameraInputs(global, __0);
            return false;
        }

        __instance.keysEnable = true;
        ProcessCameraInputs(global, __0);
        return true;
    }

    // Camera Input (keyboard + controller)
    private static void ProcessCameraInputs(GlobalSettings global, int playerIdx)
    {
        // Sync HUD state every frame (important when blocking input)
        GameState.hideHUD = !global.ShowHud.Value;

        // Keyboard
        var ks = GlobalInputMgr.ks;
        var ctrl = ks.IsKeyDown(Keys.LeftControl) || ks.IsKeyDown(Keys.RightControl);
        var alt = ks.IsKeyDown(Keys.LeftAlt) || ks.IsKeyDown(Keys.RightAlt);
        var tickCount = Environment.TickCount;
        var gp = GetGamePadState(playerIdx);
        var useKeyboard = !_keyboardDone;
        _keyboardDone = true;
        var usePad = playerIdx is >= 0 and < 4 && !PadDone[playerIdx];
        if (usePad) PadDone[playerIdx] = true;

        // Freecam and HUD toggles are edge-detected (fire once per press).
        var freecamPressed = DevBindPressed(0, global.FreecamBind, ks, gp, playerIdx);
        var hudPressed = DevBindPressed(1, global.ToggleHudBind, ks, gp, playerIdx);
        if (DevBindPressed(2, global.MenuBind, ks, gp, playerIdx))
            DevMenuHelper.Toggle();
        // Zoom is continuous (held) for smooth, cooldown-free zooming.
        var zoomOutHeld = ZoomHeld(global.ZoomOutBind);
        var zoomInHeld = ZoomHeld(global.ZoomInBind);

        // Toggle free-cam (default keyboard F5, gamepad RS+LS), or via menu request.
        if ((freecamPressed || global.ActivateFreecam) && tickCount - global.LastActivateTime >= GlobalSettings.ThrottleInterval)
        {
            global.ToggleFreeCam();
            global.LastActivateTime = tickCount;
        }

        if (useKeyboard && global.FreeCamActive)
        {
            // Pan with WASD
            if (KDown(ks, Keys.W)) global.CamOffsetY -= global.CamSpeed;
            if (KDown(ks, Keys.S)) global.CamOffsetY += global.CamSpeed;
            if (KDown(ks, Keys.A)) global.CamOffsetX -= global.CamSpeed;
            if (KDown(ks, Keys.D)) global.CamOffsetX += global.CamSpeed;

            // Speed: Q slower, E faster
            if (KDown(ks, Keys.Q) && tickCount - global.LastSpeedDownTime >= GlobalSettings.SpeedThrottleInterval)
            {
                global.CamSpeed = Math.Max(1f, global.CamSpeed - 1f);
                global.LastSpeedDownTime = tickCount;
            }

            if (KDown(ks, Keys.E) && tickCount - global.LastSpeedUpTime >= GlobalSettings.SpeedThrottleInterval)
            {
                global.CamSpeed += 1f;
                global.LastSpeedUpTime = tickCount;
            }

            // Zoom: F zoom in, R zoom out
            var zoomStep = ctrl ? 0.1f : alt ? 10f : 1f;
            if (KDown(ks, Keys.F))
                global.CamZoom = Math.Max(0.5f, global.CamZoom - zoomStep);

            if (KDown(ks, Keys.R))
                global.CamZoom += zoomStep;
        }

        // HUD visibility toggle (default keyboard F6, gamepad B)
        if (hudPressed && tickCount - global.LastToggleHudTime >= GlobalSettings.ThrottleInterval)
        {
            global.ShowHud.Value = !global.ShowHud.Value;
            global.LastToggleHudTime = tickCount;
        }

        // Non-freecam zoom (default keyboard F7/F8, gamepad RS+DLeft / RS+DRight).
        // Continuous while held, no interval cooldown, so it zooms smoothly.
        if (zoomOutHeld)
            global.CamZoomNonFreecam.Value = Math.Max(0.5f, global.CamZoomNonFreecam.Value - ZoomStep);
        if (zoomInHeld)
            global.CamZoomNonFreecam.Value += ZoomStep;

        // Monster-type visibility toggles
        var monsterKeys = new[] { Keys.D0, Keys.D1, Keys.D2, Keys.D3, Keys.D4, Keys.D5, Keys.D6, Keys.D7 };
        for (var i = 0; i < monsterKeys.Length; i++)
            if (KSingle(ks, monsterKeys[i]))
                global.ShowMonsterType[i].Value = !global.ShowMonsterType[i].Value;

        // Controller analog / freecam controls.
        // Discrete toggle combos (freecam, HUD, zoom) are handled by the rebindable binds above and are not duplicated here.
        if (!usePad || !gp.IsConnected) return;

        var rscPressed = gp.Buttons.RightStick == ButtonState.Pressed;

        // Non-freecam zoom: RS + left-stick X (analog).
        if (rscPressed)
        {
            var stickX = gp.ThumbSticks.Left.X;
            if (Math.Abs(stickX) > 0.3f)
            {
                switch (stickX)
                {
                    case < -0.3f when tickCount - global.LastZoomOutTime >= GlobalSettings.NonfreecamZoomThrottleInterval:
                        global.CamZoomNonFreecam.Value = Math.Max(0.5f, global.CamZoomNonFreecam.Value - 0.05f);
                        global.LastZoomOutTime = tickCount;
                        break;
                    case > 0.3f when tickCount - global.LastZoomInTime >= GlobalSettings.NonfreecamZoomThrottleInterval:
                        global.CamZoomNonFreecam.Value += 0.05f;
                        global.LastZoomInTime = tickCount;
                        break;
                }
            }
        }

        if (!global.FreeCamActive) return;

        // Camera pan: left stick + D-pad
        var panSpeed = global.CamSpeed;
        global.CamOffsetX += gp.ThumbSticks.Left.X * panSpeed;
        global.CamOffsetY -= gp.ThumbSticks.Left.Y * panSpeed; // Y inverted
        if (gp.DPad.Left == ButtonState.Pressed) global.CamOffsetX -= panSpeed;
        if (gp.DPad.Right == ButtonState.Pressed) global.CamOffsetX += panSpeed;
        if (gp.DPad.Up == ButtonState.Pressed) global.CamOffsetY -= panSpeed;
        if (gp.DPad.Down == ButtonState.Pressed) global.CamOffsetY += panSpeed;

        // Camera speed: bumpers
        if (GpSingle(playerIdx, g => g.Buttons.A == ButtonState.Pressed) && tickCount - global.LastSpeedDownTime >= GlobalSettings.SpeedThrottleInterval) 
        {
            global.CamSpeed = Math.Max(1f, global.CamSpeed - 1f);
            global.LastSpeedDownTime = tickCount;
        }
        if (GpSingle(playerIdx, g => g.Buttons.X == ButtonState.Pressed) && tickCount - global.LastSpeedUpTime >= GlobalSettings.SpeedThrottleInterval) 
        {
            global.CamSpeed = Math.Max(1f, global.CamSpeed + 1f);
            global.LastSpeedUpTime = tickCount;
        }

        // Camera zoom: triggers
        var zoomDelta = 0f;
        var zoomDeltaMulti = 0.3f;
        if (GpSingle(playerIdx, g => g.Buttons.Y == ButtonState.Pressed)) zoomDeltaMulti = 0.1f;
        if (gp.Triggers.Left > 0.3f) zoomDelta -= gp.Triggers.Left * zoomDeltaMulti;
        if (gp.Triggers.Right > 0.3f) zoomDelta += gp.Triggers.Right * zoomDeltaMulti;
        if (zoomDelta != 0f) global.CamZoom = Math.Max(1f, global.CamZoom + zoomDelta);
        return;

        bool ZoomHeld(Keybind bind) => bind != null &&
                                       ((useKeyboard && bind.HeldKeyboard(ks)) || (usePad && bind.HeldGamepad(gp)));
    }

    // SCROLL OVERRIDE, runs after CamMgr finishes its own scroll update
    [HarmonyPostfix]
    [HarmonyPatch(typeof(CamMgr), "Update", typeof(float), typeof(float))]
    public static void CamMgrUpdatePatch()
    {
        var global = SaS2DevTools.Instance?.Global;
        if (global is not { FreeCamActive: true }) return;
        ScrollManager.scroll = new Vector2(global.CamOffsetX, global.CamOffsetY);
        ScrollManager.zoom = -global.CamZoom;
        ScrollManager.UpdateCannedValues();
        ScrollManager.tL = ScrollManager.GetRealLoc(default, 1f);
        ScrollManager.bR = ScrollManager.GetRealLoc(ScrollManager.screenSize, 1f);
    }

    // Zoom only
    [HarmonyPostfix]
    [HarmonyPatch(typeof(CamMgr), "Update", typeof(float), typeof(float))]
    public static void CamMgrUpdateZoomPatch()
    {
        var global = SaS2DevTools.Instance?.Global;
        if (global is { FreeCamActive: true } or null || GameState.state != 1) return;
        ScrollManager.zoom *= global.CamZoomNonFreecam.Value;
        ScrollManager.UpdateCannedValues();
        ScrollManager.tL = ScrollManager.GetRealLoc(default, 1f);
        ScrollManager.bR = ScrollManager.GetRealLoc(ScrollManager.screenSize, 1f);
    }

    // Skip drawing hidden entity types
    private static bool ShouldDrawCharacter(Character c)
    {
        var global = SaS2DevTools.Instance?.Global;
        if (global == null) return true;

        // Menu previews (character creator, save list, continue menu, bestiary) are characters that were never spawned: PlayerSave.InitChar/LevelCharacterCreator/LevelBestiary all build them with exists = false.
        // They are not world entities, so the per-type visibility filters must not touch them or hiding e.g. NPCs would blank out the menu character preview.
        if (!c.exists)
            return c.playerIdx < 0 || global.ShowPlayer.Value;

        // Local player character?
        if (c.playerIdx >= 0 && PlayerMgr.player != null && c.playerIdx < PlayerMgr.player.Length &&
            c.ID == PlayerMgr.player[c.playerIdx].charIdx)
            return global.ShowPlayer.Value;

        // Monster / NPC / chest etc.
        if (c.monsterIdx <= -1) return true;
        var mDef = MonsterCatalog.monsterDef[c.monsterIdx];
        if (c.boss && !global.ShowBosses.Value) return false;
        return global.GetTypeVisible(mDef.type);
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Character), nameof(Character.Draw), typeof(Vector2), typeof(float))]
    // ReSharper disable once InconsistentNaming
    public static bool DrawPatch(Character __instance) => ShouldDrawCharacter(__instance);

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Character), nameof(Character.DrawShadow), typeof(MonsterDef), typeof(bool))]
    // ReSharper disable once InconsistentNaming
    public static bool DrawShadowPatch(Character __instance) => ShouldDrawCharacter(__instance);

    // Free-cam status, visibility legend
    [HarmonyPostfix]
    [HarmonyPatch(typeof(GameDraw), "DrawGame")]
    public static void DrawGamePatch()
    {
        var global = SaS2DevTools.Instance?.Global;
        if (global == null) return;
        GameState.hideHUD = !global.ShowHud.Value;
        GameState.drawFPS = global.ShowFps.Value;
        if (!global.ShowHud.Value) return;
        if (global.MonsterInfo.Value && GameState.state == 1)
        {
            SpriteTools.BeginAlpha();
            MonsterInfoOverlay.Draw(ShouldDrawCharacter);
            SpriteTools.End();
        }

        if (!global.ShowDebugHud.Value) return;
        SpriteTools.BeginAlpha();
        var y = 300;
        const float scale = 0.45f;
        const float scaleSmall = 0.32f;
        if (global.FreeCamActive)
        {
            Text.DrawText(new StringBuilder($"[FREE-CAM] X:{global.CamOffsetX:0} Y:{global.CamOffsetY:0}"),
                new Vector2(100, y), new Color(0.4f, 1f, 0.5f, 1f), scale, 0);
            y += 40;
            Text.DrawText(new StringBuilder($"  Zoom:{global.CamZoom:F1}  Speed:{global.CamSpeed:F1}"),
                new Vector2(100, y), new Color(0.4f, 1f, 0.5f, 1f), scaleSmall, 0);
            y += 45;
        }

        Text.DrawText(new StringBuilder("PLAYER: " + (global.ShowPlayer.Value ? "on" : "off")), new Vector2(100, y),
            Color.White, scaleSmall, 0);
        y += 28;
        for (var i = 0; i < GlobalSettings.MonsterTypeLabels.Length; i++)
        {
            var vis = global.ShowMonsterType[i].Value;
            Text.DrawText(new StringBuilder($"{GlobalSettings.MonsterTypeLabels[i]}: {(vis ? "on" : "off")}"),
                new Vector2(100, y), vis ? Color.White : new Color(0.5f, 0.5f, 0.5f, 1f), scaleSmall, 0);
            y += 24;
        }

        SpriteTools.End();
    }
}

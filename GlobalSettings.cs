using BepInEx.Configuration;
using Common;

namespace SaS2DevTools;

/// <summary>
/// Global (non-player-specific) settings.
/// Currently covers the Camera section and Entity Visibility section.
/// Runtime state (offsets, active flag) is kept in plain fields and resets each session, persisted defaults live in ConfigEntries.
/// </summary>
public class GlobalSettings
{
    // Labels for the eight monster-slot types
    public static readonly string[] MonsterTypeLabels =
        ["NPC", "Monster", "Chest", "Switch", "Trap", "Harvest", "Critter", "Travel"];

    /// Per-type visibility flags indexed by MonsterDef.type (0-7).
    public readonly ConfigEntry<bool>[] ShowMonsterType = new ConfigEntry<bool>[8];

    /// Whether free-cam is currently active.
    public bool FreeCamActive;
    public bool ActivateFreecam;
    public float LastActivateTime;
    public float LastToggleHudTime;
    public float LastSpeedDownTime;
    public float LastSpeedUpTime;
    public float LastZoomInTime;
    public float LastZoomOutTime;
    public const float ThrottleInterval = 500f;
    public const float SpeedThrottleInterval = 100f;
    public const float NonfreecamZoomThrottleInterval = 50f;
    
    /// Current camera scroll position when free-cam is on (world-space center).
    public float CamOffsetX;

    public float CamOffsetY;

    /// Current zoom level used by free-cam (positive = zoomed in, mapped to ScrollManager.zoom = -CamZoom to match the game's sign convention).
    public float CamZoom;

    /// How fast the camera pans per input tick when using keyboard/d-pad.
    public float CamSpeed;

    // Persisted defaults so the user's preferred zoom/speed survive restarts.
    private readonly ConfigEntry<float> _defaultCamSpeed;
    private readonly ConfigEntry<float> _defaultCamZoom;

    /// Block player movement/actions while freecam is active.
    public readonly ConfigEntry<bool> BlockInputInFreecam;

    public readonly ConfigEntry<float> CamZoomNonFreecam;

    // Visibility
    public readonly ConfigEntry<bool> ShowHud;
    public readonly ConfigEntry<bool> ShowDebugHud;
    public readonly ConfigEntry<bool> ShowPlayer;
    public readonly ConfigEntry<bool> ShowBosses;
    public readonly ConfigEntry<bool> ShowPickups;
    public readonly ConfigEntry<bool> ShowSmashables;
    public readonly ConfigEntry<bool> ShowMapEntities;
    public readonly ConfigEntry<bool> ShowFps;
    public readonly ConfigEntry<bool> MonsterInfo;

    // Keybinds (rebindable combos: keyboard modifier+key and/or gamepad modifier+button).
    public readonly Keybind FreecamBind;
    public readonly Keybind ToggleHudBind;
    public readonly Keybind MenuBind;
    public readonly Keybind SwitchTabBind;
    public readonly Keybind ZoomOutBind;
    public readonly Keybind ZoomInBind;

    public GlobalSettings(ConfigFile cfg)
    {
        const string camSection = "Camera";
        const string visSection = "Visibility";

        _defaultCamSpeed = cfg.Bind(camSection, "DefaultCamSpeed", 10f,
            "Default camera pan speed (units per tick). Saved between sessions.");
        _defaultCamZoom = cfg.Bind(camSection, "DefaultCamZoom", 10f,
            "Default free-cam zoom level. Saved between sessions.");
        BlockInputInFreecam = cfg.Bind(camSection, "BlockInputInFreecam", true,
            "When free-cam is active, prevent the player character from moving or using actions.");
        CamZoomNonFreecam = cfg.Bind(camSection, "CamZoomNonFreecam", 1f,
            "Camera Zoom outside of Freecam");

        // Initialize runtime state from saved defaults.
        CamSpeed = _defaultCamSpeed.Value;
        CamZoom = _defaultCamZoom.Value;

        ShowHud = cfg.Bind(visSection, "ShowHUD", true,
            "Show the in-game HUD.");

        ShowDebugHud = cfg.Bind(visSection, "ShowDebug", false,
            "Show the in-game Debug HUD.");
        ShowPlayer = cfg.Bind(visSection, "ShowPlayer", true,
            "Show the player character and their shadow.");
        ShowBosses = cfg.Bind(visSection, "ShowBosses", true,
            "Show bosses. Turning it off hides them whatever their entity type is set to.");

        ShowPickups = cfg.Bind(visSection, "ShowPickups", true,
            "Show items lying on the map. They can still be picked up while hidden.");
        ShowSmashables = cfg.Bind(visSection, "ShowSmashables", true,
            "Show breakable objects. They can still be broken while hidden.");
        ShowMapEntities = cfg.Bind(visSection, "ShowMapEntities", true,
            "Show map objects such as rotten wood. Their collision stays.");
        ShowFps = cfg.Bind(visSection, "ShowFPS", false,
            "Show the game's FPS counter. It is hidden together with the HUD.");
        MonsterInfo = cfg.Bind(visSection, "MonsterInfo", false,
            "Show health bars with numbers over players and monsters.");

        for (var i = 0; i < MonsterTypeLabels.Length; i++)
            ShowMonsterType[i] = cfg.Bind(visSection, $"Show_{MonsterTypeLabels[i]}", true,
                $"Show {MonsterTypeLabels[i]} entities.");

        // Keybinds (rebindable combos via the Dev menu). Format "KbMod|KbKey|PadMod|PadButton";
        // gamepad codes: RS=-29, LS=-28, B=-15, DLeft=-10, DRight=-11.
        const string keybindSection = "Keybinds";
        FreecamBind = new Keybind(cfg.Bind(keybindSection, "Toggle Freecam", "None|F5|-29|-28",
            "Toggle free-cam. Default keyboard F5, gamepad RS+LS."));
        ToggleHudBind = new Keybind(cfg.Bind(keybindSection, "Toggle HUD", "None|F6|-28|-15",
            "Toggle the HUD. Default keyboard F6, gamepad LS+B."));
        MenuBind = new Keybind(cfg.Bind(keybindSection, "Toggle Dev Menu", "None|F9|0|0",
            "Open or close the Dev Tools menu while playing. Default keyboard F9."));
        SwitchTabBind = new Keybind(cfg.Bind(keybindSection, "Switch Tab", "None|None|0|0",
            "Optional key or button combo that switches to the next tab while the Dev Tools menu is open."));
        ZoomOutBind = new Keybind(cfg.Bind(keybindSection, "Zoom Out", "None|F7|-29|-10",
            "Zoom the camera out (non-freecam). Default keyboard F7, gamepad RS+DLeft."));
        ZoomInBind = new Keybind(cfg.Bind(keybindSection, "Zoom In", "None|F8|-29|-11",
            "Zoom the camera in (non-freecam). Default keyboard F8, gamepad RS+DRight."));
    }

    /// Returns true when the given monster type index should be drawn.
    public bool GetTypeVisible(int type) =>
        (uint)type < (uint)ShowMonsterType.Length && ShowMonsterType[type].Value;

    /// Snap the free-cam offset to whatever the game camera currently shows,
    /// so there is no jump when switching into free-cam mode.
    private void InitFreeCamPosition()
    {
        CamOffsetX = ScrollManager.scroll.X;
        CamOffsetY = ScrollManager.scroll.Y;
    }

    /// Reset the free-cam back to the player (same as InitFreeCamPosition, useful as a menu action while free-cam is already active).
    public void ResetCamToPlayer() => InitFreeCamPosition();

    /// Toggle free-cam on/off, snaps the offset when turning on.
    public void ToggleFreeCam()
    {
        ActivateFreecam = false;
        FreeCamActive = !FreeCamActive;
        if (FreeCamActive) InitFreeCamPosition();
    }

    /// Persist the current runtime speed/zoom back to config so they survive the next launch.
    public void SaveDefaults()
    {
        _defaultCamSpeed.Value = CamSpeed;
        _defaultCamZoom.Value = CamZoom;
    }
}

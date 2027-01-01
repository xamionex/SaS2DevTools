using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Common;
using HarmonyLib;
using Menumancer.hud;
using Menumancer.UIFormat;
using ProjectMage;
using ProjectMage.character;
using ProjectMage.config;
using ProjectMage.gamestate;
using ProjectMage.gamestate.mage;
using ProjectMage.player;
using ProjectMage.player.menu;

namespace SaS2DevTools;

public class LevelDevMenu : LevelBase
{
    // Full sorted config list, doesn't change
    private List<DevConfigEntry> _allConfigs;

    // Configs for the currently active tab only
    private List<DevConfigEntry> _displayedConfigs;

    // Tab state
    private List<string> _tabs;
    private int _currentTabIndex;

    // Kept for the whole session so a newly opened menu starts where the last one was left.
    private static string _lastTab;
    private static readonly Dictionary<string, KeyValuePair<int, int>> LastRows = new();

    private int _selectedIndex;
    private int _scrollIndex;
    private int _visibleRows = 8;
    private int _lastSelectedIndex = -1;
    private int _edgeNextMs;
    private bool _edgeScrolling;
    private readonly int _returnScreen;
    private int _currentPlayerId;
    private bool _fast;

    // UI Constants
    private const float TabBarHeight = 36f; // height of one tab row
    private const float TabPadX = 18f; // horizontal text padding inside each tab
    private const float TabGap = 2f; // horizontal gap between tabs
    private const float ItemHeight = 40f;
    private const float SectionHeight = 60f;
    private const float SectionGap = 20f; // extra space between two section groups
    private const float TopMargin = 40f; // space above the tab bar
    private const float BottomMargin = 40f; // space kept clear under the last item, above the control tips

    // The control tips keep the screen position they had before the box was made taller to cover tips
    private const float OldBoxHeightFactor = 0.7f;
    private const float TipsOffsetY = 25f;

    // Box placement, the height is a fraction of the screen height at menu height 1
    private const float BoxHeightFactor = 0.9f;
    private const float BoxOffsetY = 45f; // moves the box down so it covers the tips
    private const float ScreenMargin = 8f; // space kept between the box and the top and bottom screen edges
    private const int MinVisibleRows = 3; // small menu heights are raised until this many rows fit
    private const float MaxValueWidthFactor = 0.42f; // limits the value column to this part of a row

    // Limits of the Menu Width and Menu Height options
    internal const float MinMenuSize = 0.5f;
    internal const float MaxMenuWidth = 2f;
    internal const float MaxMenuHeight = 1.2f; // fills the screen

    private float _listX;
    private float _listY;
    private float _listWidth;
    private const float ValueWidth = 240f;

    // Color Editing State
    private int _colorCompIndex = -1; // -1 = none, 0=R, 1=G, 2=B, 3=A

    // Keybind capture state. Non-null while waiting for the user to press a key/button to rebind.
    private DevConfigEntry _rebindingConfig;

    // Starts as held, so a button that is still down from opening or rebinding does not switch tabs.
    private bool _switchHeld = true;
    private Keybind.Capture _rebindCapture;

    // Mouse hit-test rects recorded during Draw() and consumed by the next Update().
    // Mouse input only applies to the player whose ID == 0 (see MouseMgr), matching vanilla.
    private struct ItemHit
    {
        public int Index;
        public Rectangle Rect;
    }

    private Rectangle[] _tabHitRects;
    private readonly List<ItemHit> _itemHitRects = [];

    // 10 = LevelGameMenu, 25 = LevelMainMenu
    public LevelDevMenu(Player player, int returnToScreen = 10)
    {
        this.player = player;
        _returnScreen = returnToScreen;
        Init("DevOptions", player);
    }

    public sealed override void Init(string strScreen, Player plr)
    {
        base.Init(strScreen, plr);
        // Make this screen modal to block game input
        if (!screen.uiFlag.Contains(9)) screen.uiFlag.Add(9);
        _currentPlayerId = plr.ID; // 0 = Player1, 1 = Player2

        // Build config list from the active SaS2DevTools instance
        _allConfigs = BuildDevConfigList();
        _allConfigs = _allConfigs
            .OrderBy(c => c.ModName)
            .ThenBy(c => c.Order)
            .ThenBy(c => c.DisplayName)
            .ToList();

        _tabs = _allConfigs
            .GroupBy(c => c.ModName)
            .OrderBy(g => g.Min(c => c.Order))
            .Select(g => g.Key)
            .ToList();
        
        _currentTabIndex = SaS2DevTools.RememberLastPosition.Value ? Math.Max(0, _tabs.IndexOf(_lastTab)) : 0;
        RefreshDisplayedConfigs();
    }

    private void RememberPosition()
    {
        if (_tabs.Count == 0) return;

        _lastTab = _tabs[_currentTabIndex];
        LastRows[_lastTab] = new KeyValuePair<int, int>(_selectedIndex, _scrollIndex);
    }

    private void RefreshDisplayedConfigs()
    {
        if (_tabs.Count == 0)
        {
            _displayedConfigs = [];
            return;
        }

        var tab = _tabs[_currentTabIndex];
        _displayedConfigs = _allConfigs.Where(c => c.ModName == tab).ToList();
        _selectedIndex = 0;
        _scrollIndex = 0;
        if (SaS2DevTools.RememberLastPosition.Value && LastRows.TryGetValue(tab, out var row) &&
            row.Key < _displayedConfigs.Count)
        {
            _selectedIndex = row.Key;
            _scrollIndex = row.Value;
        }

        _lastSelectedIndex = -1;
        _edgeNextMs = 0;
        _edgeScrolling = false;
        _colorCompIndex = -1;
        _fast = false;
    }

    private bool HasTabs => _tabs.Count > 1;

    // Helper to get the correct ConfigEntryBase for the current player
    private DevConfigEntry GetActiveEntry(DevConfigEntry cfg) => cfg;

    // Helper to replace missing Math.Clamp in .NET Framework 4.5
    private static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(max, value));
    private static float Clamp(float value, float min, float max) => Math.Max(min, Math.Min(max, value));

    public override void Update(Character character, float frameTime)
    {
        if (!CanInput()) return;

        // Stored before input is handled, so switching tabs keeps the row of the tab being left.
        RememberPosition();

        // While rebinding, capture the next key press and ignore all other input.
        if (_rebindingConfig != null)
        {
            HandleRebindCapture();
            return;
        }

        // Mouse navigation (player 0 only). Returns true when it consumes a discrete action.
        if (HandleMouseInput()) return;

        // Tab navigation
        if (HasTabs)
        {
            var bind = SaS2DevTools.Instance.Global.SwitchTabBind;
            var held = bind.Held(GlobalInputMgr.ks, GetPlayerGamePad());
            var switched = held && !_switchHeld;
            _switchHeld = held;
            if (switched)
            {
                _currentTabIndex = (_currentTabIndex + 1) % _tabs.Count;
                RefreshDisplayedConfigs();
                PlaySelect();
                return;
            }

            if (player.keys.keyCatLeft)
            {
                _currentTabIndex = (_currentTabIndex - 1 + _tabs.Count) % _tabs.Count;
                RefreshDisplayedConfigs();
                PlaySelect();
                return;
            }

            if (player.keys.keyCatRight)
            {
                _currentTabIndex = (_currentTabIndex + 1) % _tabs.Count;
                RefreshDisplayedConfigs();
                PlaySelect();
                return;
            }
        }

        if (_displayedConfigs.Count == 0) return;

        if (player.keys.keyUp || player.keys.keyDown)
        {
            var up = player.keys.keyUp;
            if (up)
            {
                if (_selectedIndex > 0)
                    _selectedIndex--;
                else if (SaS2DevTools.WrapUp.Value)
                    _selectedIndex = _displayedConfigs.Count - 1;
                else
                    return;
            }
            else
            {
                if (_selectedIndex < _displayedConfigs.Count - 1)
                    _selectedIndex++;
                else if (SaS2DevTools.WrapDown.Value)
                    _selectedIndex = 0;
                else
                    return;
            }

            _colorCompIndex = -1;
            PlaySelect();
            EnsureVisible();
            return;
        }

        var config = _displayedConfigs[_selectedIndex];
        var activeEntry = GetActiveEntry(config);
        var isColor = IsColorString(activeEntry);
        var isBool = IsBool(activeEntry);
        var isKeybind = config.IsKeybind;
        var valueChanged = false;

        // Reset to default: X-option (Backspace / controller X) works on any option type.
        if (player.keys.keyXOption)
        {
            ResetOption(config);
            PlaySelect();
            return;
        }

        // Keybind: Accept enters capture mode; Y-option (Tab / controller Y) toggles enable/disable.
        if (isKeybind)
        {
            if (player.keys.keyAccept)
            {
                BeginRebind(config);
                return;
            }

            if (player.keys.keyYOption)
            {
                config.Keybind.ToggleEnabled();
                PlaySelect();
                return;
            }
        }

        // Color Picker: Accept cycles R -> G -> B -> A -> Off
        if (player.keys.keyAccept && isColor)
        {
            _colorCompIndex++;
            if (_colorCompIndex > 3) _colorCompIndex = -1;
            PlayAccept();
            return;
        }
        // Handle action items
        if (player.keys.keyAccept && config.IsAction)
        {
            config.InvokeAction();
            PlayAccept();
            return;
        }

        if ((player.keys.keyLeft || player.keys.keyRight || isBool && player.keys.keyAccept) && !isKeybind)
        {
            var right = player.keys.keyRight;
            if (isColor && _colorCompIndex != -1)
                ModifyColorComponent(config, _colorCompIndex, right);
            else
                ModifyValue(config, right, _fast);

            valueChanged = true;
        }
        else if (player.keys.keyAccept && !isColor && !config.IsAction && !isKeybind)
        {
            _fast = !_fast;
        }

        if (valueChanged)
        {
            SaS2DevTools.Instance.Config.Save();
            PlaySelect();
        }

        if (player.keys.keyCancel)
        {
            Close();
        }
    }

    public bool IsRebinding => _rebindingConfig != null;

    // A negative return screen means the menu was opened straight from gameplay.
    public void Close()
    {
        RememberPosition();
        PlayCancel();
        Deactivate();
        if (_returnScreen >= 0)
            player.menu.GetLevelByScreen(_returnScreen).Activate();
    }

    private static void ModifyValue(DevConfigEntry config, bool increase, bool fast = false)
    {
        var type = config.SettingType;

        if (type == typeof(bool))
        {
            config.BoolValue = !config.BoolValue;
        }
        else if (type.IsEnum)
        {
            CycleEnum(config, increase);
        }
        else if (type == typeof(int))
        {
            config.IntValue += fast ? increase ? 10 : -10 : increase ? 1 : -1;
        }
        else if (type == typeof(long))
        {
            config.LongValue += fast ? increase ? 1 : -1 : increase ? 1000 : -1000;
        }
        else if (type == typeof(float))
        {
            config.FloatValue += fast ? increase ? 0.5f : -0.5f : increase ? 0.05f : -0.05f;
        }
        else if (type == typeof(string))
        {
            // Cycle through the registered acceptable values list (if provided).
            // Color strings (4-part comma format) are handled separately via the
            // color picker and never reach this branch.
            var acceptable = config.AcceptableValues;
            if (acceptable == null || acceptable.Length == 0) return;

            var current = (string)config.BoxedValue ?? "";
            var idx = Array.IndexOf(acceptable, current);

            // If the stored value isn't in the list, snap to the first item
            if (idx < 0) idx = 0;
            else
                idx = increase
                    ? (idx + 1) % acceptable.Length
                    : (idx - 1 + acceptable.Length) % acceptable.Length;

            config.StringValue = acceptable[idx];
        }
    }

    private static void ModifyColorComponent(DevConfigEntry config, int comp, bool inc)
    {
        var parts = ((string)config.BoxedValue).Split(',');
        if (parts.Length != 4) return;

        if (comp < 3) // RGB channels (0-255)
        {
            if (int.TryParse(parts[comp], out var v))
            {
                v = Clamp(inc ? v + 5 : v - 5, 0, 255);
                parts[comp] = v.ToString();
            }
        }
        else // Alpha channel (0.0-1.0)
        {
            if (float.TryParse(parts[comp], NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            {
                v = (float)Math.Round(Clamp(inc ? v + 0.05f : v - 0.05f, 0f, 1f), 2);
                parts[comp] = v.ToString(CultureInfo.InvariantCulture);
            }
        }

        config.BoxedValue = string.Join(",", parts);
    }

    private static void CycleEnum(DevConfigEntry entry, bool forward)
    {
        var values = Enum.GetValues(entry.SettingType);
        var index = Array.IndexOf(values, entry.BoxedValue);
        index = forward
            ? (index + 1) % values.Length
            : (index - 1 + values.Length) % values.Length;
        entry.BoxedValue = values.GetValue(index);
    }

    private static bool IsColorString(DevConfigEntry entry) =>
        entry.SettingType == typeof(string) && ((string)entry.BoxedValue)?.Split(',').Length == 4;

    private static bool IsBool(DevConfigEntry entry) => entry.SettingType == typeof(bool);

    /// Width of each tab, limited to the box width.
    private float[] MeasureTabs(float boxWidth, float scale) =>
    [
        .. _tabs.Select(tab => Math.Min(boxWidth,
            Text.GetStringSpace(new StringBuilder(tab), 0.65f * scale, player, 1) + TabPadX * 2f * scale))
    ];

    /// Builds the list of rows that fit inside boxWidth, each row a list of tab indices.
    private static List<List<int>> BuildTabRows(float[] tabWidths, float boxWidth, float scale)
    {
        var rows = new List<List<int>>();
        var currentRow = new List<int>();
        var currentRowWidth = 0f;

        for (var t = 0; t < tabWidths.Length; t++)
        {
            var w = tabWidths[t];
            if (currentRow.Count > 0 && currentRowWidth + w + TabGap * scale > boxWidth)
            {
                rows.Add(currentRow);
                currentRow = [];
                currentRowWidth = 0f;
            }

            currentRow.Add(t);
            currentRowWidth += w + (currentRow.Count > 1 ? TabGap * scale : 0f);
        }

        if (currentRow.Count > 0) rows.Add(currentRow);
        return rows;
    }

    private void DrawTabs(List<List<int>> rows, float[] tabWidths, float boxX, float boxY, float boxWidth, float scale)
    {
        var tabY = boxY + 6f * scale;
        var tabH = (TabBarHeight - 6f) * scale;

        // (Re)build the tab hit-test table for mouse clicks.
        if (_tabHitRects == null || _tabHitRects.Length != _tabs.Count)
            _tabHitRects = new Rectangle[_tabs.Count];

        // Draw each row, centered
        for (var r = 0; r < rows.Count; r++)
        {
            var rowIndices = rows[r];
            var rowTotalWidth = rowIndices.Sum(idx => tabWidths[idx]) + (rowIndices.Count - 1) * TabGap * scale;
            var curX = boxX + (boxWidth - rowTotalWidth) / 2f;
            var rowY = tabY + r * TabBarHeight * scale;

            foreach (var idx in rowIndices)
            {
                var tw = tabWidths[idx];
                var rect = new Rectangle((int)curX, (int)rowY, (int)tw, (int)tabH);
                _tabHitRects[idx] = rect;

                var selected = idx == _currentTabIndex;
                UIRender.DrawRect(rect, selected ? 0.35f : 0.15f, selected ? 3 : 0, 1f, 1f, UIRender.interfaceTex);
                DrawFittedText(new StringBuilder(_tabs[idx]), new Vector2(curX + tw / 2f, rowY + tabH * 0.72f),
                    selected ? Color.Yellow : new Color(0.7f, 0.7f, 0.7f, 1f), 0.65f * scale, 1,
                    tw - TabPadX * scale);

                curX += tw + TabGap * scale;
            }
        }
    }

    /// Vertical placement of the box and the control tips, kept inside the screen.
    /// <paramref name="height"/> is the Menu Height option, <paramref name="scale"/> the text scale.
    private static void GetVerticalLayout(float vpHeight, float height, float scale, out float top, out float bottom,
        out float tipsY)
    {
        var halfHeight = vpHeight * BoxHeightFactor * height / 2f;
        var maxBottom = vpHeight - ScreenMargin * scale;
        top = Math.Max(ScreenMargin * scale, vpHeight / 2f - halfHeight + BoxOffsetY * scale);
        bottom = Math.Min(maxBottom, vpHeight / 2f + halfHeight + BoxOffsetY * scale);

        // The space below the tips is the same for every height.
        var defaultBottom = Math.Min(maxBottom, vpHeight * (1f + BoxHeightFactor) / 2f + BoxOffsetY * scale);
        var defaultTipsY = vpHeight * (1f + OldBoxHeightFactor) / 2f + TipsOffsetY * scale;
        tipsY = bottom - (defaultBottom - defaultTipsY);
    }

    // A partly scrolled row can hang below the list by up to one row, so that much is kept free on top of the bottom margin.
    private static float GetListHeight(float tipsY, float listY, float scale) =>
        Math.Max(0f, tipsY - (ItemHeight + BottomMargin) * scale - listY);

    /// Smallest menu height from the requested one that leaves room for a few rows.
    private static float FitHeight(float requested, float vpHeight, float tabsHeight, float scale)
    {
        var height = requested;
        while (height < MaxMenuHeight)
        {
            GetVerticalLayout(vpHeight, height, scale, out var top, out _, out var tipsY);
            var listY = top + TopMargin * scale + tabsHeight;
            if (GetListHeight(tipsY, listY, scale) >= MinVisibleRows * ItemHeight * scale) break;
            height = Math.Min(MaxMenuHeight, height + 0.01f);
        }

        return height;
    }

    public override void Draw()
    {
        base.Draw();
        var vp = Game1.Instance.GraphicsDevice.Viewport;
        // Text and spacing grow with the screen above 1080p, the width and height options only change the box.
        var scale = Math.Max(1f, vp.Height / 1080f);
        var boxWidth = vp.Width * 0.5f * Clamp(SaS2DevTools.MenuWidth.Value, MinMenuSize, MaxMenuWidth);
        var tabWidths = HasTabs ? MeasureTabs(boxWidth, scale) : [];
        var tabRows = BuildTabRows(tabWidths, boxWidth, scale);
        var tabsHeight = tabRows.Count * TabBarHeight * scale;
        var height = FitHeight(Clamp(SaS2DevTools.MenuHeight.Value, MinMenuSize, MaxMenuHeight), vp.Height, tabsHeight, scale);
        GetVerticalLayout(vp.Height, height, scale, out var boxY, out var boxBottom, out var tipsY);

        // Always assume local coop; menu takes place in respective player's side
        // Above width 1 the second player's box grows to the left instead of running off the right edge.
        // Wide boxes keep the margin of the default width, so the names stay on the screen.
        var margin = Math.Min(boxWidth, vp.Width * 0.5f) * 0.025f;
        var isMainPlayer = player.ID == GameSessionMgr.gameSession.mainPlayerIdx;
        var boxX = isMainPlayer
            ? 0f - margin
            : Math.Min(vp.Width * 0.5f + margin, vp.Width + margin - boxWidth);

        UIRender.DrawRect(new Rectangle((int)boxX, (int)boxY, (int)boxWidth, (int)(boxBottom - boxY)), 0.85f, 0, 1f, 1f,
            UIRender.interfaceTex);

        if (HasTabs) DrawTabs(tabRows, tabWidths, boxX, boxY, boxWidth, scale);

        // Config list area.
        _listX = boxX + 40f * scale;
        _listY = boxY + TopMargin * scale + tabsHeight;
        _listWidth = boxWidth - 80f * scale;
        var listHeight = GetListHeight(tipsY, _listY, scale);
        var rowHeight = Math.Max(14f, ItemHeight * scale);
        var hasHeader = !HasTabs && _displayedConfigs.Count > 0;
        var headerHeight = hasHeader ? SectionHeight * scale : 0f;
        _visibleRows = Math.Max(1, (int)(Math.Max(0f, listHeight - headerHeight) / rowHeight));

        if (_selectedIndex != _lastSelectedIndex)
        {
            _lastSelectedIndex = _selectedIndex;
            EnsureVisible();
        }

        var maxScroll = Math.Max(0, _displayedConfigs.Count - _visibleRows);
        _scrollIndex = Clamp(_scrollIndex, 0, maxScroll);

        _edgeScrolling = false;
        if (MouseMgr.isActive && _rebindingConfig == null && _displayedConfigs.Count > _visibleRows)
        {
            var mouse = MouseMgr.mLoc;
            if (mouse.X > _listX && mouse.X < _listX + _listWidth)
            {
                var band = Math.Max(16f, rowHeight * 1.5f);
                var dir = 0;
                if (mouse.Y >= _listY && mouse.Y <= _listY + band)
                    dir = -1;
                else if (mouse.Y >= _listY + listHeight - band && mouse.Y <= _listY + listHeight)
                    dir = 1;

                if (dir != 0)
                {
                    _edgeScrolling = true;
                    var now = Environment.TickCount;
                    if (unchecked(now - _edgeNextMs) >= 0)
                    {
                        _scrollIndex = Clamp(_scrollIndex + dir, 0, maxScroll);
                        _edgeNextMs = unchecked(now + 140);
                    }
                }
            }
        }
        if (!_edgeScrolling) _edgeNextMs = 0;

        // Rebuild the item hit-test table each frame for mouse hover/click.
        _itemHitRects.Clear();
        var listWidth = _listWidth;
        var showScrollbar = _displayedConfigs.Count > _visibleRows;
        if (showScrollbar) listWidth -= Math.Max(3, (int)(5f * scale));

        // The value column is capped so names keep most of the row in narrow menus.
        var valueWidth = Math.Min(ValueWidth * scale, listWidth * MaxValueWidthFactor);
        var valueX = _listX + listWidth - valueWidth;
        var nameX = _listX + 10f * scale;

        var topOffset = hasHeader && _scrollIndex == 0 ? headerHeight : 0f;
        if (hasHeader && _scrollIndex == 0)
        {
            Text.DrawText(new StringBuilder(_displayedConfigs[0].ModName),
                new Vector2(_listX, _listY + 35f * scale),
                new Color(0.6f, 0.8f, 1f, 1f), 0.85f * scale, 0);
            UIRender.DrawDivider(new Vector2(_listX + _listWidth / 2f, _listY + 45f * scale), 0.7f * scale,
                1f, 1f, 0.7f, 0.5f, 1, UIRender.interfaceTex);
        }

        var start = _scrollIndex;
        var end = Math.Min(_displayedConfigs.Count, _scrollIndex + _visibleRows);
        for (var i = start; i < end; i++)
        {
            var cfg = _displayedConfigs[i];
            var selected = i == _selectedIndex;
            var rowY = _listY + topOffset + (i - start) * rowHeight;
            var row = new Rectangle((int)_listX, (int)rowY, (int)listWidth, (int)rowHeight);
            _itemHitRects.Add(new ItemHit { Index = i, Rect = row });

            if (selected)
                UIRender.DrawRect(row, 0.2f, 3, 1f, 1f, UIRender.interfaceTex);

            var textColor = selected ? Color.Yellow : Color.White;
            var textY = rowY + rowHeight * 0.75f;

            DrawFittedText(new StringBuilder(cfg.DisplayName), new Vector2(nameX, textY), textColor,
                0.7f * scale, 0, valueX - nameX - 10f * scale);

            var valStr = FormatValue(cfg, selected);
            DrawFittedText(new StringBuilder(valStr), new Vector2(valueX, textY), textColor, 0.7f * scale, 0,
                valueWidth - 8f * scale);
        }

        if (showScrollbar && _displayedConfigs.Count > 0)
        {
            var trackX = (int)(_listX + _listWidth - Math.Max(2, (int)(3f * scale)));
            var thumbHeight = Math.Max((int)(8f * scale),
                (int)(listHeight * _visibleRows / _displayedConfigs.Count));
            var remaining = Math.Max(1, _displayedConfigs.Count - _visibleRows);
            var thumbY = (int)_listY + (int)((listHeight - thumbHeight) * _scrollIndex / remaining);
            SpriteTools.sprite.Draw(Game1.nullTex,
                new Rectangle(trackX, thumbY, Math.Max(2, (int)(2f * scale)), thumbHeight),
                new Color(1f, 1f, 1f, 0.35f));
        }

        DrawHelpBar(boxX, boxWidth, tipsY, boxBottom, scale);
    }

    // Control tips plus the selected setting's description, drawn right under the tip bar.
    private void DrawHelpBar(float boxX, float boxWidth, float tipsY, float boxBottom, float scale)
    {
        var useKeyboard = player.inputProfile.keyMouseEnable;
        // The game measures any literal '[' as a fixed-width icon, so plain key names are written without brackets to keep the fitting exact.
        var action = useKeyboard ? "Space" : "[a]";
        var centerX = boxX + boxWidth / 2f;
        var maxWidth = boxWidth - 40f * scale;

        var sel = _displayedConfigs is { Count: > 0 } && _selectedIndex >= 0 &&
                  _selectedIndex < _displayedConfigs.Count
            ? _displayedConfigs[_selectedIndex]
            : null;
        var selectedKeybind = sel is { IsKeybind: true };
        var selectedResettable = sel != null && (sel.IsKeybind || sel.HasDefault);

        // Fast stepping only applies to numeric options (Accept toggles it).
        var selectedSteppable = sel?.SettingType == typeof(float) || sel?.SettingType == typeof(int) ||
                                sel?.SettingType == typeof(long);

        // Line 1: edit / change / reset (/ enable toggle for keybinds, / fast stepping for numbers).
        var top = new StringBuilder();
        top.Append($"\u02ef{action}\u02f0 Cycle/Edit  |  \u02ef[ll]/[lr]\u02f0 Change");
        if (selectedResettable)
            top.Append(useKeyboard ? "  |  \u02efBksp\u02f0 Reset" : "  |  \u02ef[x]\u02f0 Reset");
        if (selectedKeybind)
            top.Append(useKeyboard ? "  |  \u02efTab\u02f0 On/Off" : "  |  \u02ef[y]\u02f0 On/Off");
        else if (selectedSteppable)
        {
            // Fast stepping also has a middle mouse toggle, which controller players do not have.
            var fastKeys = useKeyboard ? $"\u02ef{action}\u02f0/\u02efMMB\u02f0" : $"\u02ef{action}\u02f0";
            top.Append($"  |  {fastKeys} Fast: {(_fast ? "On" : "Off")}");
        }

        DrawFittedText(top, new Vector2(centerX, tipsY), Color.White, 0.6f * scale, 1, maxWidth, player, 1);

        // Line 2: back / tab (kept on their own line so the bar does not get too wide).
        var bottom = new StringBuilder();
        bottom.Append("\u02ef[b]\u02f0 Back");
        if (HasTabs) bottom.Append(useKeyboard ? "  |  \u02efZ/X\u02f0 Tab" : "  |  \u02ef[lb]/[rb]\u02f0 Tab");

        var line2Y = tipsY + 30f * scale;
        DrawFittedText(bottom, new Vector2(centerX, line2Y), Color.White, 0.6f * scale, 1, maxWidth, player, 1);

        DrawSelectedDescription(boxX, boxWidth, line2Y + 30f * scale, boxBottom, scale);
    }

    // Draws what the currently selected setting does (its config description), word-wrapped to the menu width.
    private void DrawSelectedDescription(float boxX, float boxWidth, float startY, float boxBottom, float scale)
    {
        if (_displayedConfigs is not { Count: > 0 } || _selectedIndex < 0 || _selectedIndex >= _displayedConfigs.Count)
            return;

        var desc = GetActiveEntry(_displayedConfigs[_selectedIndex]).Description;
        if (string.IsNullOrEmpty(desc)) return;

        var size = 0.55f * scale;
        var color = new Color(0.75f, 0.75f, 0.75f, 1f);
        var centerX = boxX + boxWidth / 2f;
        var y = startY;
        // Stop once the lines would run off the bottom of the box.
        foreach (var line in WrapText(desc, size, boxWidth - 80f * scale).TakeWhile(_ => !(y > boxBottom - 2f * scale)))
        {
            Text.DrawText(new StringBuilder(line), new Vector2(centerX, y), color, size, 1, player, 1);
            y += size * 40f;
        }
    }

    // Word-wraps text into lines that fit maxWidth, measured with the game's own font metrics.
    private List<string> WrapText(string txt, float size, float maxWidth)
    {
        var lines = new List<string>();
        foreach (var rawLine in txt.Replace("\r\n", "\n").Split('\n'))
        {
            var current = "";
            foreach (var word in rawLine.Split([' '], StringSplitOptions.RemoveEmptyEntries))
            {
                // A single word wider than a whole line is hard-split so nothing overflows.
                if (current.Length == 0 && MeasureText(word, size) > maxWidth)
                {
                    var chunk = "";
                    foreach (var ch in word)
                    {
                        if (chunk.Length > 0 && MeasureText(chunk + ch, size) > maxWidth)
                        {
                            lines.Add(chunk);
                            chunk = "";
                        }

                        chunk += ch;
                    }

                    current = chunk;
                    continue;
                }

                var candidate = current.Length == 0 ? word : current + " " + word;
                if (current.Length > 0 && MeasureText(candidate, size) > maxWidth)
                {
                    lines.Add(current);
                    current = word;
                }
                else
                {
                    current = candidate;
                }
            }

            lines.Add(current);
        }

        return lines;
    }

    // Draws text squeezed horizontally to fit maxWidth, text that already fits keeps its normal width.
    // The game's width-limited DrawText uses a different glyph origin than the plain one and does not pick the font texture, so both are corrected here.
    private static void DrawFittedText(StringBuilder text, Vector2 position, Color color, float size, int align,
        float maxWidth, Player plr = null, int replaceIcons = 0)
    {
        Text.texture = ConfigMgr.accessiblefont ? Text.textAccessibleTex : Text.textTex;
        var origin = position - new Vector2(8f, 16f) * (size * 0.8f);
        Text.DrawText(text, origin, color, size, align, Math.Max(1f, maxWidth), plr, replaceIcons, false, false);
    }

    // Width of a string as DrawText renders it at the same size (DrawText scales glyphs by 0.8 internally).
    private float MeasureText(string txt, float size) =>
        Text.GetStringSpace(new StringBuilder(txt), size * 0.8f, player, 1);

    private string FormatValue(DevConfigEntry config, bool selected)
    {
        // Action items show a button prompt
        if (config.IsAction)
            return "[Activate]";

        // Keybind: show the bound combo, or a prompt while capturing.
        if (config.IsKeybind)
            return _rebindingConfig == config ? "Press input... (Esc)" : config.Keybind.DisplayString();

        // Color string: show component highlight when actively editing
        if (IsColorString(config) && selected && _colorCompIndex != -1)
        {
            var p = ((string)config.BoxedValue).Split(',');
            p[_colorCompIndex] = ">" + p[_colorCompIndex] + "<";
            return string.Join(",", p);
        }

        // Bool
        if (config.SettingType == typeof(bool)) return config.BoolValue ? "On" : "Off";

        // Float
        if (config.SettingType == typeof(float))
            return config.IsPercent
                ? $"{Math.Round(config.FloatValue * 100f)}%"
                : config.FloatValue.ToString("F2");

        // String with acceptable-values list: show "Value (N/Total)"
        if (config.SettingType == typeof(string) &&
            config.AcceptableValues is { Length: > 0 } values &&
            !IsColorString(config))
        {
            var current = (string)config.BoxedValue ?? "";
            var idx = Array.IndexOf((Array)values, current);
            var pos = idx >= 0 ? idx + 1 : 1; // snap display to 1 if value is unexpected
            return $"{current} ({pos}/{values.Length})";
        }

        return config.BoxedValue?.ToString() ?? "null";
    }

    // Scrolling helpers
    private void EnsureVisible()
    {
        if (_displayedConfigs.Count == 0)
        {
            _scrollIndex = 0;
            return;
        }

        var rows = Math.Max(1, _visibleRows);
        if (_selectedIndex < _scrollIndex)
            _scrollIndex = _selectedIndex;
        if (_selectedIndex >= _scrollIndex + rows)
            _scrollIndex = _selectedIndex - rows + 1;

        var maxScroll = Math.Max(0, _displayedConfigs.Count - rows);
        _scrollIndex = Clamp(_scrollIndex, 0, maxScroll);
    }

    // Mouse navigation for player 0. Reads MouseMgr public state and the hit-test rects recorded
    // during the previous Draw(). Mirrors vanilla CheckMouseHover: hover only re-selects while the
    // cursor is moving, so it never fights keyboard/controller nav at rest. Returns true when a
    // discrete action (tab/value click or scroll) was performed.
    // Unlike vanilla queueClick, the MouseMgr click and wheel flags stay latched until EndDraw, which runs once per rendered frame while this handler runs once per Update.
    // They are therefore consumed here as soon as an action is taken, so one press or one wheel notch performs exactly one action no matter how many Updates a frame runs.
    private bool HandleMouseInput()
    {
        if (player.ID != 0) return false;

        // Scroll wheel scrolls the list viewport instead of moving the selection.
        if ((MouseMgr.isScrollUp || MouseMgr.isScrollDown) && _displayedConfigs.Count > 0)
        {
            var up = MouseMgr.isScrollUp;
            MouseMgr.isScrollUp = false;
            MouseMgr.isScrollDown = false;

            var rows = Math.Max(1, _visibleRows);
            var maxScroll = Math.Max(0, _displayedConfigs.Count - rows);
            _scrollIndex = Clamp(_scrollIndex + (up ? 1 : -1), 0, maxScroll);
            _fast = false;
            _edgeNextMs = unchecked(Environment.TickCount + 140);
            return true;
        }

        if (!MouseMgr.isActive) return false;

        var moved = MouseMgr.moveFrame > 0f;
        var clickActive = GameStateManager.activeFocus;
        var leftClick = clickActive && MouseMgr.isLeftClick;
        var rightClick = clickActive && MouseMgr.isRightClick;

        // Middle click toggles Fast stepping from anywhere in the menu, the mouse equivalent of Accept on non-bool rows.
        if (clickActive && MouseMgr.isMiddleClick)
        {
            MouseMgr.isMiddleClick = false;
            _fast = !_fast;
            PlaySelect();
            return true;
        }

        var mouse = MouseMgr.mLoc;

        // Tab clicks switch tabs.
        if (HasTabs && leftClick && _tabHitRects != null)
        {
            for (var t = 0; t < _tabHitRects.Length && t < _tabs.Count; t++)
            {
                if (!PointInRect(mouse, _tabHitRects[t])) continue;
                ConsumeClick(leftClick, rightClick);
                if (t != _currentTabIndex)
                {
                    _currentTabIndex = t;
                    RefreshDisplayedConfigs();
                    PlaySelect();
                }

                return true;
            }
        }

        if (_displayedConfigs.Count == 0) return false;

        // Item hover / click.
        foreach (var hit in _itemHitRects.Where(hit => PointInRect(mouse, hit.Rect)))
        {
            var hoverMoved = moved || _edgeScrolling;
            switch (hoverMoved)
            {
                // Resting cursor over the list: do nothing, let keyboard/controller drive.
                case false when !leftClick && !rightClick:
                    return false;
                // Moving the cursor, or edge scrolling rows under it, selects the row underneath.
                case true when hit.Index != _selectedIndex:
                    _selectedIndex = hit.Index;
                    _colorCompIndex = -1;
                    PlaySelect();
                    break;
            }

            if (!leftClick && !rightClick) return false; // hover only, no value change

            // Any click from here on is acted upon, so consume the latched press: one press is one action.
            ConsumeClick(leftClick, rightClick);

            // A click acts on the clicked row: left = increase, right = decrease.
            if (hit.Index != _selectedIndex)
            {
                _selectedIndex = hit.Index;
                _colorCompIndex = -1;
            }

            var config = _displayedConfigs[_selectedIndex];

            // Keybind: left click rebinds; right click resets to default.
            if (config.IsKeybind)
            {
                if (leftClick) BeginRebind(config);
                else if (rightClick)
                {
                    config.Keybind.ResetToDefault();
                    PlaySelect();
                }

                return true;
            }

            // Action row: left click activates it.
            if (config.IsAction)
            {
                if (leftClick)
                {
                    config.InvokeAction();
                    PlayAccept();
                }

                return true;
            }

            // Color picker: a left click enters component mode (R, G, B, A, Off) like Accept while no component is active;
            // once a component is active, clicks nudge it up or down. Other value types behave as a normal value change.
            if (IsColorString(config))
            {
                if (_colorCompIndex == -1)
                {
                    if (leftClick) _colorCompIndex = 0;
                }
                else
                {
                    ModifyColorComponent(config, _colorCompIndex, leftClick);
                }
            }
            else
            {
                ModifyValue(config, leftClick, _fast);
            }

            SaS2DevTools.Instance.Config.Save();
            PlaySelect();
            return true;
        }

        return false;
    }

    private static bool PointInRect(Vector2 p, Rectangle r) =>
        p.X > r.X && p.X < r.Right && p.Y > r.Y && p.Y < r.Bottom;

    // Consumes the latched click flags so a single physical press is acted on once, even when a frame runs several Updates.
    // MouseMgr only clears them in EndDraw, which happens once per rendered frame, while the mouse is handled here in Update.
    private static void ConsumeClick(bool left, bool right)
    {
        if (left) MouseMgr.isLeftClick = false;
        if (right) MouseMgr.isRightClick = false;
    }

    // The gamepad assigned to this menu's player (falls back to pad 0 for keyboard players),
    // used when capturing controller combos.
    private GamePadState GetPlayerGamePad()
    {
        var idx = player.inputProfile?.gamepadIdx ?? -1;
        if (idx < 0) idx = 0;
        var gps = GlobalInputMgr.gps;
        return gps != null && idx < gps.Length ? gps[idx] : default;
    }

    // Reset an option to its default. Keybinds restore their default combo (and re-enable);
    // config-backed options restore the config entry's default. Live/runtime values and action
    // rows have no resettable default and are left unchanged.
    private void ResetOption(DevConfigEntry config)
    {
        if (config.IsKeybind)
        {
            config.Keybind.ResetToDefault();
            return;
        }

        if (!config.HasDefault) return;
        config.BoxedValue = config.DefaultValue;
        SaS2DevTools.Instance.Config.Save();
        _colorCompIndex = -1;
    }

    // Enter keybind capture mode. Inputs held right now (e.g. the Accept key/button) are ignored
    // until released; the combo commits only once all capture inputs are released.
    private void BeginRebind(DevConfigEntry config)
    {
        _rebindingConfig = config;
        _switchHeld = true;
        _rebindCapture = new Keybind.Capture(GlobalInputMgr.ks, GetPlayerGamePad());
        PlayAccept();
    }

    // Drive the capture each frame; commit on release. Escape cancels.
    private void HandleRebindCapture()
    {
        var ks = GlobalInputMgr.ks;
        if (ks.IsKeyDown(Keys.Escape))
        {
            EndRebind();
            PlayCancel();
            return;
        }

        if (_rebindCapture.Poll(ks, GetPlayerGamePad(), _rebindingConfig.Keybind))
        {
            _rebindingConfig.Keybind.Save();
            EndRebind();
            PlayAccept();
        }
    }

    private void EndRebind()
    {
        _rebindingConfig = null;
        _rebindCapture = null;
    }

    private new void PlaySelect() => AccessTools.Method(typeof(LevelBase), "PlaySelect")?.Invoke(this, null);
    private new void PlayAccept() => AccessTools.Method(typeof(LevelBase), "PlayAccept")?.Invoke(this, null);
    private new void PlayCancel() => AccessTools.Method(typeof(LevelBase), "PlayCancel")?.Invoke(this, null);
    private new bool CanInput() => (bool)AccessTools.Method(typeof(LevelBase), "CanInput")?.Invoke(this, null)!;

    // Self-initialization: build the config list from SaS2DevTools.Instance
    private List<DevConfigEntry> BuildDevConfigList()
    {
        var list = new List<DevConfigEntry>();
        var devTools = SaS2DevTools.Instance;
        if (devTools == null) return list;

        var cheats = devTools.GetCheats(_currentPlayerId);
        var global = devTools.Global;
        if (cheats == null || global == null) return list;

        string cat;
        var order = 0;
        // TOGGLES
        AddBool(list, cat = "Toggles", "Godmode", () => cheats.Godmode.Value, v => cheats.Godmode.Value = v,
            order: order += 1, defaultValue: cheats.Godmode.DefaultValue,
            description: cheats.Godmode.Description.Description);
        AddBool(list, cat, "Invulnerable", () => cheats.Invulnerable.Value, v => cheats.Invulnerable.Value = v,
            order: order += 1, defaultValue: cheats.Invulnerable.DefaultValue,
            description: cheats.Invulnerable.Description.Description);
        AddBool(list, cat, "Infinite Stamina", () => cheats.InfStamina.Value, v => cheats.InfStamina.Value = v,
            order: order += 1, defaultValue: cheats.InfStamina.DefaultValue,
            description: cheats.InfStamina.Description.Description);
        AddBool(list, cat, "Infinite Poise", () => cheats.InfPoise.Value, v => cheats.InfPoise.Value = v,
            order: order += 1, defaultValue: cheats.InfPoise.DefaultValue,
            description: cheats.InfPoise.Description.Description);
        AddBool(list, cat, "Unstaggerable", () => cheats.Unstaggerable.Value, v => cheats.Unstaggerable.Value = v,
            order: order += 1, defaultValue: cheats.Unstaggerable.DefaultValue,
            description: cheats.Unstaggerable.Description.Description);
        AddBool(list, cat, "One Hit Kill", () => cheats.OneHitKill.Value, v => cheats.OneHitKill.Value = v,
            order: order += 1, defaultValue: cheats.OneHitKill.DefaultValue,
            description: cheats.OneHitKill.Description.Description);
        AddBool(list, cat, "Infinite Jumps", () => cheats.InfJumps.Value, v => cheats.InfJumps.Value = v,
            order: order += 1, defaultValue: cheats.InfJumps.DefaultValue,
            description: cheats.InfJumps.Description.Description);
        AddBool(list, cat, "Play Jump Sound", () => cheats.PlayJumpSnd.Value, v => cheats.PlayJumpSnd.Value = v,
            order: order += 1, defaultValue: cheats.PlayJumpSnd.DefaultValue,
            description: cheats.PlayJumpSnd.Description.Description);
        AddBool(list, cat, "Increase Jump Amount", () => cheats.IncreaseJumps.Value, v => cheats.IncreaseJumps.Value = v,
            order: order += 1, defaultValue: cheats.IncreaseJumps.DefaultValue,
            description: cheats.IncreaseJumps.Description.Description);
        AddInt(list, cat, "Extra Jump Amount", () => cheats.ExtraJumps.Value, v => cheats.ExtraJumps.Value = v,
            order: order += 1, defaultValue: cheats.ExtraJumps.DefaultValue,
            description: cheats.ExtraJumps.Description.Description);
        AddBool(list, cat, "No Fall Damage", () => cheats.NoFallDmg.Value, v => cheats.NoFallDmg.Value = v,
            order: order += 1, defaultValue: cheats.NoFallDmg.DefaultValue,
            description: cheats.NoFallDmg.Description.Description);
        AddBool(list, cat, "NoClip", () => cheats.NoClip.Value, v => cheats.NoClip.Value = v, order: order += 1,
            defaultValue: cheats.NoClip.DefaultValue, description: cheats.NoClip.Description.Description);
        AddFloat(list, cat, "NoClipSpeed", () => cheats.NoClipSpeed.Value, v => cheats.NoClipSpeed.Value = v,
            order: order += 1, defaultValue: cheats.NoClipSpeed.DefaultValue,
            description: cheats.NoClipSpeed.Description.Description);

        // STATS & ACTIONS (live values / actions - no resettable default)
        AddLong(list, cat = "Stats and Actions", "Silver", () => player.stats.silver, v => player.stats.silver = v,
            order: order += 1, description: "Silver held by this player.");
        AddLong(list, cat, "XP", () => player.stats.xp, v => player.stats.xp = v, order: order += 1,
            description: "Experience points of this player.");
        AddAction(list, cat, "Teleport to Mage", TeleportToMageArena, order += 1,
            "Teleports this player to the first living mage on the map.");
        AddAction(list, cat, "Refill Health/Stam", () =>
        {
            var c = (Character)AccessTools.Method(typeof(Player), "GetCharacter").Invoke(player, null);
            if (c == null) return;
            c.hp = 9999f;
            c.stamina = 9999f;
        }, order += 1, "Refills health and stamina of this player to 9999.");
        for (var i = 0; i < cheats.StatBonus.Length; i++)
        {
            var bonus = cheats.StatBonus[i];
            AddInt(list, cat, PlayerCheats.StatNames[i] + " Bonus", () => bonus.Value, v => bonus.Value = v,
                order: order += 1, defaultValue: bonus.DefaultValue, description: bonus.Description.Description);
        }

        // CAMERA (CamSpeed/CamZoom are runtime values - reset via "Save defaults" action instead)
        AddBool(list, cat = "Camera", "Block Input in Freecam", () => global.BlockInputInFreecam.Value,
            v => global.BlockInputInFreecam.Value = v, order: order += 1,
            defaultValue: global.BlockInputInFreecam.DefaultValue,
            description: global.BlockInputInFreecam.Description.Description);
        AddFloat(list, cat, "Camera Speed (pixels/tick)", () => global.CamSpeed, v => global.CamSpeed = v,
            order: order += 1,
            description: "Free-cam panning speed in pixels per tick. Saved as the startup default by the action below.");
        AddFloat(list, cat, "Camera Zoom", () => global.CamZoom, v => global.CamZoom = v, order: order += 1,
            description: "Free-cam zoom level. Saved as the startup default by the action below.");
        AddFloat(list, cat, "Camera Zoom Multiplier (Non-freecam)", () => global.CamZoomNonFreecam.Value,
            v => global.CamZoomNonFreecam.Value = v, order: order += 1,
            defaultValue: global.CamZoomNonFreecam.DefaultValue,
            description: "Camera zoom multiplier used outside free-cam (100% = default).", isPercent: true);
        AddAction(list, cat, "Save current speed/zoom as defaults", global.SaveDefaults, order += 1,
            "Stores the current camera speed and zoom as the values restored on the next launch.");

        // VISIBILITY
        AddBool(list, cat = "Visibility", "Show HUD", () => global.ShowHud.Value, v => global.ShowHud.Value = v,
            order: order += 1, defaultValue: global.ShowHud.DefaultValue,
            description: global.ShowHud.Description.Description);
        AddBool(list, cat, "Show Debug HUD", () => global.ShowDebugHud.Value, v => global.ShowDebugHud.Value = v,
            order: order += 1, defaultValue: global.ShowDebugHud.DefaultValue,
            description: global.ShowDebugHud.Description.Description);
        AddBool(list, cat, "Show Player", () => global.ShowPlayer.Value, v => global.ShowPlayer.Value = v,
            order: order += 1, defaultValue: global.ShowPlayer.DefaultValue,
            description: global.ShowPlayer.Description.Description);

        AddBool(list, cat, "Show Bosses", () => global.ShowBosses.Value, v => global.ShowBosses.Value = v,
            order: order += 1, defaultValue: global.ShowBosses.DefaultValue,
            description: global.ShowBosses.Description.Description);

        AddBool(list, cat, "Show Pickups", () => global.ShowPickups.Value, v => global.ShowPickups.Value = v,
            order: order += 1, defaultValue: global.ShowPickups.DefaultValue,
            description: global.ShowPickups.Description.Description);
        AddBool(list, cat, "Show Smashables", () => global.ShowSmashables.Value, v => global.ShowSmashables.Value = v,
            order: order += 1, defaultValue: global.ShowSmashables.DefaultValue,
            description: global.ShowSmashables.Description.Description);
        AddBool(list, cat, "Show Map Entities", () => global.ShowMapEntities.Value,
            v => global.ShowMapEntities.Value = v, order: order += 1, defaultValue: global.ShowMapEntities.DefaultValue,
            description: global.ShowMapEntities.Description.Description);
        AddBool(list, cat, "Show FPS", () => global.ShowFps.Value, v => global.ShowFps.Value = v,
            order: order += 1, defaultValue: global.ShowFps.DefaultValue,
            description: global.ShowFps.Description.Description);
        AddBool(list, cat, "Monster Info", () => global.MonsterInfo.Value, v => global.MonsterInfo.Value = v,
            order: order += 1, defaultValue: global.MonsterInfo.DefaultValue,
            description: global.MonsterInfo.Description.Description);

        // Per-monster visibility toggles
        for (var i = 0; i < GlobalSettings.MonsterTypeLabels.Length; i++)
        {
            var label = GlobalSettings.MonsterTypeLabels[i];
            var idx = i;
            AddBool(list, cat, $"Show {label}",
                () => global.ShowMonsterType[idx].Value,
                v => global.ShowMonsterType[idx].Value = v, order: order += 1,
                defaultValue: global.ShowMonsterType[idx].DefaultValue,
                description: global.ShowMonsterType[idx].Description.Description);
        }

        // KEYBINDS (keyboard only; controller binds remain fixed)
        AddKeybind(list, cat = "Keybinds", "Toggle Freecam", global.FreecamBind, order += 1,
            global.FreecamBind.Config.Description.Description);
        AddKeybind(list, cat, "Toggle Dev Menu", global.MenuBind, order += 1,
            global.MenuBind.Config.Description.Description);
        AddKeybind(list, cat, "Toggle HUD", global.ToggleHudBind, order += 1,
            global.ToggleHudBind.Config.Description.Description);
        AddKeybind(list, cat, "Zoom Out (non-freecam)", global.ZoomOutBind, order += 1,
            global.ZoomOutBind.Config.Description.Description);
        AddKeybind(list, cat, "Zoom In (non-freecam)", global.ZoomInBind, order += 1,
            global.ZoomInBind.Config.Description.Description);

        // MENU (the menu's own navigation and appearance options)
        AddBool(list, cat = "Navigation", "Wrap Around When Going Down", () => SaS2DevTools.WrapDown.Value,
            v => SaS2DevTools.WrapDown.Value = v, order: order += 1, defaultValue: SaS2DevTools.WrapDown.DefaultValue,
            description: SaS2DevTools.WrapDown.Description.Description);
        AddBool(list, cat, "Wrap Around When Going Up", () => SaS2DevTools.WrapUp.Value,
            v => SaS2DevTools.WrapUp.Value = v, order: order += 1, defaultValue: SaS2DevTools.WrapUp.DefaultValue,
            description: SaS2DevTools.WrapUp.Description.Description);
        AddBool(list, cat, "Remember Last Position", () => SaS2DevTools.RememberLastPosition.Value,
            v => SaS2DevTools.RememberLastPosition.Value = v, order: order += 1,
            defaultValue: SaS2DevTools.RememberLastPosition.DefaultValue,
            description: SaS2DevTools.RememberLastPosition.Description.Description);
        AddKeybind(list, cat, "Switch Tab", global.SwitchTabBind, order += 1,
            global.SwitchTabBind.Config.Description.Description);
        // Rounded so many steps do not add up to a value slightly next to the shown one.
        AddFloat(list, cat = "Appearance", "Menu Width", () => SaS2DevTools.MenuWidth.Value,
            v => SaS2DevTools.MenuWidth.Value = (float)Math.Round(v, 2), order: order += 1,
            defaultValue: SaS2DevTools.MenuWidth.DefaultValue,
            description: SaS2DevTools.MenuWidth.Description.Description);
        AddFloat(list, cat, "Menu Height", () => SaS2DevTools.MenuHeight.Value,
            v => SaS2DevTools.MenuHeight.Value = (float)Math.Round(v, 2), order: order += 1,
            defaultValue: SaS2DevTools.MenuHeight.DefaultValue,
            description: SaS2DevTools.MenuHeight.Description.Description);

        return list;
    }

    private static void AddBool(List<DevConfigEntry> list, string mod, string name, Func<bool> getter, Action<bool> setter, int order = 0, object defaultValue = null, string description = null)
    {
        list.Add(new DevConfigEntry(mod, name, typeof(bool), getter, setter, order, defaultValue, description));
    }

    private static void AddInt(List<DevConfigEntry> list, string mod, string name, Func<int> getter, Action<int> setter, int order = 0, object defaultValue = null, string description = null)
    {
        list.Add(new DevConfigEntry(mod, name, typeof(int), getter, setter, order, defaultValue, description));
    }

    private static void AddFloat(List<DevConfigEntry> list, string mod, string name, Func<float> getter, Action<float> setter, int order = 0, object defaultValue = null, string description = null, bool isPercent = false)
    {
        list.Add(new DevConfigEntry(mod, name, typeof(float), getter, setter, order, defaultValue, description, isPercent));
    }

    private static void AddLong(List<DevConfigEntry> list, string mod, string name, Func<long> getter, Action<long> setter, int order = 0, object defaultValue = null, string description = null)
    {
        list.Add(new DevConfigEntry(mod, name, typeof(long), getter, setter, order, defaultValue, description));
    }

    private static void AddAction(List<DevConfigEntry> list, string mod, string name, Action action, int order = 0, string description = null)
    {
        list.Add(new DevConfigEntry(mod, name, typeof(void), null, null, action, order, null, null, description));
    }

    private static void AddKeybind(List<DevConfigEntry> list, string mod, string name, Keybind keybind, int order = 0, string description = null)
    {
        list.Add(new DevConfigEntry(mod, name, typeof(void), null, null, null, order, keybind, null, description));
    }

    private void TeleportToMageArena()
    {
        var session = GameSessionMgr.gameSession;
        if (session?.mageMgr == null) return;
        var character = (Character)AccessTools.Method(typeof(Player), "GetCharacter").Invoke(player, null);
        if (character is not { exists: true }) return;
        var mageArray = (Mage[])AccessTools.Field(typeof(MageMgr), "mage").GetValue(session.mageMgr);
        foreach (var m in mageArray)
        {
            if (!m.exists || m.charIdx < 0) continue;
            var mageChar = CharMgr.character[m.charIdx];
            character.loc = mageChar.loc;
            if (character.warp == null) return;
            character.warp.active = true;
            character.warp.warpDest = mageChar.loc;
            return;
        }
    }

    // Internal equivalent of RegisteredConfig
    private class DevConfigEntry(
        string mod,
        string name,
        Type type,
        Func<object> getter,
        Action<object> setter,
        Action action = null,
        int order = 0,
        Keybind keybind = null,
        object defaultValue = null,
        string description = null,
        bool isPercent = false)
    {
        public readonly string ModName = mod;
        public readonly string DisplayName = name;
        public readonly int Order = order;
        public readonly Type SettingType = type;
        public readonly string[] AcceptableValues = null;

        /// What this setting does, shown under the control tips while the row is selected.
        public readonly string Description = description;

        /// When true and the type is float, the value is shown as a percentage (1.0 = 100%).
        public readonly bool IsPercent = isPercent;

        /// Non-null when this row is a rebindable key/button combo (see Keybind).
        public readonly Keybind Keybind = keybind;
        public bool IsKeybind => Keybind != null;

        public bool IsAction => action != null;

        /// The value restored by a reset (null when this option has no resettable default).
        public readonly object DefaultValue = defaultValue;
        public bool HasDefault => DefaultValue != null;

        public DevConfigEntry(string mod, string name, Type type, Func<bool> getter, Action<bool> setter,
                int order = 0, object defaultValue = null, string description = null)
            : this(mod, name, type, () => getter(), v => setter((bool)v), null, order, null, defaultValue, description) { }

        public DevConfigEntry(string mod, string name, Type type, Func<int> getter, Action<int> setter,
                int order = 0, object defaultValue = null, string description = null)
            : this(mod, name, type, () => getter(), v => setter((int)v), null, order, null, defaultValue, description) { }

        public DevConfigEntry(string mod, string name, Type type, Func<float> getter, Action<float> setter,
                int order = 0, object defaultValue = null, string description = null, bool isPercent = false)
            : this(mod, name, type, () => getter(), v => setter((float)v), null, order, null, defaultValue, description,
                isPercent) { }

        public DevConfigEntry(string mod, string name, Type type, Func<long> getter, Action<long> setter,
                int order = 0, object defaultValue = null, string description = null)
            : this(mod, name, type, () => getter(), v => setter((long)v), null, order, null, defaultValue, description) { }

        public object BoxedValue
        {
            get => action != null ? null : getter();
            set
            {
                if (action == null && setter != null) setter(value);
            }
        }

        public bool BoolValue
        {
            get => (bool)getter();
            set => setter(value);
        }

        public long LongValue
        {
            get => (long)getter();
            set => setter(value);
        }

        public int IntValue
        {
            get => (int)getter();
            set => setter(value);
        }

        public float FloatValue
        {
            get => (float)getter();
            set => setter(value);
        }

        public string StringValue
        {
            get => (string)getter();
            set => setter(value);
        }

        public void InvokeAction() => action?.Invoke();
    }
}

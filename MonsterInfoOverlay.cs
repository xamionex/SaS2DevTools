using System;
using System.Text;
using Bestiary.monsters;
using Common;
using HarmonyLib;
using Menumancer.hud;
using ProjectMage;
using ProjectMage.character;
using ProjectMage.player;
using Color = Common.Color;

namespace SaS2DevTools;

/// Health bars with numbers over players and monsters. The game has no such view of its own.
internal static class MonsterInfoOverlay
{
    private const int MonsterType = 1;
    private const float BarWidth = 110f;
    private const float BarHeight = 7f;
    private static readonly StringBuilder Label = new();

    private static readonly Func<PlayerStats, bool, float> PlayerMaxHp =
        AccessTools.MethodDelegate<Func<PlayerStats, bool, float>>(AccessTools.Method(typeof(PlayerStats), "GetMaxHP"));

    /// Call inside an open alpha sprite batch.
    public static void Draw(Func<Character, bool> visible)
    {
        var characters = CharMgr.character;
        if (characters == null) return;

        var viewport = Game1.Instance.GraphicsDevice.Viewport;
        var scale = viewport.Height / 1080f;

        foreach (var c in characters)
        {
            if (c is not { exists: true } || c.monsterIdx < 0 || c.hp <= 0f || !visible(c)) continue;

            var mDef = MonsterCatalog.monsterDef[c.monsterIdx];
            var isPlayer = c.playerIdx >= 0;
            if (!isPlayer && mDef.type != MonsterType) continue;

            var head = ScrollManager.GetScreenLoc(c.loc, 0);
            head.Y -= mDef.boxHeight * ScrollManager.cannedDepth[0] + 20f * scale;
            if (head.X < 0f || head.X > viewport.Width || head.Y < 0f || head.Y > viewport.Height) continue;

            var max = isPlayer ? PlayerMaxHp(c.GetPlayer().stats, true) : c.stats.GetMaxHP();
            if (max <= 0f) continue;

            var width = BarWidth * scale;
            var bar = new Rectangle((int)(head.X - width / 2f), (int)head.Y, (int)width, (int)(BarHeight * scale));
            SpriteTools.sprite.Draw(Game1.nullTex, bar, new Color(0f, 0f, 0f, 0.7f));
            bar.Width = (int)(width * MathHelper.Clamp(c.hp / max, 0f, 1f));
            SpriteTools.sprite.Draw(Game1.nullTex, bar,
                isPlayer ? new Color(0.3f, 0.8f, 0.4f, 1f) : new Color(0.85f, 0.25f, 0.2f, 1f));

            Label.Clear();
            Label.Append((int)Math.Ceiling(c.hp)).Append(" / ").Append((int)Math.Ceiling(max));
            Text.DrawText(Label, new Vector2(head.X, head.Y - 22f * scale), Color.White, 0.35f * scale, 1);
        }
    }
}

using System.Numerics;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Host;

namespace Nue.Unified;

internal static class TimelightMapMarkers
{
    private static readonly Vector4 SquadInk = new(.92f, .78f, .48f, 1);
    private static readonly Vector4 HostileInk = new(1, .30f, .29f, 1);
    private static readonly Vector4 TraderInk = new(.27f, .88f, .66f, 1);
    private static readonly Vector4 HurtInk = new(1, .50f, .22f, 1);

    internal static void Draw(object? player, List<UiControl> controls, UiRect map, UiRect clip, float extent)
    {
        if (player is null || AccessTools.Property(player.GetType(), "Session").GetValue(player) is not WorldSession session) return;
        var characters = session.CurrentSnapshot.Characters;
        float worldPerPixel = 2 * extent / map.Width;
        bool local = worldPerPixel < 90;
        var routeInk = SquadInk with { W = .72f };
        int routeBudget = 160, markerBudget = 100, serial = 0;
        var labels = new List<UiRect>();
        Vector2 Project(Vector3 point) => new(
            map.X + (point.X + extent) / (2 * extent) * map.Width,
            map.Y + (point.Z + extent) / (2 * extent) * map.Height);
        bool Visible(Vector2 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) &&
            p.X >= clip.X && p.X <= clip.X + clip.Width && p.Y >= clip.Y && p.Y <= clip.Y + clip.Height;

        foreach (var character in characters)
        {
            if (routeBudget <= 0) break;
            if (!character.IsPlayer || !character.Selected || character.Body is { Dead: true } ||
                character.Path is not { Count: > 0 } path) continue;
            var previous = Project(character.Position);
            foreach (var waypoint in path)
            {
                var next = Project(waypoint);
                float distance = Vector2.Distance(previous, next);
                if (float.IsFinite(distance) && distance > 0)
                {
                    int steps = (int)Math.Clamp(MathF.Ceiling(distance / 9), 1, 140);
                    for (int i = 1; i <= steps && routeBudget > 0; i++)
                    {
                        var point = Vector2.Lerp(previous, next, i / (float)steps);
                        if (!Visible(point)) continue;
                        Add("", new(point.X - 1, point.Y - 1, 2, 2), routeInk);
                        routeBudget--;
                    }
                }
                previous = next;
                if (routeBudget <= 0) break;
            }
        }

        // Selected units and active threats get first choice of uncluttered label positions.
        foreach (var character in characters.OrderByDescending(c => c.IsPlayer && c.Selected)
            .ThenByDescending(c => c.IsPlayer).ThenByDescending(c => c.Attacking))
        {
            if (markerBudget <= 0) break;
            if (character.Body is { Dead: true }) continue;
            bool hostile = character.HostileToPlayer;
            bool trader = local && !hostile && character.IsTrader && character.Path is { Count: > 0 };
            if (!character.IsPlayer && (!local || !hostile && !trader)) continue;
            var point = Project(character.Position);
            if (!Visible(point)) continue;
            markerBudget--;

            var ink = character.IsPlayer ? SquadInk : hostile ? HostileInk : TraderInk;
            bool hurt = character.IsPlayer && character.HealthParts.Any(
                part => part.Maximum > 0 && part.Flesh - part.Stun < part.Maximum * .65f);
            if (hurt) Add("○", new(point.X - 10, point.Y - 10, 20, 20), HurtInk, 19);
            Add(trader ? "◇" : "●", new(point.X - 6, point.Y - 6, 12, 12), ink, 11);
            if (!(character.IsPlayer || hostile && character.Attacking || trader) ||
                string.IsNullOrWhiteSpace(character.Name)) continue;
            string text = character.Name;
            if (text.Length > 28) text = text[..27] + "…";
            float width = Math.Min(176, Math.Max(28, 8 + text.Length * 7));
            var caption = new UiRect(Math.Clamp(point.X + 8, clip.X, Math.Max(clip.X, clip.X + clip.Width - width)),
                Math.Clamp(point.Y - 8, clip.Y, Math.Max(clip.Y, clip.Y + clip.Height - 16)), width, 16);
            if (labels.Any(other =>
                caption.X < other.X + other.Width && caption.X + caption.Width > other.X &&
                caption.Y < other.Y + other.Height && caption.Y + caption.Height > other.Y)) continue;
            labels.Add(caption);
            Add(text, caption, ink, 11, new(.07f, .06f, .05f, .88f));
        }

        void Add(string caption, UiRect bounds, Vector4 ink, int font = 0, Vector4 background = default)
        {
            bool text = caption.Length != 0;
            var style = new Dictionary<string, string>();
            if (text)
            {
                style["FontName"] = "Kenshi_StandardFont_Small";
                style["FontPixels"] = font.ToString(System.Globalization.CultureInfo.InvariantCulture);
                style["TextAlign"] = "Center VCenter";
            }
            controls.Add(new("NueMapMarker-" + serial++, text ? "TextBox" : "Widget", bounds, caption,
                "", "", true, style, text ? background : ink, TextColour: text ? ink : default,
                Pickable: false, Clip: clip));
        }
    }
}

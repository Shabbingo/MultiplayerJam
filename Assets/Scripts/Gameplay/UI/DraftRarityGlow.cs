using Gameplay.Leaderboard;
using Unity.MP_FPS.Cards;
using UnityEngine;
using UnityEngine.UIElements;

namespace Unity.MP_FPS.UI
{
    internal sealed class DraftRarityGlow : VisualElement
    {
        private CardRarity _rarity;

        public CardRarity Rarity
        {
            get => _rarity;
            set
            {
                if (_rarity == value) return;
                _rarity = value;
                MarkDirtyRepaint();
            }
        }

        public DraftRarityGlow()
        {
            pickingMode = PickingMode.Ignore;
            AddToClassList("draft-rarity-glow");
            generateVisualContent += Draw;
            schedule.Execute(() =>
            {
                if (_rarity == CardRarity.Rare && LeaderboardManager.ClientInstance?.IsDrafting == true)
                    MarkDirtyRepaint();
            }).Every(110);
        }

        private void Draw(MeshGenerationContext context)
        {
            float w = contentRect.width;
            float h = contentRect.height;
            if (w < 18f || h < 18f) return;

            var painter = context.painter2D;
            var color = HeldCardStatText.GetRarityAccent(_rarity);
            if (_rarity == CardRarity.Epic)
            {
                StrokeRim(painter, w, h, color, 11f, 0.09f);
                StrokeRim(painter, w, h, color, 7f, 0.17f);
                StrokeRim(painter, w, h, Color.Lerp(color, Color.white, 0.28f), 2f, 1f);
            }
            else if (_rarity == CardRarity.Rare)
            {
                StrokeRim(painter, w, h, color, 6f, 0.17f);
                StrokeRim(painter, w, h, color, 1.5f, 0.95f);
                int phase = Mathf.FloorToInt(Time.unscaledTime * 9f);
                float first = 0.22f + 0.56f * Mathf.PerlinNoise(phase * 0.38f, w);
                float second = 0.22f + 0.56f * Mathf.PerlinNoise(phase * 0.42f, h);
                DrawZap(painter, new Vector2(1f, h * first), Vector2.left, color, phase);
                DrawZap(painter, new Vector2(w - 1f, h * second), Vector2.right, color, phase + 2);
            }
            else
            {
                StrokeRim(painter, w, h, color, 1f, 0.75f);
            }
        }

        private static void StrokeRim(Painter2D p, float w, float h, Color color,
            float width, float alpha)
        {
            color.a = alpha;
            p.strokeColor = color;
            p.lineWidth = width;
            const float Radius = 8f;
            p.BeginPath();
            p.MoveTo(new Vector2(Radius, 1f));
            p.ArcTo(new Vector2(w - 1f, 1f), new Vector2(w - 1f, h - 1f), Radius);
            p.ArcTo(new Vector2(w - 1f, h - 1f), new Vector2(1f, h - 1f), Radius);
            p.ArcTo(new Vector2(1f, h - 1f), new Vector2(1f, 1f), Radius);
            p.ArcTo(new Vector2(1f, 1f), new Vector2(Radius, 1f), Radius);
            p.ClosePath();
            p.Stroke();
        }

        private static void DrawZap(Painter2D p, Vector2 origin, Vector2 outward,
            Color glow, int phase)
        {
            float flip = (phase & 1) == 0 ? 1f : -1f;
            float length = 6f + 3f * Mathf.PerlinNoise(phase * 0.52f, 3f);
            Vector2 bend = origin + outward * 4f + Vector2.up * (3f * flip);
            Vector2 kink = origin + outward * 3f + Vector2.down * (2f * flip);
            Vector2 tip = origin + outward * length + Vector2.up * (4f * flip);
            p.strokeColor = new Color(glow.r, glow.g, glow.b, 0.25f);
            p.lineWidth = 4f;
            TraceZap(p, origin, bend, kink, tip);
            p.strokeColor = Color.Lerp(glow, Color.white, 0.55f);
            p.lineWidth = 1.2f;
            TraceZap(p, origin, bend, kink, tip);
        }

        private static void TraceZap(Painter2D p, Vector2 origin, Vector2 bend, Vector2 kink, Vector2 tip)
        {
            p.BeginPath();
            p.MoveTo(origin);
            p.LineTo(bend);
            p.LineTo(kink);
            p.LineTo(tip);
            p.Stroke();
        }
    }
}

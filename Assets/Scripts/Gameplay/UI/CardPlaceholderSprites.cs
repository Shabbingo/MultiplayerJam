using System.Collections.Generic;
using Unity.MP_FPS.Cards;
using UnityEngine;

namespace Unity.MP_FPS.UI
{
    internal static class CardPlaceholderSprites
    {
        private const int Size = 96;
        private const int GridStep = 8;
        private const int GridMargin = 12;
        private static readonly Dictionary<int, Sprite> Sprites = new();
        private static readonly int[] ApprovedRuneCardIds =
        {
            36, 41, 25, 12, 34, 1, 14, 16,
            15, 29, 18, 7, 4, 9, 37, 32,
            35, 30, 5, 20, 21, 33, 38, 22,
            10, 27, 24, 26, 8, 23, 13, 3,
            19, 6, 39, 28, 17, 31, 11
        };
        private static Texture2D _approvedRunes;

        public static Sprite Resolve(CardModifierDefinition card)
        {
            if (card.Icon != null)
                return card.Icon;
            if (Sprites.TryGetValue(card.CardId, out var sprite))
                return sprite;

            int cell = System.Array.IndexOf(ApprovedRuneCardIds, card.CardId);
            if (cell >= 0)
            {
                if (_approvedRunes == null)
                    _approvedRunes = Resources.Load<Texture2D>("UI/ApprovedCardRunes");
                if (_approvedRunes != null)
                {
                    float width = _approvedRunes.width / 8f;
                    float height = _approvedRunes.height / 5f;
                    var bounds = new Rect((cell % 8) * width, (4 - cell / 8) * height, width, height);
                    sprite = Sprite.Create(_approvedRunes, bounds, new Vector2(0.5f, 0.5f),
                        128f, 0, SpriteMeshType.FullRect);
                    sprite.name = $"{card.DisplayName} rune";
                    sprite.hideFlags = HideFlags.DontSave;
                    Sprites.Add(card.CardId, sprite);
                    return sprite;
                }
            }

            var (strokes, color) = GetDesign(card.CardId);
            var field = new float[Size * Size];
            for (int i = 0; i < field.Length; i++)
                field[i] = float.NegativeInfinity;
            foreach (string stroke in strokes.Split(' '))
            {
                if (stroke[0] == '!')
                {
                    FillShape(field, stroke);
                    continue;
                }

                bool closed = Point(stroke, 0) == Point(stroke, stroke.Length - 2);
                for (int i = 2; i < stroke.Length; i += 2)
                    DrawStroke(field, Point(stroke, i - 2), Point(stroke, i),
                        !closed && i == 2, !closed && i == stroke.Length - 2);
            }

            var pixels = new Color32[field.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                float depth = field[i];
                float body = Mathf.Clamp01(depth + 0.5f);
                float halo = Mathf.Clamp01(1f + depth / 6f);
                float core = Mathf.Clamp01(depth / 4f) * 0.58f;
                Color light = Color.Lerp(color, Color.white, core);
                light.a = Mathf.Max(body, halo * halo * 0.26f);
                pixels[i] = light;
            }

            var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false)
            {
                name = $"{card.DisplayName} placeholder texture",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            sprite = Sprite.Create(texture, new Rect(0, 0, Size, Size),
                new Vector2(0.5f, 0.5f), Size, 0, SpriteMeshType.FullRect);
            sprite.name = $"{card.DisplayName} placeholder";
            sprite.hideFlags = HideFlags.DontSave;
            Sprites.Add(card.CardId, sprite);
            return sprite;
        }

        private static Vector2 Point(string path, int index) => new(
            GridMargin + (path[index] - '0') * GridStep,
            GridMargin + (9 - (path[index + 1] - '0')) * GridStep);

        private static void DrawStroke(float[] field, Vector2 start, Vector2 end,
            bool taperStart, bool taperEnd)
        {
            Vector2 line = end - start;
            float lengthSquared = line.sqrMagnitude;
            const float Padding = 11f;
            int left = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(start.x, end.x) - Padding));
            int right = Mathf.Min(Size - 1, Mathf.CeilToInt(Mathf.Max(start.x, end.x) + Padding));
            int bottom = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(start.y, end.y) - Padding));
            int top = Mathf.Min(Size - 1, Mathf.CeilToInt(Mathf.Max(start.y, end.y) + Padding));
            for (int y = bottom; y <= top; y++)
            for (int x = left; x <= right; x++)
            {
                var position = new Vector2(x, y);
                float along = lengthSquared > 0f
                    ? Mathf.Clamp01(Vector2.Dot(position - start, line) / lengthSquared) : 0f;
                float distance = Vector2.Distance(position, start + line * along);
                float taper = Mathf.Min(taperStart ? Mathf.Clamp01(along * 2.8f) : 1f,
                    taperEnd ? Mathf.Clamp01((1f - along) * 2.8f) : 1f);
                float radius = Mathf.Lerp(0.8f, 4.1f, taper);
                int index = y * Size + x;
                field[index] = Mathf.Max(field[index], radius - distance);
            }
        }

        private static void FillShape(float[] field, string path)
        {
            var vertices = new Vector2[(path.Length - 1) / 2];
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = Point(path, 1 + i * 2);

            for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                var point = new Vector2(x, y);
                float nearestSquared = float.PositiveInfinity;
                bool inside = false;
                for (int i = 0, previous = vertices.Length - 1; i < vertices.Length; previous = i++)
                {
                    Vector2 a = vertices[previous];
                    Vector2 b = vertices[i];
                    Vector2 edge = b - a;
                    if (edge.sqrMagnitude <= 0f)
                        continue;
                    if ((a.y > y) != (b.y > y) && x < a.x + (y - a.y) * edge.x / edge.y)
                        inside = !inside;
                    float along = Mathf.Clamp01(Vector2.Dot(point - a, edge) / edge.sqrMagnitude);
                    nearestSquared = Mathf.Min(nearestSquared, (point - a - edge * along).sqrMagnitude);
                }
                int index = y * Size + x;
                float distance = Mathf.Sqrt(nearestSquared);
                field[index] = Mathf.Max(field[index], inside ? distance : -distance);
            }
        }

        private static readonly Color32 Blue = new(76, 210, 255, 255);
        private static readonly Color32 Gold = new(255, 172, 64, 255);
        private static readonly Color32 Mint = new(93, 241, 187, 255);
        private static readonly Color32 Violet = new(185, 111, 255, 255);
        private static readonly Color32 Rose = new(255, 112, 157, 255);

        // Each pair is an x/y point on a 10-by-10 grid. A leading ! fills the shape.
        private static (string Strokes, Color32 Color) GetDesign(int cardId) => cardId switch
        {
            1 => ("1828384572 5262727364 3353637353", Gold), // Bounce
            3 => ("1421517286584714 4454 4455", Mint), // Slow Shield
            4 => ("1421517286584714 3454 4345 7282", Mint), // Extra Reflect
            5 => ("1827466653 536474 315181", Blue), // Homing Projectiles
            6 => ("2241718386714122 435455 5464", Blue), // Slow Target
            7 => ("!453827291827153405463655496458637556855494537243834262326331 !70817261", Gold), // Explosive Payload
            8 => ("143458 3464 3470 3482 3486", Gold), // Scatter Weapon
            9 => ("74213242538485786949392725 162536", Blue), // Faster Reload
            10 => ("172333373717 465161666646 7478 6686", Blue), // More Ammo
            11 => ("1827354565738111 63738171", Blue), // Wire Guided
            12 => ("43246567574837352443 482868", Rose), // Bleed
            13 => ("172334435363738788685648372717 4858", Rose), // Siphon Life Bullets
            14 => ("172733424648381717 58757888 7882", Blue), // Bullet Size
            15 => ("15254564736465452515 3454 3738", Blue), // Bullet Speed
            16 => ("1727271717 3656563636 6181816661", Blue), // Bullet Size/Distance
            17 => ("227262 177767 627262 177757", Violet), // Swap Position
            18 => ("1421517286584714 344454 4246", Mint), // Energy Transfer
            19 => ("1421517286584714 3453544647 6223", Mint), // Burst of Speed Shield
            20 => ("1121818858181111 354555 4347", Mint), // Large Health Capacity
            21 => ("2232727737272222 3454 4246", Mint), // Small Health Capacity
            22 => ("14213345382714 44516375685744", Violet), // Mirror Image
            23 => ("122141526171827857481812 24344757", Rose), // Second Chance
            24 => ("123171828671312612 2644546682", Violet), // Null Field
            25 => ("30283847 50586877 14547354 647364", Gold), // Armour Piercing
            26 => ("!13233282534414 !15253484554616 !17273686574818", Mint), // Rapid Fire
            27 => ("1232425152728386775848171212 344454 4246", Rose), // More Health
            28 => ("223171828671312622 4048 0484 435445", Mint), // Small Target
            29 => ("2635465566463526 443424 446484 444844", Violet), // Conservation of Mass
            30 => ("21414252637578181821 19395979", Gold), // Heavy Footed
            31 => ("163244537287827667584816 3747 5767", Rose), // Tiny Terror
            32 => ("!132241617274645332 !7284867757465575 !675838272634453646", Violet), // Gravity Well
            33 => ("183246537356565818 1737 3747", Gold), // Last Word
            34 => ("172132735484856858382717 434656574743", Rose), // Blood Reload
            35 => ("353245657576685828252535 435363 52617282", Gold), // Grenade Launcher
            36 => ("!042342628394735333 !052647678695765636 !44545545", Violet), // Active Camo
            37 => ("!1243544516353433 !4174947647656463", Gold), // Forward Charge
            38 => ("!4153645446342443 !25162747677665867758381706 !40514231", Blue), // Mega Jump
            39 => ("2253865845 1646 1828", Mint), // Small Dash
            41 => ("124372 4147 1423 627311 354555 4347", Gold), // Airburst
            42 => ("1736567785864717 274767 4445", Blue), // Deployable Bubble
            43 => ("2224767222 23436373 4464", Blue), // Shield Wall
            _ => ("2141828758181221 44374754", Blue)
        };
    }
}

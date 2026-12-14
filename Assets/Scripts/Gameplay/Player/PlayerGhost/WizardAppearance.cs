using System;
using UnityEngine;

namespace Unity.MP_FPS
{
    public enum WizardTrimColor
    {
        Red, Blue, Green, Orange, Pink, Purple
    }

    public enum WizardClothColor
    {
        Brown, Gray, Black, Navy
    }

    [Serializable]
    public struct WizardAppearance
    {
        private static readonly Color32[] s_TrimPalette =
        {
            new(223, 42, 52, 255),
            new(37, 114, 230, 255),
            new(39, 166, 78, 255),
            new(247, 120, 31, 255),
            new(235, 76, 151, 255),
            new(147, 80, 218, 255),
        };

        private static readonly Color32[] s_ClothPalette =
        {
            new(97, 59, 39, 255),
            new(85, 88, 98, 255),
            new(29, 29, 35, 255),
            new(34, 50, 87, 255),
        };

        private static readonly int s_BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int s_Color = Shader.PropertyToID("_Color");
        private static readonly int s_Smoothness = Shader.PropertyToID("_Smoothness");

        [SerializeField] private WizardTrimColor m_Trim;
        [SerializeField] private WizardClothColor m_Cloth;

        public WizardTrimColor Trim => m_Trim;
        public WizardClothColor Cloth => m_Cloth;
        internal Color TrimTint => s_TrimPalette[Mathf.Clamp((int)m_Trim, 0, s_TrimPalette.Length - 1)];

        public WizardAppearance(WizardTrimColor trim, WizardClothColor cloth)
        {
            m_Trim = trim;
            m_Cloth = cloth;
        }

        public static WizardAppearance ForPlayer(int networkId)
        {
            int index = Mathf.Max(1, networkId) - 1;
            int trim = index % s_TrimPalette.Length;
            int cloth = (index % s_ClothPalette.Length + index / s_TrimPalette.Length) % s_ClothPalette.Length;
            return new WizardAppearance((WizardTrimColor)trim, (WizardClothColor)cloth);
        }

        public void ApplyTo(GameObject visualRoot)
        {
            if (!visualRoot)
                return;

            Color trim = TrimTint;
            Color cloth = s_ClothPalette[Mathf.Clamp((int)m_Cloth, 0, s_ClothPalette.Length - 1)];
            var block = new MaterialPropertyBlock();
            foreach (var renderer in visualRoot.GetComponentsInChildren<Renderer>(true))
            {
                var materials = renderer.sharedMaterials;
                for (int slot = 0; slot < materials.Length; slot++)
                {
                    var material = materials[slot];
                    if (!material || !TryGetTint(material.name, trim, cloth, out var tint, out var isGem))
                        continue;

                    renderer.GetPropertyBlock(block, slot);
                    if (material.HasProperty(s_BaseColor))
                        block.SetColor(s_BaseColor, tint);
                    if (material.HasProperty(s_Color))
                        block.SetColor(s_Color, tint);
                    if (isGem && material.HasProperty(s_Smoothness))
                        block.SetFloat(s_Smoothness, 0.94f);
                    renderer.SetPropertyBlock(block, slot);
                    block.Clear();
                }
            }
        }

        private static bool TryGetTint(string materialName, Color trim, Color cloth, out Color tint, out bool isGem)
        {
            // Blender adds suffixes such as ".001" to the first-person materials.
            int suffix = materialName.IndexOf('.');
            if (suffix >= 0)
                materialName = materialName.Substring(0, suffix);

            isGem = false;
            switch (materialName)
            {
                case "Sleaves":
                case "Band":
                    tint = trim;
                    return true;
                case "Robe":
                case "Hat":
                case "UnderShirt":
                    tint = cloth;
                    return true;
                case "BigGem":
                    tint = trim;
                    isGem = true;
                    return true;
                case "LittleGem":
                    tint = Color.Lerp(trim, Color.black, 0.25f);
                    isGem = true;
                    return true;
                default:
                    tint = default;
                    return false;
            }
        }
    }
}

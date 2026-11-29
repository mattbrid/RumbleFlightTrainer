using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace RumbleFlightTrainer;

internal sealed partial class FlightHudView
{
    // The Gym leaderboard's NameCanvas uses this GoodDog Plain TMP font asset.
    private const string LeaderboardFontName = "RUMBLE Text Material";

    private TMP_FontAsset? hudFont;
    private readonly Dictionary<float, Material> hudTextMaterials = new();
    private Material? hudTextBackingMaterial;

    private TextMeshPro CreateHudLabel(Transform parent, string name, Vector2 size, TextAlignmentOptions alignment,
        float fontSize, float outlineWidth, float? smallestOutlineFontSize = null)
    {
        var text = Child(parent, name).AddComponent<TextMeshPro>();
        text.transform.localScale = Vector3.one * 0.024f;
        text.rectTransform.sizeDelta = size;
        text.rectTransform.pivot = new Vector2(0.5f, alignment == TextAlignmentOptions.Top ? 1f : 0.5f);
        hudFont ??= Resources.FindObjectsOfTypeAll<TMP_FontAsset>()
            .FirstOrDefault(font => font.name == LeaderboardFontName) ?? text.font;
        text.font = hudFont;
        text.fontSize = fontSize;
        var fontMaterial = hudFont.material;
        float weight = Mathf.Max(fontMaterial.GetFloat("_WeightNormal"), fontMaterial.GetFloat("_WeightBold")) / 4f;
        float groupFontSize = smallestOutlineFontSize ?? fontSize;
        float shaderWidth = HudTextOutline.ShaderWidth(outlineWidth, fontSize, weight, groupFontSize);
        if (!hudTextMaterials.TryGetValue(shaderWidth, out var material))
        {
            material = CreateHudTextMaterial(fontMaterial, shaderWidth);
            hudTextMaterials.Add(shaderWidth, material);
        }
        text.fontSharedMaterial = material;
        text.alignment = alignment;
        text.richText = false;
        text.text = string.Empty;
        text.color = Color.white;
        text.UpdateMeshPadding();

        var renderer = text.GetComponent<MeshRenderer>();
        ConfigureTextRenderer(renderer, (int)DrawOrder.Text * 2 + 1);
        float backingRadius = HudTextOutline.BackingRadiusMeters(outlineWidth, groupFontSize);
        if (backingRadius > 0f)
            AddTextBacking(text, fontMaterial, backingRadius);
        return text;
    }

    private void AddTextBacking(TextMeshPro text, Material fontMaterial, float radiusMeters)
    {
        if (hudTextBackingMaterial is null)
        {
            // Each offset copy blends onto the same surface. Keep its SDF ramp at the glyph edge
            // so several faint passes through the atlas padding cannot add up to a dark rectangle.
            hudTextBackingMaterial = CreateHudTextMaterial(fontMaterial, 0f);
            hudTextBackingMaterial.SetColor("_FaceColor", Color.black);
            hudTextBackingMaterial.DisableKeyword("OUTLINE_ON");
        }

        // Share TMP's live mesh so text, layout, and visibility follow the face without duplicating layout work.
        var mesh = text.mesh;
        float radius = radiusMeters / text.transform.localScale.x;
        const int samples = 8;
        for (int i = 0; i < samples; i++)
        {
            float angle = i * (2f * Mathf.PI / samples);
            var copy = Child(text.transform, "Text outline backing");
            copy.transform.localPosition = new Vector3(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius, 0f);
            copy.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = copy.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = hudTextBackingMaterial;
            ConfigureTextRenderer(renderer, (int)DrawOrder.Text * 2);
        }
    }

    private static void ConfigureTextRenderer(MeshRenderer renderer, int order)
    {
        renderer.sortingOrder = order;
        renderer.allowOcclusionWhenDynamic = false;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
    }

    private Material CreateHudTextMaterial(Material fontMaterial, float outlineWidth)
    {
        // Use the game's mobile SDF pass for both the face and outline. Its ZTest is configurable.
        var material = new Material(fontMaterial);
        materials.Add(material);
        Shader sdf = Shader.Find("TextMeshPro/Mobile/Distance Field");
        if (sdf != null)
            material.shader = sdf;
        material.SetFloat("unity_GUIZTestMode", (float)CompareFunction.Always);
        material.renderQueue = (int)RenderQueue.Overlay;
        material.SetColor("_FaceColor", Color.white);
        material.SetColor("_OutlineColor", Color.black);
        material.SetFloat("_FaceDilate", outlineWidth);
        material.SetFloat("_OutlineWidth", outlineWidth);
        material.SetFloat("_OutlineSoftness", 0f);
        // Keep the SDF smoothing ramp from reaching the empty glyph padding at small sizes and oblique angles.
        material.SetFloat("_Sharpness", 1f);
        material.SetFloat("_PerspectiveFilter", 0f);
        material.DisableKeyword("UNDERLAY_ON");
        material.DisableKeyword("UNDERLAY_INNER");
        material.EnableKeyword("OUTLINE_ON");
        return material;
    }
}

using System.IO;
using System.Linq;
using EFT.Hideout;
using Il2CppInterop.Runtime;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace HideoutExtensions
{
    /// <summary>
    /// The screens the mod puts over the overview while you move an area or lay out rooms: a see-through screen that keeps
    /// clicks off the game, and a dark band along the top saying what the keys do, in the overview's own font.
    /// </summary>
    internal static class Ui
    {
        public static readonly Color Text = new Color(.85f, .83f, .78f), Panel = new Color(.04f, .04f, .04f, .94f), ButtonColour = new Color(.22f, .21f, .18f, 1);
        private static TMP_FontAsset font;

        /// <summary>The overview's own font (its area icons'), once they're there.</summary>
        public static TMP_FontAsset Font()
        {
            if (font != null) return font;
            AreaIcon icon = Object.FindObjectsOfType<AreaIcon>(true).FirstOrDefault(i => i._currentAreaLevel != null);
            return font = icon != null ? icon._currentAreaLevel.font : null;
        }

        /// <summary>A canvas over the whole screen, scaled as the game's 1920 x 1080 screens are.</summary>
        public static GameObject Overlay(string name, int order)
        {
            var go = new GameObject(name, Il2CppType.Of<RectTransform>());
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = order;
            var scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = .5f;
            go.AddComponent<GraphicRaycaster>();
            // A see-through screen over the game, so its clicks don't select or open anything.
            var screen = new GameObject("Screen", Il2CppType.Of<RectTransform>()).GetComponent<RectTransform>();
            screen.SetParent(go.transform, false);
            screen.anchorMin = Vector2.zero; screen.anchorMax = Vector2.one; screen.offsetMin = screen.offsetMax = Vector2.zero;
            screen.gameObject.AddComponent<Image>().color = new Color(0, 0, 0, .001f);
            return go;
        }

        /// <summary>A rectangle hung from <paramref name="anchor"/> by its top middle.</summary>
        public static RectTransform Rect(Transform parent, string name, Vector2 anchor, Vector2 position, Vector2 size)
        {
            var rect = new GameObject(name, Il2CppType.Of<RectTransform>()).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = anchor; rect.pivot = new Vector2(.5f, 1);
            rect.anchoredPosition = position; rect.sizeDelta = size;
            return rect;
        }

        /// <summary>Text filling its parent.</summary>
        public static TextMeshProUGUI Label(Transform parent, string text, float size, TextAlignmentOptions align = TextAlignmentOptions.Center)
        {
            var rect = new GameObject("Label", Il2CppType.Of<RectTransform>()).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one; rect.offsetMin = rect.offsetMax = Vector2.zero;
            var label = rect.gameObject.AddComponent<TextMeshProUGUI>();
            if (Font() != null) label.font = Font();
            label.fontSize = size; label.alignment = align; label.raycastTarget = false;
            label.color = Text; label.richText = true; label.enableWordWrapping = true;
            label.text = text;
            return label;
        }

        /// <summary>The dark band along the top of the screen, and the text in it.</summary>
        public static TextMeshProUGUI Hint(Transform overlay)
        {
            RectTransform band = Rect(overlay, "Hint backing", new Vector2(.5f, 1), new Vector2(0, -82), new Vector2(1380, 96));
            var shade = band.gameObject.AddComponent<Image>();
            shade.color = new Color(0, 0, 0, .72f); shade.raycastTarget = false;
            RectTransform text = Rect(overlay, "Hint", new Vector2(.5f, 1), new Vector2(0, -88), new Vector2(1340, 86));
            return Label(text, "", 19);
        }

        /// <summary>
        /// A picture from the plugin's folder, or null if it isn't there. With <paramref name="like"/>, drawn at the size that
        /// picture is drawn (as a button's own icon is); otherwise at 100 pixels per unit.
        /// </summary>
        public static Sprite Picture(string file, Sprite like = null)
        {
            string path = Path.Combine(Plugin.Folder, file);
            if (!File.Exists(path)) return null;
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = file };
            if (!ImageConversion.LoadImage(texture, File.ReadAllBytes(path))) return null;
            texture.wrapMode = TextureWrapMode.Clamp;
            float perUnit = like != null && like.rect.width > 0 ? like.pixelsPerUnit * texture.width / like.rect.width : 100;
            return Sprite.Create(texture, new UnityEngine.Rect(0, 0, texture.width, texture.height), new Vector2(.5f, .5f), perUnit);
        }
    }
}

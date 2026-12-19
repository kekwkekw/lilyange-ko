using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using UnityEngine;
using UnityEngine.UI;
using Il2CppTMPro;

namespace LilyMod
{
    // Explicit local request only. No upload and no automatic recurring scene scan.
    internal static class UiInspection
    {
        private static string PathOf(Component component)
        {
            var parts = new List<string>();
            for (var t = component.transform; t != null; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        internal static void PollRequest()
        {
            string request = Path.Combine(LilytransStore.RootDir, "inspect_ui.request");
            if (!File.Exists(request)) return;
            try
            {
                File.Delete(request);
                var rows = new List<object>();
                foreach (var text in UnityEngine.Object.FindObjectsOfType<Text>())
                    if (text != null && text.gameObject.activeInHierarchy && !UiTextPatch.Private(text,text.text))
                        rows.Add(new { kind = "Text", path = PathOf(text), text = text.text,
                            font=text.font?.name,size=text.fontSize,style=(int)text.fontStyle,
                            lines=text.cachedTextGenerator?.lineCount, width=text.rectTransform.rect.width,
                            height=text.rectTransform.rect.height, role=LabelSlots.Get(text)?.Slot.Field.ToString(), route=UiTextPatch.Lookup(text,text.text)?.Route });
                foreach (var text in UnityEngine.Object.FindObjectsOfType<TMP_Text>())
                    if (text != null && text.gameObject.activeInHierarchy && !UiTextPatch.Private(text,text.text))
                        rows.Add(new { kind = "TMP", path = PathOf(text), text = text.text });
                foreach (var image in UnityEngine.Object.FindObjectsOfType<Image>())
                    if (image != null && image.gameObject.activeInHierarchy && image.sprite != null)
                        rows.Add(new { kind = "Image", path = PathOf(image), sprite = image.sprite.name,
                            width = image.sprite.rect.width, height = image.sprite.rect.height,
                            raycastTarget = image.raycastTarget,
                            physicsShapeCount = ImagePatch.PhysicsShapeCount(image.sprite),
                            hitSource = ImagePatch.HitSource(image.sprite).name,
                            hitSourceShapeCount = ImagePatch.PhysicsShapeCount(ImagePatch.HitSource(image.sprite)),
                            buttonShape = image.GetComponent<Il2Cpp.ButtonShape>() != null });
                foreach (var raw in UnityEngine.Object.FindObjectsOfType<RawImage>())
                    if (raw != null && raw.gameObject.activeInHierarchy && raw.texture != null)
                        rows.Add(new { kind = "RawImage", path = PathOf(raw), texture = raw.texture.name,
                            width = raw.texture.width, height = raw.texture.height });
                foreach (var button in UnityEngine.Object.FindObjectsOfType<Button>())
                    if (button != null && button.gameObject.activeInHierarchy)
                        rows.Add(new { kind = "Button", path = PathOf(button), interactable = button.IsInteractable() });
                File.WriteAllText(Path.Combine(LilytransStore.RootDir, "ui_inspection.json"),
                    JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }), System.Text.Encoding.UTF8);
                LilyModCore.Log?.Msg("[LILY-UI] Saved requested local UI inspection.");
            }
            catch (Exception ex) { LilyModCore.Log?.Warning("[LILY-UI] Inspection failed: " + ex.Message); }
        }
    }
}

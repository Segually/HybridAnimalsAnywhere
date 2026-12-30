using UnityEngine;
using UnityEngine.UI;

// Makes the few screens that have no prefab. Sizes and colors match HAModHelper.
public static class CodeUI
{
	private static Font font => WindowControl.Instance.miniwindow_header_L.font;

	public static GameObject CreateObject(string name, GameObject parent)
	{
		GameObject obj = new GameObject(name, typeof(RectTransform));
		obj.layer = 5;
		obj.transform.SetParent(parent.transform, false);
		((RectTransform)obj.transform).sizeDelta = Vector2.zero;
		return obj;
	}

	public static RectTransform Place(GameObject obj, float x, float y, float width, float height)
	{
		RectTransform rect = (RectTransform)obj.transform;
		rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
		rect.sizeDelta = new Vector2(width, height);
		rect.anchoredPosition = new Vector2(x, y);
		return rect;
	}

	private static void Fill(GameObject obj, float margin)
	{
		RectTransform rect = (RectTransform)obj.transform;
		rect.anchorMin = Vector2.zero;
		rect.anchorMax = Vector2.one;
		rect.offsetMin = new Vector2(margin, 0f);
		rect.offsetMax = new Vector2(-margin, 0f);
	}

	public static Text CreateLabel(GameObject parent, string name, string text, TextAnchor alignment, Color color, int size)
	{
		Text label = CreateObject(name, parent).AddComponent<Text>();
		label.font = font;
		label.text = text;
		label.color = color;
		label.supportRichText = false;
		label.alignment = alignment;
		label.fontSize = size;
		label.raycastTarget = false;
		return label;
	}

	public static Button CreateButton(GameObject parent, string name, string text, Image look, Color color)
	{
		GameObject obj = CreateObject(name, parent);
		Image image = obj.AddComponent<Image>();
		image.sprite = look.sprite;
		image.type = look.type;
		image.pixelsPerUnitMultiplier = look.pixelsPerUnitMultiplier;
		Button button = obj.AddComponent<Button>();
		SetColors(button, color);
		Text label = CreateLabel(obj, "Text", text, TextAnchor.MiddleCenter, Color.white, 30);
		label.supportRichText = true;
		Fill(label.gameObject, 0f);
		return button;
	}

	public static void SetColors(Selectable selectable, Color color)
	{
		ColorBlock colors = new ColorBlock();
		colors.colorMultiplier = 1f;
		colors.normalColor = color;
		colors.selectedColor = color;
		colors.highlightedColor = color * 1.2f;
		colors.pressedColor = color * 0.8f;
		colors.disabledColor = Color.clear;
		selectable.colors = colors;
	}

	public static InputField CreateInputField(GameObject parent, string placeholder, int limit)
	{
		GameObject obj = CreateObject(placeholder, parent);
		Image image = obj.AddComponent<Image>();
		image.color = new Color(0f, 0f, 0f, 0.5f);
		InputField field = obj.AddComponent<InputField>();
		field.targetGraphic = image;
		GameObject area = CreateObject("TextArea", obj);
		area.AddComponent<RectMask2D>();
		Fill(area, 10f);
		Text hint = CreateLabel(area, "Placeholder", placeholder, TextAnchor.MiddleLeft, new Color(0.5f, 0.5f, 0.5f, 1f), 26);
		Fill(hint.gameObject, 0f);
		Text text = CreateLabel(area, "Text", "", TextAnchor.MiddleLeft, Color.white, 26);
		Fill(text.gameObject, 0f);
		field.placeholder = hint;
		field.textComponent = text;
		field.characterLimit = limit;
		return field;
	}

	// Returns the object to put the rows in.
	public static RectTransform CreateScroll(GameObject parent, float height, Color track_color, Color handle_color)
	{
		const float visible = 445f;
		GameObject view = CreateObject("List", parent);
		RectTransform view_rect = Place(view, 0f, 0f, 832f, visible);
		view.AddComponent<Image>().color = Color.clear;
		view.AddComponent<RectMask2D>();
		RectTransform content = (RectTransform)CreateObject("Rows", view).transform;
		content.anchorMin = content.anchorMax = content.pivot = new Vector2(0.5f, 1f);
		content.anchoredPosition = Vector2.zero;
		content.sizeDelta = new Vector2(810f, Mathf.Max(height, visible));
		if (height <= visible) return content;

		ScrollRect scroll = view.AddComponent<ScrollRect>();
		scroll.content = content;
		scroll.viewport = view_rect;
		scroll.horizontal = false;
		scroll.scrollSensitivity = 50f;
		scroll.movementType = ScrollRect.MovementType.Clamped;

		GameObject track = CreateObject("Scroll", parent);
		Place(track, 410f, 0f, 14f, visible);
		track.AddComponent<Image>().color = track_color;
		GameObject area = CreateObject("Sliding Area", track);
		RectTransform area_rect = (RectTransform)area.transform;
		area_rect.anchorMin = Vector2.zero;
		area_rect.anchorMax = Vector2.one;
		area_rect.sizeDelta = new Vector2(-20f, -20f);
		GameObject handle = CreateObject("Handle", area);
		Image handle_image = handle.AddComponent<Image>();
		RectTransform handle_rect = (RectTransform)handle.transform;
		handle_rect.sizeDelta = new Vector2(20f, 20f);
		Scrollbar bar = track.AddComponent<Scrollbar>();
		bar.handleRect = handle_rect;
		bar.targetGraphic = handle_image;
		bar.SetDirection(Scrollbar.Direction.BottomToTop, false);
		SetColors(bar, handle_color);
		scroll.verticalScrollbar = bar;
		return content;
	}
}

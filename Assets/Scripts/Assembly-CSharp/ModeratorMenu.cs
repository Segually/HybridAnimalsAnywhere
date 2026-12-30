using System;
using UnityEngine;
using UnityEngine.UI;

// The moderator screens of HAMP servers, opened with the stars on the friends list. The left
// star is for moderators of the friend server, the right one for moderators of this server.
public static class ModeratorMenu
{
	private class Account
	{
		public string name;

		public string display;

		public bool moderator;

		public string ban;

		public bool online;
	}

	private static readonly Color ink = new Color(0.045f, 0.14f, 0.22f);

	private static readonly Color muted = new Color(0.67f, 0.83f, 0.91f);

	private static readonly Color green = new Color(0.24f, 0.68f, 0.4f);

	private static readonly Color blue = new Color(0.04f, 0.49f, 0.59f);

	private static readonly Color red = new Color(0.88f, 0.26f, 0.25f);

	private static GameObject global_star;

	private static GameObject server_star;

	private static GameObject panel;

	private static GameObject friends;

	private static GameObject body;

	private static Button players_tab;

	private static Button reports_tab;

	private static Text result;

	private static bool server_mode;

	private static bool utilities_open;

	private static int request;

	private static int player_page;

	private static int report_page;

	private static int detail_page;

	private static string query = "";

	private static Account selected;

	private static InputField new_code;

	private static bool open => panel != null;

	// ---- Opening and closing ----

	public static void Hide()
	{
		Close();
		if (global_star != null) UnityEngine.Object.Destroy(global_star);
		if (server_star != null) UnityEngine.Object.Destroy(server_star);
		global_star = server_star = null;
	}

	public static void Refresh()
	{
		if (open && !(server_mode ? HampServer.is_server_moderator : HampServer.is_global_moderator)) Close();
		if (!HampServer.is_global_moderator && !HampServer.is_server_moderator)
		{
			Hide();
			return;
		}
		if (FriendServerInterface.Instance == null || FriendServerInterface.Instance.curr_screen != FriendServerInterface.friend_window_screen.friend_list || WindowPrefabsControl.Instance == null) return;
		GameObject screen = WindowPrefabsControl.Instance.GetScreen("FRIENDS-friends_list");
		if (screen == null) return;
		UpdateStar(ref global_star, screen, false, HampServer.is_global_moderator);
		UpdateStar(ref server_star, screen, true, HampServer.is_server_moderator);
	}

	private static void UpdateStar(ref GameObject star, GameObject screen, bool server, bool visible)
	{
		if (star != null && star.transform.parent == screen.transform && visible) return;
		if (star != null) UnityEngine.Object.Destroy(star);
		star = null;
		if (!visible) return;
		Sprite sprite = null;
		GameObject ratings = ResourceControl.Instance.LoadWindowSynchronously("Rating Stars");
		if (ratings == null) return;
		foreach (Image image in ratings.GetComponentsInChildren<Image>(true))
		{
			if (image.sprite != null && image.sprite.name == "rating_star")
			{
				sprite = image.sprite;
				break;
			}
		}
		if (sprite == null) return;
		star = CodeUI.CreateObject("Star", screen);
		CodeUI.Place(star, server ? 432f : -432f, 356f, 80f, 80f);
		Image icon = star.AddComponent<Image>();
		icon.sprite = sprite;
		icon.color = server ? new Color(0.34f, 1f, 0.42f) : new Color(1f, 0.82f, 0.18f);
		star.AddComponent<Button>().onClick.AddListener(() => ShowPanel(server));
	}

	private static void ShowPanel(bool server)
	{
		GameObject star = server ? server_star : global_star;
		if (open || star == null || !(server ? HampServer.is_server_moderator : HampServer.is_global_moderator)) return;
		server_mode = server;
		friends = star.transform.parent.gameObject;
		WindowControl window = WindowControl.Instance;
		window.HideMiniwindowHeaders();
		panel = CodeUI.CreateObject("Moderator", friends.transform.parent.gameObject);
		CodeUI.Place(panel, 0f, 0f, 100f, 100f);
		friends.SetActive(false);

		Image title = CodeUI.CreateObject("Title", panel).AddComponent<Image>();
		title.sprite = window.miniwindow_header_L_bg.sprite;
		title.type = Image.Type.Sliced;
		title.color = window.miniwindow_header_L_bg.color;
		CodeUI.Place(title.gameObject, 0f, 356f, 475f, 112f);
		AddLabel(title.gameObject, server ? "Server Moderator" : "Moderator", 0, 0, 440, 52, TextAnchor.MiddleCenter);
		players_tab = AddButton(panel, "Players", -444, 200, 220, blue, () => ShowPlayers(0));
		reports_tab = AddButton(panel, server ? "Utilities" : "Reports", -444, 112, 220, ink, () =>
		{
			if (server) ShowUtilities();
			else ShowReports(0);
		});
		AddButton(panel, "Friends", -444, -329, 220, blue, Close);
		Image line = CodeUI.CreateObject("Divider", panel).AddComponent<Image>();
		line.color = new Color(0.55f, 0.8f, 1f, 0.3f);
		CodeUI.Place(line.gameObject, -313f, -43f, 2f, 640f);
		ShowPlayers(0);
	}

	private static void Close()
	{
		request++;
		ClearAccount();
		if (panel != null) UnityEngine.Object.Destroy(panel);
		if (friends != null)
		{
			friends.SetActive(true);
			if (WindowControl.Instance != null) WindowControl.Instance.ShowMiniwindowHeaders();
		}
		panel = friends = null;
		server_mode = utilities_open = false;
		result = null;
		query = "";
		player_page = report_page = 0;
	}

	// ---- Parts of a page ----

	private static Button AddButton(GameObject parent, string text, int x, int y, int width, Color color, Action click)
	{
		Image look = ResourceControl.Instance.LoadWindowSynchronously("FRIENDS-register").transform.Find("button/Image").GetComponent<Image>();
		Button button = CodeUI.CreateButton(parent, text, text, look, color);
		CodeUI.Place(button.gameObject, x, y, width, 70f);
		Image face = button.GetComponent<Image>();
		face.type = Image.Type.Sliced;
		face.pixelsPerUnitMultiplier = 4f;
		button.GetComponentInChildren<Text>().fontSize = width < 170 ? 26 : 30;
		int created = Time.frameCount;
		button.onClick.AddListener(() =>
		{
			if (Time.frameCount > created && button.gameObject.activeInHierarchy) click();
		});
		return button;
	}

	private static Text AddLabel(GameObject parent, string text, int x, int y, int width, int size, TextAnchor alignment = TextAnchor.MiddleLeft)
	{
		Text label = CodeUI.CreateLabel(parent, "Label", text, alignment, Color.white, size);
		label.resizeTextForBestFit = true;
		label.resizeTextMinSize = 16;
		label.resizeTextMaxSize = size;
		CodeUI.Place(label.gameObject, x, y, width, size + 20);
		return label;
	}

	private static InputField AddField(string placeholder, int x, int y, int width, int limit)
	{
		InputField field = CodeUI.CreateInputField(body, placeholder, limit);
		CodeUI.Place(field.gameObject, x, y, width, 68f);
		return field;
	}

	private static void NewPage(bool right_tab)
	{
		request++;
		ClearAccount();
		if (body != null)
		{
			body.SetActive(false);
			UnityEngine.Object.Destroy(body);
		}
		utilities_open = server_mode && right_tab;
		body = CodeUI.CreateObject("Content", panel);
		CodeUI.Place(body, 128f, -45f, 838f, 640f);
		CodeUI.SetColors(players_tab, right_tab ? ink : blue);
		CodeUI.SetColors(reports_tab, right_tab ? blue : ink);
		result = AddLabel(body, "", 0, -276, 810, 24, TextAnchor.MiddleCenter);
	}

	private static GameObject AddRow(GameObject list, int index, string title, string subtitle)
	{
		GameObject row = CodeUI.CreateObject("Entry", list);
		RectTransform rect = CodeUI.Place(row, 0f, -52f - 108f * index, 788f, 98f);
		rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
		row.AddComponent<Image>().color = ink;
		AddLabel(row, title, -87, 20, 575, 30);
		AddLabel(row, subtitle, -87, -21, 575, 23).color = muted;
		return row;
	}

	private static void AddPageButtons(int page, bool more, Action<int> change)
	{
		if (page > 0) AddButton(body, "Prev", -325, -276, 170, blue, () => change(page - 1));
		if (more) AddButton(body, "Next", 325, -276, 170, blue, () => change(page + 1));
	}

	public static void Result(string message)
	{
		if (open && result != null) result.text = message;
	}

	public static void ServerResult(string message)
	{
		if (server_mode) Result(message);
	}

	// ---- Messages ----

	private static void SendStaff(HampServer.staff_action action, Action<Packet> write = null)
	{
		if (!HampServer.SendStaff(action, write)) Result("Unavailable.");
	}

	private static void Fetch(byte action, Action<Packet> write)
	{
		Result(HampServer.SendReview(++request, action, write) ? "Loading..." : "Server update required.");
	}

	public static void Receive(Packet incoming, bool server)
	{
		if (!open || server_mode != server || incoming.GetLong() != request) return;
		int action = incoming.GetByte();
		if (action == 3)
		{
			Result(incoming.GetString());
			return;
		}
		if (action == 4 || action == 5)
		{
			string name = incoming.GetString();
			if (selected == null || selected.name != name) return;
			if (action == 4)
			{
				selected.display = incoming.GetString();
				ShowPlayer(selected);
				Result("Display name saved.");
			}
			else ShowNewCode(selected, incoming.GetString());
			return;
		}
		bool more = incoming.GetByte() == 1;
		Result("");
		if (action == 2)
		{
			ShowReportDetail(incoming, more);
			return;
		}
		if (action != 0 && action != 1) return;
		int count = incoming.GetByte();
		if (count == 0) Result(action == 0 ? "No players found." : "No reports.");
		GameObject list = CodeUI.CreateScroll(body, 108f * count, ink, blue).gameObject;
		for (int i = 0; i < count; i++)
		{
			if (action == 0) AddPlayerRow(list, i, incoming);
			else AddReportRow(list, i, incoming);
		}
		if (action == 0) AddPageButtons(player_page, more, ShowPlayers);
		else AddPageButtons(report_page, more, ShowReports);
	}

	// ---- Players ----

	private static void ShowPlayers(int page)
	{
		NewPage(false);
		player_page = page;
		InputField search = AddField("Username or display name", -105, 275, 614, 32);
		search.text = query;
		AddButton(body, "Search", 322, 275, 180, blue, () =>
		{
			query = search.text.Trim();
			ShowPlayers(0);
		});
		if (server_mode)
		{
			int id = ++request;
			SendStaff(HampServer.staff_action.players, packet =>
			{
				packet.PutLong(id);
				packet.PutString(query);
				packet.PutLong(page);
			});
			return;
		}
		Fetch(0, packet =>
		{
			packet.PutString(query);
			packet.PutLong(page);
		});
	}

	private static void AddPlayerRow(GameObject list, int index, Packet incoming)
	{
		Account account = new Account();
		account.name = incoming.GetString();
		account.display = incoming.GetString();
		account.online = incoming.GetByte() == 1;
		account.moderator = incoming.GetByte() == 1;
		if (incoming.GetByte() == 1)
		{
			incoming.GetLong(); // when it was applied
			int seconds = incoming.GetLong();
			bool appealable = incoming.GetByte() == 1;
			string until = seconds < 0 ? "Permanent" : "Until " + DateTime.Now.AddSeconds(seconds).ToString("g");
			account.ban = until + " / " + (appealable ? "Appealable" : "No appeal") + "\n" + incoming.GetString();
		}
		string state = account.ban != null ? "Banned" : account.online ? "Online" : "Offline";
		GameObject row = AddRow(list, index, account.display, account.name + "   /   " + state + (account.moderator ? "   /   Moderator" : ""));
		AddButton(row, "View", 300, 0, 150, blue, () => ShowPlayer(account));
	}

	private static void ClearAccount()
	{
		if (new_code != null) new_code.text = "";
		new_code = null;
		selected = null;
	}

	private static void NewAccountPage(Account account, string title, Action back)
	{
		NewPage(false);
		selected = account;
		AddButton(body, "Back", -325, 275, 170, blue, back);
		AddLabel(body, title, 94, 275, 585, 32);
		AddLabel(body, account.name, 0, 187, 800, 30, TextAnchor.MiddleCenter);
	}

	private static void ShowPlayer(Account account)
	{
		NewAccountPage(account, account.display, () => ShowPlayers(player_page));
		bool self = account.name == PlayerData.Instance.GetGlobalString("username_lower");
		if (server_mode)
		{
			ShowServerPlayer(account, self);
			return;
		}
		if (account.moderator && !self)
		{
			Result("Global moderator");
			return;
		}
		AddLabel(body, "Display name", 0, 123, 780, 23).color = muted;
		InputField display = AddField("Display name", -116, 60, 548, 128);
		display.text = account.display;
		AddButton(body, "Set name", 286, 60, 208, green, () => Fetch(4, packet =>
		{
			packet.PutString(account.name);
			packet.PutString(display.text.Trim());
		})).interactable = HampServer.can_manage_accounts;
		if (account.moderator)
		{
			Result("Global moderator");
			return;
		}
		AddButton(body, "Reset rand_code", 0, -50, 380, blue, () => ConfirmReset(account)).interactable = HampServer.can_manage_accounts;
		AddButton(body, account.ban != null ? "View ban" : "Ban", 0, -165, 380, red, () => ShowBan(account));
	}

	private static void ShowServerPlayer(Account account, bool self)
	{
		if (self)
		{
			Result("You");
			return;
		}
		Action<HampServer.staff_action> send = action => SendStaff(action, packet => packet.PutString(account.name));
		AddButton(body, account.online ? "Teleport to" : "Last position", -196, 70, 360, blue, () => send(HampServer.staff_action.go_to));
		AddButton(body, "Bring here", 196, 70, 360, blue, () => send(HampServer.staff_action.bring)).interactable = account.online && !account.moderator;
		if (account.moderator)
		{
			Result("Server moderator");
			return;
		}
		AddButton(body, "Kick", -196, -44, 360, red, () => send(HampServer.staff_action.kick)).interactable = account.online;
		AddButton(body, account.ban == null ? "Ban" : "View ban", 196, -44, 360, red, () => ShowBan(account));
	}

	private static void ConfirmReset(Account account)
	{
		NewAccountPage(account, "Reset rand_code", () => ShowPlayer(account));
		AddLabel(body, "Reset this player's rand_code?\nThis will sign them out.", 0, 36, 770, 32, TextAnchor.MiddleCenter).rectTransform.sizeDelta = new Vector2(770f, 125f);
		AddButton(body, "Cancel", -175, -130, 300, blue, () => ShowPlayer(account));
		Button reset = null;
		reset = AddButton(body, "Reset", 175, -130, 300, red, () =>
		{
			reset.interactable = false;
			Fetch(5, packet => packet.PutString(account.name));
		});
	}

	private static void ShowNewCode(Account account, string code)
	{
		NewAccountPage(account, "New rand_code", () => ShowPlayer(account));
		InputField field = AddField("rand_code", 0, 65, 785, 32);
		new_code = field;
		field.readOnly = true;
		field.inputType = InputField.InputType.Password;
		field.text = code;
		Button show = null;
		show = AddButton(body, "Show", -175, -65, 300, blue, () =>
		{
			bool reveal = field.inputType == InputField.InputType.Password;
			field.inputType = reveal ? InputField.InputType.Standard : InputField.InputType.Password;
			field.ForceLabelUpdate();
			show.GetComponentInChildren<Text>().text = reveal ? "Hide" : "Show";
		});
		AddButton(body, "Copy", 175, -65, 300, blue, () =>
		{
			GUIUtility.systemCopyBuffer = field.text;
			Result("Copied.");
		});
	}

	private static void ShowBan(Account account)
	{
		NewAccountPage(account, server_mode ? "Server ban" : account.ban == null ? "Ban player" : "Ban details", () => ShowPlayer(account));
		if (account.ban != null)
		{
			AddLabel(body, account.ban, 0, 32, 790, 27, TextAnchor.MiddleCenter).rectTransform.sizeDelta = new Vector2(790f, 218f);
			AddButton(body, "Unban", 0, -162, 260, green, () =>
			{
				if (server_mode) SendStaff(HampServer.staff_action.unban, packet => packet.PutString(account.name));
				else Result(HampServer.UnbanPlayer(account.name) ? "Sent." : "Unavailable.");
			});
			return;
		}
		InputField reason = AddField("Reason", 0, 85, 780, 256);
		InputField duration = AddField("Seconds (-1 = permanent)", -176, -18, 428, 10);
		bool appealable = true;
		Button toggle = null;
		toggle = AddButton(body, "Appealable: Yes", 231, -18, 318, blue, () =>
		{
			appealable = !appealable;
			toggle.GetComponentInChildren<Text>().text = appealable ? "Appealable: Yes" : "Appealable: No";
		});
		AddButton(body, "Ban", 0, -162, 260, red, () =>
		{
			int seconds;
			if (!int.TryParse(duration.text, out seconds) || (seconds != -1 && seconds <= 0))
			{
				Result("Enter seconds or -1.");
				return;
			}
			if (!server_mode)
			{
				Result(HampServer.BanPlayer(account.name, seconds, appealable, reason.text) ? "Sent." : "Enter a reason.");
				return;
			}
			if (string.IsNullOrWhiteSpace(reason.text))
			{
				Result("Enter a reason.");
				return;
			}
			SendStaff(HampServer.staff_action.ban, packet =>
			{
				packet.PutString(account.name);
				packet.PutLong(seconds);
				packet.PutByte((byte)(appealable ? 1 : 0));
				packet.PutString(reason.text.Trim());
			});
		});
	}

	// ---- Reports ----

	private static void ShowReports(int page)
	{
		NewPage(true);
		report_page = page;
		AddLabel(body, "Reports", -100, 275, 605, 32);
		AddButton(body, "Refresh", 320, 275, 180, blue, () => ShowReports(0));
		Fetch(1, packet => packet.PutLong(page));
	}

	private static void AddReportRow(GameObject list, int index, Packet incoming)
	{
		int id = incoming.GetLong();
		string reporter = incoming.GetString();
		string date = incoming.GetString();
		string reviewer = incoming.GetString();
		GameObject row = AddRow(list, index, "#" + id + "   /   " + reporter, date + " UTC   /   " + (reviewer.Length == 0 ? "Open" : "Reviewed by " + reviewer));
		AddButton(row, "View", 300, 0, 150, blue, () => ShowReport(id, 0));
	}

	private static void NewReportPage(int page)
	{
		NewPage(true);
		detail_page = page;
		AddButton(body, "Back", -325, 275, 170, blue, () => ShowReports(report_page));
	}

	private static void ShowReport(int id, int page)
	{
		NewReportPage(page);
		Fetch(2, packet =>
		{
			packet.PutLong(id);
			packet.PutLong(page);
		});
	}

	private static void MarkReport(int id, bool reviewed)
	{
		NewReportPage(0);
		Fetch(3, packet =>
		{
			packet.PutLong(id);
			packet.PutByte((byte)(reviewed ? 1 : 0));
		});
	}

	private static void ShowReportDetail(Packet incoming, bool more)
	{
		int id = incoming.GetLong();
		string reporter = incoming.GetString();
		string date = incoming.GetString();
		bool reviewed = incoming.GetString().Length != 0;
		AddLabel(body, "#" + id + "   /   " + reporter, -12, 291, 410, 28);
		AddLabel(body, date + " UTC", -12, 252, 410, 22).color = muted;
		AddButton(body, reviewed ? "Reopen" : "Reviewed", 302, 275, 216, reviewed ? blue : green, () => MarkReport(id, !reviewed));
		Text text = AddLabel(body, incoming.GetString(), 0, 0, 775, 25, TextAnchor.UpperLeft);
		text.resizeTextForBestFit = false;
		int height = Mathf.CeilToInt(text.preferredHeight) + 20;
		text.transform.SetParent(CodeUI.CreateScroll(body, height, ink, blue), false);
		RectTransform rect = text.rectTransform;
		rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 1f);
		rect.sizeDelta = new Vector2(775f, height);
		rect.anchoredPosition = new Vector2(-6f, -6f);
		AddPageButtons(detail_page, more, page => ShowReport(id, page));
	}

	// ---- Utilities ----

	public static void UpdateTools()
	{
		if (open && utilities_open) ShowUtilities();
	}

	private static void ShowUtilities()
	{
		NewPage(true);
		AddButton(body, "Mod Land Claim", 0, 160, 500, blue, () => SendStaff(HampServer.staff_action.claim));
		AddButton(body, HampServer.bypass_claims ? "Bypass Claims: On" : "Bypass Claims: Off", 0, 48, 500, HampServer.bypass_claims ? green : ink, () => SendStaff(HampServer.staff_action.bypass, packet => packet.PutByte((byte)(HampServer.bypass_claims ? 0 : 1))));
		if (HampServer.server_pvp) return;
		// HAModHelper shows a sword symbol here, but not every platform has a font with it.
		AddButton(body, HampServer.personal_pvp ? "Personal PvP: On" : "Personal PvP: Off", 0, -64, 500, HampServer.personal_pvp ? red : ink, () => SendStaff(HampServer.staff_action.sword, packet => packet.PutByte((byte)(HampServer.personal_pvp ? 0 : 1))));
	}
}

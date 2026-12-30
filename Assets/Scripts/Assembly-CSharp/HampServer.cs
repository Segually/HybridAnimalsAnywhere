using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// Extra features of HAMP servers, the community servers for this game. Follows what
// HAModHelper does. Other servers ignore the hello, and then nothing here is used.
public static class HampServer
{
	public enum staff_action : byte
	{
		players = 1,
		go_to = 2,
		bring = 3,
		kick = 4,
		ban = 5,
		unban = 6,
		claim = 7,
		bypass = 8,
		sword = 9
	}

	private const byte JOIN_CONFIRMED = 0x02;

	private const byte HELLO = 0xE0;

	private const byte CHANNEL = 0xE1;

	private const byte ACCESS_DENIED = 0xE3;

	private const byte MODERATION = 0xE4;

	private const byte REVIEW = 0xE5;

	private const short PROTOCOL = 2;

	// Same format as HAModHelper: build type, version it matches, and what is asking.
	private const string CLIENT_VERSION = "release:0.6.1@HybridAnimalsAnywhere";

	private const string CORE_CHANNEL = "hamp:core";

	private const string TELE_CHANNEL = "hamp:tele";

	private const string STAFF_CHANNEL = "hamp:staff";

	private static bool is_hamp;

	private static bool is_relay;

	private static short server_protocol;

	private static readonly List<string> server_channels = new List<string>();

	private static string pending_kick_reason;

	private static bool claim_requested;

	public static bool is_server_moderator { get; private set; }

	public static bool server_pvp { get; private set; }

	public static bool bypass_claims { get; private set; }

	public static bool personal_pvp { get; private set; }

	private static bool is_hamp_friend_server;

	private static string friend_server_name = "";

	private static string friend_denial;

	private static bool can_review;

	public static bool can_manage_accounts { get; private set; }

	public static bool is_global_moderator { get; private set; }

	private static Connection game_connection => GameServerConnector.Instance.game_server_connection;

	private static Packet BuildHello()
	{
		Packet packet = new Packet();
		packet.PutByte(HELLO);
		packet.PutShort(PROTOCOL);
		packet.PutString(CLIENT_VERSION);
		packet.PutShort((short)0); // number of mods
		return packet;
	}

	// ---- Game server ----

	// Returns true if the message was for us and the game shouldn't read it.
	public static bool ReceiveFromGameServer(Packet incoming)
	{
		byte command = incoming.PeekByte();
		switch (command)
		{
		case JOIN_CONFIRMED:
			ResetSession();
			if (game_connection != null) game_connection.Send(BuildHello(), Connection.priority.SUPER_HIGH);
			return false;
		case HELLO:
			incoming.GetByte();
			OnWelcome(incoming);
			return true;
		case CHANNEL:
			incoming.GetByte();
			OnChannelMessage(incoming);
			return true;
		case ACCESS_DENIED:
			incoming.GetByte();
			pending_kick_reason = ReadBan(incoming, "Game");
			return true;
		}
		return false;
	}

	private static void ResetSession()
	{
		ResetPortals();
		is_server_moderator = server_pvp = bypass_claims = personal_pvp = claim_requested = false;
		ModeratorMenu.Refresh();
		is_hamp = false;
		is_relay = false;
		server_protocol = 0;
		server_channels.Clear();
		pending_kick_reason = null;
	}

	// Shows why the server disconnected us instead of "Lost connection to Host".
	public static void OnGameServerDisconnected()
	{
		string reason = pending_kick_reason;
		ResetSession();
		if (string.IsNullOrEmpty(reason)) return;
		GameServerConnector.Instance.disconnected_string = reason;
		if (SceneManager.GetActiveScene().name != "Game" && PopupControl.Instance != null)
		{
			PopupControl.Instance.ShowMessage(reason, PopupControl.context.message);
			GameServerConnector.Instance.disconnected_string = "";
		}
	}

	private static bool HasChannel(string channel)
	{
		return is_hamp && !is_relay && server_protocol >= 2 && server_channels.Contains(channel);
	}

	private static void OnWelcome(Packet incoming)
	{
		server_protocol = incoming.GetShort();
		incoming.GetString(); // server name
		server_channels.Clear();
		int count = incoming.GetShort();
		for (int i = 0; i < count; i++) server_channels.Add(incoming.GetString());
		is_relay = server_protocol >= 2 && incoming.GetByte() == 1;
		is_hamp = true;
		if (HasChannel(TELE_CHANNEL)) SendToChannel(TELE_CHANNEL, packet => packet.PutByte(2));
		if (HasChannel(STAFF_CHANNEL)) SendToChannel(STAFF_CHANNEL, packet => packet.PutByte(0));
	}

	private static bool SendToChannel(string channel, Action<Packet> write)
	{
		if (!is_hamp || is_relay || game_connection == null) return false;
		Packet packet = new Packet();
		packet.PutByte(CHANNEL);
		packet.PutString(channel);
		write(packet);
		game_connection.Send(packet, Connection.priority.DEFAULT);
		return true;
	}

	private static void OnChannelMessage(Packet incoming)
	{
		string channel = incoming.GetString();
		if (channel == CORE_CHANNEL)
		{
			byte type = incoming.GetByte();
			if (type == 1) pending_kick_reason = incoming.GetString();
			else if (type == 2) pending_kick_reason = "Incompatible mods" + ReadModList(incoming, "Missing") + ReadModList(incoming, "Extra");
		}
		else if (channel == TELE_CHANNEL && HasChannel(TELE_CHANNEL)) OnPortalMessage(incoming);
		else if (channel == STAFF_CHANNEL && HasChannel(STAFF_CHANNEL)) OnStaffMessage(incoming);
	}

	private static string ReadModList(Packet incoming, string label)
	{
		int count = incoming.GetShort();
		if (count <= 0) return "";
		string result = "\n" + label + " (" + count + "):";
		for (int i = 0; i < count; i++)
		{
			string id = incoming.GetString();
			if (id == "") break;
			id = id.Replace('<', '‹').Replace('>', '›');
			int at = id.LastIndexOf('@');
			if (at > 0 && id.Length - at > 9) id = id.Substring(0, at) + " (" + id.Substring(at + 1, 8) + ")";
			result += "\n- " + id;
		}
		return result;
	}

	private static string ReadBan(Packet incoming, string server)
	{
		incoming.GetLong(); // when it was applied
		int seconds = incoming.GetLong();
		bool appealable = incoming.GetByte() == 1;
		string reason = incoming.GetString();
		string expiry = seconds < 0 ? "never expire" : "expire " + DateTime.Now.AddSeconds(seconds).ToString("g");
		return "You're banned from this " + server + " Server.\n\nReason:\n" + reason + "\n\nThis ban will " + expiry + ". You " + (appealable ? "can" : "cannot") + " appeal this ban.";
	}

	// ---- Server moderators ----

	public static bool SendStaff(staff_action action, Action<Packet> write = null)
	{
		if (!is_server_moderator || !HasChannel(STAFF_CHANNEL)) return false;
		bool sent = SendToChannel(STAFF_CHANNEL, packet =>
		{
			packet.PutByte((byte)action);
			if (write != null) write(packet);
		});
		if (action == staff_action.claim) claim_requested = sent;
		return sent;
	}

	private static void OnStaffMessage(Packet incoming)
	{
		switch (incoming.GetByte())
		{
		case 0:
			is_server_moderator = incoming.GetByte() == 1;
			server_pvp = incoming.GetByte() == 1;
			bypass_claims = incoming.GetByte() == 1 && is_server_moderator;
			personal_pvp = incoming.GetByte() == 1 && is_server_moderator && !server_pvp;
			if (!is_server_moderator) claim_requested = false;
			ModeratorMenu.Refresh();
			ModeratorMenu.UpdateTools();
			break;
		case 1:
			if (is_server_moderator) ModeratorMenu.Receive(incoming, true);
			break;
		case 2:
			ModeratorMenu.ServerResult(incoming.GetString());
			break;
		case 3:
			if (!is_server_moderator || !claim_requested) break;
			claim_requested = false;
			if (inventory_ctr.Instance != null) inventory_ctr.Instance.GiveItem("Admin Land Claim", 1, null);
			break;
		}
	}

	// Moderators can build on claimed land, but on HAMP servers only while Bypass Claims is on.
	public static bool ModeratorIgnoresClaims()
	{
		return GameServerConnector.Instance.is_moderator && (!is_server_moderator || bypass_claims);
	}

	public static bool ModeratorOwnsAllClaims()
	{
		return is_server_moderator && bypass_claims;
	}

	// ---- Friend server ----

	public static bool ReceiveFromFriendServer(Packet incoming)
	{
		byte command = incoming.PeekByte();
		switch (command)
		{
		case HELLO:
			incoming.GetByte();
			OnFriendServerWelcome(incoming);
			return true;
		case CHANNEL:
			return true;
		case ACCESS_DENIED:
			incoming.GetByte();
			friend_denial = ReadBan(incoming, "Friend");
			return true;
		case MODERATION:
			incoming.GetByte();
			is_global_moderator = incoming.GetByte() == 1;
			string message = incoming.GetString();
			ModeratorMenu.Refresh();
			if (message.Length != 0) ModeratorMenu.Result(message);
			return true;
		case REVIEW:
			incoming.GetByte();
			if (can_review && is_global_moderator) ModeratorMenu.Receive(incoming, false);
			return true;
		}
		return false;
	}

	public static void OnFriendServerLogin()
	{
		ResetFriendServer();
		FriendServerConnector.Instance.friend_server_connection.Send(BuildHello(), Connection.priority.DEFAULT);
	}

	private static void ResetFriendServer()
	{
		can_manage_accounts = can_review = is_hamp_friend_server = is_global_moderator = false;
		friend_server_name = "";
		friend_denial = null;
		ModeratorMenu.Refresh();
	}

	public static void OnFriendServerDisconnected()
	{
		string message = friend_denial;
		ResetFriendServer();
		if (message != null && PopupControl.Instance != null) PopupControl.Instance.ShowMessage(message, PopupControl.context.message);
	}

	private static void OnFriendServerWelcome(Packet incoming)
	{
		incoming.GetShort(); // protocol
		friend_server_name = incoming.GetString();
		int count = incoming.GetShort();
		bool moderation = false;
		for (int i = 0; i < count; i++)
		{
			string channel = incoming.GetString();
			if (channel == "hamp:moderation") moderation = true;
			else if (channel == "hamp:review") can_review = true;
			else if (channel == "hamp:accounts") can_manage_accounts = true;
		}
		is_hamp_friend_server = true;
		if (moderation) SendModeration(0);
		ShowFriendServerName();
	}

	// Adds the server's name after "Logged in as" on the friends list.
	public static void ShowFriendServerName()
	{
		if (!is_hamp_friend_server || friend_server_name == "") return;
		if (WindowPrefabsControl.Instance == null || WindowPrefabsControl.Instance.GetScreen("FRIENDS-friends_list") == null) return;
		Text label = WindowPrefabsControl.Instance.GetTextLegacy("FRIENDS-friends_list", "my username");
		const string marker = "<color=#cccccc> | Server: </color>";
		if (label != null && !label.text.Contains(marker)) label.text += marker + friend_server_name;
	}

	private static bool SendToFriendServer(byte command, Action<Packet> write)
	{
		Connection connection = FriendServerConnector.Instance.friend_server_connection;
		if (!is_hamp_friend_server || connection == null) return false;
		Packet packet = new Packet();
		packet.PutByte(command);
		write(packet);
		connection.Send(packet, Connection.priority.DEFAULT);
		return true;
	}

	private static bool SendModeration(byte action, Action<Packet> write = null)
	{
		return SendToFriendServer(MODERATION, packet =>
		{
			packet.PutByte(action);
			if (write != null) write(packet);
		});
	}

	public static bool SendReview(int request, byte action, Action<Packet> write)
	{
		return can_review && is_global_moderator && SendToFriendServer(REVIEW, packet =>
		{
			packet.PutLong(request);
			packet.PutByte(action);
			write(packet);
		});
	}

	public static bool BanPlayer(string username, int seconds, bool appealable, string reason)
	{
		if (!is_global_moderator || string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(reason) || reason.Length > 256 || (seconds <= 0 && seconds != -1)) return false;
		return SendModeration(1, packet =>
		{
			packet.PutString(username.Trim().ToLowerInvariant());
			packet.PutLong(seconds);
			packet.PutByte((byte)(appealable ? 1 : 0));
			packet.PutString(reason.Trim());
		});
	}

	public static bool UnbanPlayer(string username)
	{
		return is_global_moderator && !string.IsNullOrWhiteSpace(username) && SendModeration(2, packet => packet.PutString(username.Trim().ToLowerInvariant()));
	}

	// ---- Teleport screen: Mod Portals on the left, Player Portals on the right ----

	private static Connection portals_connection;

	private static bool portals_moderator;

	private static int portals_requested = -1;

	private static int portals_page;

	private static bool portals_more;

	private static GameObject no_portals_label;

	private static GameObject mod_portal_button;

	private static bool mod_portal_on;

	private static bool portals_enabled
	{
		get
		{
			GameServerConnector game = GameServerConnector.Instance;
			return portals_connection != null && game != null && game.FullyInGame() && !game.is_host && game.game_server_connection == portals_connection && is_hamp && !is_relay;
		}
	}

	private static bool portals_open => portals_enabled && WindowControl.Instance != null && WindowControl.Instance.curr_miniwindow == WindowControl.miniwindow_type_t.teleport && CustomTeleporterControl.Instance != null && !CustomTeleporterControl.Instance.save_window_open;

	public static bool mod_portals_tab_open => portals_open && WindowControl.Instance.curr_miniwindow_tab_selected == WindowControl.tab.left;

	private static void ResetPortals()
	{
		portals_connection = null;
		portals_moderator = false;
		portals_page = 0;
		portals_more = false;
		ClearPortals();
	}

	public static void ClearPortals()
	{
		portals_requested = -1;
		if (no_portals_label != null) UnityEngine.Object.Destroy(no_portals_label);
		no_portals_label = null;
		ClearModPortalButton();
	}

	private static void ClearModPortalButton()
	{
		if (mod_portal_button != null) UnityEngine.Object.Destroy(mod_portal_button);
		mod_portal_button = null;
		mod_portal_on = false;
	}

	private static void ShowPortalTabs()
	{
		if (!portals_open) return;
		WindowControl window = WindowControl.Instance;
		CustomTeleporterControl teleporters = CustomTeleporterControl.Instance;
		window.ShowMiniwindowHeaders();
		window.miniwindow_header_L.text = "Mod Portals";
		window.miniwindow_header_R.text = "Player Portals";
		teleporters.tele_search_button.SetActive(!mod_portals_tab_open && !teleporters.in_search_screen);
	}

	public static void OnPlayerPortalsRequested()
	{
		if (!portals_open) return;
		ClearPortals();
		CustomTeleporterControl.Instance.in_search_screen = false;
		ShowPortalTabs();
	}

	public static void OnSearchOpened()
	{
		if (portals_open) ClearPortals();
	}

	public static void OnSearchClosed()
	{
		if (!portals_open) return;
		WindowControl.Instance.VisuallySelectRightMiniwindowTab();
		CustomTeleporterControl.Instance.OnRightMiniwindowTabPressed();
	}

	// Returns false if this server has no mod portals, so the normal teleport list is used.
	public static bool RequestModPortals(int page)
	{
		if (!mod_portals_tab_open || page < 0 || page > short.MaxValue || !HasChannel(TELE_CHANNEL)) return false;
		if (!SendToChannel(TELE_CHANNEL, packet =>
		{
			packet.PutByte(1);
			packet.PutShort((short)page);
		})) return false;
		ClearPortals();
		inventory_ctr inventory = inventory_ctr.Instance;
		CustomTeleporterControl teleporters = CustomTeleporterControl.Instance;
		teleporters.in_search_screen = false;
		ShowPortalTabs();
		inventory.crafting_Tab.SetActive(true);
		inventory.LayOutCraftingTab(inventory_ctr.background_strip_layout.normal);
		inventory.crafting_page_left.SetActive(false);
		inventory.crafting_page_right.SetActive(false);
		teleporters.teleporter_L = teleporters.teleporter_mid = teleporters.teleporter_R = null;
		for (int i = 0; i < 3; i++) inventory.instantiated_crafting_slots[i].gameObject.SetActive(false);
		portals_requested = page;
		return true;
	}

	public static void ChangeModPortalsPage(int dir)
	{
		if (portals_requested < 0 && ((dir == 1 && portals_more) || (dir == -1 && portals_page > 0))) RequestModPortals(portals_page + dir);
	}

	private static void OnPortalMessage(Packet incoming)
	{
		switch (incoming.GetByte())
		{
		case 1:
			int page = incoming.GetShort();
			bool more = incoming.GetByte() != 0;
			int count = incoming.GetByte();
			if (page < 0 || count > 3) return;
			List<OnlineTeleporter> portals = new List<OnlineTeleporter>();
			for (int i = 0; i < count; i++)
			{
				OnlineTeleporter portal = new OnlineTeleporter();
				portal.title = incoming.GetString();
				portal.description = incoming.GetString();
				portal.tele_str = incoming.GetString();
				portal.to_zone = incoming.GetString();
				portal.to_chunkX = incoming.GetShort();
				portal.to_chunkZ = incoming.GetShort();
				portal.to_innerX = incoming.GetShort();
				portal.to_innerZ = incoming.GetShort();
				portal.built_by = incoming.GetString();
				portals.Add(portal);
			}
			ShowModPortals(page, more, portals);
			break;
		case 2:
			bool moderator = incoming.GetByte() == 1;
			int total = incoming.GetShort();
			if (total < 0 || total > 3) return;
			List<string> marked = new List<string>();
			for (int i = 0; i < total; i++) marked.Add(incoming.GetString());
			OnPortalStatus(moderator, marked);
			break;
		}
	}

	private static void ShowModPortals(int page, bool more, List<OnlineTeleporter> portals)
	{
		if (!mod_portals_tab_open || portals_requested != page) return;
		portals_requested = -1;
		portals_page = page;
		portals_more = more;
		inventory_ctr inventory = inventory_ctr.Instance;
		CustomTeleporterControl teleporters = CustomTeleporterControl.Instance;
		inventory.craft_PAGE = page;
		inventory.crafting_page_left.SetActive(page > 0);
		inventory.crafting_page_right.SetActive(more);
		if (portals.Count == 0)
		{
			if (page > 0)
			{
				RequestModPortals(page - 1);
				return;
			}
			Text label = CodeUI.CreateLabel(inventory.crafting_Tab, "NoPortals", "No mod portals.", TextAnchor.MiddleCenter, Color.white, 32);
			CodeUI.Place(label.gameObject, 0f, -55f, 800f, 120f);
			no_portals_label = label.gameObject;
		}
		for (int i = 0; i < portals.Count; i++)
		{
			if (i == 0) teleporters.teleporter_L = portals[i];
			else if (i == 1) teleporters.teleporter_mid = portals[i];
			else teleporters.teleporter_R = portals[i];
			inventory.instantiated_crafting_slots[i].gameObject.SetActive(true);
			teleporters.DrawOnlineTeleporterSlot(i, portals[i]);
		}
	}

	private static void OnPortalStatus(bool moderator, List<string> marked)
	{
		if (game_connection == null) return;
		portals_connection = game_connection;
		portals_moderator = moderator;
		GameServerConnector.Instance.is_moderator = moderator;
		if (!moderator) ClearModPortalButton();
		if (!mod_portals_tab_open || portals_requested >= 0) return;
		CustomTeleporterControl teleporters = CustomTeleporterControl.Instance;
		foreach (OnlineTeleporter portal in new[] { teleporters.teleporter_L, teleporters.teleporter_mid, teleporters.teleporter_R })
		{
			if (portal != null && !marked.Contains(portal.tele_str))
			{
				RequestModPortals(portals_page);
				return;
			}
		}
	}

	// Lets moderators choose if the teleporter they are saving is a mod portal.
	public static void AddModPortalButton(bool on)
	{
		ClearModPortalButton();
		if (!portals_enabled || !portals_moderator) return;
		GameObject screen = WindowPrefabsControl.Instance.GetScreen("Teleport-save");
		if (screen == null) return;
		Image save = screen.transform.Find("SAVE").GetComponent<Image>();
		Button button = CodeUI.CreateButton(screen, "ModPortal", "", save, save.color);
		mod_portal_button = button.gameObject;
		Vector2 position = save.rectTransform.anchoredPosition;
		CodeUI.Place(mod_portal_button, position.x + 370f, position.y, 370f, save.rectTransform.sizeDelta.y);
		Text text = button.GetComponentInChildren<Text>();
		text.font = save.GetComponentInChildren<Text>().font;
		text.fontSize = 37;
		Action<bool> set = value =>
		{
			mod_portal_on = value;
			text.text = value ? "MOD PORTAL: ON" : "MOD PORTAL: OFF";
			CodeUI.SetColors(button, value ? save.color : new Color(0.24f, 0.32f, 0.39f));
		};
		set(on);
		button.onClick.AddListener(() => set(!mod_portal_on));
	}

	public static void OnTeleporterSaved(string zone, int chunkX, int chunkZ, int innerX, int innerZ)
	{
		if (mod_portal_button == null || !portals_enabled || !portals_moderator) return;
		SendToChannel(TELE_CHANNEL, packet =>
		{
			packet.PutByte(3);
			packet.PutString(zone + "," + chunkX + "," + chunkZ + "," + innerX + "," + innerZ);
			packet.PutByte((byte)(mod_portal_on ? 1 : 0));
		});
		ClearModPortalButton();
	}
}

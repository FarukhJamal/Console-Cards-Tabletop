using System;
using System.Collections.Generic;
using ConsoleCards.Application.Authority;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    public sealed partial class FrontEndView
    {
        private const string RevisedLobby = "Pages/Lobby/Board/";
        private const string RevisedRoom = "Pages/Room/Board/";
        private const string BrowserPath = RevisedLobby + "Browser/";
        private const string FilterPath = BrowserPath + "Public/Filter";
        private const string HostContent = "Host/Scroll/Viewport/Content/";
        private const string BrowseRows = BrowserPath + "Public/List/Viewport/Content";
        private static readonly Color LobbyRaised = new Color32(66, 69, 71, 255);
        private static readonly Color LobbySurface = new Color32(41, 46, 47, 255);
        private static readonly Color LobbySelected = new Color32(61, 69, 69, 255);
        private static readonly Color LobbyRow = new Color32(35, 41, 42, 255);

        private readonly List<PublicLobbyRow> publicLobbyRows = new List<PublicLobbyRow>();
        private bool showCreateLobby;
        private string selectedLobby = string.Empty;

        private bool HasRevisedOnline => Find(BrowserPath.TrimEnd('/')) != null;

        private void BindRevisedOnline()
        {
            On(RevisedLobby + "Back", Back);
            On(RevisedRoom + "Back", RoomBack);
            On(RevisedLobby + "Where/Local", LeaveOnlineForLibrary);
            On(RevisedRoom + "Where/Local", LeaveOnlineForLibrary);
            On(RevisedLobby + "Create", () => ShowCreateLobby(true));
            On(RevisedLobby + "Browse", () => ShowCreateLobby(false));
            On(RevisedRoom + "Leave", () => actions?.LeaveRoom?.Invoke());
            On(BrowserPath + "CodePanel/Join", () => JoinCode(FieldText(BrowserPath + "CodePanel/Code")));
            On(BrowserPath + "Public/Footer/Join", JoinSelectedLobby);
            On(BrowserPath + "Public/Refresh", () => actions?.OpenOnline?.Invoke());

            InputField filter = Field(FilterPath);
            if (filter != null)
            {
                filter.onValueChanged.RemoveListener(FilterPublicLobbies);
                filter.onValueChanged.AddListener(FilterPublicLobbies);
            }

            string draft = RevisedLobby + HostContent + "Details/";
            On(draft + "Public", () => SetLobbyPrivacy(false));
            On(draft + "Private", () => SetLobbyPrivacy(true));
            On(draft + "Submit", () => actions?.CreateRoom?.Invoke(FieldText(draft + "Name"), roomPrivate));
            string picker = ServerPickerPath;
            On(picker + "Server", () =>
            {
                Transform regions = Find(picker + "Regions");
                SetActive(picker + "Regions", regions != null && !regions.gameObject.activeSelf);
            });
            for (int i = 0; i < OnlineRegions.Codes.Length; i++)
            {
                string region = OnlineRegions.Codes[i];
                string path = picker + "Regions/Region" + i;
                SetText(path + "/Label", LobbyRegionName(region));
                On(path, () =>
                {
                    SetActive(picker + "Regions", false);
                    actions?.SetOnlineRegion?.Invoke(region);
                });
            }

            string room = RevisedRoom + HostContent;
            On(room + "Details/Copy", CopyRoomCodeBoard);
            if (HasColourPicker)
            {
                for (int i = 0; i < ColourSwatches; i++)
                {
                    int colour = i;
                    On(room + "Players/You/Swatch" + i, () => actions?.PickOnlineColour?.Invoke(colour)); // COLOUR-PICK
                }
            }
            else
            {
                On(room + "Players/You/Swatch0", () => actions?.CycleOnlineColour?.Invoke(-1));
                On(room + "Players/You/Swatch2", () => actions?.CycleOnlineColour?.Invoke(1));
            }
            On(room + "Players/You/Previous", () => actions?.CycleOnlineSeat?.Invoke(-1));
            On(room + "Players/You/Next", () => actions?.CycleOnlineSeat?.Invoke(1));
            On(room + "Game/Choose", OpenRoomGamePicker);
            On(room + "Game/Ready", PressOnlineStart);
        }

        // SERVER-TOP (owner playtest, 2026-12-22: the server could be picked only on the Create tab): the picker sits beside
        // ON THIS COMPUTER / ONLINE (Console Cards > UI > Move Lobby Server Picker To Top), so Join uses it too. A lobby
        // not moved yet keeps it in the Create details.
        private string ServerPickerPath => Find(RevisedLobby + "ServerPicker") != null
            ? RevisedLobby + "ServerPicker/" : RevisedLobby + HostContent + "Details/";

        // N1 (owner playtest, 2026-12-22): the Game menu's Main menu shows the Room screen during an online game, and BACK
        // there left the room. During a game BACK (and Esc) go back to the table; before or after one, as before.
        private bool CanGoBackToTable => page == FrontEndPage.Room && model?.Online != null && model.Online.InRoom
            && model.Online.Started && !model.Online.Loading;

        // COLOUR-PICK (owner, 2026-12-22): "Your colour" lists every colour (Console Cards > UI > Update Room Screen); a
        // colour another player has is dimmed and cannot be pressed. A Room screen not updated yet cycles as before.
        private const int ColourSwatches = 4;
        private const string YouPath = RevisedRoom + HostContent + "Players/You/";
        private bool HasColourPicker => Find(YouPath + "Swatch" + (ColourSwatches - 1)) != null;

        // SERVER-TOP on the Room screen: the room's server beside ON THIS COMPUTER / ONLINE (read-only); its details
        // panel is shorter by that row.
        private bool RoomServerOnTop => Find(RevisedRoom + "ServerPicker") != null;
        private const float RoomServerRow = 56f;

        private void RenderColourPicker(OnlineScreenModel online)
        {
            for (int i = 0; i < ColourSwatches; i++)
            {
                string swatch = YouPath + "Swatch" + i;
                bool shown = i < online.Colours.Length;
                SetActive(swatch, shown);
                if (!shown) continue;
                bool mine = i == online.ColourIndex;
                bool taken = !mine && online.ColourTaken[i];
                SetLobbySwatch(swatch, online.Colours[i], online.ColourNames[i]);
                SetActive(swatch + "/Ring", mine);
                SetActive(swatch + "/Inner", mine);
                TintImage(swatch + "/Inner", online.Colours[i]);
                SetInteractable(swatch, !mine && !taken);
                if (Find(swatch) is Transform part && part.TryGetComponent(out CanvasGroup group)) group.alpha = taken ? 0.3f : 1f;
            }
        }

        private void RoomBack()
        {
            if (CanGoBackToTable) actions?.BackToTable?.Invoke();
            else LeaveOnlineForLibrary();
        }

        private void ShowCreateLobby(bool visible)
        {
            showCreateLobby = visible;
            SetActive(ServerPickerPath + "Regions", false);
            Render();
        }

        private void SetLobbyPrivacy(bool privateLobby)
        {
            roomPrivate = privateLobby;
            Render();
        }

        private void JoinCode(string code)
        {
            if (model?.Online?.Connected == true && !string.IsNullOrWhiteSpace(code))
                actions?.JoinRoom?.Invoke(code.Trim());
        }

        private void JoinSelectedLobby()
        {
            OnlineScreenModel online = model?.Online;
            if (online == null) return;
            foreach (OnlineRoomRow room in online.Rooms)
            {
                if (room.Code != selectedLobby || !room.CanJoin) continue;
                JoinCode(room.Code);
                return;
            }
        }

        private void FilterPublicLobbies(string _)
        {
            if (page == FrontEndPage.Lobby && model?.Online != null)
                RenderPublicLobbies(model.Online);
        }

        private void RenderRevisedOnline(OnlineScreenModel online)
        {
            if (page == FrontEndPage.Room)
            {
                RenderRevisedRoom(online);
                return;
            }

            SetActive(RevisedLobby + "Browser", !showCreateLobby);
            SetActive(RevisedLobby + "Host", showCreateLobby);
            SetInteractable(RevisedLobby + "Leave", false);
            TintImage(RevisedLobby + "Create", showCreateLobby ? LobbyRaised : Color.clear);
            TintImage(RevisedLobby + "Browse", showCreateLobby ? Color.clear : LobbyRaised);
            SetText(RevisedLobby + "Status", online.Status);
            SetActive(RevisedLobby + "Status", !online.Connected || !string.IsNullOrEmpty(online.Status) &&
                !online.Status.StartsWith("Connected", StringComparison.OrdinalIgnoreCase));
            string picker = ServerPickerPath; // SERVER-TOP
            SetText(picker + "Server/Label", LobbyRegionName(online.ServerRegion));
            SetInteractable(picker + "Server", !online.Busy);
            if (!showCreateLobby)
            {
                SetInteractable(BrowserPath + "CodePanel/Join", online.Connected);
                SetInteractable(BrowserPath + "Public/Refresh", !online.Busy);
                RenderPublicLobbies(online);
                return;
            }

            string details = RevisedLobby + HostContent + "Details/";
            InputField name = Field(details + "Name");
            if (name != null && !name.isFocused && string.IsNullOrEmpty(name.text))
                name.SetTextWithoutNotify(online.DefaultRoomTitle);
            SetLobbyVisibility(details, roomPrivate);
            SetInteractable(details + "Submit", online.Connected);
        }

        private void SetLobbyVisibility(string details, bool privateLobby)
        {
            TintLobbyFace(details + "Public", privateLobby ? LobbySurface : LobbySelected);
            TintLobbyFace(details + "Private", privateLobby ? LobbySelected : LobbySurface);
        }

        private void TintLobbyFace(string path, Color fill)
        {
            TintImage(Find(path + "/Fill") != null ? path + "/Fill" : path, fill);
        }

        private void RenderPublicLobbies(OnlineScreenModel online)
        {
            Transform list = Find(BrowseRows);
            Transform template = list?.Find("Row");
            if (template == null) return;

            string filter = FieldText(FilterPath).Trim();
            OnlineRoomRow selection = null;
            OnlineRoomRow first = null;
            int count = 0;
            foreach (OnlineRoomRow room in online.Rooms)
            {
                if (filter.Length != 0 && room.Code.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    room.Title.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (first == null) first = room;
                if (room.Code == selectedLobby) selection = room;
                if (count == publicLobbyRows.Count) publicLobbyRows.Add(CreatePublicLobbyRow(template));
                PublicLobbyRow row = publicLobbyRows[count++];
                row.Code = room.Code;
                row.Button.gameObject.SetActive(true);
                row.Columns[0].text = room.Title;
                row.Columns[1].text = room.Game;
                row.Columns[2].text = room.Capacity > 0 ? $"{room.Players} of {room.Capacity}" : room.Players.ToString();
                row.Columns[3].text = LobbyRegionName(room.Region);
                row.Columns[4].text = room.CanJoin ? "Waiting" : room.Players >= room.Capacity ? "Full" : "Closed";
            }

            selection = selection ?? first;
            selectedLobby = selection?.Code ?? string.Empty;
            for (int i = 0; i < publicLobbyRows.Count; i++)
            {
                PublicLobbyRow row = publicLobbyRows[i];
                row.Button.gameObject.SetActive(i < count);
                if (i < count && row.Button.targetGraphic is Image face)
                    face.color = row.Code == selectedLobby ? LobbySurface : LobbyRow;
            }

            SetActive(BrowserPath + "Public/Empty", count == 0);
            SetText(BrowserPath + "Public/Empty", online.Busy ? "Connecting…" : !online.Connected ? online.Status
                : filter.Length > 0 ? "No matching public lobbies" : "No public lobbies");
            const string footer = BrowserPath + "Public/Footer/";
            SetText(footer + "SelectionTitle", selection?.Title ?? string.Empty);
            SetText(footer + "SelectionGame", selection?.Game ?? string.Empty);
            SetText(footer + "SelectionSeats", selection != null
                ? $"{Mathf.Max(0, selection.Capacity - selection.Players)} seats Available" : string.Empty);
            SetActive(footer + "SelectionGameDot", selection != null);
            SetActive(footer + "SelectionSeatsDot", selection != null);
            SetInteractable(footer + "Join", online.Connected && selection?.CanJoin == true);
        }

        private PublicLobbyRow CreatePublicLobbyRow(Transform template)
        {
            Transform instance = Instantiate(template, template.parent, false);
            var row = new PublicLobbyRow(instance);
            row.Button.onClick.AddListener(() =>
            {
                selectedLobby = row.Code;
                if (model?.Online != null) RenderPublicLobbies(model.Online);
            });
            return row;
        }

        private sealed class PublicLobbyRow
        {
            public readonly Button Button;
            public readonly Text[] Columns = new Text[5];
            public string Code;

            public PublicLobbyRow(Transform root)
            {
                Button = root.GetComponent<Button>();
                for (int i = 0; i < Columns.Length; i++) Columns[i] = root.Find("Column" + i).GetComponent<Text>();
            }
        }

        private void RenderRevisedRoom(OnlineScreenModel online)
        {
            RenderLoadingCard(RevisedRoom, online);
            bool backToTable = CanGoBackToTable && !online.Busy && online.Waiting.Length == 0; // N1
            SetActive(RevisedRoom + "Status", online.Busy || !online.InRoom || online.Waiting.Length > 0 || backToTable);
            SetText(RevisedRoom + "Status", online.Waiting.Length > 0 ? online.Waiting
                : backToTable ? "The game is on: press BACK to return to the table." : online.Status);
            SetInteractable(RevisedRoom + "Leave", online.InRoom);
            SetInteractable(RevisedRoom + "Create", false);
            SetInteractable(RevisedRoom + "Browse", false);
            SetActive(RevisedRoom + "Host", online.InRoom);
            if (!online.InRoom) return;

            string contentPath = RevisedRoom + HostContent;
            string details = contentPath + "Details/";
            InputField name = Field(details + "Name");
            if (name != null)
            {
                name.SetTextWithoutNotify(online.RoomTitle);
                name.readOnly = true;
                name.interactable = false;
            }
            SetLobbyVisibility(details, online.RoomPrivate);
            foreach (string control in new[] { "Public", "Private", "Server" })
                SetInteractable(details + control, false);
            int separator = online.RoomCode.IndexOf('-');
            string region = separator > 0 ? online.RoomCode.Substring(0, separator) : online.ServerRegion;
            string server = RoomServerOnTop ? RevisedRoom + "ServerPicker/" : details; // SERVER-TOP
            SetInteractable(server + "Server", false);
            SetText(server + "Server/Label", LobbyRegionName(region));
            SetText(details + "Code/Label", online.RoomCode);
            SetInteractable(details + "Copy", online.RoomCode.Length > 0);

            string playersPath = contentPath + "Players";
            int members = Mathf.Min(online.Members.Count, OnlineBoardSeats);
            int slots = Mathf.Clamp(Mathf.Max(online.Seats, members + (online.Started ? 0 : 1)), 0, OnlineBoardSeats);
            for (int i = 0; i < OnlineBoardSeats; i++)
            {
                string row = playersPath + "/Seats/Seat" + i;
                SetActive(row, i < slots);
                if (i >= slots) continue;
                bool taken = i < members;
                SetActive(row + "/Open", !taken);
                SetActive(row + "/Dot", taken);
                SetActive(row + "/Name", taken);
                SetActive(row + "/State", taken);
                SetActive(row + "/Host", taken && online.Members[i].IsHost);
                SetActive(row + "/Ping", taken);
                if (!taken) continue;
                OnlineMemberRow member = online.Members[i];
                // N1: the seat's link (optional: Console Cards > Network > Add Ping To Rosters). Bound by the player each
                // refresh, so it follows seat changes, a player leaving and a reconnect.
                if (Find(row + "/Ping") is Transform ping && ping.TryGetComponent(out NetworkPingIndicator seatPing))
                    seatPing.BindTableSeat(member.Player);
                TintImage(row + "/Dot", member.Colour);
                SetText(row + "/Name", member.Name + (member.IsYou ? " (You)" : string.Empty));
                SetText(row + "/State", LobbyTitleCase(member.State));
                if (Find(row + "/Host") is RectTransform badge && texts.TryGetValue(row + "/Name", out Text label))
                {
                    Vector2 at = badge.anchoredPosition;
                    at.x = label.rectTransform.anchoredPosition.x + Mathf.Min(label.preferredWidth, 380f * 4f / 3f) + 14f;
                    badge.anchoredPosition = at;
                }
            }

            float rowsHeight = (slots - 2) * 60f * 4f / 3f;
            float serverRow = RoomServerOnTop ? RoomServerRow : 0f; // SERVER-TOP: the details are shorter by it
            SetRevisedLobbyHeight(contentPath.TrimEnd('/'), 719f * 4f / 3f + rowsHeight - serverRow);
            SetRevisedLobbyHeight(playersPath, 258f * 4f / 3f + rowsHeight);
            SetRevisedLobbyHeight(playersPath + "/Fill", 256f * 4f / 3f + rowsHeight);
            SetRevisedLobbyTop(playersPath + "/You", 197f * 4f / 3f + rowsHeight);
            SetRevisedLobbyTop(contentPath + "Game", 536f * 4f / 3f + rowsHeight - serverRow);

            string you = playersPath + "/You/";
            if (HasColourPicker) RenderColourPicker(online);
            else
            {
                SetLobbySwatch(you + "Swatch0", online.ColourBefore, online.ColourBeforeName);
                SetLobbySwatch(you + "Swatch1", online.Colour, online.ColourName);
                SetLobbySwatch(you + "Swatch2", online.ColourAfter, online.ColourAfterName);
                TintImage(you + "Swatch1/Inner", online.Colour);
            }
            SetText(you + "Seat/Label", online.SeatNumber);
            SetInteractable(you + "Previous", online.CanChangeSeat);
            SetInteractable(you + "Next", online.CanChangeSeat);

            bool chosen = online.GameName.Length > 0 && online.GameName != "NOT CHOSEN YET";
            string game = contentPath + "Game/";
            SetText(game + "Name", chosen ? online.GameName : "NO GAME CHOSEN");
            SetText(game + "Detail", chosen ? online.GameDetail : online.IsHost
                ? "Choose a game before hosting." : "The host chooses the game.");
            SetActive(game + "Choose", online.IsHost);
            SetActive(game + "Ready", !online.IsHost);
            SetInteractable(game + "Ready", online.CanReady);
            SetText(game + "Ready/Label", online.Ready ? "Not ready" : "Ready");
        }

        private static string LobbyTitleCase(string text) => text.Length == 0 ? text
            : text.Substring(0, 1) + text.Substring(1).ToLowerInvariant();

        private static string LobbyRegionName(string code)
        {
            string name = OnlineRegions.NameOf(code);
            if (name == "UAE") return name;
            if (name.Length > 3 && name[2] == ' ' && name.StartsWith("US", StringComparison.Ordinal))
                return "US " + LobbyTitleCase(name.Substring(3));
            if (name.Length > 3 && name[1] == '.')
                return name.Substring(0, 3) + LobbyTitleCase(name.Substring(3));
            return LobbyTitleCase(name);
        }

        private void SetLobbySwatch(string path, Color color, string name)
        {
            TintImage(path + "/Dot", color);
            SetText(path + "/Label", LobbyTitleCase(name));
        }

        private void SetRevisedLobbyHeight(string path, float height)
        {
            if (Find(path) is RectTransform rect && !Mathf.Approximately(rect.sizeDelta.y, height))
                rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
        }

        private void SetRevisedLobbyTop(string path, float top)
        {
            if (Find(path) is RectTransform rect && !Mathf.Approximately(rect.anchoredPosition.y, -top))
                rect.anchoredPosition = new Vector2(rect.anchoredPosition.x, -top);
        }
    }
}

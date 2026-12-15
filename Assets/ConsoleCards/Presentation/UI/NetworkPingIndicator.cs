using ConsoleCards.Application.Authority;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Presentation.Composition;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>
    /// N1 (owner approval 2026-12-12): a reusable, prefab-authored ping chip. All visuals are serialized references set
    /// in the prefab, nothing is built at runtime. Data comes through <see cref="INetworkLinkStatusSource"/>:
    /// <list type="bullet">
    /// <item><see cref="BindLocal"/>: this computer's own link (a guest's to the host; the host's room state);</item>
    /// <item><see cref="BindSeat"/>: one seat's link, for a roster row;</item>
    /// <item><see cref="BindTableSeat"/>: one seat's link from the table's own figures, for a roster row that knows only
    /// its player;</item>
    /// <item><see cref="Show"/>: draw a given status directly (no source), for custom bindings.</item>
    /// </list>
    /// With "Find Table Source" on and nothing bound, it binds itself to the table's local link once online play exists.
    /// It redraws only when the source's version changes; texts are cached, so steady state allocates nothing.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class NetworkPingIndicator : MonoBehaviour
    {
        [Header("Visuals (set in the prefab)")]
        [SerializeField] private Text label;
        [Tooltip("Optional: transport and application round trips, jitter, direct or relayed.")]
        [SerializeField] private Text detailLabel;
        [Tooltip("Optional: tinted by the link quality.")]
        [SerializeField] private Graphic qualityMark;
        [Tooltip("Optional: shown while the newest measurement is stale.")]
        [SerializeField] private GameObject staleMark;
        [Tooltip("Optional: faded out while there is no link to show (offline, not in a room).")]
        [SerializeField] private CanvasGroup visibility;

        [Header("Binding")]
        [SerializeField] private bool findTableSource = true;
        [SerializeField] private bool hideWhenNoLink = true;

        [Header("Colours")]
        [SerializeField] private Color goodColour = new Color(0.35f, 0.8f, 0.4f);
        [SerializeField] private Color fairColour = new Color(0.95f, 0.75f, 0.25f);
        [SerializeField] private Color poorColour = new Color(0.9f, 0.3f, 0.25f);
        [SerializeField] private Color unknownColour = new Color(0.6f, 0.6f, 0.6f);

        [Header("Texts")]
        [SerializeField] private string hostText = "Host";
        [SerializeField] private string noFigureText = "-- ms";
        [Tooltip("Detail line of a seat in the room with no figure (yet): never shown as 0 ms.")]
        [SerializeField] private string unavailableDetailText = "not measured yet";
        [SerializeField] private string unresponsiveText = "No reply";
        [SerializeField] private string disconnectedText = "Disconnected";
        [SerializeField] private string reconnectingText = "Reconnecting";
        [SerializeField] private string resyncingText = "Syncing";
        [SerializeField] private string endedText = "Ended";
        [SerializeField] private string roomOfflineText = "Room offline";

        private const float FindSeconds = 1f;
        private const int CachedMilliseconds = 1000;
        private static readonly string[] MillisecondTexts = new string[CachedMilliseconds];

        private INetworkLinkStatusSource source;
        private PlayerId seat;
        private bool bySeat;
        private bool bound;
        private bool seatFromTable;
        private int shownVersion = int.MinValue;
        private float nextFindAt;

        /// <summary>Shows this computer's own link.</summary>
        public void BindLocal(INetworkLinkStatusSource linkSource)
        {
            seatFromTable = false;
            source = linkSource;
            bySeat = false;
            bound = linkSource != null;
            shownVersion = int.MinValue;
        }

        /// <summary>Shows one seat's link (a roster row).</summary>
        public void BindSeat(INetworkLinkStatusSource linkSource, PlayerId player)
        {
            seatFromTable = false;
            source = linkSource;
            seat = player;
            bySeat = true;
            bound = linkSource != null;
            shownVersion = int.MinValue;
        }

        /// <summary>
        /// Shows one seat's link from the table's own figures (found as "Find Table Source" does), for a roster row. Call
        /// it on every refresh: the same player again keeps what is drawn; a row given another player (seats changed, a
        /// player left) redraws for that player. An empty player in a room shows "unavailable", never 0 ms.
        /// </summary>
        public void BindTableSeat(PlayerId player)
        {
            if (seatFromTable && seat == player) return;
            seatFromTable = true;
            seat = player;
            bySeat = true;
            source = null;
            bound = false;
            shownVersion = int.MinValue;
            nextFindAt = 0f;
        }

        public void Unbind()
        {
            seatFromTable = false;
            source = null;
            bound = false;
            shownVersion = int.MinValue;
            ShowNone();
        }

        private void OnEnable() => shownVersion = int.MinValue;

        private void Update()
        {
            if (!bound && (findTableSource || seatFromTable) && Time.unscaledTime >= nextFindAt)
            {
                nextFindAt = Time.unscaledTime + FindSeconds;
                TabletopComposition table = FindAnyObjectByType<TabletopComposition>();
                INetworkLinkStatusSource tableLinks = table != null ? table.NetworkLinks : null;
                if (tableLinks != null && seatFromTable)
                {
                    source = tableLinks;
                    bound = true;
                    shownVersion = int.MinValue;
                }
                else if (tableLinks != null) BindLocal(tableLinks);
            }

            if (source == null)
            {
                if (shownVersion != int.MinValue + 1)
                {
                    shownVersion = int.MinValue + 1;
                    ShowNone();
                }

                return;
            }

            if (source.Version == shownVersion) return;
            shownVersion = source.Version;
            bool has = bySeat ? source.TryGetLink(seat, out NetworkLinkStatus status) : source.TryGetLocalLink(out status);
            if (has) Show(status);
            else if (bySeat && source.TryGetLocalLink(out _)) ShowUnavailable(); // in a room, no figure for this seat
            else ShowNone();
        }

        /// <summary>Draws one status (also usable with no source bound).</summary>
        public void Show(NetworkLinkStatus status)
        {
            SetVisible(true);
            if (label != null) label.text = MainText(status);
            if (detailLabel != null) detailLabel.text = DetailText(status);
            if (qualityMark != null) qualityMark.color = ColourOf(status);
            if (staleMark != null && staleMark.activeSelf != status.IsStale) staleMark.SetActive(status.IsStale);
        }

        private void ShowUnavailable()
        {
            SetVisible(true);
            if (label != null) label.text = noFigureText;
            if (detailLabel != null) detailLabel.text = unavailableDetailText;
            if (qualityMark != null) qualityMark.color = unknownColour;
            if (staleMark != null && staleMark.activeSelf) staleMark.SetActive(false);
        }

        private void ShowNone()
        {
            if (hideWhenNoLink) SetVisible(false);
            if (label != null) label.text = noFigureText;
            if (detailLabel != null) detailLabel.text = string.Empty;
            if (qualityMark != null) qualityMark.color = unknownColour;
            if (staleMark != null && staleMark.activeSelf) staleMark.SetActive(false);
        }

        private void SetVisible(bool visible)
        {
            if (visibility == null) return;
            visibility.alpha = visible ? 1f : 0f;
            visibility.blocksRaycasts = visible;
        }

        private string MainText(NetworkLinkStatus status)
        {
            switch (status.State)
            {
                case NetworkLinkState.Host: return hostText;
                case NetworkLinkState.RoomOffline: return roomOfflineText;
                case NetworkLinkState.Unresponsive: return unresponsiveText;
                case NetworkLinkState.Disconnected: return disconnectedText;
                case NetworkLinkState.Reconnecting: return reconnectingText;
                case NetworkLinkState.Resyncing: return resyncingText;
                case NetworkLinkState.Ended: return endedText;
                default: return MillisecondsText(status.DisplayRttMs);
            }
        }

        // Built only when it changes (about once a second while shown).
        private static string DetailText(NetworkLinkStatus status)
        {
            if (status.State == NetworkLinkState.Host || status.State == NetworkLinkState.RoomOffline) return string.Empty;
            return $"app {Figure(status.AppRttMs)}, net {Figure(status.TransportRttMs)}, jitter {Figure(status.JitterMs)}"
                + (status.Relayed ? ", relayed" : ", direct") + (status.IsStale ? ", stale" : string.Empty);
        }

        private static string Figure(int milliseconds) => milliseconds < 0 ? "--" : milliseconds + " ms";

        private string MillisecondsText(int milliseconds)
        {
            if (milliseconds < 0) return noFigureText;
            if (milliseconds >= CachedMilliseconds) return "999+ ms";
            return MillisecondTexts[milliseconds] ??= milliseconds + " ms";
        }

        private Color ColourOf(NetworkLinkStatus status)
        {
            if (status.State == NetworkLinkState.Host) return goodColour;
            if (status.State == NetworkLinkState.RoomOffline || status.State == NetworkLinkState.Disconnected
                || status.State == NetworkLinkState.Ended) return poorColour;
            switch (status.Quality)
            {
                case NetworkLinkQuality.Good: return goodColour;
                case NetworkLinkQuality.Fair: return fairColour;
                case NetworkLinkQuality.Poor: return poorColour;
                default: return unknownColour;
            }
        }
    }
}

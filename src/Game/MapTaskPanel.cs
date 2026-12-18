using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using NuclearOption.UIStyleSystem;
using Overwatch.Comms;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Overwatch.Game
{
    [HarmonyPatch(typeof(VirtualMFD), "Start")]
    internal static class MapTaskMfdPatch
    {
        static void Postfix(VirtualMFD __instance) => MapTaskPanel.Attach(__instance);
    }

    [HarmonyPatch(typeof(DynamicMap), "MapControls")]
    internal static class MapTaskInputPatch
    {
        // Block only the pointer region belonging to this page. Native map updates,
        // rendering and all controls outside that region keep their ordinary path.
        static bool Prefix() => !MapTaskPanel.PointerOverPage();
    }

    internal static class MapTaskPanel
    {
        static readonly HashSet<MapTaskPanelView> Views = new HashSet<MapTaskPanelView>();
        static readonly FieldInfo Buttons = AccessTools.Field(typeof(VirtualMFD), "rightButtons");
        static readonly FieldInfo Screens = AccessTools.Field(typeof(VirtualMFD), "rightScreens");
        static float _nextFind;
        static bool _warned;

        internal static void Ensure(Config config)
        {
            if (config == null || !config.Enabled.Value || !config.MapTaskBoardEnabled.Value || Time.unscaledTime < _nextFind) return;
            _nextFind = Time.unscaledTime + 2f;
            if (Views.Count == 0) Attach(Object.FindObjectOfType<VirtualMFD>());
        }

        internal static void Attach(VirtualMFD mfd)
        {
            if (mfd == null || Plugin.Cfg == null || GameManager.gameState == GameState.Editor) return;
            foreach (var view in Views) if (view != null && view.Owner == mfd) return;
            GameObject created = null;
            try
            {
                var buttons = Buttons.GetValue(mfd) as List<Button>;
                var screens = Screens.GetValue(mfd) as List<MFDScreen>;
                if (buttons == null || screens == null || buttons.Count == 0) return;
                MFDScreen prototype = null; foreach (var screen in screens) if (screen != null) { prototype = screen; break; }
                if (prototype == null || !(prototype.transform is RectTransform)) return;
                var present = new bool[buttons.Count]; var occupied = new bool[screens.Count];
                for (int i = 0; i < present.Length; i++) present[i] = buttons[i] != null;
                for (int i = 0; i < occupied.Length; i++) occupied[i] = screens[i] != null;
                int slot = MapTaskBoardPolicy.FreeMfdSlot(present, occupied);
                if (slot < 0) { if (!_warned) { _warned = true; Plugin.Log?.LogWarning("TASK page: no unused native MFD slot; existing map buttons retained."); } return; }
                Button button = buttons[slot];
                var label = button.GetComponentInChildren<TextMeshProUGUI>(true);
                if (label == null) return;
                created = new GameObject("OVERWATCH Task MFD", typeof(RectTransform), typeof(MFDScreen));
                created.layer = prototype.gameObject.layer;
                var rect = (RectTransform)created.transform;
                rect.SetParent(prototype.transform.parent, false);
                CopyRect((RectTransform)prototype.transform, rect);
                var screenNew = created.GetComponent<MFDScreen>();
                screenNew.label = label; screenNew.shortName = "TASK"; screenNew.aircraftOnly = false;
                var selected = NewRect("TASK selected", button.transform);
                Stretch(selected, 3); selected.SetAsFirstSibling();
                var highlight = selected.gameObject.AddComponent<Image>(); highlight.raycastTarget = false;
                highlight.color = new Color(0, .9f, .15f, .22f); highlight.enabled = false;
                screenNew.highlight = highlight;
                var panel = NewRect("Task board", rect); screenNew.displayPanel = panel.gameObject;
                panel.gameObject.SetActive(false);
                var controller = created.AddComponent<MapTaskPanelView>();
                controller.Initialize(mfd, button, screens, slot, screenNew, panel, selected.gameObject, label.text, button.enabled, button.interactable, label.font, prototype.displayPanel == null ? null : prototype.displayPanel.GetComponent<Image>());
                while (screens.Count <= slot) screens.Add(null);
                screens[slot] = screenNew;
                screenNew.Setup(mfd, "TASK");
                bool nativeClick = false;
                for (int i = 0; i < button.onClick.GetPersistentEventCount(); i++) if (button.onClick.GetPersistentTarget(i) == mfd && button.onClick.GetPersistentMethodName(i) == "PressRightButton") nativeClick = true;
                if (!nativeClick) controller.AddButtonListener();
                button.enabled = button.interactable = true;
                screenNew.CloseScreen(new Vector3(Screen.width, 0, 0));
                Views.Add(controller); controller.RefreshVisibility();
                Plugin.Log?.LogInfo("TASK page attached to unused native right MFD slot " + slot + ".");
            }
            catch (Exception error)
            {
                if (created != null) Object.Destroy(created);
                if (!_warned) { _warned = true; Plugin.Log?.LogWarning("TASK page unavailable; native map retained: " + error.GetType().Name); }
            }
        }

        internal static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform)); go.layer = parent.gameObject.layer;
            var rect = (RectTransform)go.transform; rect.SetParent(parent, false); return rect;
        }
        internal static void Stretch(RectTransform rect, float inset = 0)
        { rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one; rect.offsetMin = Vector2.one * inset; rect.offsetMax = -Vector2.one * inset; }
        static void CopyRect(RectTransform from, RectTransform to)
        { to.anchorMin = from.anchorMin; to.anchorMax = from.anchorMax; to.pivot = from.pivot; to.sizeDelta = from.sizeDelta; to.anchoredPosition3D = from.anchoredPosition3D; to.localRotation = from.localRotation; to.localScale = from.localScale; }
        internal static void Remove(MapTaskPanelView view) => Views.Remove(view);
        internal static bool PointerOverPage()
        {
            if (!DynamicMap.mapMaximized) return false;
            foreach (var view in Views) if (view != null && view.PointerInside()) return true;
            return false;
        }
        internal static void Reset()
        {
            var old = new List<MapTaskPanelView>(Views); Views.Clear();
            foreach (var view in old) if (view != null) view.Detach();
            _nextFind = 0; _warned = false;
        }
    }

    internal sealed class MapTaskPanelView : MonoBehaviour
    {
        sealed class RowView { internal Button Button; internal TMP_Text Text; internal MapTaskRow Model; }
        internal VirtualMFD Owner;
        Button _tabButton; List<MFDScreen> _screens; int _slot;
        MFDScreen _screen; RectTransform _panel; GameObject _selection;
        string _oldLabel; bool _oldEnabled, _oldInteractable, _detached, _built, _wasOpen;
        UnityAction _listener; TMP_FontAsset _font; Sprite _nativeFrame;
        Canvas _canvas; Image _background;
        TMP_Text _heading, _summary, _details, _notice, _pageText;
        Button _accept, _focus, _brief, _cancel, _previous, _next;
        readonly List<Button> _filters = new List<Button>();
        readonly List<RowView> _rows = new List<RowView>();
        readonly List<MapTaskRow> _visible = new List<MapTaskRow>();
        MapTaskBoardState _state; MapTaskFilter _filter; string _selected;
        int _page, _perPage = 5, _mission, _aircraft, _screenWidth, _screenHeight;
        float _refreshAt, _messageUntil, _width = 420, _height = 630;
        string _message; Color _green = new Color(.2f, 1, .2f);

        internal void Initialize(VirtualMFD owner, Button button, List<MFDScreen> screens, int slot, MFDScreen screen, RectTransform panel, GameObject selection, string oldLabel, bool enabledBefore, bool interactableBefore, TMP_FontAsset font, Image frame)
        {
            Owner = owner; _tabButton = button; _screens = screens; _slot = slot; _screen = screen; _panel = panel; _selection = selection;
            _oldLabel = oldLabel; _oldEnabled = enabledBefore; _oldInteractable = interactableBefore; _font = font; _nativeFrame = frame?.sprite;
            _canvas = owner.GetComponentInParent<Canvas>();
            ThemeManager.ThemeGroupChanged.AddListener(this, ReadTheme);
            ReadTheme();
        }
        internal void AddButtonListener() { _listener = () => Owner.PressRightButton(_tabButton); _tabButton.onClick.AddListener(_listener); }
        void ReadTheme() { try { _green = ThemeManager.Active.ColorTheme.AllClear; } catch { } _refreshAt = 0; }
        bool Enabled => Plugin.Cfg != null && Plugin.Cfg.Enabled.Value && Plugin.Cfg.MapTaskBoardEnabled.Value;
        bool Open => Enabled && DynamicMap.mapMaximized && _screen != null && _screen.isActive && _panel != null && _panel.gameObject.activeInHierarchy;

        internal void RefreshVisibility()
        {
            if (_tabButton == null) return;
            bool visible = Enabled && DynamicMap.mapMaximized && Owner != null && Owner.gameObject.activeInHierarchy;
            if (_tabButton.gameObject.activeSelf != visible) _tabButton.gameObject.SetActive(visible);
            if (!Enabled && _panel != null && _panel.gameObject.activeSelf) _screen.CloseScreen(new Vector3(Screen.width, 0, 0));
        }
        void Update()
        {
            try
            {
                RefreshVisibility();
                bool open = Open;
                if (!open) { _wasOpen = false; return; }
                if (!_built) Build();
                if (!_wasOpen || _screenWidth != Screen.width || _screenHeight != Screen.height) { Layout(); _refreshAt = 0; }
                _wasOpen = true;
                if (Time.unscaledTime >= _refreshAt) { _refreshAt = Time.unscaledTime + .5f; Refresh(); }
            }
            catch (Exception error)
            {
                Plugin.Log?.LogWarning("TASK page closed after error; native map controls retained: " + error.GetType().Name);
                Detach();
            }
        }

        internal bool PointerInside()
        {
            if (!Enabled || !DynamicMap.mapMaximized) return false;
            Camera camera = _canvas == null || _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
            return _tabButton != null && _tabButton.gameObject.activeInHierarchy && RectTransformUtility.RectangleContainsScreenPoint(_tabButton.transform as RectTransform, Input.mousePosition, camera) ||
                Open && RectTransformUtility.RectangleContainsScreenPoint(_panel, Input.mousePosition, camera);
        }

        TMP_Text Label(string name, float size)
        {
            var rect = MapTaskPanel.NewRect(name, _panel); var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
            if (_font != null) text.font = _font;
            text.fontSize = size; text.color = _green; text.richText = false; text.raycastTarget = false;
            text.enableWordWrapping = true; text.overflowMode = TextOverflowModes.Ellipsis; text.alignment = TextAlignmentOptions.TopLeft;
            return text;
        }
        Button Button(string name, string caption, UnityAction callback)
        {
            var rect = MapTaskPanel.NewRect(name, _panel); var image = rect.gameObject.AddComponent<Image>();
            image.sprite = _tabButton.image?.sprite; image.type = Image.Type.Sliced; image.color = new Color(.04f, .12f, .055f, .95f);
            var button = rect.gameObject.AddComponent<Button>(); button.targetGraphic = image; button.colors = _tabButton.colors; button.transition = Selectable.Transition.ColorTint;
            var outline = rect.gameObject.AddComponent<Outline>(); outline.effectColor = new Color(_green.r, _green.g, _green.b, .45f); outline.effectDistance = new Vector2(1, -1);
            var textRect = MapTaskPanel.NewRect("Label", rect); MapTaskPanel.Stretch(textRect, 5);
            var text = textRect.gameObject.AddComponent<TextMeshProUGUI>(); if (_font != null) text.font = _font;
            text.fontSize = 14; text.color = _green; text.richText = false; text.raycastTarget = false; text.enableWordWrapping = false; text.overflowMode = TextOverflowModes.Ellipsis; text.alignment = TextAlignmentOptions.Center;
            text.text = caption; if (callback != null) button.onClick.AddListener(callback); return button;
        }

        void Build()
        {
            _built = true;
            _background = _panel.gameObject.AddComponent<Image>(); _background.sprite = _nativeFrame; _background.type = Image.Type.Sliced;
            _background.color = new Color(.005f, .025f, .01f, .96f); _background.raycastTarget = true;
            var border = _panel.gameObject.AddComponent<Outline>(); border.effectColor = new Color(_green.r, _green.g, _green.b, .75f); border.effectDistance = new Vector2(1, -1);
            _heading = Label("Heading", 23); _heading.text = "OVERWATCH / TASKING";
            _summary = Label("Summary", 13);
            string[] names = { "ALL", "HELP", "TASKS", "ASSIGNED" };
            for (int i = 0; i < names.Length; i++) { var filter = (MapTaskFilter)i; _filters.Add(Button("Filter " + names[i], names[i], () => { _filter = filter; _page = 0; Refresh(); })); }
            for (int i = 0; i < 7; i++)
            {
                var row = new RowView(); row.Button = Button("Task row " + i, "", () => { if (row.Model == null) return; _selected = row.Model.Key; Refresh(); });
                row.Text = row.Button.GetComponentInChildren<TMP_Text>(); row.Text.alignment = TextAlignmentOptions.Left; row.Text.fontSize = 13; row.Text.enableWordWrapping = true;
                _rows.Add(row);
            }
            _previous = Button("Previous page", "<", () => { if (_page > 0) _page--; Refresh(); });
            _next = Button("Next page", ">", () => { _page++; Refresh(); }); _pageText = Label("Page", 13); _pageText.alignment = TextAlignmentOptions.Center;
            _details = Label("Task details", 14); _notice = Label("Request status", 12);
            _accept = Button("Accept task", "ACCEPT", () => Act(MapTaskBoardPolicy.CanJoin(Selected()) ? MapTaskAction.Join : MapTaskAction.Accept));
            _focus = Button("Locate task", "LOCATE", Focus);
            _brief = Button("Task briefing", "BRIEF", () => Act(MapTaskAction.Brief));
            _cancel = Button("Cancel task", "CANCEL TASK", () => Act(MapTaskAction.Cancel));
            Layout();
        }

        static void Place(RectTransform rect, float x, float y, float width, float height)
        { rect.anchorMin = rect.anchorMax = new Vector2(0, 1); rect.pivot = new Vector2(0, 1); rect.anchoredPosition = new Vector2(x, -y); rect.sizeDelta = new Vector2(width, height); }
        void Layout()
        {
            _screenWidth = Screen.width; _screenHeight = Screen.height;
            var ownerCanvas = Owner.GetComponentInParent<Canvas>(); if (ownerCanvas != null) _canvas = ownerCanvas;
            float scale = Mathf.Max(.01f, Mathf.Abs(transform.lossyScale.x));
            float availableHeight = Mathf.Max(100, (Screen.height - 90) / scale);
            float fit = Mathf.Min(1, Mathf.Min(availableHeight / 500, (Screen.width - 32) / (350 * scale)));
            fit = Mathf.Max(.1f, fit); _panel.localScale = Vector3.one * fit; scale *= fit;
            _height = Mathf.Clamp(availableHeight / fit, 500, 680); _width = Mathf.Clamp(Screen.width / scale * .22f, 350, 440);
            _perPage = Mathf.Clamp(Mathf.FloorToInt((_height - 352) / 46), 3, 7);
            _panel.anchorMin = _panel.anchorMax = _panel.pivot = new Vector2(.5f, .5f); _panel.sizeDelta = new Vector2(_width, _height);
            Camera camera = _canvas == null || _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
            var corners = new Vector3[4]; (_tabButton.transform as RectTransform).GetWorldCorners(corners);
            Vector2 buttonRight = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
            float screenX = buttonRight.x + 14 + _width * scale * .5f;
            if (screenX + _width * scale * .5f > Screen.width - 16) screenX = RectTransformUtility.WorldToScreenPoint(camera, corners[0]).x - 14 - _width * scale * .5f;
            screenX = Mathf.Clamp(screenX, _width * scale * .5f + 12, Screen.width - _width * scale * .5f - 12);
            float screenY = Mathf.Clamp(Screen.height * .52f, _height * scale * .5f + 12, Screen.height - _height * scale * .5f - 12);
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(transform as RectTransform, new Vector2(screenX, screenY), camera, out var local)) _panel.anchoredPosition = local - (transform as RectTransform).rect.center;
            Place(_heading.rectTransform, 13, 12, _width - 26, 30); Place(_summary.rectTransform, 13, 46, _width - 26, 22);
            float tabWidth = (_width - 26 - 15) / 4;
            for (int i = 0; i < _filters.Count; i++) Place(_filters[i].transform as RectTransform, 13 + i * (tabWidth + 5), 75, tabWidth, 28);
            float y = 116;
            for (int i = 0; i < _rows.Count; i++) { Place(_rows[i].Button.transform as RectTransform, 13, y + i * 46, _width - 26, 41); _rows[i].Button.gameObject.SetActive(i < _perPage); }
            y += _perPage * 46;
            Place(_previous.transform as RectTransform, 13, y, 35, 25); Place(_next.transform as RectTransform, _width - 48, y, 35, 25); Place(_pageText.rectTransform, 55, y + 3, _width - 110, 22);
            y += 38; Place(_details.rectTransform, 14, y, _width - 28, 97); y += 103;
            Place(_notice.rectTransform, 14, y, _width - 28, 43);
            float bottom = _height - 49, w = (_width - 36) / 3;
            Place(_accept.transform as RectTransform, 13, bottom, w, 34); Place(_focus.transform as RectTransform, 18 + w, bottom, w, 34); Place(_brief.transform as RectTransform, 23 + w * 2, bottom, w, 34);
            Place(_cancel.transform as RectTransform, 13, bottom, w, 34);
        }

        MapTaskRow Selected()
        { if (_state != null) foreach (var row in _state.Rows) if (row.Key == _selected) return row; return null; }
        string Range(MapTaskRow row)
        {
            if (row.DistanceM == float.MaxValue) return "POSITION AVAILABLE";
            bool imperial = RadioRuntime.RecognitionSnapshot?.Units == UnitsSystem.Imperial;
            return (row.DistanceM / (imperial ? 1852f : 1000f)).ToString("0.0") + (imperial ? " NM" : " KM");
        }
        string Status(MapTaskRow row) => row.OtherOwner ? "ASSIGNED " + (row.OwnerName ?? "OTHER") : row.Assigned ? "YOUR TASK" : row.Awaiting ? "RESERVING" : row.Priority >= 3 ? "EMERGENCY" : row.Priority >= 2 ? "CRITICAL" : row.Priority == 1 ? "URGENT" : "OPEN";
        void Refresh()
        {
            _state = RadioRuntime.ReadMapTasks();
            if (_mission != _state.Mission || _aircraft != _state.Aircraft) { _selected = null; _page = 0; _message = null; _mission = _state.Mission; _aircraft = _state.Aircraft; }
            if (_selected != null && Selected() == null) { _selected = null; _message = "Selected task closed or its contact was lost."; _messageUntil = Time.unscaledTime + 5; }
            _visible.Clear(); foreach (var row in _state.Rows) if (MapTaskBoardPolicy.Matches(row, _filter)) _visible.Add(row);
            int pages = Math.Max(1, (_visible.Count + _perPage - 1) / _perPage); _page = Math.Max(0, Math.Min(_page, pages - 1));
            int help = 0; foreach (var row in _state.Rows) if (MapTaskBoardPolicy.IsAssist(row.Kind)) help++;
            _summary.text = MapTaskBoardPolicy.Clean((_state.Player ?? "UNASSIGNED") + " / " + help + " HELP / " + (_state.Rows.Count - help) + " TASKS", 90);
            for (int i = 0; i < _filters.Count; i++) _filters[i].image.color = (int)_filter == i ? new Color(.09f, .32f, .12f, .95f) : new Color(.025f, .07f, .03f, .95f);
            for (int i = 0; i < _rows.Count; i++)
            {
                var view = _rows[i]; int at = _page * _perPage + i; bool shown = i < _perPage && at < _visible.Count;
                view.Button.gameObject.SetActive(shown); view.Model = shown ? _visible[at] : null;
                if (!shown) continue; var row = view.Model;
                bool assist = MapTaskBoardPolicy.IsAssist(row.Kind);
                view.Text.text = (assist ? "! " : "") + row.Title + "\n" + Status(row) + "  /  " + Range(row);
                view.Text.color = row.OtherOwner ? new Color(.6f, .67f, .6f) : assist ? new Color(1, .72f, .32f) : _green;
                view.Button.image.color = row.Key == _selected ? (assist ? new Color(.32f, .18f, .025f, .98f) : new Color(.08f, .3f, .11f, .97f)) : assist ? new Color(.14f, .075f, .012f, .97f) : new Color(.015f, .055f, .025f, .97f);
            }
            _pageText.text = _visible.Count == 0 ? "NO CURRENT CALLS OR TASKS" : (_page + 1) + " / " + pages + "  (" + _visible.Count + ")";
            _previous.interactable = _page > 0; _next.interactable = _page + 1 < pages;
            var selected = Selected();
            _details.text = selected == null ? "Select a call or task.\nLOCATE centers the map. ACCEPT requests the assignment from Overwatch." : MapTaskBoardPolicy.Clean(selected.Description, 175) + "\n" + Status(selected) + " / " + Range(selected);
            string message = _state.Notice;
            if (_state.RequestPending) message = "REQUEST SENT / WAITING FOR HOST";
            else if (!string.IsNullOrEmpty(_message) && Time.unscaledTime < _messageUntil) message = _message;
            _notice.text = message ?? "Requests and briefings use Command. Native map controls remain available outside this page.";
            bool own = selected != null && selected.Assigned && !selected.OtherOwner;
            _accept.gameObject.SetActive(!own); _cancel.gameObject.SetActive(own);
            foreach(var label in _accept.GetComponentsInChildren<TMP_Text>(true)) label.text = MapTaskBoardPolicy.CanJoin(selected) ? "JOIN TASK" : "ACCEPT";
            _accept.interactable = _state.CanCommand && !_state.RequestPending && (MapTaskBoardPolicy.CanAccept(selected) || MapTaskBoardPolicy.CanJoin(selected));
            _cancel.interactable = _state.CanCommand && own;
            _brief.interactable = _state.CanCommand && !_state.RequestPending && own;
            _focus.interactable = selected != null && selected.HasPosition && MapTaskBoardPolicy.Finite(selected.Position);
        }

        void Act(MapTaskAction action)
        {
            if (_state == null || _selected == null) return;
            var request = new MapTaskRequest { Mission = _state.Mission, Aircraft = _state.Aircraft, Key = _selected, Action = action };
            RadioRuntime.RequestMapTask(request, out _message); _messageUntil = Time.unscaledTime + 7; _refreshAt = 0; Refresh();
        }
        void Focus()
        {
            var state = RadioRuntime.ReadMapTasks(); MapTaskRow selected = null;
            foreach (var row in state.Rows) if (row.Key == _selected) { selected = row; break; }
            var map = SceneSingleton<DynamicMap>.i;
            if (selected == null || !selected.HasPosition || !MapTaskBoardPolicy.Finite(selected.Position) || map == null) { _message = "No current position is available."; _messageUntil = Time.unscaledTime + 5; Refresh(); return; }
            var position=selected.Position;
            if(MapTaskLocateHighlight.Locate(state,selected,out var friendlyPosition))position=friendlyPosition;
            map.SetMapTarget(new GlobalPosition(position.x, position.y, position.z));
        }
        internal void Detach(bool destroy = true)
        {
            if (_detached) return; _detached = true;
            ThemeManager.ThemeGroupChanged.RemoveListener(this);
            if (_screens != null && _slot >= 0 && _slot < _screens.Count && _screens[_slot] == _screen) _screens[_slot] = null;
            if (_tabButton != null) { if (_listener != null) _tabButton.onClick.RemoveListener(_listener); _tabButton.enabled = _oldEnabled; _tabButton.interactable = _oldInteractable; var label = _tabButton.GetComponentInChildren<TMP_Text>(true); if (label != null) label.text = _oldLabel; }
            if (_selection != null) Object.Destroy(_selection);
            MapTaskPanel.Remove(this); if (destroy) Object.Destroy(gameObject);
        }
        void OnDestroy() { if (!_detached) Detach(false); }
    }
}

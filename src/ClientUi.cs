using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace SmelterDwarf
{
    internal static class RpcNames
    {
        public const string RequestState = "SmelterDwarf_RequestState";
        public const string UpdateConfig = "SmelterDwarf_UpdateConfig";
        public const string RunCommand = "SmelterDwarf_RunCommand";
        public const string SyncState = "SmelterDwarf_SyncState";
        public const string Notify = "SmelterDwarf_Notify";
    }

    // Optional client-side graphical UI. Only active on non-dedicated clients that have
    // SmelterDwarf.dll installed; vanilla clients without the mod are never affected.
    internal sealed class ClientUi : MonoBehaviour
    {
        private enum Tab { General, Items, Reserves, Stations }

        private const int WindowId = 0x53445746;

        public static ClientUi Instance { get; private set; }
        public static bool IsOpen => Instance != null && Instance._open;
        public static bool WasClosedThisFrame => Instance != null && Instance._closedOnFrame == Time.frameCount;

        private bool _open;
        private int _closedOnFrame = -1;
        private Tab _tab = Tab.General;
        private Rect _windowRect = new Rect(120f, 80f, 640f, 540f);
        private bool _rectInitialized;

        private DwarfConfigSnapshot _server;
        private DwarfConfigSnapshot _draft;
        private bool _dirty;
        private bool _waitingForServer;
        private float _requestTime;
        private string _notice = "";
        private float _noticeUntil;

        private Vector2 _itemsScroll;
        private Vector2 _reservesScroll;
        private Vector2 _stationsScroll;
        private string _customItemInput = "";
        private string _customStationInput = "";
        private string _newReserveItem = "";
        private string _newReserveAmount = "100";
        private readonly Dictionary<string, string> _reserveInputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private bool _stylesReady;
        private GUIStyle _windowStyle;
        private GUIStyle _boxStyle;
        private GUIStyle _headerStyle;
        private GUIStyle _subHeaderStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _mutedStyle;
        private GUIStyle _buttonStyle;
        private GUIStyle _tabStyle;
        private GUIStyle _tabActiveStyle;
        private GUIStyle _primaryButtonStyle;
        private GUIStyle _dangerButtonStyle;
        private GUIStyle _successButtonStyle;
        private GUIStyle _textFieldStyle;
        private GUIStyle _toggleButtonStyle;
        private GUIStyle _toggleBlockedStyle;

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        public void ResetSession()
        {
            _open = false;
            _server = null;
            _draft = null;
            _dirty = false;
            _waitingForServer = false;
            _notice = "";
            _reserveInputs.Clear();
        }

        public void Open()
        {
            if (ZNet.instance == null || ZNet.instance.IsDedicated()) return;
            _open = true;
            CenterIfNeeded();
            RequestStateFromServer();
        }

        public void Close()
        {
            if (_open)
            {
                _open = false;
                _closedOnFrame = Time.frameCount;
            }
        }

        public void Toggle()
        {
            if (_open) Close();
            else Open();
        }

        public void RequestStateFromServer()
        {
            if (ZNet.instance == null || ZRoutedRpc.instance == null) return;
            if (ZNet.instance.IsServer()) return;
            _waitingForServer = true;
            _requestTime = Time.unscaledTime;
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.instance.GetServerPeerID(), RpcNames.RequestState);
        }

        public void OnReceiveState(ZPackage pkg)
        {
            DwarfConfigSnapshot snap = DwarfConfigSnapshot.Deserialize(pkg);
            if (snap == null) return;

            _waitingForServer = false;
            _server = snap;
            if (!_dirty || _draft == null)
            {
                _draft = snap.Clone();
                _dirty = false;
                SyncReserveInputs();
            }
            else
            {
                _draft.CanEdit = snap.CanEdit;
                _draft.StatusText = snap.StatusText;
                _draft.DiscoveredItems = new List<string>(snap.DiscoveredItems);
                _draft.DiscoveredStations = new List<string>(snap.DiscoveredStations);
                SetNotice("El servidor actualizó su configuración. Pulsa Recargar si quieres verla.");
            }
        }

        public void OnReceiveNotify(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            SetNotice(text);
        }

        public void SendCommandToServer(string argsText)
        {
            if (ZNet.instance == null || ZRoutedRpc.instance == null || ZNet.instance.IsServer())
            {
                AddLocalChat("SmelterDwarf solo está activo en servidores dedicados.");
                return;
            }
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.instance.GetServerPeerID(), RpcNames.RunCommand, argsText ?? "");
        }

        private void SendDraftToServer()
        {
            if (_draft == null || ZNet.instance == null || ZRoutedRpc.instance == null || ZNet.instance.IsServer()) return;
            _dirty = false;
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.instance.GetServerPeerID(), RpcNames.UpdateConfig, _draft.Serialize());
            SetNotice("Enviando cambios al servidor...");
        }

        private void Update()
        {
            if (ZNet.instance == null || ZNet.instance.IsDedicated())
            {
                if (_open) _open = false;
                return;
            }

            if (Player.m_localPlayer == null)
            {
                if (_open) _open = false;
                return;
            }

            if (_open && Input.GetKeyDown(KeyCode.Escape))
            {
                Close();
                return;
            }

            KeyCode menuKey = Plugin.Instance != null ? Plugin.Instance.MenuKey : KeyCode.F7;
            if (menuKey != KeyCode.None && Input.GetKeyDown(menuKey) && !IsTypingInGame())
            {
                Toggle();
            }
        }

        private static bool IsTypingInGame()
        {
            if (Chat.instance != null && Chat.instance.HasFocus()) return true;
            if (Console.instance != null && Console.IsVisible()) return true;
            if (TextInput.IsVisible()) return true;
            if (Menu.IsVisible()) return true;
            return false;
        }

        private void CenterIfNeeded()
        {
            if (_rectInitialized) return;
            _rectInitialized = true;
            float w = Mathf.Min(680f, Screen.width - 40f);
            float h = Mathf.Min(580f, Screen.height - 40f);
            _windowRect = new Rect((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f, w, h);
        }

        private void OnGUI()
        {
            if (!_open || ZNet.instance == null || ZNet.instance.IsDedicated()) return;
            EnsureStyles();

            _windowRect.x = Mathf.Clamp(_windowRect.x, 10f, Mathf.Max(10f, Screen.width - _windowRect.width - 10f));
            _windowRect.y = Mathf.Clamp(_windowRect.y, 10f, Mathf.Max(10f, Screen.height - _windowRect.height - 10f));
            _windowRect = GUI.Window(WindowId, _windowRect, DrawWindow, "", _windowStyle);
        }

        private void DrawWindow(int id)
        {
            GUILayout.BeginVertical();

            // Header
            GUILayout.BeginHorizontal();
            GUILayout.Label("SmelterDwarf — Configuración del Enano", _headerStyle);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("X", _buttonStyle, GUILayout.Width(30f), GUILayout.Height(26f)))
                Close();
            GUILayout.EndHorizontal();

            if (ZNet.instance.IsServer())
            {
                GUILayout.Space(16f);
                GUILayout.Label("SmelterDwarf solo funciona en servidores dedicados.\nConéctate a un servidor dedicado con el mod instalado para configurar al enano.", _labelStyle);
                GUILayout.FlexibleSpace();
                GUILayout.EndVertical();
                GUI.DragWindow(new Rect(0f, 0f, _windowRect.width, 32f));
                return;
            }

            if (_draft == null)
            {
                GUILayout.Space(20f);
                if (_waitingForServer && Time.unscaledTime - _requestTime < 3.5f)
                {
                    GUILayout.Label("Solicitando configuración al servidor...", _labelStyle);
                }
                else
                {
                    GUILayout.Label("El servidor no ha respondido.\nComprueba que el servidor dedicado tiene SmelterDwarf 0.5.0+ instalado.", _labelStyle);
                    GUILayout.Space(10f);
                    if (GUILayout.Button("Reintentar conexión", _primaryButtonStyle, GUILayout.Width(180f), GUILayout.Height(30f)))
                        RequestStateFromServer();
                }
                GUILayout.FlexibleSpace();
                GUILayout.EndVertical();
                GUI.DragWindow(new Rect(0f, 0f, _windowRect.width, 32f));
                return;
            }

            // Live status strip
            GUILayout.BeginHorizontal(_boxStyle);
            GUIStyle pill = _draft.Enabled ? _successButtonStyle : _dangerButtonStyle;
            GUILayout.Label(_draft.Enabled ? "ACTIVO" : "DESACTIVADO", pill, GUILayout.Width(115f), GUILayout.Height(24f));
            GUILayout.Space(8f);
            GUILayout.Label(string.IsNullOrEmpty(_draft.StatusText) ? "Conectado al servidor" : _draft.StatusText, _mutedStyle);
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            // Tabs
            GUILayout.BeginHorizontal();
            DrawTabButton(Tab.General, "General");
            DrawTabButton(Tab.Items, $"Materiales ({_draft.IgnoredItems.Count} bloq.)");
            DrawTabButton(Tab.Reserves, $"Mínimos ({_draft.ItemReserves.Count})");
            DrawTabButton(Tab.Stations, $"Estaciones ({_draft.IgnoredStations.Count} bloq.)");
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);

            bool prevEnabled = GUI.enabled;
            if (!_draft.CanEdit)
            {
                GUILayout.Label("Modo solo lectura: el servidor tiene AdminOnly activado.", _mutedStyle);
                GUILayout.Space(4f);
            }

            switch (_tab)
            {
                case Tab.General: DrawGeneralTab(); break;
                case Tab.Items: DrawItemsTab(); break;
                case Tab.Reserves: DrawReservesTab(); break;
                case Tab.Stations: DrawStationsTab(); break;
            }

            GUI.enabled = prevEnabled;

            GUILayout.FlexibleSpace();
            DrawFooter();

            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0f, 0f, _windowRect.width, 32f));
        }

        private void DrawTabButton(Tab tab, string label)
        {
            if (GUILayout.Button(label, _tab == tab ? _tabActiveStyle : _tabStyle, GUILayout.Height(28f)))
                _tab = tab;
        }

        private void DrawGeneralTab()
        {
            GUI.enabled = _draft.CanEdit;

            GUILayout.BeginVertical(_boxStyle);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Estado del enano:", _subHeaderStyle, GUILayout.Width(210f));
            string btnLabel = _draft.Enabled ? "ACTIVO (clic para desactivar)" : "DESACTIVADO (clic para activar)";
            if (GUILayout.Button(btnLabel, _draft.Enabled ? _successButtonStyle : _dangerButtonStyle, GUILayout.Height(30f)))
            {
                _draft.Enabled = !_draft.Enabled;
                _dirty = true;
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);

            _draft.WorkRadius = DrawFloatSlider("Radio de trabajo (m)", _draft.WorkRadius, 5f, 120f, 1f, "0");
            _draft.DropRadius = DrawFloatSlider("Radio de drops en suelo (m)", _draft.DropRadius, 1f, 25f, 0.5f, "0.0");
            _draft.CoalReserve = DrawIntSlider("Carbón objetivo (quemar madera)", _draft.CoalReserve, 0, 500, 5);
            _draft.CarryMax = DrawIntSlider("Carga máxima por viaje", _draft.CarryMax, 1, 100, 1);
            _draft.MinBatch = DrawIntSlider("Lote mínimo para salir", _draft.MinBatch, 1, 50, 1);
            _draft.WalkSpeed = DrawFloatSlider("Velocidad al caminar (m/s)", _draft.WalkSpeed, 0.5f, 10f, 0.1f, "0.0");

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Recoger drops del suelo:", _labelStyle, GUILayout.Width(230f));
            if (GUILayout.Button(_draft.CollectOutput ? "Sí (recoge y guarda en cofres)" : "No (deja drops en el suelo)",
                _draft.CollectOutput ? _toggleButtonStyle : _toggleBlockedStyle, GUILayout.Height(26f)))
            {
                _draft.CollectOutput = !_draft.CollectOutput;
                _dirty = true;
            }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            GUILayout.Space(6f);
            GUILayout.Label("Atajos: tecla F7 abre/cierra este menú. En chat también puedes usar !enano help (funciona incluso sin mod en cliente).", _mutedStyle);
        }

        private void DrawItemsTab()
        {
            GUILayout.Label("Pulsa en un material para bloquearlo (rojo = el enano NO lo meterá en estaciones).", _mutedStyle);
            GUILayout.Space(4f);

            GUI.enabled = _draft.CanEdit;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Bloquear Lino y Cebada", _buttonStyle, GUILayout.Height(26f)))
            {
                SetIgnored(_draft.IgnoredItems, "Flax", true);
                SetIgnored(_draft.IgnoredItems, "Barley", true);
            }
            if (GUILayout.Button("Permitir Lino y Cebada", _buttonStyle, GUILayout.Height(26f)))
            {
                SetIgnored(_draft.IgnoredItems, "Flax", false);
                SetIgnored(_draft.IgnoredItems, "Barley", false);
            }
            GUILayout.EndHorizontal();
            GUILayout.Space(6f);

            List<string> allItems = MergeDistinct(_draft.DiscoveredItems, _draft.IgnoredItems, Aliases.KnownItems.Select(e => e.Prefab));

            GUI.enabled = true;
            _itemsScroll = GUILayout.BeginScrollView(_itemsScroll, _boxStyle, GUILayout.Height(270f));
            GUI.enabled = _draft.CanEdit;
            for (int i = 0; i < allItems.Count; i += 2)
            {
                GUILayout.BeginHorizontal();
                DrawBlockItemButton(allItems[i]);
                if (i + 1 < allItems.Count) DrawBlockItemButton(allItems[i + 1]);
                else GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }
            GUI.enabled = true;
            GUILayout.EndScrollView();
            GUI.enabled = _draft.CanEdit;

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Añadir otro material:", _labelStyle, GUILayout.Width(145f));
            _customItemInput = GUILayout.TextField(_customItemInput, _textFieldStyle, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Bloquear", _buttonStyle, GUILayout.Width(90f), GUILayout.Height(26f)) && !string.IsNullOrWhiteSpace(_customItemInput))
            {
                string prefab = Aliases.TryResolveItem(_customItemInput, out string resolved) ? resolved : _customItemInput.Trim();
                SetIgnored(_draft.IgnoredItems, prefab, true);
                _customItemInput = "";
            }
            GUILayout.EndHorizontal();
        }

        private void DrawBlockItemButton(string prefab)
        {
            bool blocked = ContainsIgnoreCase(_draft.IgnoredItems, prefab);
            string label = (blocked ? "[BLOQ] " : "[OK] ") + Aliases.ItemDisplay(prefab);
            if (GUILayout.Button(label, blocked ? _toggleBlockedStyle : _toggleButtonStyle, GUILayout.Height(28f), GUILayout.Width(285f)))
            {
                SetIgnored(_draft.IgnoredItems, prefab, !blocked);
            }
        }

        private void DrawReservesTab()
        {
            GUILayout.Label("El enano siempre dejará al menos esta cantidad total en cofres (ej. 100 de madera).", _mutedStyle);
            GUILayout.Space(4f);

            GUI.enabled = _draft.CanEdit;
            GUILayout.BeginHorizontal();
            DrawQuickReserveButton("+ Madera 100", "Wood", 100);
            DrawQuickReserveButton("+ Cebada 50", "Barley", 50);
            DrawQuickReserveButton("+ Lino 50", "Flax", 50);
            DrawQuickReserveButton("+ Carbón 40", "Coal", 40);
            GUILayout.EndHorizontal();
            GUILayout.Space(6f);

            GUI.enabled = true;
            _reservesScroll = GUILayout.BeginScrollView(_reservesScroll, _boxStyle, GUILayout.Height(250f));
            GUI.enabled = _draft.CanEdit;
            if (_draft.ItemReserves.Count == 0)
            {
                GUILayout.Label("No hay reservas mínimas configuradas.", _mutedStyle);
            }
            else
            {
                var keys = _draft.ItemReserves.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
                foreach (string key in keys)
                {
                    int val = _draft.ItemReserves[key];
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(Aliases.ItemDisplay(key), _labelStyle, GUILayout.Width(220f));

                    if (GUILayout.Button("-50", _buttonStyle, GUILayout.Width(42f))) AdjustReserve(key, -50);
                    if (GUILayout.Button("-10", _buttonStyle, GUILayout.Width(42f))) AdjustReserve(key, -10);

                    if (!_reserveInputs.TryGetValue(key, out string text)) text = val.ToString(CultureInfo.InvariantCulture);
                    string edited = GUILayout.TextField(text, _textFieldStyle, GUILayout.Width(64f));
                    if (edited != text)
                    {
                        _reserveInputs[key] = edited;
                        if (int.TryParse(edited, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed > 0)
                        {
                            _draft.ItemReserves[key] = parsed;
                            _dirty = true;
                        }
                    }

                    if (GUILayout.Button("+10", _buttonStyle, GUILayout.Width(42f))) AdjustReserve(key, 10);
                    if (GUILayout.Button("+50", _buttonStyle, GUILayout.Width(42f))) AdjustReserve(key, 50);

                    if (GUILayout.Button("Quitar", _dangerButtonStyle, GUILayout.Width(64f)))
                    {
                        _draft.ItemReserves.Remove(key);
                        _reserveInputs.Remove(key);
                        _dirty = true;
                    }
                    GUILayout.EndHorizontal();
                }
            }
            GUI.enabled = true;
            GUILayout.EndScrollView();
            GUI.enabled = _draft.CanEdit;

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Material:", _labelStyle, GUILayout.Width(62f));
            _newReserveItem = GUILayout.TextField(_newReserveItem, _textFieldStyle, GUILayout.Width(200f));
            GUILayout.Label("Mínimo:", _labelStyle, GUILayout.Width(58f));
            _newReserveAmount = GUILayout.TextField(_newReserveAmount, _textFieldStyle, GUILayout.Width(72f));
            if (GUILayout.Button("Añadir", _primaryButtonStyle, GUILayout.Width(80f), GUILayout.Height(26f)))
            {
                if (!string.IsNullOrWhiteSpace(_newReserveItem)
                    && int.TryParse(_newReserveAmount, NumberStyles.Integer, CultureInfo.InvariantCulture, out int amt)
                    && amt > 0)
                {
                    string prefab = Aliases.TryResolveItem(_newReserveItem, out string resolved) ? resolved : _newReserveItem.Trim();
                    _draft.ItemReserves[prefab] = amt;
                    _reserveInputs[prefab] = amt.ToString(CultureInfo.InvariantCulture);
                    _dirty = true;
                    _newReserveItem = "";
                }
            }
            GUILayout.EndHorizontal();
        }

        private void DrawStationsTab()
        {
            GUILayout.Label("Pulsa en una estación para ignorarla (rojo = el enano NO la tocará).", _mutedStyle);
            GUILayout.Space(6f);

            GUI.enabled = _draft.CanEdit;
            List<string> allStations = MergeDistinct(_draft.DiscoveredStations, _draft.IgnoredStations, Aliases.KnownStations.Select(e => e.Prefab));

            GUI.enabled = true;
            _stationsScroll = GUILayout.BeginScrollView(_stationsScroll, _boxStyle, GUILayout.Height(290f));
            GUI.enabled = _draft.CanEdit;
            foreach (string prefab in allStations)
            {
                bool blocked = ContainsIgnoreCase(_draft.IgnoredStations, prefab);
                string label = (blocked ? "[IGNORADA] " : "[ACTIVA] ") + Aliases.StationDisplay(prefab);
                if (GUILayout.Button(label, blocked ? _toggleBlockedStyle : _toggleButtonStyle, GUILayout.Height(30f)))
                    SetIgnored(_draft.IgnoredStations, prefab, !blocked);
            }
            GUI.enabled = true;
            GUILayout.EndScrollView();
            GUI.enabled = _draft.CanEdit;

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Otra estación:", _labelStyle, GUILayout.Width(100f));
            _customStationInput = GUILayout.TextField(_customStationInput, _textFieldStyle, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Ignorar", _buttonStyle, GUILayout.Width(90f), GUILayout.Height(26f)) && !string.IsNullOrWhiteSpace(_customStationInput))
            {
                string prefab = Aliases.TryResolveStation(_customStationInput, out string resolved) ? resolved : _customStationInput.Trim();
                SetIgnored(_draft.IgnoredStations, prefab, true);
                _customStationInput = "";
            }
            GUILayout.EndHorizontal();
        }

        private void DrawFooter()
        {
            if (!string.IsNullOrEmpty(_notice) && Time.unscaledTime < _noticeUntil)
            {
                GUILayout.Label(_notice, _subHeaderStyle);
                GUILayout.Space(4f);
            }

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Recargar", _buttonStyle, GUILayout.Width(110f), GUILayout.Height(32f)))
            {
                _dirty = false;
                RequestStateFromServer();
                SetNotice("Recargando desde el servidor...");
            }

            GUILayout.FlexibleSpace();

            if (_dirty)
                GUILayout.Label("Cambios sin guardar", _mutedStyle);

            GUILayout.Space(8f);
            bool prev = GUI.enabled;
            GUI.enabled = _draft != null && _draft.CanEdit;
            if (GUILayout.Button("Aplicar y guardar", _dirty ? _primaryButtonStyle : _buttonStyle, GUILayout.Width(170f), GUILayout.Height(32f)))
                SendDraftToServer();
            GUI.enabled = prev;
            GUILayout.EndHorizontal();
        }

        private float DrawFloatSlider(string label, float value, float min, float max, float step, string fmt)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _labelStyle, GUILayout.Width(230f));
            float raw = GUILayout.HorizontalSlider(value, min, max, GUILayout.ExpandWidth(true));
            float snapped = Mathf.Clamp(Mathf.Round(raw / step) * step, min, max);
            GUILayout.Label(snapped.ToString(fmt, CultureInfo.InvariantCulture), _subHeaderStyle, GUILayout.Width(54f));
            GUILayout.EndHorizontal();
            if (Mathf.Abs(snapped - value) > 0.001f) _dirty = true;
            return snapped;
        }

        private int DrawIntSlider(string label, int value, int min, int max, int step)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _labelStyle, GUILayout.Width(230f));
            float raw = GUILayout.HorizontalSlider(value, min, max, GUILayout.ExpandWidth(true));
            int snapped = Mathf.Clamp(Mathf.RoundToInt(raw / step) * step, min, max);
            GUILayout.Label(snapped.ToString(CultureInfo.InvariantCulture), _subHeaderStyle, GUILayout.Width(54f));
            GUILayout.EndHorizontal();
            if (snapped != value) _dirty = true;
            return snapped;
        }

        private void DrawQuickReserveButton(string label, string prefab, int defaultAmount)
        {
            if (GUILayout.Button(label, _buttonStyle, GUILayout.Height(26f)))
            {
                if (!_draft.ItemReserves.ContainsKey(prefab))
                    _draft.ItemReserves[prefab] = defaultAmount;
                else
                    _draft.ItemReserves[prefab] += defaultAmount;
                _reserveInputs[prefab] = _draft.ItemReserves[prefab].ToString(CultureInfo.InvariantCulture);
                _dirty = true;
            }
        }

        private void AdjustReserve(string key, int delta)
        {
            int cur = _draft.ItemReserves.TryGetValue(key, out int v) ? v : 0;
            int next = Math.Max(0, cur + delta);
            if (next == 0)
            {
                _draft.ItemReserves.Remove(key);
                _reserveInputs.Remove(key);
            }
            else
            {
                _draft.ItemReserves[key] = next;
                _reserveInputs[key] = next.ToString(CultureInfo.InvariantCulture);
            }
            _dirty = true;
        }

        private void SyncReserveInputs()
        {
            _reserveInputs.Clear();
            if (_draft == null) return;
            foreach (var kv in _draft.ItemReserves)
                _reserveInputs[kv.Key] = kv.Value.ToString(CultureInfo.InvariantCulture);
        }

        private void SetIgnored(List<string> list, string prefab, bool blocked)
        {
            list.RemoveAll(s => string.Equals(s, prefab, StringComparison.OrdinalIgnoreCase));
            if (blocked) list.Add(prefab);
            _dirty = true;
        }

        private static bool ContainsIgnoreCase(List<string> list, string value)
        {
            return list.Any(s => string.Equals(s, value, StringComparison.OrdinalIgnoreCase));
        }

        private static List<string> MergeDistinct(IEnumerable<string> a, IEnumerable<string> b, IEnumerable<string> c)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ordered = new List<string>();
            foreach (string s in c.Concat(a).Concat(b))
            {
                if (string.IsNullOrWhiteSpace(s)) continue;
                string trimmed = s.Trim();
                if (seen.Add(trimmed)) ordered.Add(trimmed);
            }
            return ordered;
        }

        private void SetNotice(string text)
        {
            _notice = text;
            _noticeUntil = Time.unscaledTime + 6f;
        }

        private static void AddLocalChat(string text)
        {
            if (Chat.instance != null)
                Chat.instance.AddString("Enano", text, Talker.Type.Normal);
        }

        private void EnsureStyles()
        {
            if (_stylesReady) return;
            _stylesReady = true;

            Texture2D bgDark = MakeTex(new Color(0.09f, 0.10f, 0.12f, 0.96f));
            Texture2D bgBox = MakeTex(new Color(0.14f, 0.15f, 0.18f, 0.92f));
            Texture2D bgBtn = MakeTex(new Color(0.22f, 0.24f, 0.28f, 0.95f));
            Texture2D bgBtnHover = MakeTex(new Color(0.30f, 0.32f, 0.38f, 0.98f));
            Texture2D bgGold = MakeTex(new Color(0.68f, 0.50f, 0.18f, 0.98f));
            Texture2D bgGoldHover = MakeTex(new Color(0.78f, 0.58f, 0.22f, 1f));
            Texture2D bgGreen = MakeTex(new Color(0.18f, 0.45f, 0.24f, 0.95f));
            Texture2D bgGreenHover = MakeTex(new Color(0.22f, 0.55f, 0.30f, 1f));
            Texture2D bgRed = MakeTex(new Color(0.55f, 0.18f, 0.18f, 0.95f));
            Texture2D bgRedHover = MakeTex(new Color(0.68f, 0.22f, 0.22f, 1f));
            Texture2D bgInput = MakeTex(new Color(0.07f, 0.08f, 0.10f, 0.98f));

            _windowStyle = new GUIStyle(GUI.skin.window)
            {
                padding = new RectOffset(14, 14, 12, 12),
                normal = { background = bgDark, textColor = Color.white },
                onNormal = { background = bgDark, textColor = Color.white },
            };

            _boxStyle = new GUIStyle(GUI.skin.box)
            {
                padding = new RectOffset(10, 10, 8, 8),
                normal = { background = bgBox, textColor = Color.white },
            };

            _headerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 17,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.96f, 0.80f, 0.42f) },
            };

            _subHeaderStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.95f, 0.88f, 0.72f) },
            };

            _labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                wordWrap = true,
                normal = { textColor = new Color(0.92f, 0.92f, 0.94f) },
            };

            _mutedStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                wordWrap = true,
                normal = { textColor = new Color(0.70f, 0.73f, 0.78f) },
            };

            _buttonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 13,
                normal = { background = bgBtn, textColor = Color.white },
                hover = { background = bgBtnHover, textColor = Color.white },
                active = { background = bgGold, textColor = Color.white },
            };

            _tabStyle = new GUIStyle(_buttonStyle) { fontStyle = FontStyle.Normal };
            _tabActiveStyle = new GUIStyle(_buttonStyle)
            {
                fontStyle = FontStyle.Bold,
                normal = { background = bgGold, textColor = Color.white },
                hover = { background = bgGoldHover, textColor = Color.white },
            };

            _primaryButtonStyle = new GUIStyle(_tabActiveStyle);

            _successButtonStyle = new GUIStyle(_buttonStyle)
            {
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal = { background = bgGreen, textColor = Color.white },
                hover = { background = bgGreenHover, textColor = Color.white },
            };

            _dangerButtonStyle = new GUIStyle(_buttonStyle)
            {
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal = { background = bgRed, textColor = Color.white },
                hover = { background = bgRedHover, textColor = Color.white },
            };

            _toggleButtonStyle = new GUIStyle(_buttonStyle)
            {
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(10, 8, 4, 4),
                normal = { background = bgGreen, textColor = Color.white },
                hover = { background = bgGreenHover, textColor = Color.white },
            };

            _toggleBlockedStyle = new GUIStyle(_buttonStyle)
            {
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(10, 8, 4, 4),
                normal = { background = bgRed, textColor = Color.white },
                hover = { background = bgRedHover, textColor = Color.white },
            };

            _textFieldStyle = new GUIStyle(GUI.skin.textField)
            {
                fontSize = 13,
                normal = { background = bgInput, textColor = Color.white },
                focused = { background = bgInput, textColor = Color.white },
                padding = new RectOffset(6, 6, 4, 4),
            };
        }

        private static Texture2D MakeTex(Color color)
        {
            var tex = new Texture2D(1, 1);
            tex.SetPixel(0, 0, color);
            tex.Apply();
            tex.hideFlags = HideFlags.HideAndDontSave;
            return tex;
        }
    }

    // Client-only Harmony patches: cursor unlock, input lock while UI is open, local /enano
    // command, and local interception of "!enano ui" / "!enano menu".
    internal static class ClientUiPatches
    {
        [HarmonyPatch(typeof(Player), nameof(Player.TakeInput))]
        [HarmonyPostfix]
        private static void BlockPlayerInput(ref bool __result)
        {
            if (ClientUi.IsOpen) __result = false;
        }

        [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.TakeInput))]
        [HarmonyPostfix]
        private static void BlockControllerInput(ref bool __result)
        {
            if (ClientUi.IsOpen) __result = false;
        }

        [HarmonyPatch(typeof(GameCamera), nameof(GameCamera.UpdateMouseCapture))]
        [HarmonyPrefix]
        private static bool UnlockCursorWhileOpen()
        {
            if (!ClientUi.IsOpen) return true;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            return false;
        }

        [HarmonyPatch(typeof(Menu), nameof(Menu.Update))]
        [HarmonyPrefix]
        private static bool SuppressPauseMenuOnEscape()
        {
            if (ClientUi.WasClosedThisFrame) return false;
            if (!ClientUi.IsOpen) return true;
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                ClientUi.Instance.Close();
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(Chat), nameof(Chat.SendText))]
        [HarmonyPrefix]
        private static bool InterceptLocalUiChat(string text)
        {
            if (ClientUi.Instance == null || string.IsNullOrWhiteSpace(text)) return true;
            if (!ChatCommands.TryStripPrefix(text, out string args)) return true;

            string trimmed = args.Trim().ToLowerInvariant();
            if (trimmed == "ui" || trimmed == "menu" || trimmed == "menú")
            {
                ClientUi.Instance.Open();
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(ZNet), nameof(ZNet.OnDestroy))]
        [HarmonyPostfix]
        private static void OnDisconnect()
        {
            if (ClientUi.Instance != null) ClientUi.Instance.ResetSession();
        }

        [HarmonyPatch(typeof(Terminal), nameof(Terminal.InitTerminal))]
        [HarmonyPostfix]
        private static void RegisterLocalCommands()
        {
            RegisterSlash("enano");
            RegisterSlash("dwarf");
        }

        private static void RegisterSlash(string name)
        {
            if (Terminal.commands.ContainsKey(name)) return;
            new Terminal.ConsoleCommand(
                name,
                "Abre la configuración de SmelterDwarf o envía un comando al servidor (ej: /enano, /enano off, /enano block lino)",
                args =>
                {
                    if (ClientUi.Instance == null) return;
                    if (args.Length <= 1)
                    {
                        ClientUi.Instance.Open();
                        return;
                    }
                    string sub = args[1].ToLowerInvariant();
                    if (sub == "ui" || sub == "menu" || sub == "menú")
                    {
                        ClientUi.Instance.Open();
                        return;
                    }
                    string rest = string.Join(" ", args.Args.Skip(1));
                    ClientUi.Instance.SendCommandToServer(rest);
                },
                isCheat: false,
                isNetwork: false,
                onlyServer: false,
                isSecret: false,
                allowInDevBuild: false,
                optionsFetcher: () => new List<string> { "ui", "status", "on", "off", "toggle", "block", "unblock", "min", "set", "list", "help" });
        }
    }
}

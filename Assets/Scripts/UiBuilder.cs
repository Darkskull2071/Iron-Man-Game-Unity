using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace IronManGame
{
    /// <summary>
    /// All UI built from code (uGUI): centered title screen, pause
    /// with MAIN MENU, death/win screens, controls panel, and the
    /// suit HUD that only appears from Mark II onward.
    /// </summary>
    public partial class IronManGame
    {
        private Font _font;
        private GameObject _titleScreen;
        private GameObject _pauseScreen;
        private GameObject _deadScreen;
        private GameObject _winScreen;
        private GameObject _controlsPanel;
        private State _controlsReturn = State.Title;
        private Text _winStats;
        private GameObject _hudRoot;
        private Text _objectiveLabel;
        private Text _suitLabel;
        private Text _invLabel;
        private Text _qualityLabel;
        private Text _crosshair;
        private Image _healthFill;
        private Image _energyFill;
        private Text _promptLabel;
        private Text _hintLabel;
        private float _hintTimer;
        private Text _debugLabel;
        // v0.1.27 manual menu hit-testing registry: every
        // MakeButton registers here so clicks work even if
        // EventSystem/GraphicRaycaster deliver nothing.
        private class ManualButton
        {
            public string Name;
            public RectTransform Rt;
            public Image Img;
            public System.Action Action;
            public Color BaseColor;
            public float LastInvoke = -99f;
        }
        private readonly System.Collections.Generic.List<ManualButton>
            _manualButtons =
            new System.Collections.Generic.List<ManualButton>();
        private Image _damageFlash;
        private Image _whiteFlash;
        private string _promptCache = "<none>";

        private bool _fontLogged;
        private Font UiFont()
        {
            if (_font != null) return _font;
            // Unity 6 removed Arial.ttf as the built-in font;
            // LegacyRuntime.ttf is its replacement, but some
            // installs return null for both, which renders every
            // label invisible (v0.1.22 title screen). Fall back
            // to OS fonts, which always exist on Windows/Mac.
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (_font == null)
                _font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            if (_font == null)
            {
                string[] osFonts = { "Segoe UI", "Arial", "Helvetica",
                    "Verdana", "Tahoma" };
                _font = Font.CreateDynamicFontFromOSFont(osFonts, 32);
            }
            if (!_fontLogged)
            {
                _fontLogged = true;
                if (_font == null)
                    Debug.LogError("IronManGame: no UI font found; "
                        + "menu text will be invisible.");
                else
                    Debug.Log("IronManGame: UI font = " + _font.name);
            }
            return _font;
        }

        private RectTransform Rect(GameObject go, Vector2 anchorMin,
            Vector2 anchorMax, Vector2 pos, Vector2 size, Vector2 pivot)
        {
            var rt = go.GetComponent<RectTransform>();
            if (rt == null)
                rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            return rt;
        }

        private Text MakeText(Transform parent, string text, int size,
            Vector2 anchor, Vector2 pos, Vector2 boxSize,
            TextAnchor align = TextAnchor.MiddleCenter, bool bold = false,
            Color color = default(Color))
        {
            var go = new GameObject("Text", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var label = go.AddComponent<Text>();
            label.font = UiFont();
            label.text = text;
            label.fontSize = size;
            label.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            label.alignment = align;
            label.color = color == default(Color) ? Color.white : color;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            // Labels never need clicks; keep them from eating raycasts
            // meant for buttons underneath (e.g. wide status text).
            label.raycastTarget = false;
            var shadow = go.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.65f);
            shadow.effectDistance = new Vector2(1.5f, -1.5f);
            Rect(go, anchor, anchor, pos, boxSize,
                align == TextAnchor.MiddleLeft ? new Vector2(0f, 0.5f)
                : align == TextAnchor.MiddleRight ? new Vector2(1f, 0.5f)
                : new Vector2(0.5f, 0.5f));
            return label;
        }

        private Button MakeButton(Transform parent, string text, Vector2 pos,
            UnityEngine.Events.UnityAction onClick, float width = 320f)
        {
            var go = new GameObject("Button_" + text, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<Image>();
            image.color = new Color(0.04f, 0.07f, 0.12f, 0.82f);
            var button = go.AddComponent<Button>();
            ColorBlock colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1.25f, 1.25f, 1.25f);
            colors.pressedColor = new Color(0.75f, 0.85f, 1f);
            colors.selectedColor = new Color(1.35f, 1.30f, 1.10f);
            button.colors = colors;
            var entry = new ManualButton
            {
                Name = text,
                // v0.1.28: UnityAction does not implicitly
                // convert to System.Action; wrap it.
                Action = () => { if (onClick != null) onClick(); },
                BaseColor = image.color
            };
            // Both EventSystem and manual hit-testing route
            // through InvokeManualButton, which dedupes a
            // click delivered by both paths.
            button.onClick.AddListener(
                () => InvokeManualButton(entry));
            Rect(go, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos,
                new Vector2(width, 54f), new Vector2(0.5f, 0.5f));
            MakeText(go.transform, text, 24, new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(width, 54f),
                TextAnchor.MiddleCenter, bold: true);
            entry.Rt = go.GetComponent<RectTransform>();
            entry.Img = image;
            _manualButtons.Add(entry);
            return button;
        }

        private GameObject MakeScreen(Transform parent, string name, float dim)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<Image>();
            image.color = new Color(0.02f, 0.03f, 0.05f, dim);
            // v0.1.26: full-screen panels must never eat clicks
            // (buttons are children with their own raycast).
            image.raycastTarget = false;
            Rect(go, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero,
                new Vector2(0.5f, 0.5f));
            return go;
        }

        private void BuildUi()
        {
            // uGUI buttons receive NO clicks without an EventSystem.
            // The bootstrap scene has none and a code-built Canvas
            // doesn't create one (only the editor menu does) — this
            // was why START was dead on the title screen (v0.1.3 fix).
            if (EventSystem.current == null)
            {
                var eventGo = new GameObject("EventSystem");
                eventGo.AddComponent<EventSystem>();
                eventGo.AddComponent<StandaloneInputModule>();
            }
            else
            {
                // v0.1.26: a scene/template EventSystem may carry
                // InputSystemUIInputModule, which ignores legacy
                // input and can leave buttons dead under Both.
                // Force the legacy module, disable any other.
                GameObject eventGo = EventSystem.current.gameObject;
                foreach (BaseInputModule module
                    in eventGo.GetComponents<BaseInputModule>())
                    if (!(module is StandaloneInputModule))
                        module.enabled = false;
                if (eventGo.GetComponent<StandaloneInputModule>() == null)
                    eventGo.AddComponent<StandaloneInputModule>();
            }

            var canvasGo = new GameObject("Canvas", typeof(RectTransform));
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280f, 720f);
            scaler.matchWidthOrHeight = 0.5f;
            canvasGo.AddComponent<GraphicRaycaster>();
            Transform c = canvasGo.transform;
            var center = new Vector2(0.5f, 0.5f);

            // Full-screen flashes (under menus, over world).
            _damageFlash = MakeScreen(c, "DamageFlash", 0f).GetComponent<Image>();
            _damageFlash.color = new Color(0.85f, 0.1f, 0.1f, 0f);
            _damageFlash.raycastTarget = false;
            _whiteFlash = MakeScreen(c, "WhiteFlash", 0f).GetComponent<Image>();
            _whiteFlash.color = new Color(1f, 1f, 1f, 0f);
            _whiteFlash.raycastTarget = false;

            BuildHud(c);

            // Prompt + hint (visible before the Mark II HUD exists).
            _promptLabel = MakeText(c, "", 22, new Vector2(0.5f, 0f),
                new Vector2(0f, 92f), new Vector2(900f, 34f));
            _hintLabel = MakeText(c, "", 21, new Vector2(0.5f, 0f),
                new Vector2(0f, 132f), new Vector2(1000f, 34f),
                color: new Color(0.85f, 0.92f, 1f));
            // v0.1.26 tiny debug line (state/version/lock) so
            // Tucker can report exactly where the game thinks
            // it is. Top-right, small, never blocks clicks.
            _debugLabel = MakeText(c, "", 14, new Vector2(1f, 1f),
                new Vector2(-16f, -26f), new Vector2(860f, 44f),
                TextAnchor.MiddleRight,
                color: new Color(0.75f, 0.85f, 1f, 0.75f));

            // Title screen: centered, clean (v0.1.10 layout).
            _titleScreen = MakeScreen(c, "TitleScreen", 0.42f);
            Transform t = _titleScreen.transform;
            MakeText(t, "IRON MAN GAME", 72, center, new Vector2(0f, 150f),
                new Vector2(1100f, 100f), bold: true);
            MakeText(t, "Version " + Version, 26, center, new Vector2(0f, 82f),
                new Vector2(600f, 40f), color: new Color(0.95f, 0.80f, 0.45f));
            var startButton = MakeButton(t, "START",
                new Vector2(0f, -6f), OnStart);
            // Pre-select START so controller/keyboard navigation
            // (Ally sticks + A, or Enter) works without a mouse.
            if (EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(
                    startButton.gameObject);
            MakeButton(t, "CONTROLS", new Vector2(0f, -74f),
                () => ShowControls(State.Title));
            MakeButton(t, "CHECK FOR UPDATES", new Vector2(0f, -142f),
                OnCheckForUpdates);
            _updateStatus = MakeText(t, "", 18, center,
                new Vector2(0f, -192f), new Vector2(1050f, 30f),
                color: new Color(0.80f, 0.90f, 1f));
            _updateButton = MakeButton(t, "UPDATE", new Vector2(-112f, -240f),
                OnUpdateClicked, width: 208f).gameObject;
            _laterButton = MakeButton(t, "LATER", new Vector2(112f, -240f),
                OnLaterClicked, width: 208f).gameObject;
            ShowUpdateButtons(false);
            MakeText(t, "Unity port — fan-made homage, no Marvel assets",
                16, center, new Vector2(0f, -302f), new Vector2(800f, 28f),
                color: new Color(0.75f, 0.82f, 0.92f));

            // Pause.
            _pauseScreen = MakeScreen(c, "PauseScreen", 0.55f);
            Transform p = _pauseScreen.transform;
            MakeText(p, "PAUSED", 54, center, new Vector2(0f, 170f),
                new Vector2(700f, 80f), bold: true);
            MakeButton(p, "RESUME", new Vector2(0f, 70f), OnResume);
            MakeButton(p, "RESTART", new Vector2(0f, -2f), OnRestart);
            MakeButton(p, "CONTROLS", new Vector2(0f, -74f),
                () => ShowControls(State.Paused));
            MakeButton(p, "MAIN MENU", new Vector2(0f, -146f), OnMainMenu);

            // Death.
            _deadScreen = MakeScreen(c, "DeadScreen", 0.62f);
            Transform d = _deadScreen.transform;
            MakeText(d, "SIGNAL LOST", 54, center, new Vector2(0f, 130f),
                new Vector2(800f, 80f), bold: true,
                color: new Color(1f, 0.45f, 0.4f));
            MakeButton(d, "RESPAWN", new Vector2(0f, 20f), OnRespawn);
            MakeButton(d, "MAIN MENU", new Vector2(0f, -52f), OnMainMenu);

            // Win.
            _winScreen = MakeScreen(c, "WinScreen", 0.45f);
            Transform wn = _winScreen.transform;
            MakeText(wn, "YOU MADE IT OUT", 54, center, new Vector2(0f, 140f),
                new Vector2(900f, 80f), bold: true,
                color: new Color(0.55f, 0.95f, 0.65f));
            _winStats = MakeText(wn, "", 26, center, new Vector2(0f, 70f),
                new Vector2(700f, 40f));
            MakeButton(wn, "PLAY AGAIN", new Vector2(0f, -10f), OnRestart);
            MakeButton(wn, "MAIN MENU", new Vector2(0f, -82f), OnMainMenu);

            // Controls panel.
            _controlsPanel = MakeScreen(c, "ControlsPanel", 0.78f);
            Transform cp = _controlsPanel.transform;
            MakeText(cp, "CONTROLS", 44, center, new Vector2(0f, 250f),
                new Vector2(700f, 64f), bold: true);
            MakeText(cp,
                "WASD / Left stick — move        Mouse / Right stick — look\n" +
                "SHIFT — sprint        SPACE (hold) — jump / fly\n" +
                "E / X button — build at workbench        Q / Y button — cycle suit\n" +
                "LEFT MOUSE / Right trigger — flamethrower / repulsors\n" +
                "RIGHT MOUSE (hold, release) — Mark III unibeam\n" +
                "F — flashlight        F2 — quality        F11 — fullscreen\n" +
                "ESC / Start — pause",
                23, center, new Vector2(0f, 60f), new Vector2(1050f, 300f));
            MakeButton(cp, "BACK", new Vector2(0f, -190f),
                () => SetState(_controlsReturn));

            UpdateObjective();
            RefreshHud(force: true);
        }

        private void BuildHud(Transform c)
        {
            _hudRoot = new GameObject("Hud", typeof(RectTransform));
            _hudRoot.transform.SetParent(c, false);
            Rect(_hudRoot, Vector2.zero, Vector2.one, Vector2.zero,
                Vector2.zero, new Vector2(0.5f, 0.5f));
            Transform h = _hudRoot.transform;

            _objectiveLabel = MakeText(h, "", 20, new Vector2(0f, 1f),
                new Vector2(24f, -34f), new Vector2(950f, 52f),
                TextAnchor.MiddleLeft);
            _suitLabel = MakeText(h, "", 22, new Vector2(0f, 0f),
                new Vector2(24f, 118f), new Vector2(420f, 32f),
                TextAnchor.MiddleLeft, bold: true);
            _invLabel = MakeText(h, "", 19, new Vector2(0f, 0f),
                new Vector2(24f, 88f), new Vector2(520f, 30f),
                TextAnchor.MiddleLeft);
            _healthFill = MakeBar(h, new Vector2(24f, 58f),
                new Color(0.35f, 0.9f, 0.45f));
            _energyFill = MakeBar(h, new Vector2(24f, 34f),
                new Color(0.4f, 0.75f, 1f));
            _qualityLabel = MakeText(h, "", 17, new Vector2(1f, 0f),
                new Vector2(-24f, 34f), new Vector2(320f, 28f),
                TextAnchor.MiddleRight,
                color: new Color(0.8f, 0.86f, 0.94f));
            _crosshair = MakeText(h, "+", 26, new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(40f, 40f));
        }

        private Image MakeBar(Transform parent, Vector2 pos, Color fillColor)
        {
            var bg = new GameObject("Bar", typeof(RectTransform));
            bg.transform.SetParent(parent, false);
            var bgImage = bg.AddComponent<Image>();
            bgImage.color = new Color(0.05f, 0.07f, 0.10f, 0.75f);
            bgImage.raycastTarget = false;
            Rect(bg, Vector2.zero, Vector2.zero, pos, new Vector2(280f, 16f),
                new Vector2(0f, 0.5f));
            var fillGo = new GameObject("Fill", typeof(RectTransform));
            fillGo.transform.SetParent(bg.transform, false);
            var fill = fillGo.AddComponent<Image>();
            fill.raycastTarget = false;
            fill.color = fillColor;
            fill.type = Image.Type.Filled;
            fill.fillMethod = Image.FillMethod.Horizontal;
            fill.fillOrigin = 0;
            fill.fillAmount = 1f;
            Rect(fillGo, Vector2.zero, Vector2.one, Vector2.zero,
                Vector2.zero, new Vector2(0.5f, 0.5f));
            return fill;
        }

        private void InvokeManualButton(ManualButton entry)
        {
            // Dedupe: EventSystem click + manual hit-test for
            // the same physical click must fire only once.
            if (Time.unscaledTime - entry.LastInvoke < 0.35f)
                return;
            entry.LastInvoke = Time.unscaledTime;
            Debug.Log("IronManGame: menu button: " + entry.Name);
            entry.Action();
        }

        private static bool ScreenRectContains(RectTransform rt,
            Vector2 screenPos)
        {
            // Overlay canvas: RectangleContainsScreenPoint with
            // a null camera is exact. Corner fallback covers a
            // canvas whose scale/parents confuse the first test.
            if (RectTransformUtility.RectangleContainsScreenPoint(
                    rt, screenPos, null))
                return true;
            var corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            foreach (Vector3 corner in corners)
            {
                minX = Mathf.Min(minX, corner.x);
                minY = Mathf.Min(minY, corner.y);
                maxX = Mathf.Max(maxX, corner.x);
                maxY = Mathf.Max(maxY, corner.y);
            }
            return screenPos.x >= minX && screenPos.x <= maxX
                && screenPos.y >= minY && screenPos.y <= maxY;
        }

        // v0.1.27: EventSystem-independent menu input. Hover
        // highlight + click by RectTransform screen rect, for
        // every menu screen (title/pause/dead/win/controls).
        private void UpdateManualMenu()
        {
            if (_state == State.Playing) return;
            Vector2 mouse = Input.mousePosition;
            ManualButton hovered = null;
            foreach (ManualButton entry in _manualButtons)
            {
                if (entry.Rt == null
                    || !entry.Rt.gameObject.activeInHierarchy)
                {
                    if (entry.Img != null)
                        entry.Img.color = entry.BaseColor;
                    continue;
                }
                if (ScreenRectContains(entry.Rt, mouse))
                    hovered = entry; // last drawn wins
            }
            foreach (ManualButton entry in _manualButtons)
                if (entry.Img != null)
                    entry.Img.color = entry == hovered
                        ? new Color(0.16f, 0.24f, 0.38f, 0.95f)
                        : entry.BaseColor;
            if (hovered != null && Input.GetMouseButtonDown(0))
                InvokeManualButton(hovered);
        }

        private void ShowControls(State returnTo)
        {
            _controlsReturn = returnTo;
            _titleScreen.SetActive(false);
            _pauseScreen.SetActive(false);
            _controlsPanel.SetActive(true);
        }

        private void RefreshScreens()
        {
            if (_titleScreen == null) return;
            _titleScreen.SetActive(_state == State.Title);
            _pauseScreen.SetActive(_state == State.Paused);
            _deadScreen.SetActive(_state == State.Dead);
            _winScreen.SetActive(_state == State.Win);
            _controlsPanel.SetActive(false);
            RefreshHudVisibility();
            RefreshDebugLine();
        }

        private void RefreshDebugLine()
        {
            if (_debugLabel == null) return;
            Vector3 mouse = Input.mousePosition;
            string text = "v" + Version + " - " + _state
                + (_state == State.Playing
                    ? (Cursor.lockState == CursorLockMode.Locked
                        ? " - mouse locked"
                        : " - click game to lock mouse")
                    : "")
                + " - key: " + _lastKey
                + " - mouse (" + (int)mouse.x + ","
                + (int)mouse.y + ")";
            if (_state == State.Title && _titleTime > 10f
                && !_anyInputSeen)
                text += "\nno input seen - click Game view";
            _debugLabel.text = text;
        }

        private void RefreshHudVisibility()
        {
            if (_hudRoot == null) return;
            // No HUD until Mark II boots it up; Mark I hides it again.
            bool show = _suit >= 2
                && (_state == State.Playing || _state == State.Paused);
            _hudRoot.SetActive(show);
            if (_crosshair != null)
                _crosshair.gameObject.SetActive(show && _state == State.Playing);
        }

        private void RefreshHud(bool force = false)
        {
            if (_healthFill == null) return;
            _healthFill.fillAmount = Mathf.Clamp01(_health / 100f);
            _energyFill.fillAmount = Mathf.Clamp01(_energy / 100f);
            _suitLabel.text = "SUIT: " + SuitNames[_suit];
            _invLabel.text = "Cells " + _inv["cell"] + "   Scrap " + _inv["scrap"]
                + "   Fuel " + _inv["fuel"] + "   Cores " + _inv["core"];
            _qualityLabel.text = "QUALITY: " + QualityNames[_qualityLevel] + " [F2]";
        }

        private void UpdateObjective()
        {
            if (_objectiveLabel == null) return;
            string text;
            switch (_stage)
            {
                case 0:
                    text = "OBJECTIVE: Collect power cells ("
                        + Mathf.Min(_inv["cell"], 3)
                        + "/3), then use the base workbench [E]";
                    break;
                case 2:
                    text = "OBJECTIVE: Collect scrap plates ("
                        + Mathf.Min(_inv["scrap"], 4)
                        + "/4), then build plating at the workbench [E]";
                    break;
                case 4:
                    text = "OBJECTIVE: Collect fuel canisters ("
                        + Mathf.Min(_inv["fuel"], 2)
                        + "/2), then finish Mark I at the workbench [E]";
                    break;
                case 6:
                    text = "OBJECTIVE: Mark I online - burn through the base door (north tunnel) (hold LEFT MOUSE)";
                    break;
                case 7:
                    text = "OBJECTIVE: Escape through the tunnel to daylight. Mind the turrets!";
                    break;
                case 8:
                    text = "OBJECTIVE: Gather tech cores ("
                        + Mathf.Min(_inv["core"], 3) + "/3) + scrap ("
                        + Mathf.Min(_inv["scrap"], 3)
                        + "/3), build MARK II at the workshop [E]";
                    break;
                case 9:
                    text = "OBJECTIVE: Gather tech cores ("
                        + Mathf.Min(_inv["core"], 4) + "/4) + scrap ("
                        + Mathf.Min(_inv["scrap"], 4)
                        + "/4), build MARK III at the workshop [E]";
                    break;
                case 10:
                    text = "OBJECTIVE: Fly through the rings (" + _ringsDone
                        + "/3) - hold SPACE to fly";
                    break;
                case 11:
                    text = "OBJECTIVE: Reach the landing beacon";
                    break;
                default:
                    text = "OBJECTIVE: Follow the current objective.";
                    break;
            }
            _objectiveLabel.text = text;
        }

        private void SetPrompt(string text)
        {
            if (_promptLabel == null || text == _promptCache) return;
            _promptCache = text;
            _promptLabel.text = _state == State.Playing ? text : "";
        }

        private void ShowHint(string text, float hold)
        {
            if (_hintLabel == null) return;
            _hintLabel.text = text;
            _hintTimer = hold;
            Color c = _hintLabel.color;
            c.a = 1f;
            _hintLabel.color = c;
        }

        private void UpdateHint(float dt)
        {
            if (_hintLabel == null || _hintTimer <= 0f) return;
            _hintTimer -= dt;
            if (_hintTimer <= 0f)
            {
                Color c = _hintLabel.color;
                c.a = Mathf.Max(0f, c.a - dt * 1.5f);
                _hintLabel.color = c;
                if (c.a <= 0f) _hintLabel.text = "";
                else _hintTimer = 0.01f;
            }
        }

        private void DamageFlash()
        {
            if (_damageFlash != null)
                _damageFlash.color = new Color(0.85f, 0.1f, 0.1f, 0.32f);
        }

        private void FlashWhite(float alpha)
        {
            if (_whiteFlash != null)
                _whiteFlash.color = new Color(1f, 1f, 1f, alpha);
        }

        private void FadeOverlays(float dt)
        {
            if (_damageFlash != null && _damageFlash.color.a > 0f)
            {
                Color c = _damageFlash.color;
                c.a = Mathf.Max(0f, c.a - dt * 1.6f);
                _damageFlash.color = c;
            }
            if (_whiteFlash != null && _whiteFlash.color.a > 0f)
            {
                Color c = _whiteFlash.color;
                c.a = Mathf.Max(0f, c.a - dt * 0.55f);
                _whiteFlash.color = c;
            }
        }

        private void SetWinStats(string text)
        {
            if (_winStats != null) _winStats.text = text;
        }
    }
}

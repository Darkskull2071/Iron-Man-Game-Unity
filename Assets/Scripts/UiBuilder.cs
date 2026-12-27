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
        private int _lastObjectiveStage = -1;
        private Text _suitLabel;
        private Text _invLabel;
        private Text _qualityLabel;
        private Text _crosshair;
        private Image _healthFill;
        private Image _energyFill;
        private Text _promptLabel;
        private Text _hintLabel;
        private float _hintTimer;
        private Image _damageFlash;
        private Image _whiteFlash;
        private Image _fadeBlack;
        private Text _introLabel;
        private string _promptCache = "<none>";
        // First button of each menu, pre-selected when the screen
        // opens so keyboard/controller navigation works at once.
        private Button _titleStartButton;
        private Button _pauseResumeButton;
        private Button _deadRespawnButton;
        private Button _winPlayAgainButton;
        private Button _controlsBackButton;

        // Shared menu palette (v0.1.14 polish): one gold accent,
        // one muted blue-grey for secondary text, steel-blue
        // buttons. Every screen draws from these so title, pause,
        // death, win and controls read as one interface.
        private static readonly Color UiAccent =
            new Color(0.95f, 0.80f, 0.45f);
        private static readonly Color UiMuted =
            new Color(0.75f, 0.82f, 0.92f);
        private static readonly Color UiPanel =
            new Color(0.04f, 0.06f, 0.10f, 0.72f);

        // Must never return null: a Text with no font renders
        // nothing at all (the invisible-labels bug). Built-in
        // LegacyRuntime first, then the older Arial built-in,
        // then a dynamic font built from an OS-installed family
        // so some real font is always behind every label.
        private Font UiFont()
        {
            if (_font != null) return _font;
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (_font == null)
                _font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            if (_font == null)
                _font = OsFallbackFont();
            if (_font == null)
                _font = new Font();
            return _font;
        }

        private static Font OsFallbackFont()
        {
            string[] preferred =
            {
                "Segoe UI", "Helvetica Neue", "Arial",
                "Liberation Sans", "DejaVu Sans"
            };
            string[] installed = Font.GetOSInstalledFontNames();
            if (installed != null)
            {
                for (int i = 0; i < preferred.Length; i++)
                    for (int j = 0; j < installed.Length; j++)
                        if (string.Equals(preferred[i], installed[j],
                                System.StringComparison.OrdinalIgnoreCase))
                            return Font.CreateDynamicFontFromOSFont(
                                installed[j], 16);
                if (installed.Length > 0)
                    return Font.CreateDynamicFontFromOSFont(
                        installed[0], 16);
            }
            return Font.CreateDynamicFontFromOSFont("Arial", 16);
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
            label.lineSpacing = 1.12f;
            // No label uses rich-text tags; keep angle brackets in
            // status/objective strings literal instead of parsed.
            label.supportRichText = false;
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

        // Wiring note: onClick stays a UnityAction and is added
        // exactly as before — menu clicks have been fragile
        // (missing EventSystem, v0.1.3), so this polish only
        // changes how buttons look and navigate, never how the
        // click reaches its handler.
        private Button MakeButton(Transform parent, string text, Vector2 pos,
            UnityEngine.Events.UnityAction onClick, float width = 320f)
        {
            var go = new GameObject("Button_" + text, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<Image>();
            // White base so the ColorBlock tints below are the
            // literal on-screen colours, not multipliers of an
            // already-dark image (the old >1 highlight tint was
            // clamped away and hover barely registered).
            image.color = Color.white;
            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            button.transition = Selectable.Transition.ColorTint;
            ColorBlock colors = button.colors;
            colors.normalColor = new Color(0.10f, 0.22f, 0.38f, 0.92f);
            colors.highlightedColor =
                new Color(0.17f, 0.35f, 0.58f, 0.96f);
            colors.pressedColor = new Color(0.55f, 0.40f, 0.14f, 0.98f);
            // Selected (keyboard/controller focus) sits between
            // normal and hover but warmer, so focus is visible
            // even while the mouse hovers a different button.
            colors.selectedColor = new Color(0.24f, 0.34f, 0.50f, 0.96f);
            colors.disabledColor = new Color(0.25f, 0.27f, 0.30f, 0.55f);
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.08f;
            button.colors = colors;
            button.onClick.AddListener(onClick);
            button.onClick.AddListener(() => _audio.PlayUiClick());
            var hover = go.AddComponent<EventTrigger>();
            var hoverEntry = new EventTrigger.Entry
            {
                eventID = EventTriggerType.PointerEnter
            };
            hoverEntry.callback.AddListener(
                _ => _audio.PlayUiHover());
            hover.triggers.Add(hoverEntry);
            var selectEntry = new EventTrigger.Entry
            {
                eventID = EventTriggerType.Select
            };
            selectEntry.callback.AddListener(
                _ => _audio.PlayUiHover());
            hover.triggers.Add(selectEntry);
            Rect(go, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos,
                new Vector2(width, 54f), new Vector2(0.5f, 0.5f));
            MakeText(go.transform, text, 24, new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(width, 54f),
                TextAnchor.MiddleCenter, bold: true);
            return button;
        }

        // Explicit up/down chain with wrap-around for a vertical
        // menu column. Automatic navigation can wander onto
        // hidden or neighbouring-screen buttons; an explicit
        // chain only ever visits this screen's own buttons.
        private static void WireVerticalNavigation(params Button[] buttons)
        {
            int count = buttons.Length;
            for (int i = 0; i < count; i++)
            {
                Navigation nav = buttons[i].navigation;
                nav.mode = Navigation.Mode.Explicit;
                nav.selectOnUp = buttons[(i + count - 1) % count];
                nav.selectOnDown = buttons[(i + 1) % count];
                nav.selectOnLeft = null;
                nav.selectOnRight = null;
                buttons[i].navigation = nav;
            }
        }

        private static void SelectButton(Button button)
        {
            if (button != null && EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(
                    button.gameObject);
        }

        // Centred backing panel + gold rule under the heading,
        // shared by every menu screen. Neither graphic takes
        // raycasts, so buttons above them keep every click.
        private void MakePanel(Transform parent, Vector2 pos, Vector2 size)
        {
            var go = new GameObject("Panel", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<Image>();
            image.color = UiPanel;
            image.raycastTarget = false;
            Rect(go, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos,
                size, new Vector2(0.5f, 0.5f));
        }

        private void MakeAccentRule(Transform parent, Vector2 pos)
        {
            var go = new GameObject("AccentRule", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<Image>();
            image.color = UiAccent;
            image.raycastTarget = false;
            Rect(go, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos,
                new Vector2(180f, 3f), new Vector2(0.5f, 0.5f));
        }

        private GameObject MakeScreen(Transform parent, string name, float dim)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<Image>();
            image.color = new Color(0.02f, 0.03f, 0.05f, dim);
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

            // Opening fade + caption (v0.1.13): above world,
            // below menus so pause stays visible mid-intro.
            _fadeBlack = MakeScreen(c, "FadeBlack", 0f)
                .GetComponent<Image>();
            _fadeBlack.color = new Color(0f, 0f, 0f, 0f);
            _fadeBlack.raycastTarget = false;
            _introLabel = MakeText(c, "", 30,
                new Vector2(0.5f, 0.5f),
                new Vector2(0f, -120f), new Vector2(900f, 44f),
                color: new Color(0.85f, 0.88f, 0.92f));

            BuildHud(c);

            // Prompt + hint (visible before the Mark II HUD exists).
            _promptLabel = MakeText(c, "", 22, new Vector2(0.5f, 0f),
                new Vector2(0f, 92f), new Vector2(900f, 34f));
            _hintLabel = MakeText(c, "", 21, new Vector2(0.5f, 0f),
                new Vector2(0f, 132f), new Vector2(1000f, 34f),
                color: new Color(0.85f, 0.92f, 1f));

            // Title screen: centered, clean (v0.1.10 layout,
            // v0.1.14 panel/accent polish). Button column keeps
            // its 68 px pitch (54 px button + 14 px gap), the
            // same pitch pause/death/win now use.
            _titleScreen = MakeScreen(c, "TitleScreen", 0.42f);
            Transform t = _titleScreen.transform;
            // Wide enough for the longest update-status line.
            MakePanel(t, new Vector2(0f, -45f), new Vector2(880f, 580f));
            MakeText(t, "IRON MAN GAME", 72, center, new Vector2(0f, 150f),
                new Vector2(1100f, 100f), bold: true);
            // Version comes from the const in IronManGame.cs —
            // never hardcode it here or the label goes stale.
            MakeText(t, "Version " + Version, 26, center, new Vector2(0f, 82f),
                new Vector2(600f, 40f), color: UiAccent);
            MakeAccentRule(t, new Vector2(0f, 46f));
            _titleStartButton = MakeButton(t, "▶  START",
                new Vector2(0f, -6f), OnStart);
            var titleControlsButton = MakeButton(t, "CONTROLS",
                new Vector2(0f, -74f), () => ShowControls(State.Title));
            var titleUpdatesButton = MakeButton(t, "CHECK FOR UPDATES",
                new Vector2(0f, -142f), OnCheckForUpdates);
            WireVerticalNavigation(_titleStartButton, titleControlsButton,
                titleUpdatesButton);
            // Pre-select START so controller/keyboard navigation
            // (Ally sticks + A, or Enter) works without a mouse.
            // RefreshScreens re-selects it whenever title shows.
            SelectButton(_titleStartButton);
            _updateStatus = MakeText(t, "", 18, center,
                new Vector2(0f, -192f), new Vector2(1050f, 30f),
                color: new Color(0.80f, 0.90f, 1f));
            var updateButton = MakeButton(t, "UPDATE",
                new Vector2(-112f, -240f), OnUpdateClicked, width: 208f);
            var laterButton = MakeButton(t, "LATER",
                new Vector2(112f, -240f), OnLaterClicked, width: 208f);
            _updateButton = updateButton.gameObject;
            _laterButton = laterButton.gameObject;
            // UPDATE/LATER stay out of the main column chain:
            // they are hidden unless an update is pending, and
            // explicit navigation onto a hidden button stalls.
            // Side-by-side pair instead, up returns to the column.
            Navigation updateNav = updateButton.navigation;
            updateNav.mode = Navigation.Mode.Explicit;
            updateNav.selectOnRight = laterButton;
            updateNav.selectOnUp = titleUpdatesButton;
            updateNav.selectOnDown = _titleStartButton;
            updateButton.navigation = updateNav;
            Navigation laterNav = laterButton.navigation;
            laterNav.mode = Navigation.Mode.Explicit;
            laterNav.selectOnLeft = updateButton;
            laterNav.selectOnUp = titleUpdatesButton;
            laterNav.selectOnDown = _titleStartButton;
            laterButton.navigation = laterNav;
            ShowUpdateButtons(false);
            MakeText(t, "Unity port — fan-made homage, no Marvel assets",
                16, center, new Vector2(0f, -292f), new Vector2(800f, 28f),
                color: UiMuted);

            // Pause. Same 68 px button pitch as the title column.
            _pauseScreen = MakeScreen(c, "PauseScreen", 0.55f);
            Transform p = _pauseScreen.transform;
            MakePanel(p, new Vector2(0f, 22f), new Vector2(520f, 440f));
            MakeText(p, "PAUSED", 54, center, new Vector2(0f, 170f),
                new Vector2(700f, 80f), bold: true);
            MakeAccentRule(p, new Vector2(0f, 118f));
            _pauseResumeButton = MakeButton(p, "RESUME",
                new Vector2(0f, 66f), OnResume);
            var pauseRestartButton = MakeButton(p, "RESTART",
                new Vector2(0f, -2f), OnRestart);
            var pauseControlsButton = MakeButton(p, "CONTROLS",
                new Vector2(0f, -70f), () => ShowControls(State.Paused));
            var pauseMenuButton = MakeButton(p, "MAIN MENU",
                new Vector2(0f, -138f), OnMainMenu);
            WireVerticalNavigation(_pauseResumeButton, pauseRestartButton,
                pauseControlsButton, pauseMenuButton);

            // Death.
            _deadScreen = MakeScreen(c, "DeadScreen", 0.62f);
            Transform d = _deadScreen.transform;
            MakePanel(d, new Vector2(0f, 44f), new Vector2(540f, 320f));
            MakeText(d, "SIGNAL LOST", 54, center, new Vector2(0f, 130f),
                new Vector2(800f, 80f), bold: true,
                color: new Color(1f, 0.45f, 0.4f));
            MakeAccentRule(d, new Vector2(0f, 78f));
            _deadRespawnButton = MakeButton(d, "RESPAWN",
                new Vector2(0f, 14f), OnRespawn);
            var deadMenuButton = MakeButton(d, "MAIN MENU",
                new Vector2(0f, -54f), OnMainMenu);
            WireVerticalNavigation(_deadRespawnButton, deadMenuButton);

            // Win.
            _winScreen = MakeScreen(c, "WinScreen", 0.45f);
            Transform wn = _winScreen.transform;
            MakePanel(wn, new Vector2(0f, 40f), new Vector2(640f, 360f));
            MakeText(wn, "YOU MADE IT OUT", 54, center, new Vector2(0f, 140f),
                new Vector2(900f, 80f), bold: true,
                color: new Color(0.55f, 0.95f, 0.65f));
            MakeAccentRule(wn, new Vector2(0f, 96f));
            _winStats = MakeText(wn, "", 26, center, new Vector2(0f, 62f),
                new Vector2(700f, 40f), color: UiAccent);
            _winPlayAgainButton = MakeButton(wn, "PLAY AGAIN",
                new Vector2(0f, -6f), OnRestart);
            var winMenuButton = MakeButton(wn, "MAIN MENU",
                new Vector2(0f, -74f), OnMainMenu);
            WireVerticalNavigation(_winPlayAgainButton, winMenuButton);

            // Controls panel. Every binding below is checked
            // against the input code in IronManGame.cs (FireHeld,
            // FlyHeld, SprintHeld, HandleMenuKeys, UpdateCombat)
            // and the axes in ProjectSettings/InputManager.asset:
            // arrows ride the Horizontal/Vertical alt buttons,
            // PadFly is the left trigger, PadFire the right.
            _controlsPanel = MakeScreen(c, "ControlsPanel", 0.78f);
            Transform cp = _controlsPanel.transform;
            MakePanel(cp, new Vector2(0f, 34f), new Vector2(1100f, 580f));
            MakeText(cp, "CONTROLS", 48, center, new Vector2(0f, 262f),
                new Vector2(700f, 64f), bold: true);
            MakeAccentRule(cp, new Vector2(0f, 222f));
            MakeText(cp,
                "Move — WASD / Arrow keys · Left stick\n" +
                "Look — Mouse · Right stick\n" +
                "Sprint — Shift · Left stick click\n" +
                "Jump / fly (hold) — Space · A button or Left trigger\n" +
                "Interact / build — E · X button\n" +
                "Cycle suit — Q · Y button\n" +
                "Flamethrower / repulsors — Left mouse · " +
                "Right trigger (RB fallback)\n" +
                "Mark III unibeam (hold, release) — Right mouse · B button\n" +
                "Flashlight — F · LB button\n" +
                "Quality — F2        Fullscreen — F11        Mute — M\n" +
                "Pause / resume — Esc · Start button (B resumes)",
                22, center, new Vector2(0f, 38f), new Vector2(1050f, 340f));
            _controlsBackButton = MakeButton(cp, "BACK",
                new Vector2(0f, -198f), () => SetState(_controlsReturn));
            WireVerticalNavigation(_controlsBackButton);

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
            Rect(bg, Vector2.zero, Vector2.zero, pos, new Vector2(280f, 16f),
                new Vector2(0f, 0.5f));
            var fillGo = new GameObject("Fill", typeof(RectTransform));
            fillGo.transform.SetParent(bg.transform, false);
            var fill = fillGo.AddComponent<Image>();
            fill.color = fillColor;
            fill.type = Image.Type.Filled;
            fill.fillMethod = Image.FillMethod.Horizontal;
            fill.fillOrigin = 0;
            fill.fillAmount = 1f;
            Rect(fillGo, Vector2.zero, Vector2.one, Vector2.zero,
                Vector2.zero, new Vector2(0.5f, 0.5f));
            return fill;
        }

        private void ShowControls(State returnTo)
        {
            _controlsReturn = returnTo;
            _titleScreen.SetActive(false);
            _pauseScreen.SetActive(false);
            _controlsPanel.SetActive(true);
            SelectButton(_controlsBackButton);
        }

        private void RefreshScreens()
        {
            if (_titleScreen == null) return;
            _titleScreen.SetActive(_state == State.Title);
            _pauseScreen.SetActive(_state == State.Paused);
            _deadScreen.SetActive(_state == State.Dead);
            _winScreen.SetActive(_state == State.Win);
            _controlsPanel.SetActive(false);
            // Focus the first button of whichever menu just
            // opened, so sticks/keys navigate immediately (pause
            // used to open with nothing selected). During play,
            // clear focus so A/Enter submit presses cannot fire
            // a hidden menu button.
            switch (_state)
            {
                case State.Title: SelectButton(_titleStartButton); break;
                case State.Paused: SelectButton(_pauseResumeButton); break;
                case State.Dead: SelectButton(_deadRespawnButton); break;
                case State.Win: SelectButton(_winPlayAgainButton); break;
                default:
                    if (EventSystem.current != null)
                        EventSystem.current.SetSelectedGameObject(null);
                    break;
            }
            RefreshHudVisibility();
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
            if (!InteriorPropsEnabled)
            {
                // Empty cave (v0.1.20+): no pickups exist, so
                // quest text would soft-lock the player.
                _objectiveLabel.text =
                    "OBJECTIVE: Empty cave - workbench + tunnel to the outside pad";
                return;
            }
            switch (_stage)
            {
                case 0:
                    text = "OBJECTIVE: Collect power cells ("
                        + Mathf.Min(_inv["cell"], 3)
                        + "/3), then use the cave workbench [E]";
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
                    text = "OBJECTIVE: Mark I online - escape through the tunnel. Mind the turrets!";
                    break;
                case 7:
                    text = "OBJECTIVE: Escape through the tunnel to the end pad. Mind the turrets!";
                    break;
                case 8:
                    text = "OBJECTIVE: Gather tech cores ("
                        + Mathf.Min(_inv["core"], 3) + "/3) + scrap ("
                        + Mathf.Min(_inv["scrap"], 3)
                        + "/3), build MARK II at the cave workshop [E]";
                    break;
                case 9:
                    text = "OBJECTIVE: Gather tech cores ("
                        + Mathf.Min(_inv["core"], 4) + "/4) + scrap ("
                        + Mathf.Min(_inv["scrap"], 4)
                        + "/4), build MARK III at the cave workshop [E]";
                    break;
                case 10:
                    text = "OBJECTIVE: Mark III online - reach the tunnel-end pad";
                    break;
                default:
                    text = "OBJECTIVE: Follow the current objective.";
                    break;
            }
            if (_stage != _lastObjectiveStage)
            {
                bool first = _lastObjectiveStage < 0;
                _lastObjectiveStage = _stage;
                if (!first && _stage != 8 && _audio != null)
                    _audio.PlayObjective();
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

        private void SetFadeBlack(float alpha)
        {
            if (_fadeBlack != null)
                _fadeBlack.color = new Color(0f, 0f, 0f,
                    Mathf.Clamp01(alpha));
        }

        private void SetIntroText(string text)
        {
            if (_introLabel != null) _introLabel.text = text;
        }

        private void SetWinStats(string text)
        {
            if (_winStats != null) _winStats.text = text;
        }
    }
}

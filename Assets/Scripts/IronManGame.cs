using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace IronManGame
{
    /// <summary>
    /// Iron Man Game — Unity port (v0.1.28) of the Godot original.
    ///
    /// Everything (world, player, UI, audio) is built from code at
    /// runtime, exactly like the Godot version: the scene contains a
    /// single bootstrap object with this component. That keeps the
    /// port faithful and avoids hand-authored scene YAML.
    ///
    /// Fan-made homage. No Marvel assets, logos or dialogue.
    /// Models: Kenney CC0 (see Assets/Models license files).
    /// </summary>
    public partial class IronManGame : MonoBehaviour
    {
        public const string Version = "0.1.28";

        private enum State { Title, Playing, Paused, Dead, Win }
        private State _state = State.Title;

        // ---------------------------------------------------------- player
        private GameObject _player;
        private CharacterController _controller;
        private Transform _head;
        private Camera _camera;
        private PostFX _postFx;
        private Light _flashlight;
        private float _yaw = 180f;   // spawn faces -Z (toward the cave door)
        private float _pitch;
        private Vector3 _velocity;
        private float _health = 100f;
        private float _energy = 100f;
        private float _elapsed;
        private float _lastDamageTime = -99f;
        private Vector3 _checkpoint = new Vector3(0f, 0.2f, 7.6f); // v0.1.16 base chamber spawn
        private float _bobTime;
        private float _stepTimer;
        private float _shake;
        // v0.1.26 movement hotfix: mouse-position look fallback
        // state + debug-line refresh timer.
        private Vector3 _lastMousePos;
        private bool _mousePosInit;
        private float _debugTimer;
        // v0.1.27 menu-input diagnostics: last key/mouse seen,
        // title dwell time, one-shot key logs, and per-section
        // Update exception isolation.
        private string _lastKey = "none";
        private Vector3 _diagMousePos;
        private bool _diagMouseInit;
        private float _titleTime;
        private bool _anyInputSeen;
        private readonly HashSet<string> _loggedKeys =
            new HashSet<string>();
        private readonly HashSet<string> _loggedSections =
            new HashSet<string>();
        private static readonly KeyCode[] AllKeys =
            (KeyCode[])System.Enum.GetValues(typeof(KeyCode));
        private bool _wasFlying;
        private float _blastCooldown;
        private float _unibeamCharge;
        private bool _icingWarned;

        // ------------------------------------------------------------ suits
        private static readonly string[] SuitNames =
            { "NO SUIT", "MARK I", "MARK II", "MARK III" };
        private static readonly float[] SuitSpeed = { 5.2f, 4.2f, 6.2f, 7.4f };
        private static readonly float[] SuitSprint = { 7.6f, 5.4f, 9.2f, 11.0f };
        private static readonly float[] SuitArmor = { 0f, 0.55f, 0.65f, 0.78f };
        private static readonly float[] SuitFlightDrain = { 999f, 55f, 16f, 11f };
        private static readonly float[] SuitThrust = { 0f, 15f, 21f, 25f };
        private static readonly Color[] SuitColors =
        {
            new Color(0.25f, 0.25f, 0.28f), new Color(0.42f, 0.43f, 0.45f),
            new Color(0.78f, 0.80f, 0.84f), new Color(0.62f, 0.10f, 0.10f)
        };
        private static readonly Color[] SuitAccent =
        {
            new Color(0.20f, 0.20f, 0.20f), new Color(0.30f, 0.30f, 0.32f),
            new Color(0.45f, 0.75f, 0.95f), new Color(0.95f, 0.72f, 0.25f)
        };
        private readonly bool[] _suitsBuilt = { true, false, false, false };
        private int _suit;

        // ------------------------------------------------------------ quest
        // Stage machine, same numbering as the Godot version.
        private int _stage;
        private readonly Dictionary<string, int> _inv = new Dictionary<string, int>
        {
            { "cell", 0 }, { "scrap", 0 }, { "fuel", 0 }, { "core", 0 }
        };
        private int _ringsDone;
        private bool _escaped;
        private static readonly Vector3 CaveBenchPos = new Vector3(-2.2f, 1f, 0.5f); // v0.1.16 base hall west wall
        private static readonly Vector3 ShopBenchPos = new Vector3(16f, 1f, -55f);

        // ------------------------------------------------------------ world
        private class Pickup
        {
            public GameObject Node;
            public string Kind;
            public bool Taken;
            public float BaseY;
            public float Phase;
        }
        private class Turret
        {
            public GameObject Node;
            public Transform Head;
            public GameObject Muzzle;
            public float Hp = 60f;
            public bool Alive = true;
            public float Timer;
            public float MuzzleTimer;
        }
        private class Projectile
        {
            public GameObject Node;
            public Vector3 Vel;
            public float Life;
            public float Damage;
        }
        private class Ring
        {
            public GameObject Node;
            public Renderer Renderer;
            public Vector3 Pos;
            public bool Done;
        }
        private readonly List<Pickup> _pickups = new List<Pickup>();
        private readonly List<Turret> _turrets = new List<Turret>();
        private readonly List<Projectile> _projectiles = new List<Projectile>();
        private readonly List<Ring> _rings = new List<Ring>();
        private readonly List<GameObject> _clouds = new List<GameObject>();
        private readonly List<Light> _tunnelLamps = new List<Light>();
        // Cave/tunnel wall sconces (v0.1.8): flickered in
        // UpdateAmbientFx, half disabled on F2 Low.
        private readonly List<Light> _wallLights = new List<Light>();
        // Fake-GI bounce fills (v0.1.12): large-range warm points
        // simulating sconce/forge light bouncing off the walls.
        // Disabled on F2 Low.
        private readonly List<Light> _bounceLights = new List<Light>();
        private GameObject _door;
        private Renderer _doorRenderer;
        private float _doorHp = 120f;
        private bool _doorOpen;
        private float _doorDropT = -1f;
        private GameObject _suitFrame;
        private readonly List<GameObject> _suitFrameParts = new List<GameObject>();
        private readonly GameObject[] _stands = new GameObject[4];
        private Light _sun;
        private Light _forgeLight;
        // GPU forge fire (v0.1.9); inactive if compute failed
        // and the CPU particle fire is running instead.
        private GpuForgeFire _gpuFire;
        private Light _flameLight;
        private Light _beamLight;
        private Light _doorAlarmLight;
        private GameObject _beamMesh;
        private float _beamTimer;
        private ParticleSystem _flameFx;
        private ParticleSystem _smokeFx;
        private ParticleSystem _thrusterFx;
        private int _qualityLevel = 1; // 0 Low, 1 Medium (default), 2 High
        // v0.1.21 navmesh-readiness waypoint graph (no guards
        // yet — pathing data ready for when Tucker wants them).
        private NavGraph _navGraph;
        private static readonly string[] QualityNames = { "LOW", "MEDIUM", "HIGH" };

        private ProceduralAudio _audio;
        private float _dripTimer = 5f;
        private float _crackleTimer = 1f;
        private float _alarmTimer;
        private float _hintCooldown;

        // ------------------------------------------------------------ boot

        private void Awake()
        {
            Application.targetFrameRate = 60;
            QualitySettings.vSyncCount = 1;
            _audio = gameObject.AddComponent<ProceduralAudio>();
            // HDRP first (v0.1.12): pipeline must be assigned
            // before any material/light is created. Reflection
            // based; built-in fallback if package not imported.
            SetupHdrp();
            BuildEnvironment();
            BuildPlayer();
            BuildCave();
            BuildTunnelAndOutside();
            BuildWorkshop();
            BuildPickups();
            BuildTurrets();
            BuildRingsAndBeacon();
            _navGraph = NavGraph.Build(TerrainHeight);
            Debug.Log("NavGraph ready: " + _navGraph.NodeCount
                + " waypoints (base/tunnel/valley).");
            BuildReflectionProbe();
            BuildUi();
            ApplyQuality();
            LogMissingScripts(); // v0.1.14 diagnostic
            UpdateDayNight(0f); // title screen at 10:00 sharp
            EquipSuit(0, silent: true);
            SetState(State.Title);
            StartCoroutine(CheckForUpdates(manual: false));
        }

        private void SetState(State state)
        {
            if (_state != state)
                Debug.Log("IronManGame: state " + _state
                    + " -> " + state);
            _state = state;
            if (state == State.Title)
            {
                _titleTime = 0f;
                _anyInputSeen = false;
            }
            bool menu = state != State.Playing;
            Cursor.lockState = menu ? CursorLockMode.None : CursorLockMode.Locked;
            Cursor.visible = menu;
            Time.timeScale = state == State.Paused ? 0f : 1f;
            _mousePosInit = false;
            RefreshScreens();
        }

        private void OnApplicationFocus(bool focused)
        {
            // v0.1.26: alt-tabbing back into the editor during
            // play re-locks instead of leaving mouse-look dead.
            if (focused && _state == State.Playing)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                _mousePosInit = false;
            }
        }

        // ------------------------------------------------------------ input

        // v0.1.26: GetAxisRaw THROWS ArgumentException when an
        // axis is missing from the local InputManager.asset
        // (the updater skip-lists that file, so a stale/default
        // copy can lack the Pad* axes). The throw aborted
        // Update() inside UpdateLook every frame, before
        // UpdateMovement ever ran: cave rendered, objective
        // showed, WASD/mouse dead. Never let an axis kill the
        // frame again.
        private static float SafeAxis(string name)
        {
            try { return Input.GetAxisRaw(name); }
            catch (System.ArgumentException) { return 0f; }
        }

        private bool FireHeld()
        {
            return Input.GetMouseButton(0)
                || SafeAxis("PadFire") > 0.35f
                || Input.GetKey(KeyCode.JoystickButton5); // RB fallback
        }

        private bool FlyHeld()
        {
            return Input.GetKey(KeyCode.Space)
                || SafeAxis("PadFly") > 0.35f
                || Input.GetKey(KeyCode.JoystickButton0); // A: tap jump, hold fly
        }

        private bool SprintHeld()
        {
            return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)
                || Input.GetKey(KeyCode.JoystickButton8); // left stick click
        }

        // v0.1.27: record + log (once per key) every key/mouse
        // press legacy Input actually delivers, so a Console
        // screenshot proves whether input reaches the game at
        // all (focus/handler problem) or dies downstream.
        private void PollInputDiagnostics()
        {
            Vector3 mouse = Input.mousePosition;
            if (_diagMouseInit
                && (mouse - _diagMousePos).sqrMagnitude > 4f)
                _anyInputSeen = true;
            _diagMousePos = mouse;
            _diagMouseInit = true;
            for (int i = 0; i < 3; i++)
            {
                if (!Input.GetMouseButtonDown(i)) continue;
                _anyInputSeen = true;
                _lastKey = "Mouse" + i;
                if (_loggedKeys.Add(_lastKey))
                    Debug.Log("IronManGame: key: " + _lastKey
                        + " at (" + (int)mouse.x + ","
                        + (int)mouse.y + ")");
            }
            foreach (KeyCode key in AllKeys)
            {
                if (key == KeyCode.None) continue;
                bool down;
                try { down = Input.GetKeyDown(key); }
                catch (System.Exception) { continue; }
                if (!down) continue;
                _anyInputSeen = true;
                _lastKey = key.ToString();
                if (_loggedKeys.Add(_lastKey))
                    Debug.Log("IronManGame: key: " + _lastKey);
            }
        }

        // v0.1.27: one throwing section must never silently
        // kill the rest of Update (input included) every frame.
        private void SafeSection(string name, System.Action fn)
        {
            try { fn(); }
            catch (System.Exception e)
            {
                if (_loggedSections.Add(name))
                    Debug.LogError("IronManGame: Update section '"
                        + name + "' threw: " + e);
            }
        }

        private void HandleMenuKeys()
        {
            if (_state == State.Playing)
            {
                if (Input.GetKeyDown(KeyCode.Escape)
                    || Input.GetKeyDown(KeyCode.JoystickButton7)) // Start
                    SetState(State.Paused);
                if (Input.GetKeyDown(KeyCode.E)
                    || Input.GetKeyDown(KeyCode.JoystickButton2)) // X
                    TryInteract();
                if (Input.GetKeyDown(KeyCode.Q)
                    || Input.GetKeyDown(KeyCode.JoystickButton3)) // Y
                    CycleSuit();
                if (Input.GetKeyDown(KeyCode.F)
                    || Input.GetKeyDown(KeyCode.JoystickButton4)) // LB
                    _flashlight.enabled = !_flashlight.enabled;
                if (Input.GetKeyDown(KeyCode.F2)) CycleQuality();
                if (Input.GetKeyDown(KeyCode.F11))
                    Screen.fullScreen = !Screen.fullScreen;
            }
            else if (_state == State.Paused)
            {
                if (Input.GetKeyDown(KeyCode.Escape)
                    || Input.GetKeyDown(KeyCode.Return)
                    || Input.GetKeyDown(KeyCode.KeypadEnter)
                    || Input.GetKeyDown(KeyCode.JoystickButton7)
                    || Input.GetKeyDown(KeyCode.JoystickButton1)) // B
                    SetState(State.Playing);
            }
            else if (_state == State.Title)
            {
                // Belt and braces: START also works from keyboard /
                // controller, not just a mouse click on the button.
                if (Input.GetKeyDown(KeyCode.Return)
                    || Input.GetKeyDown(KeyCode.KeypadEnter)
                    || Input.GetKeyDown(KeyCode.Space)
                    || Input.GetKeyDown(KeyCode.A)
                    || Input.GetKeyDown(KeyCode.JoystickButton7) // Start
                    || Input.GetKeyDown(KeyCode.JoystickButton0)) // A
                    OnStart();
            }
        }

        // ------------------------------------------------------------ loop

        private void Update()
        {
            // v0.1.27: every section isolated; input first.
            SafeSection("diagnostics", PollInputDiagnostics);
            SafeSection("manual-menu", UpdateManualMenu);
            SafeSection("menu-keys", HandleMenuKeys);
            if (_state == State.Title)
                _titleTime += Time.unscaledDeltaTime;

            if (_state == State.Title)
            {
                SafeSection("title-look", () =>
                {
                    // Slow look-around behind the title screen.
                    _yaw = 180f + Mathf.Sin(Time.time * 0.16f) * 32f;
                    _pitch = -4f;
                    ApplyLook();
                });
            }
            _debugTimer -= Time.unscaledDeltaTime;
            if (_debugTimer <= 0f)
            {
                _debugTimer = 0.1f;
                SafeSection("debug-line", RefreshDebugLine);
            }
            if (_state != State.Playing)
            {
                SafeSection("ambient", () => UpdateAmbientFx(0f));
                return;
            }

            // v0.1.26: click in the Game view re-locks the
            // cursor (editor focus loss / Esc unlock left it
            // free with no way back), and a stray timeScale 0
            // can never freeze Playing.
            if (Input.GetMouseButtonDown(0)
                && Cursor.lockState != CursorLockMode.Locked)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                _mousePosInit = false; // avoid look jump
            }
            if (Time.timeScale == 0f) Time.timeScale = 1f;

            float dt = Time.deltaTime;
            _elapsed += dt;
            _hintCooldown = Mathf.Max(0f, _hintCooldown - dt);
            _blastCooldown = Mathf.Max(0f, _blastCooldown - dt);

            SafeSection("look", () => UpdateLook(dt));
            SafeSection("movement", () => UpdateMovement(dt));
            SafeSection("pickups", UpdatePickups);
            SafeSection("turrets", () => UpdateTurrets(dt));
            SafeSection("projectiles", () => UpdateProjectiles(dt));
            SafeSection("combat", () => UpdateCombat(dt));
            SafeSection("triggers", UpdateTriggers);
            SafeSection("prompt", UpdatePrompt);
            SafeSection("ambient", () => UpdateAmbientFx(dt));

            if (_elapsed - _lastDamageTime > 5f && _health > 0f)
                _health = Mathf.Min(100f, _health + 5f * dt);
            SafeSection("hud", () => RefreshHud());
        }

        private void ApplyLook()
        {
            _player.transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
            _head.localRotation = Quaternion.Euler(_pitch, 0f, 0f);
        }

        private void UpdateLook(float dt)
        {
            float mx = SafeAxis("Mouse X");
            float my = SafeAxis("Mouse Y");
            _yaw += mx * 2.2f;
            _pitch -= my * 2.2f;
            // v0.1.26 fallback: if the Mouse axes read zero
            // (missing/dead in InputManager), derive look from
            // raw mouse-position movement instead.
            Vector3 mousePos = Input.mousePosition;
            if (_mousePosInit && mx == 0f && my == 0f)
            {
                Vector3 delta = mousePos - _lastMousePos;
                // Ignore teleports (cursor lock recentring).
                if (delta.sqrMagnitude < 40000f)
                {
                    _yaw += delta.x * 0.12f;
                    _pitch -= delta.y * 0.12f;
                }
            }
            _lastMousePos = mousePos;
            _mousePosInit = true;
            // Right stick (ROG Ally / Xbox pad).
            _yaw += SafeAxis("PadLookX") * 150f * dt;
            _pitch += SafeAxis("PadLookY") * 110f * dt;
            _pitch = Mathf.Clamp(_pitch, -85f, 85f);
            ApplyLook();
        }

        private void UpdateMovement(float dt)
        {
            // v0.1.26: direct WASD/arrows first-class, axes
            // additive -- dead/missing axes can no longer
            // freeze the player.
            float ix = SafeAxis("Horizontal") + SafeAxis("PadMoveX");
            float iz = SafeAxis("Vertical") - SafeAxis("PadMoveY");
            if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) ix -= 1f;
            if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) ix += 1f;
            if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) iz -= 1f;
            if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) iz += 1f;
            var wishLocal = new Vector3(
                Mathf.Clamp(ix, -1f, 1f), 0f, Mathf.Clamp(iz, -1f, 1f));
            if (wishLocal.magnitude > 1f) wishLocal.Normalize();
            Vector3 wish = _player.transform.TransformDirection(wishLocal);

            float speed = SprintHeld() ? SuitSprint[_suit] : SuitSpeed[_suit];
            _velocity.x = wish.x * speed;
            _velocity.z = wish.z * speed;

            bool flying = false;
            if (_suit > 0 && FlyHeld() && _energy > 1f)
            {
                float thrust = SuitThrust[_suit];
                if (_suit == 2 && _player.transform.position.y > 30f)
                {
                    // Mark II icing problem, faithfully reproduced.
                    thrust = 4f;
                    if (!_icingWarned)
                    {
                        _icingWarned = true;
                        ShowHint("WARNING: Mark II icing above 30 m - descend.", 4.5f);
                    }
                }
                _velocity.y = Mathf.MoveTowards(_velocity.y, thrust, 38f * dt);
                _energy = Mathf.Max(0f, _energy - SuitFlightDrain[_suit] * dt);
                flying = true;
                if (wishLocal.z > 0.1f)
                {
                    Vector3 fwd = _camera.transform.forward;
                    _velocity.x += fwd.x * speed * 0.9f;
                    _velocity.z += fwd.z * speed * 0.9f;
                }
            }
            else
            {
                _velocity.y -= 18f * dt;
                if (_controller.isGrounded)
                {
                    _velocity.y = -0.5f;
                    _energy = Mathf.Min(100f, _energy + 26f * dt);
                    if (Input.GetKeyDown(KeyCode.Space)
                        || Input.GetKeyDown(KeyCode.JoystickButton0))
                        _velocity.y = 7.2f;
                }
            }
            if (_thrusterFx != null)
            {
                ParticleSystem.EmissionModule em = _thrusterFx.emission;
                em.enabled = flying;
            }
            if (flying && !_wasFlying) _audio.Play("thruster", 1f, -2f);
            _wasFlying = flying;

            _controller.Move(_velocity * dt);

            // Head bob + footsteps.
            bool walking = _controller.isGrounded && wishLocal.magnitude > 0.1f;
            if (walking)
            {
                _bobTime += dt * speed * 1.35f;
                _camera.transform.localPosition =
                    new Vector3(0f, Mathf.Sin(_bobTime) * 0.035f, 0f);
                _stepTimer -= dt;
                if (_stepTimer <= 0f)
                {
                    _stepTimer = speed < 6f ? 0.42f : 0.32f;
                    float[] stepPitch = { 1.15f, 0.62f, 0.9f, 0.95f };
                    _audio.Play("step",
                        stepPitch[_suit] * Random.Range(0.94f, 1.06f),
                        _suit == 1 ? 2f : 0f);
                    if (_suit == 1)
                        _audio.Play("clank", Random.Range(0.7f, 0.85f), -13f);
                }
            }
            else
            {
                Vector3 cp = _camera.transform.localPosition;
                cp.y = Mathf.MoveTowards(cp.y, 0f, dt * 0.2f);
                _camera.transform.localPosition = cp;
            }
            _shake = Mathf.MoveTowards(_shake, 0f, dt * 1.8f);
            Vector3 camPos = _camera.transform.localPosition;
            camPos.x = Random.Range(-1f, 1f) * 0.02f * _shake;
            _camera.transform.localPosition = camPos;

            UpdateBody(dt, flying, wishLocal.magnitude, speed);

            if (_player.transform.position.y < -12f)
            {
                _controller.enabled = false;
                _player.transform.position = _checkpoint;
                _controller.enabled = true;
                _velocity = Vector3.zero;
            }
        }

        private void UpdateAmbientFx(float dt)
        {
            // Day/night clock (v0.1.9): dt is 0 outside Playing,
            // so the cycle pauses on menus/title.
            UpdateDayNight(dt);
            if (_forgeLight != null)
                _forgeLight.intensity = (2.1f + Mathf.Sin(Time.time * 11f) * 0.28f
                    + Mathf.Sin(Time.time * 23f + 1.3f) * 0.12f
                    + Random.Range(-0.06f, 0.06f)) * PointLightScale;
            // Wall sconces (base 1.15 -> 1.70 in v0.1.11 so
            // pools overlap walls/floor): gentle per-light
            // flicker, phase-offset so they never pulse in unison.
            for (int i = 0; i < _wallLights.Count; i++)
                _wallLights[i].intensity = (1.70f
                    + Mathf.Sin(Time.time * 9f + i * 1.7f) * 0.08f
                    + Mathf.Sin(Time.time * 23f + i * 3.1f) * 0.03f)
                    * PointLightScale;
            // Pickup bob/spin (also behind the title screen).
            foreach (Pickup p in _pickups)
            {
                if (p.Taken) continue;
                if (Vector3.Distance(_player.transform.position,
                        p.Node.transform.position) > 30f) continue;
                p.Node.transform.Rotate(0f, 90f * Time.deltaTime, 0f);
                Vector3 pos = p.Node.transform.position;
                pos.y = p.BaseY + Mathf.Sin(Time.time * 3f + p.Phase) * 0.12f;
                p.Node.transform.position = pos;
            }
            foreach (Ring r in _rings)
                if (!r.Done) r.Node.transform.Rotate(0f, 0f, 40f * Time.deltaTime);
            if (_beamTimer > 0f)
            {
                _beamTimer -= Time.deltaTime;
                if (_beamTimer <= 0f && _beamMesh != null) _beamMesh.SetActive(false);
                if (_beamLight != null)
                {
                    _beamLight.intensity =
                        Mathf.MoveTowards(_beamLight.intensity, 0f,
                            26f * PointLightScale * Time.deltaTime);
                    if (_beamLight.intensity <= 0.01f) _beamLight.enabled = false;
                }
            }
            // Door drop animation.
            if (_doorDropT >= 0f && _door != null)
            {
                _doorDropT += Time.deltaTime / 0.9f;
                float t = Mathf.Clamp01(_doorDropT);
                Vector3 dp = _door.transform.position;
                dp.y = Mathf.Lerp(1.8f, -2.4f, t);
                _door.transform.position = dp;
                _door.transform.rotation = Quaternion.Euler(28f * t, 0f, 0f);
                if (t >= 1f) _doorDropT = -1f;
            }
            foreach (GameObject cloud in _clouds)
            {
                cloud.transform.position += Vector3.right * (0.55f * Time.deltaTime);
                if (cloud.transform.position.x > 135f)
                {
                    Vector3 cp = cloud.transform.position;
                    cp.x = -135f;
                    cloud.transform.position = cp;
                }
            }
            // Alarm lighting.
            if (_doorAlarmLight != null)
            {
                if (_escaped) _doorAlarmLight.intensity = 0.25f * PointLightScale;
                else if (_doorOpen)
                    _doorAlarmLight.intensity = (1.1f + Mathf.Sin(Time.time * 12f) * 0.7f) * PointLightScale;
                else if (_stage >= 6)
                    _doorAlarmLight.intensity = (0.6f + Mathf.Sin(Time.time * 5f) * 0.3f) * PointLightScale;
            }
            if (_state != State.Playing) return;
            if (_doorOpen && !_escaped)
            {
                foreach (Light lamp in _tunnelLamps)
                {
                    lamp.color = new Color(1f, 0.30f, 0.18f);
                    lamp.intensity = (1.2f + Mathf.Sin(Time.time * 12f) * 0.6f) * PointLightScale;
                }
                _alarmTimer -= dt;
                if (_alarmTimer <= 0f)
                {
                    _alarmTimer = 2.3f;
                    _audio.Play("alarm", 1f, -7f);
                }
            }
            // Cave ambience: drips + forge crackle.
            if (_player.transform.position.z > -14f)
            {
                _dripTimer -= dt;
                if (_dripTimer <= 0f)
                {
                    _dripTimer = Random.Range(4f, 11f);
                    _audio.Play("drip", Random.Range(0.85f, 1.2f), -5f);
                }
                if (Vector3.Distance(_player.transform.position,
                        new Vector3(6.2f, 1.6f, 5.93f)) < 14f)
                {
                    _crackleTimer -= dt;
                    if (_crackleTimer <= 0f)
                    {
                        _crackleTimer = Random.Range(0.35f, 1.3f);
                        _audio.Play("crackle", Random.Range(0.8f, 1.5f), -9f);
                    }
                }
            }
            UpdateHint(dt);
            FadeOverlays(dt);
        }

        // ------------------------------------------------------------ pickups

        private void UpdatePickups()
        {
            foreach (Pickup p in _pickups)
            {
                if (p.Taken) continue;
                if (Vector3.Distance(_player.transform.position,
                        p.Node.transform.position) > 1.8f) continue;
                p.Taken = true;
                p.Node.SetActive(false);
                _audio.Play("pickup", p.Kind == "medkit" ? 0.8f : 1f);
                if (p.Kind == "medkit")
                {
                    _health = Mathf.Min(100f, _health + 45f);
                    ShowHint("Medkit: +45 health.", 2.5f);
                }
                else
                {
                    _inv[p.Kind]++;
                    string label = p.Kind == "cell" ? "Power cell"
                        : p.Kind == "scrap" ? "Scrap plate"
                        : p.Kind == "fuel" ? "Fuel canister" : "Tech core";
                    ShowHint(label + " collected (" + _inv[p.Kind] + ").", 2.5f);
                }
                UpdateObjective();
            }
        }

        private string NearestBench()
        {
            if (Vector3.Distance(_player.transform.position, CaveBenchPos) < 3.4f)
                return "cave";
            if (Vector3.Distance(_player.transform.position, ShopBenchPos) < 3.4f)
                return "shop";
            return "";
        }

        private void UpdatePrompt()
        {
            string bench = NearestBench();
            string text = "";
            if (bench == "cave") text = "[E]  Base workbench - build";
            else if (bench == "shop") text = "[E]  Workshop bench - build   •   [Q] cycle suit";
            else if (_stage == 6 && !_doorOpen && _player.transform.position.z > -16f)
                text = "Hold LEFT MOUSE - burn through the cave door";
            SetPrompt(text);
        }

        private void UpdateTriggers()
        {
            if (!_escaped && _player.transform.position.z < -35f)
            {
                _escaped = true;
                _checkpoint = new Vector3(16f, 0.2f, -47f);
                _stage = 8;
                FlashWhite(0.85f);
                _audio.Play("win", 1f, -4f);
                ShowHint("Escaped. Head east to the workshop and gather parts for Mark II.", 6f);
                UpdateObjective();
            }
            if (_stage == 10)
            {
                foreach (Ring r in _rings)
                {
                    if (r.Done) continue;
                    if (Vector3.Distance(_player.transform.position, r.Pos) > 3f) continue;
                    r.Done = true;
                    _ringsDone++;
                    r.Renderer.sharedMaterial = Mat(
                        new Color(0.35f, 1f, 0.55f), 0.3f, 0.2f, 2.6f);
                    _audio.Play("ring");
                    ShowHint("Ring " + _ringsDone + "/3 cleared.", 3.5f);
                    if (_ringsDone >= 3) _stage = 11;
                    UpdateObjective();
                }
            }
            if (_stage == 11)
            {
                Vector3 p = _player.transform.position;
                float dx = p.x, dz = p.z + 100f;
                if (dx * dx + dz * dz < 17.64f) Win();
            }
        }

        // ------------------------------------------------------------ quest

        private bool Has(string kind, int amount) { return _inv[kind] >= amount; }
        private void Spend(string kind, int amount) { _inv[kind] -= amount; }

        private void BenchHint(string text)
        {
            if (_hintCooldown > 0f) return;
            _hintCooldown = 6f;
            ShowHint(text, 4f);
        }

        private void TryInteract()
        {
            string bench = NearestBench();
            if (bench == "cave") CaveBench();
            else if (bench == "shop") ShopBench();
            UpdateObjective();
            RefreshHud(force: true);
        }

        private void CaveBench()
        {
            if (_stage == 0)
            {
                if (!Has("cell", 3))
                {
                    BenchHint("Need 3 power cells (cyan glow). You have " + _inv["cell"] + ".");
                    return;
                }
                Spend("cell", 3);
                _audio.Play("build");
                _audio.Play("clank", Random.Range(0.9f, 1.1f), -3f);
                ShowSuitFramePart("ReactorRing");
                ShowHint("Mini reactor built and docked. Next: collect 4 scrap plates from the side tunnels.", 5f);
                _stage = 2;
            }
            else if (_stage == 2)
            {
                if (!Has("scrap", 4))
                {
                    BenchHint("Need 4 scrap plates for the armor. You have " + _inv["scrap"] + ".");
                    return;
                }
                Spend("scrap", 4);
                _audio.Play("build");
                _audio.Play("clank", Random.Range(0.9f, 1.1f), -3f);
                foreach (string part in new[]
                    { "Torso", "ArmL", "ArmR", "PauldronL", "PauldronR",
                      "ChestPlate", "Abs0", "Abs1", "Abs2" })
                    ShowSuitFramePart(part);
                ShowHint("Plating built. Next: collect 2 fuel canisters (red drums).", 5f);
                _stage = 4;
            }
            else if (_stage == 4)
            {
                if (!Has("fuel", 2))
                {
                    BenchHint("Need 2 fuel canisters for the boot rockets. You have " + _inv["fuel"] + ".");
                    return;
                }
                Spend("fuel", 2);
                _audio.Play("build");
                _audio.Play("clank", Random.Range(0.9f, 1.1f), -3f);
                _suitsBuilt[1] = true;
                ShowStand(1);
                EquipSuit(1);
                _stage = 6;
                if (_suitFrame != null) _suitFrame.SetActive(false);
                ShowHint("Mark I equipped. Hold LEFT MOUSE to burn the door; hold SPACE for a rocket burst.", 6f);
            }
            else if (_stage >= 6) BenchHint("Mark I is built. Burn through the base door, north past the crossroads.");
            else BenchHint("Keep gathering parts for the suit.");
        }

        private void ShopBench()
        {
            if (_stage == 8)
            {
                if (!Has("core", 3) || !Has("scrap", 3))
                {
                    BenchHint("Mark II needs 3 tech cores and 3 scrap. Cores: "
                        + _inv["core"] + ". Scrap: " + _inv["scrap"] + ".");
                    return;
                }
                Spend("core", 3); Spend("scrap", 3);
                _suitsBuilt[2] = true;
                ShowStand(2);
                EquipSuit(2);
                _stage = 9;
                _audio.Play("build");
                _audio.Play("clank", Random.Range(0.9f, 1.1f), -3f);
                ShowHint("Mark II equipped. Hold SPACE to fly; avoid icing above 30 m.", 6f);
            }
            else if (_stage == 9)
            {
                if (!Has("core", 4) || !Has("scrap", 4))
                {
                    BenchHint("Mark III needs 4 tech cores and 4 scrap. Cores: "
                        + _inv["core"] + ". Scrap: " + _inv["scrap"] + ".");
                    return;
                }
                Spend("core", 4); Spend("scrap", 4);
                _suitsBuilt[3] = true;
                ShowStand(3);
                EquipSuit(3);
                _stage = 10;
                _audio.Play("build");
                _audio.Play("clank", Random.Range(0.9f, 1.1f), -3f);
                ShowHint("Mark III equipped. Hold RIGHT MOUSE to charge the unibeam. Fly through 3 rings.", 6f);
            }
            else BenchHint("Press Q to cycle built suits.");
        }

        private void ShowSuitFramePart(string partName)
        {
            foreach (GameObject part in _suitFrameParts)
                if (part.name == partName) part.SetActive(true);
        }

        private void ShowStand(int mark)
        {
            if (mark >= 1 && mark < _stands.Length && _stands[mark] != null)
                _stands[mark].SetActive(true);
        }

        private void EquipSuit(int mark, bool silent = false)
        {
            _suit = mark;
            _energy = 100f;
            ApplyBodySuit(mark);
            RefreshHudVisibility();
            RefreshHud(force: true);
            if (!silent)
            {
                _audio.Play("equip");
                _audio.Play("clank", 0.8f, -4f);
                _shake = Mathf.Min(1f, _shake + 0.5f);
            }
        }

        private void CycleSuit()
        {
            var built = new List<int>();
            for (int i = 1; i < 4; i++)
                if (_suitsBuilt[i]) built.Add(i);
            if (built.Count < 2)
            {
                if (built.Count == 1) ShowHint("Only one suit built so far.", 3f);
                return;
            }
            int idx = built.IndexOf(_suit);
            int next = built[(idx + 1) % built.Count];
            EquipSuit(next);
            ShowHint(next == 1 ? "Mark I equipped."
                : next == 2 ? "Mark II equipped. Mind the icing ceiling."
                : "Mark III equipped.", 3f);
        }

        // ------------------------------------------------------------ combat

        private Vector3 AimDir() { return _camera.transform.forward; }

        private void UpdateCombat(float dt)
        {
            if (_flameLight != null) _flameLight.enabled = false;
            SetEmission(_flameFx, false);
            SetEmission(_smokeFx, false);
            if (_suit == 0) return;

            if (_suit == 1)
            {
                if (FireHeld())
                {
                    SetEmission(_flameFx, true);
                    if (_flameLight != null)
                    {
                        _flameLight.enabled = true;
                        _flameLight.intensity = (2.6f + Random.Range(-0.4f, 0.4f)) * PointLightScale;
                    }
                    if (_blastCooldown <= 0f)
                    {
                        _blastCooldown = 0.16f;
                        _audio.Play("flame", Random.Range(0.92f, 1.08f), -3f);
                    }
                    FlameDamage(42f * dt);
                }
            }
            else if (FireHeld() && _blastCooldown <= 0f)
            {
                _blastCooldown = _suit == 2 ? 0.24f : 0.18f;
                FireRepulsor();
            }

            if (_suit == 3)
            {
                bool charging = Input.GetMouseButton(1)
                    || Input.GetKey(KeyCode.JoystickButton1); // B
                if (charging)
                {
                    _unibeamCharge = Mathf.Min(1f, _unibeamCharge + dt * 0.9f);
                    SetChestGlowScale(1f + _unibeamCharge * 1.6f);
                }
                else if (_unibeamCharge > 0.25f)
                {
                    FireUnibeam(_unibeamCharge);
                    _unibeamCharge = 0f;
                    SetChestGlowScale(1f);
                }
                else
                {
                    _unibeamCharge = 0f;
                    SetChestGlowScale(1f);
                }
            }
        }

        private static void SetEmission(ParticleSystem ps, bool on)
        {
            if (ps == null) return;
            ParticleSystem.EmissionModule em = ps.emission;
            em.enabled = on;
        }

        private void FlameDamage(float amount)
        {
            Vector3 origin = _camera.transform.position;
            Vector3 dir = AimDir();
            if (!_doorOpen)
            {
                Vector3 toDoor = new Vector3(0f, 1.8f, -13.5f) - origin;
                if (toDoor.magnitude < 11f
                    && Vector3.Dot(dir, toDoor.normalized) > 0.86f)
                {
                    SetEmission(_smokeFx, true);
                    _shake = Mathf.Min(1f, _shake + 0.35f);
                    DamageDoor(amount);
                }
            }
            foreach (Turret t in _turrets)
            {
                if (!t.Alive) continue;
                Vector3 tp = t.Node.transform.position + Vector3.up * 0.85f;
                Vector3 toT = tp - origin;
                if (toT.magnitude < 11f
                    && Vector3.Dot(dir, toT.normalized) > 0.90f)
                    DamageTurret(t, amount);
            }
        }

        private void FireRepulsor()
        {
            _audio.Play("repulsor", Random.Range(0.96f, 1.05f));
            var node = new GameObject("RepulsorBolt");
            node.transform.position =
                _camera.transform.position + AimDir() * 0.8f;
            var bolt = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(bolt.GetComponent<Collider>());
            bolt.transform.SetParent(node.transform, false);
            bolt.transform.localScale = Vector3.one * 0.28f;
            bolt.GetComponent<Renderer>().sharedMaterial =
                Mat(new Color(0.65f, 0.92f, 1f), 0.2f, 0f, 3.6f);
            var light = node.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = new Color(0.55f, 0.85f, 1f);
            light.intensity = 1.4f * PointLightScale;
            light.range = 6f;
            _projectiles.Add(new Projectile
            {
                Node = node,
                Vel = AimDir() * 46f,
                Life = 2.2f,
                Damage = _suit == 2 ? 26f : 34f
            });
        }

        private void FireUnibeam(float charge)
        {
            _audio.Play("door");
            Vector3 origin = _camera.transform.position;
            Vector3 dir = AimDir();
            if (_beamMesh != null)
            {
                _beamMesh.SetActive(true);
                _beamMesh.transform.position = origin + dir * 21f;
                _beamMesh.transform.rotation =
                    Quaternion.FromToRotation(Vector3.up, dir);
                _beamTimer = 0.28f;
            }
            if (_beamLight != null)
            {
                _beamLight.enabled = true;
                _beamLight.intensity = 3f * PointLightScale;
                _beamLight.transform.position = origin + dir * 3f;
            }
            float damage = 90f * charge + 30f;
            if (!_doorOpen)
            {
                Vector3 toDoor = new Vector3(0f, 1.8f, -13.5f) - origin;
                if (Vector3.Dot(dir, toDoor.normalized) > 0.92f)
                    DamageDoor(damage);
            }
            foreach (Turret t in _turrets)
            {
                if (!t.Alive) continue;
                Vector3 tp = t.Node.transform.position + Vector3.up * 0.85f;
                Vector3 toT = tp - origin;
                if (toT.magnitude < 45f
                    && Vector3.Dot(dir, toT.normalized) > 0.94f)
                    DamageTurret(t, damage);
            }
        }

        private void UpdateProjectiles(float dt)
        {
            for (int i = _projectiles.Count - 1; i >= 0; i--)
            {
                Projectile p = _projectiles[i];
                p.Node.transform.position += p.Vel * dt;
                p.Life -= dt;
                Vector3 pos = p.Node.transform.position;
                bool dead = p.Life <= 0f || pos.y < 0.05f;
                if (!dead && !_doorOpen && Mathf.Abs(pos.x) < 2.1f
                    && pos.y > 0f && pos.y < 4.3f
                    && Mathf.Abs(pos.z + 13.5f) < 0.6f)
                {
                    DamageDoor(p.Damage);
                    dead = true;
                }
                if (!dead)
                {
                    foreach (Turret t in _turrets)
                    {
                        if (!t.Alive) continue;
                        Vector3 tp = t.Node.transform.position + Vector3.up * 0.85f;
                        if (Vector3.Distance(pos, tp) < 0.85f)
                        {
                            DamageTurret(t, p.Damage);
                            dead = true;
                            break;
                        }
                    }
                }
                if (dead)
                {
                    Destroy(p.Node);
                    _projectiles.RemoveAt(i);
                }
            }
        }

        private void DamageDoor(float amount)
        {
            if (_doorOpen) return;
            _doorHp -= amount;
            if (_doorRenderer != null)
            {
                float heat = Mathf.Clamp01(1f - _doorHp / 120f);
                _doorRenderer.sharedMaterial = Mat(
                    Color.Lerp(new Color(0.42f, 0.44f, 0.48f),
                        new Color(0.85f, 0.46f, 0.24f), heat),
                    0.55f, 0.7f, heat * 1.4f, "metal");
            }
            if (_doorHp > 0f) return;
            _doorOpen = true;
            _stage = 7;
            _audio.Play("door");
            _audio.Play("clank", 0.65f, 2f);
            _audio.Play("alarm", 1f, -5f);
            _alarmTimer = 2.3f;
            _shake = 1.6f;
            _doorDropT = 0f;
            Collider col = _door.GetComponent<Collider>();
            if (col != null) Destroy(col);
            ShowHint("Door destroyed. Escape through the tunnel - watch for turrets.", 4.5f);
            UpdateObjective();
        }

        private void DamageTurret(Turret t, float amount)
        {
            if (!t.Alive) return;
            t.Hp -= amount;
            if (t.Hp > 0f) return;
            t.Alive = false;
            _audio.Play("door");
            t.Node.transform.rotation = Quaternion.Euler(0f, 180f, 40f);
            t.Node.transform.position += Vector3.down * 0.25f;
            ShowHint("Turret destroyed.", 2.5f);
        }

        private void UpdateTurrets(float dt)
        {
            if (_stage < 6) return;
            foreach (Turret t in _turrets)
            {
                if (t.MuzzleTimer > 0f)
                {
                    t.MuzzleTimer -= dt;
                    if (t.MuzzleTimer <= 0f && t.Muzzle != null)
                        t.Muzzle.SetActive(false);
                }
                if (!t.Alive) continue;
                Vector3 target = _player.transform.position + Vector3.up * 1.2f;
                float dist = Vector3.Distance(
                    t.Node.transform.position, _player.transform.position);
                if (dist >= 22f) continue;
                // Model barrels point along local -Z; LookAt aims +Z,
                // so flip 180 degrees after aiming.
                t.Head.LookAt(target);
                t.Head.Rotate(0f, 180f, 0f);
                t.Timer -= dt;
                if (t.Timer > 0f) continue;
                t.Timer = 1.15f;
                float dmg = Mathf.Clamp(13f - dist * 0.32f, 4f, 12f);
                if (t.Muzzle != null)
                {
                    t.Muzzle.SetActive(true);
                    t.MuzzleTimer = 0.07f;
                }
                _audio.Play("turret", Random.Range(0.92f, 1.08f), -4f);
                TakeDamage(dmg);
            }
        }

        private void TakeDamage(float amount)
        {
            if (_state != State.Playing) return;
            _health -= amount * (1f - SuitArmor[_suit]);
            _lastDamageTime = _elapsed;
            DamageFlash();
            _audio.Play("hit");
            if (_health <= 0f)
            {
                _health = 0f;
                SetState(State.Dead);
            }
            RefreshHud(force: true);
        }

        private void Win()
        {
            _audio.Play("win");
            SetWinStats("Escape time: " + FormatTime(_elapsed));
            SetState(State.Win);
        }

        private static string FormatTime(float seconds)
        {
            int total = (int)seconds;
            return string.Format("{0:00}:{1:00}", total / 60, total % 60);
        }

        // ------------------------------------------------------------ menu actions

        private void OnStart()
        {
            // v0.1.6: don't start mid-install — the updater is
            // overwriting project files; starting now could play a
            // half-updated mix. The check phase doesn't block.
            if (_installing)
            {
                SetUpdateStatus("Updating — one moment, sir...");
                return;
            }
            _yaw = 180f;
            _pitch = 0f;
            ApplyLook();
            if (_controller != null) _controller.enabled = true;
            SetState(State.Playing);
            ShowHint("Collect 3 power cells, then use the cave workbench [E].", 5f);
            UpdateObjective();
        }

        private void OnResume()
        {
            if (_controller != null) _controller.enabled = true;
            SetState(State.Playing);
        }

        private void OnRestart()
        {
            Time.timeScale = 1f;
            SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
        }

        private void OnMainMenu() { OnRestart(); } // fresh scene boots to title

        private void OnRespawn()
        {
            _health = 100f;
            _energy = 100f;
            _velocity = Vector3.zero;
            _controller.enabled = false;
            _player.transform.position = _checkpoint;
            _controller.enabled = true;
            SetState(State.Playing);
            RefreshHud(force: true);
        }

        private void CycleQuality()
        {
            _qualityLevel = (_qualityLevel + 1) % 3;
            ApplyQuality();
            ShowHint("Quality: " + QualityNames[_qualityLevel], 2f);
            RefreshHud(force: true);
        }

        // F2 quality tiers. Everything is set in code at runtime
        // (startup = Medium, F2 cycles) so shadows look the same
        // regardless of the editor's generated QualitySettings.
        //
        // Soft directional shadows (v0.1.5): the sun is
        // LightShadows.Soft and every tier keeps
        // ShadowQuality.All (soft PCF) -- Low drops resolution /
        // distance instead of going hard-edged. Built-in RP soft
        // shadows are PCF: the blur radius scales with shadow-map
        // texel size, so a shorter shadowDistance + cascades keep
        // the cave sun-patch edge soft but defined, while distant
        // valley shadows get progressively softer. This is not
        // contact-hardening; edges near the caster stay fairly
        // crisp, which is what we want for the roof-crack shaft.
        //
        //   tier    map    dist  cascades  splits (of distance)
        //   Low     1024   55m   2         0.15
        //   Medium  2048   90m   4         0.07 / 0.20 / 0.47
        //   High    4096   140m  4         0.05 / 0.15 / 0.35
        //
        // Medium covers cave + tunnel + most of the valley from
        // any viewpoint (valley is ~110m deep) without wasting
        // texels; High reaches the beacon from the tunnel mouth.
        private void ApplyQuality()
        {
            // v0.1.21: F2 grass density (Low hides every
            // other tuft; terrain mesh itself is one draw).
            for (int i = 0; i < _grassTufts.Count; i++)
                _grassTufts[i].SetActive(
                    _qualityLevel > 0 || i % 2 == 0);
            if (HdrpActive)
            {
                // HDRP quality (v0.1.12): pipeline asset owns
                // shadows/volumetrics; F2 switches camera AA
                // (FXAA Low, TAA Medium/High), sconce/bounce
                // halves, and fire counts. MSAA stays off.
                QualitySettings.antiAliasing = 0;
                HdrpCameraAa(_qualityLevel);
                for (int i = 0; i < _wallLights.Count; i++)
                    _wallLights[i].enabled =
                        _qualityLevel > 0 || i % 2 == 0;
                for (int i = 0; i < _bounceLights.Count; i++)
                    _bounceLights[i].enabled = _qualityLevel > 0;
                if (_gpuFire != null)
                    _gpuFire.SetQuality(_qualityLevel);
                if (_shaftDust != null)
                {
                    ParticleSystem.MainModule dustMain =
                        _shaftDust.main;
                    dustMain.maxParticles =
                        _qualityLevel == 0 ? 45 : 110;
                }
                return;
            }
            QualitySettings.shadows = ShadowQuality.All;
            QualitySettings.shadowProjection = ShadowProjection.StableFit;
            // No baked lighting in this project, so shadowmask
            // mode is moot; leave the editor default untouched.
            int sunShadowMap;
            switch (_qualityLevel)
            {
                case 0: // Low: soft, just smaller + nearer
                    QualitySettings.shadowDistance = 55f;
                    QualitySettings.shadowResolution = ShadowResolution.Low;
                    QualitySettings.shadowCascades = 2;
                    QualitySettings.shadowCascade2Split = 0.15f;
                    QualitySettings.pixelLightCount = 2;
                    QualitySettings.antiAliasing = 0;
                    sunShadowMap = 1024;
                    break;
                case 2: // High
                    QualitySettings.shadowDistance = 140f;
                    QualitySettings.shadowResolution = ShadowResolution.VeryHigh;
                    QualitySettings.shadowCascades = 4;
                    QualitySettings.shadowCascade4Split =
                        new Vector3(0.05f, 0.15f, 0.35f);
                    QualitySettings.pixelLightCount = 12;
                    QualitySettings.antiAliasing = 4;
                    sunShadowMap = 4096;
                    break;
                default: // Medium (default, Ally 60fps target)
                    QualitySettings.shadowDistance = 90f;
                    QualitySettings.shadowResolution = ShadowResolution.High;
                    QualitySettings.shadowCascades = 4;
                    QualitySettings.shadowCascade4Split =
                        new Vector3(0.07f, 0.20f, 0.47f);
                    QualitySettings.pixelLightCount = 10; // v0.1.12: +bounce fills
                    QualitySettings.antiAliasing = 2;
                    sunShadowMap = 2048;
                    break;
            }
            // Deterministic sun map size (shadowResolution alone is
            // platform-relative). Cascades subdivide this map.
            if (_sun != null) _sun.shadowCustomResolution = sunShadowMap;
            // Crepuscular rays (v0.1.6): Low keeps the outer glow +
            // core shaft and thins the dust; Medium/High get the
            // mid cone and all four slim ray streaks.
            for (int i = 0; i < _shaftPieces.Count; i++)
                _shaftPieces[i].SetActive(
                    _qualityLevel > 0 || i == 0 || i == 2);
            // Bloom + grading (v0.1.7): Low keeps a shorter
            // chain and gentler glow; every tier stays graded.
            if (_postFx != null)
            {
                _postFx.Levels = _qualityLevel == 0 ? 3
                    : _qualityLevel == 2 ? 5 : 4;
                // v0.1.12: threshold above 1.0 in PostFX and
                // gentler intensity — only true highlights bleed.
                _postFx.BloomIntensity = _qualityLevel == 0 ? 0.18f
                    : _qualityLevel == 2 ? 0.28f : 0.22f;
                // SSAO (v0.1.12): off on Low, half-res kernel
                // samples on Medium/High.
                _postFx.AoSamples = _qualityLevel == 0 ? 0
                    : _qualityLevel == 2 ? 20 : 12;
                // God-ray radial-blur samples by tier.
                _postFx.ShaftSamples = _qualityLevel == 0 ? 24
                    : _qualityLevel == 2 ? 64 : 48;
                _postFx.Fxaa = true;
            }
            // Wall sconces (v0.1.8): Low runs half of them (bulbs
            // stay emissive, so they still read as lit fixtures);
            // Medium/High run all. pixelLightCount above is sized
            // for them: Low 2, Medium 8, High 12.
            for (int i = 0; i < _wallLights.Count; i++)
                _wallLights[i].enabled =
                    _qualityLevel > 0 || i % 2 == 0;
            // Bounce fills (v0.1.12) off on Low.
            for (int i = 0; i < _bounceLights.Count; i++)
                _bounceLights[i].enabled = _qualityLevel > 0;
            // GPU forge fire: 768 / 3072 / 6144 (v0.1.11: more,
            // smaller particles so flames read as tongues)
            // particles by tier; no-op on the CPU fallback.
            if (_gpuFire != null)
                _gpuFire.SetQuality(_qualityLevel);
            // Volumetric clouds (v0.1.9): raymarch steps/octaves
            // by tier; the day/night cycle itself runs on all.
            if (_skyMat != null)
            {
                _skyMat.SetFloat("_CloudSteps",
                    _qualityLevel == 0 ? 8f
                    : _qualityLevel == 2 ? 20f : 16f);
                _skyMat.SetFloat("_CloudOctaves",
                    _qualityLevel == 0 ? 2f : 3f);
                _skyMat.SetFloat("_CloudCoverage",
                    _qualityLevel == 0 ? 0.55f : 0.5f);
            }
            if (_shaftDust != null)
            {
                ParticleSystem.MainModule dustMain = _shaftDust.main;
                dustMain.maxParticles = _qualityLevel == 0 ? 45 : 110;
                ParticleSystem.EmissionModule dustEmission =
                    _shaftDust.emission;
                dustEmission.rateOverTime =
                    dustMain.maxParticles / 9f;
            }
        }
    }
}

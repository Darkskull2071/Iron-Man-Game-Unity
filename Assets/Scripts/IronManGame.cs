using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace IronManGame
{
    /// <summary>
    /// Iron Man Game — Unity port (v0.1.15) of the Godot original.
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
        public const string Version = "0.1.21";

        // v0.1.21 (Tucker: "tunnel isnt fixed make a tunnel
        // in blender"): tunnel rebuilt in Blender as an
        // explicit arched tube (4.0 x 3.8 m bore, flat floor,
        // framed mouths, no displacement/stalactites in bore).
        // v0.1.20 (Tucker: "remove everything, empty cave,
        // except the bench"): interior props/pickups/turrets
        // do not spawn. Systems stay in code for re-adding;
        // flip this to true to restore the furnished cave.
        // Quest build stages stall without pickups by design.
        private static readonly bool InteriorPropsEnabled = false;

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
        private Vector3 _checkpoint = new Vector3(0f, 0.2f, 4.2f);
        private float _bobTime;
        private float _stepTimer;
        private float _shake;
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
        private bool _escaped;
        private static readonly Vector3 CaveBenchPos = new Vector3(-2.9f, 1f, -4.15f);

        // ------------------------------------------------------------ world
        private class Pickup
        {
            public GameObject Node;
            public string Kind;
            public bool Taken;
            public float BaseY;
            public float Phase;
            public Light Light;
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
        private readonly List<Pickup> _pickups = new List<Pickup>();
        private readonly List<Turret> _turrets = new List<Turret>();
        private readonly List<Projectile> _projectiles = new List<Projectile>();
        // Procedural fixture lights (v0.1.13): torches/sconces,
        // hanging lamps, forge-adjacent machinery, generator,
        // workbench monitors, crystals, tunnel pad. Shadowless,
        // flicker/pulse per fixture, distance-culled in
        // UpdateAmbientFx so the Ally only pays for nearby ones.
        private class ProcLight
        {
            public Light Light;
            public float Base;
            public float Flicker;
            public float Phase;
            public float CullDist;
        }
        private readonly List<ProcLight> _procLights =
            new List<ProcLight>();
        private float _buildFxT;
        private float _machineryTimer = 7f;
        // Opening sequence (v0.1.13): -1 = inactive.
        private float _introT = -1f;
        private int _introStage;
        private readonly List<Light> _tunnelLamps = new List<Light>();
        // Cave/tunnel wall sconces (v0.1.8): flickered in
        // UpdateAmbientFx, half disabled on F2 Low.
        private readonly List<Light> _wallLights = new List<Light>();
        private GameObject _door;
        private Renderer _doorRenderer;
        private float _doorHp = 120f;
        // v0.1.12: no steel door; doorway starts open.
        private bool _doorOpen = true;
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
            BuildEnvironment();
            BuildPlayer();
            BuildCave();
            BuildTunnel();
            if (InteriorPropsEnabled)
            {
                BuildSuitStands();
                BuildPickups();
                BuildTurrets();
            }
            BuildUi();
            ApplyQuality();
            UpdateDayNight(0f); // title screen at 10:00 sharp
            EquipSuit(0, silent: true);
            SetState(State.Title);
            StartCoroutine(CheckForUpdates(manual: false));
        }

        private void SetState(State state)
        {
            _state = state;
            bool menu = state != State.Playing;
            Cursor.lockState = menu ? CursorLockMode.None : CursorLockMode.Locked;
            Cursor.visible = menu;
            Time.timeScale = state == State.Paused ? 0f : 1f;
            RefreshScreens();
        }

        // ------------------------------------------------------------ input

        private bool FireHeld()
        {
            return Input.GetMouseButton(0)
                || Input.GetAxisRaw("PadFire") > 0.35f
                || Input.GetKey(KeyCode.JoystickButton5); // RB fallback
        }

        private bool FlyHeld()
        {
            return Input.GetKey(KeyCode.Space)
                || Input.GetAxisRaw("PadFly") > 0.35f
                || Input.GetKey(KeyCode.JoystickButton0); // A: tap jump, hold fly
        }

        private bool SprintHeld()
        {
            return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)
                || Input.GetKey(KeyCode.JoystickButton8); // left stick click
        }

        private void HandleMenuKeys()
        {
            if (Input.GetKeyDown(KeyCode.M))
                _audio.SetMuted(!_audio.IsMuted);
            if (_state == State.Playing)
            {
                if (_introT >= 0f)
                {
                    // Opening: only pause works; any other key
                    // skips the sequence (UpdateIntro).
                    if (Input.GetKeyDown(KeyCode.Escape)
                        || Input.GetKeyDown(KeyCode.JoystickButton7))
                        SetState(State.Paused);
                    return;
                }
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
                    || Input.GetKeyDown(KeyCode.JoystickButton7)
                    || Input.GetKeyDown(KeyCode.JoystickButton1)) // B
                    SetState(State.Playing);
            }
            else if (_state == State.Title)
            {
                if (_controlsPanel != null && _controlsPanel.activeSelf)
                    return;
                // Belt and braces: START also works from keyboard /
                // controller, not just a mouse click on the button.
                if (Input.GetKeyDown(KeyCode.Return)
                    || Input.GetKeyDown(KeyCode.KeypadEnter)
                    || Input.GetKeyDown(KeyCode.JoystickButton0)) // A
                    OnStart();
            }
        }

        // ------------------------------------------------------------ loop

        private void Update()
        {
            HandleMenuKeys();

            if (_state == State.Title)
            {
                // Slow look-around behind the title screen.
                _yaw = 180f + Mathf.Sin(Time.time * 0.16f) * 32f;
                _pitch = -4f;
                ApplyLook();
            }
            if (_state != State.Playing)
            {
                UpdateAmbientFx(0f);
                return;
            }

            float dt = Time.deltaTime;
            if (_introT >= 0f)
            {
                UpdateIntro(dt);
                UpdateAmbientFx(dt);
                RefreshHud();
                return;
            }
            _elapsed += dt;
            _hintCooldown = Mathf.Max(0f, _hintCooldown - dt);
            _blastCooldown = Mathf.Max(0f, _blastCooldown - dt);

            UpdateLook(dt);
            UpdateMovement(dt);
            UpdatePickups();
            UpdateTurrets(dt);
            UpdateProjectiles(dt);
            UpdateCombat(dt);
            UpdateTriggers();
            UpdatePrompt();
            UpdateAmbientFx(dt);

            if (_elapsed - _lastDamageTime > 5f && _health > 0f)
                _health = Mathf.Min(100f, _health + 5f * dt);
            RefreshHud();
        }

        private void ApplyLook()
        {
            _player.transform.rotation = Quaternion.Euler(0f, _yaw, 0f);
            _head.localRotation = Quaternion.Euler(_pitch, 0f, 0f);
        }

        private void UpdateLook(float dt)
        {
            _yaw += Input.GetAxisRaw("Mouse X") * 2.2f;
            _pitch -= Input.GetAxisRaw("Mouse Y") * 2.2f;
            // Right stick (ROG Ally / Xbox pad).
            _yaw += Input.GetAxisRaw("PadLookX") * 150f * dt;
            _pitch += Input.GetAxisRaw("PadLookY") * 110f * dt;
            _pitch = Mathf.Clamp(_pitch, -85f, 85f);
            ApplyLook();
        }

        private void UpdateMovement(float dt)
        {
            float ix = Input.GetAxisRaw("Horizontal") + Input.GetAxisRaw("PadMoveX");
            float iz = Input.GetAxisRaw("Vertical") - Input.GetAxisRaw("PadMoveY");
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
                    _audio.PlayFootstep(_suit, speed >= 6f);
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
                _forgeLight.intensity = 2.1f + Mathf.Sin(Time.time * 11f) * 0.28f
                    + Mathf.Sin(Time.time * 23f + 1.3f) * 0.12f
                    + Random.Range(-0.06f, 0.06f);
            // Wall sconces (base 1.15 -> 1.70 in v0.1.11 so
            // pools overlap walls/floor): gentle per-light
            // flicker, phase-offset so they never pulse in unison.
            for (int i = 0; i < _wallLights.Count; i++)
            {
                _wallLights[i].intensity = 1.90f
                    + Mathf.Sin(Time.time * 9f + i * 1.7f) * 0.08f
                    + Mathf.Sin(Time.time * 23f + i * 3.1f) * 0.03f;
                // Distance cull (v0.1.13) + F2 Low half.
                float wd = Vector3.Distance(
                    _player.transform.position,
                    _wallLights[i].transform.position);
                _wallLights[i].enabled = wd < 42f
                    && (_qualityLevel > 0 || i % 2 == 0);
            }
            // Procedural fixture lights: per-fixture flicker,
            // distance-culled (tighter on Low).
            float cullScale = _qualityLevel == 0 ? 0.7f : 1f;
            foreach (ProcLight pl in _procLights)
            {
                if (pl.Light == null) continue;
                float pd = Vector3.Distance(
                    _player.transform.position,
                    pl.Light.transform.position);
                pl.Light.enabled = pd < pl.CullDist * cullScale;
                if (!pl.Light.enabled) continue;
                pl.Light.intensity = pl.Base * (1f
                    + Mathf.Sin(Time.time * 8.3f + pl.Phase)
                        * pl.Flicker
                    + Mathf.Sin(Time.time * 21f + pl.Phase * 2.7f)
                        * pl.Flicker * 0.45f);
            }
            UpdateBuildFx();
            // Pickup bob/spin (also behind the title screen).
            foreach (Pickup p in _pickups)
            {
                if (p.Taken) continue;
                if (Vector3.Distance(_player.transform.position,
                        p.Node.transform.position) > 45f) continue;
                p.Node.transform.Rotate(0f, 90f * Time.deltaTime, 0f);
                Vector3 pos = p.Node.transform.position;
                pos.y = p.BaseY + Mathf.Sin(Time.time * 3f + p.Phase) * 0.12f;
                p.Node.transform.position = pos;
                if (p.Light != null)
                    p.Light.enabled = Vector3.Distance(
                        _player.transform.position, pos) < 16f;
            }
            if (_beamTimer > 0f)
            {
                _beamTimer -= Time.deltaTime;
                if (_beamTimer <= 0f && _beamMesh != null) _beamMesh.SetActive(false);
                if (_beamLight != null)
                {
                    _beamLight.intensity =
                        Mathf.MoveTowards(_beamLight.intensity, 0f, 26f * Time.deltaTime);
                    if (_beamLight.intensity <= 0.01f) _beamLight.enabled = false;
                }
            }
            // Door drop animation.
            if (_doorDropT >= 0f && _door != null)
            {
                _doorDropT += Time.deltaTime / 0.9f;
                float t = Mathf.Clamp01(_doorDropT);
                Vector3 dp = _door.transform.position;
                dp.y = Mathf.Lerp(2.15f, -2.4f, t);
                _door.transform.position = dp;
                _door.transform.rotation = Quaternion.Euler(28f * t, 0f, 0f);
                if (t >= 1f) _doorDropT = -1f;
            }
            // Alarm lighting.
            if (_doorAlarmLight != null)
            {
                if (_escaped) _doorAlarmLight.intensity = 0.25f;
                else if (_stage >= 6)
                    _doorAlarmLight.intensity = 1.1f + Mathf.Sin(Time.time * 12f) * 0.7f;
            }
            if (_state != State.Playing) return;
            if (_stage >= 6 && !_escaped)
            {
                foreach (Light lamp in _tunnelLamps)
                {
                    lamp.color = new Color(1f, 0.30f, 0.18f);
                    lamp.intensity = 1.2f + Mathf.Sin(Time.time * 12f) * 0.6f;
                }
                _alarmTimer -= dt;
                if (_alarmTimer <= 0f)
                {
                    _alarmTimer = 2.3f;
                    _audio.Play("alarm", 1f, -7f);
                }
            }
            else
            {
                foreach (Light lamp in _tunnelLamps)
                    lamp.color = new Color(1f, 0.78f, 0.5f);
            }
            // Cave ambience: drips + forge crackle.
            if (_player.transform.position.z > -10f)
            {
                _dripTimer -= dt;
                if (_dripTimer <= 0f)
                {
                    _dripTimer = Random.Range(4f, 11f);
                    _audio.Play("drip", Random.Range(0.85f, 1.2f), -5f);
                }
                _machineryTimer -= dt;
                if (_machineryTimer <= 0f)
                {
                    _machineryTimer = Random.Range(6f, 14f);
                    _audio.Play("machinery",
                        Random.Range(0.85f, 1.05f), -13f);
                }
                if (Vector3.Distance(_player.transform.position,
                        new Vector3(-4.0f, 1.6f, -1.9f)) < 10f)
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
            // v0.1.13: one workshop, inside the cave. The old
            // outside workshop went with the open world.
            if (Vector3.Distance(_player.transform.position, CaveBenchPos) < 3.4f)
                return "cave";
            return "";
        }

        private void UpdatePrompt()
        {
            string bench = NearestBench();
            string text = "";
            if (bench == "cave")
                text = _stage >= 8
                    ? "[E]  Cave workshop - build   •   [Q] cycle suit"
                    : "[E]  Cave workbench - build";
            SetPrompt(text);
        }

        private void UpdateTriggers()
        {
            // Escape = reach the tunnel-end pad in Mark I
            // (v0.1.13: no open world beyond it).
            if (!_escaped && _stage >= 6 && _stage < 8
                && _player.transform.position.z < -13.9f)
            {
                _escaped = true;
                _checkpoint = new Vector3(0f, 0.2f, 4.2f);
                _stage = 8;
                FlashWhite(0.85f);
                _audio.Play("win", 1f, -4f);
                ShowHint("You made it through the tunnel. Return to the cave workshop and build Mark II.", 6f);
                UpdateObjective();
            }
            // Finale: Mark III built, reach the tunnel-end pad.
            if (_stage == 10 && _player.transform.position.z < -13.9f)
                Win();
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
            if (bench == "cave")
            {
                if (_stage >= 8) ShopBench();
                else CaveBench();
            }
            UpdateObjective();
            RefreshHud(force: true);
        }

        private void CaveBench()
        {
            if (_stage == 0)
            {
                if (!Has("cell", 3))
                {
                    BenchHint(InteriorPropsEnabled
                        ? "Need 3 power cells (cyan glow). You have " + _inv["cell"] + "."
                        : "Empty cave - no power cells to collect.");
                    return;
                }
                Spend("cell", 3);
                _audio.Play("build");
                StartBuildFx();
                _audio.Play("clank", Random.Range(0.9f, 1.1f), -3f);
                ShowSuitFramePart("ReactorRing");
                ShowHint("Mini reactor built. Next: collect 4 scrap plates.", 5f);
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
                StartBuildFx();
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
                StartBuildFx();
                _audio.Play("clank", Random.Range(0.9f, 1.1f), -3f);
                _suitsBuilt[1] = true;
                ShowStand(1);
                EquipSuit(1);
                _stage = 6;
                if (_suitFrame != null) _suitFrame.SetActive(false);
                ShowHint("Mark I equipped. Escape through the tunnel; hold SPACE for a rocket burst.", 6f);
            }
            else if (_stage >= 6) BenchHint("Mark I is built. Escape through the tunnel.");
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
                StartBuildFx();
                _audio.Play("clank", Random.Range(0.9f, 1.1f), -3f);
                ShowHint("Mark II equipped. Hold SPACE to fly around the cave; build Mark III next.", 6f);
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
                StartBuildFx();
                _audio.Play("clank", Random.Range(0.9f, 1.1f), -3f);
                ShowHint("Mark III equipped. Hold RIGHT MOUSE to charge the unibeam. Reach the tunnel-end pad.", 6f);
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
                : next == 2 ? "Mark II equipped."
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
                        _flameLight.intensity = 2.6f + Random.Range(-0.4f, 0.4f);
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
                Vector3 toDoor = new Vector3(0f, 2f, -5f) - origin;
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
            light.intensity = 1.4f;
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
                _beamLight.intensity = 3f;
                _beamLight.transform.position = origin + dir * 3f;
            }
            float damage = 90f * charge + 30f;
            if (!_doorOpen)
            {
                Vector3 toDoor = new Vector3(0f, 2f, -5f) - origin;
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
                    && Mathf.Abs(pos.z + 5f) < 0.6f)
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
            if (_doorOpen || _door == null) return;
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
            SetState(State.Playing);
            // Opening sequence (v0.1.13): wake in darkness,
            // cave ambience + distant machinery, slow reveal
            // of the workshop. ~3.2 s, any key/click skips.
            _introT = 0f;
            _introStage = 0;
            SetFadeBlack(1f);
            SetIntroText("");
            _audio.Play("machinery", 0.9f, -10f);
            _audio.Play("drip", 0.9f, -6f);
            UpdateObjective();
        }

        private void UpdateIntro(float dt)
        {
            _introT += dt;
            float t = _introT;
            bool skip = t > 0.45f && (Input.anyKeyDown
                || Input.GetMouseButtonDown(0));
            if (skip && t < 2.9f) { _introT = t = 2.9f; }
            // Dark hold, then reveal.
            float reveal = Mathf.Clamp01((t - 0.9f) / 2.0f);
            reveal = reveal * reveal * (3f - 2f * reveal);
            SetFadeBlack(1f - reveal);
            // Slow pan across the workshop, settling facing
            // the bench/door axis.
            float pan = Mathf.Clamp01(t / 3.2f);
            _yaw = 180f + 30f * Mathf.Sin(pan * Mathf.PI);
            _pitch = -3f - 3f * Mathf.Sin(pan * Mathf.PI);
            ApplyLook();
            if (_introStage == 0 && t > 0.7f)
            {
                _introStage = 1;
                _audio.Play("clank", 0.55f, -15f);
                SetIntroText("the cave");
            }
            if (_introStage == 1 && t > 2.1f)
            {
                _introStage = 2;
                SetIntroText("build the armor");
            }
            if (t >= 3.2f)
            {
                _introT = -1f;
                _yaw = 180f;
                _pitch = 0f;
                ApplyLook();
                SetFadeBlack(0f);
                SetIntroText("");
                ShowHint(InteriorPropsEnabled
                    ? "Collect 3 power cells, then use the cave workbench [E]."
                    : "Empty cave: bench in the corner, tunnel out to the pad.", 5f);
                UpdateObjective();
            }
        }

        private void StartBuildFx()
        {
            // Welding + holograms around the suit frame while
            // a stage is assembled (v0.1.13).
            _buildFxT = 3.2f;
            if (_holoGroup != null) _holoGroup.SetActive(true);
            SetEmission(_weldFx, true);
            if (_weldLight != null) _weldLight.enabled = true;
            _audio.Play("weld", Random.Range(0.95f, 1.1f), -6f);
            _audio.Play("machinery", 1.05f, -11f);
        }

        private void UpdateBuildFx()
        {
            if (_holoRing != null && _holoGroup != null
                && _holoGroup.activeSelf)
            {
                _holoRing.transform.Rotate(0f, 55f * Time.deltaTime, 0f);
                float pulse = 0.85f
                    + 0.15f * Mathf.Sin(Time.time * 6f);
                _holoRing.transform.localScale =
                    Vector3.one * pulse;
            }
            if (_buildFxT <= 0f) return;
            _buildFxT -= Time.deltaTime;
            if (_weldLight != null)
                _weldLight.intensity =
                    1.6f + Random.Range(-0.9f, 0.9f);
            if (_buildFxT <= 0f)
            {
                SetEmission(_weldFx, false);
                if (_weldLight != null) _weldLight.enabled = false;
                if (_holoGroup != null) _holoGroup.SetActive(false);
            }
        }

        private void OnResume() { SetState(State.Playing); }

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
                    QualitySettings.pixelLightCount = 8;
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
                _postFx.BloomIntensity = _qualityLevel == 0 ? 0.38f
                    : _qualityLevel == 2 ? 0.50f : 0.45f;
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
                dustMain.maxParticles = _qualityLevel == 0 ? 55
                    : _qualityLevel == 2 ? 210 : 140;
                ParticleSystem.EmissionModule dustEmission =
                    _shaftDust.emission;
                dustEmission.rateOverTime =
                    dustMain.maxParticles / 9f;
            }
            // Cave/tunnel dust + haze (v0.1.13) by tier.
            SetDustCount(_caveDust,
                _qualityLevel == 0 ? 110
                : _qualityLevel == 2 ? 520 : 340);
            SetDustCount(_tunnelDust,
                _qualityLevel == 0 ? 50
                : _qualityLevel == 2 ? 220 : 140);
            foreach (GameObject haze in _hazePlanes)
                haze.SetActive(_qualityLevel > 0);
        }
    }
}

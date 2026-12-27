using System.Collections.Generic;
using UnityEngine;

namespace IronManGame
{
    /// <summary>
    /// Player model REMOVED in v0.1.6 at Tucker's request: no
    /// visible body, legs, arms or gauntlets in first person. The
    /// build/apply/update entry points below are no-ops (call sites
    /// in WorldBuilder/IronManGame are unchanged or removed), and
    /// the old construction code is kept only so the model can be
    /// restored later if he asks. Weapon/flight effects never
    /// referenced gauntlet transforms — they originate from the
    /// camera — so removal changes nothing else. No player shadow.
    ///
    /// v0.1.14 polish: the entry points used to start with a bare
    /// unconditional return, which made everything below them
    /// unreachable code (4x CS0162 in the editor). They now early-
    /// out on the PlayerModelEnabled flag instead: same runtime
    /// behaviour, no unreachable code, and the dormant model below
    /// stays compilable so it cannot silently rot. Restoring the
    /// model means flipping the flag AND re-adding the BuildBody /
    /// BuildGauntlets call sites (they have no callers today —
    /// BuildPlayer in WorldBuilder.cs is where they belonged).
    /// </summary>
    public partial class IronManGame
    {
        // Deliberately NOT const: a const false would make the
        // guarded code provably unreachable again (CS0162).
        private static readonly bool PlayerModelEnabled = false;

        private class BodyPart
        {
            public Renderer Renderer;
            public string Role; // primary, accent, dark, cloth, pants, shoe, skin
        }
        private readonly List<BodyPart> _bodyParts = new List<BodyPart>();
        private Transform _bodyRoot;
        private Transform _hipL, _hipR, _shinL, _shinR, _armL, _armR;
        private GameObject _chestGlow;
        private float _walkPhase;
        private float _moveAmount;
        private float _flightAmount;
        private readonly List<BodyPart> _gauntletParts = new List<BodyPart>();
        private Renderer _palmL, _palmR;

        private GameObject BodyBox(Transform parent, Vector3 pos, Vector3 size,
            string role, string name = "BodyPart")
        {
            GameObject part = Box(parent, pos, size,
                Mat(Color.white, 0.7f), false, name: name);
            part.GetComponent<Renderer>().shadowCastingMode =
                UnityEngine.Rendering.ShadowCastingMode.On;
            _bodyParts.Add(new BodyPart
            {
                Renderer = part.GetComponent<Renderer>(),
                Role = role
            });
            return part;
        }

        private void BuildBody()
        {
            if (!PlayerModelEnabled) return; // v0.1.6: model removed
            var root = new GameObject("Body");
            root.transform.SetParent(_player.transform, false);
            _bodyRoot = root.transform;
            Transform b = _bodyRoot;

            // Pelvis / abdomen / chest (chest top ~1.49 m, below camera).
            BodyBox(b, new Vector3(0f, 0.98f, 0f), new Vector3(0.40f, 0.22f, 0.26f), "pants");
            BodyBox(b, new Vector3(0f, 1.16f, 0.01f), new Vector3(0.42f, 0.20f, 0.27f), "primary");
            BodyBox(b, new Vector3(0f, 1.36f, 0.01f), new Vector3(0.52f, 0.28f, 0.30f), "primary");
            BodyBox(b, new Vector3(-0.14f, 1.40f, 0.17f), new Vector3(0.24f, 0.20f, 0.05f), "accent");
            BodyBox(b, new Vector3(0.14f, 1.40f, 0.17f), new Vector3(0.24f, 0.20f, 0.05f), "accent");
            BodyBox(b, new Vector3(0f, 1.24f, 0.16f), new Vector3(0.40f, 0.06f, 0.04f), "dark");
            // Neck stub (no head mesh in first person).
            Cylinder(b, new Vector3(0f, 1.56f, 0f), 0.07f, 0.14f,
                Mat(new Color(0.80f, 0.62f, 0.50f), 0.8f));
            _chestGlow = Sphere(b, new Vector3(0f, 1.40f, 0.20f), 0.065f,
                Mat(new Color(0.65f, 0.92f, 1f), 0.2f, 0f, 3.4f),
                name: "ChestReactor");
            _chestGlow.SetActive(false);

            // Pauldrons + upper arms on shoulder pivots.
            _armL = MakeLimb(b, new Vector3(-0.34f, 1.46f, 0f), "ArmL");
            _armR = MakeLimb(b, new Vector3(0.34f, 1.46f, 0f), "ArmR");
            BodyBox(_armL, new Vector3(-0.03f, 0.02f, 0f),
                new Vector3(0.24f, 0.20f, 0.28f), "primary");
            BodyBox(_armR, new Vector3(0.03f, 0.02f, 0f),
                new Vector3(0.24f, 0.20f, 0.28f), "primary");
            BodyBox(_armL, new Vector3(-0.03f, -0.26f, 0f),
                new Vector3(0.16f, 0.38f, 0.18f), "cloth");
            BodyBox(_armR, new Vector3(0.03f, -0.26f, 0f),
                new Vector3(0.16f, 0.38f, 0.18f), "cloth");

            // Legs: hip pivot -> thigh, knee pivot -> shin + boot.
            _hipL = MakeLimb(b, new Vector3(-0.15f, 0.92f, 0f), "HipL");
            _hipR = MakeLimb(b, new Vector3(0.15f, 0.92f, 0f), "HipR");
            BodyBox(_hipL, new Vector3(0f, -0.22f, 0f),
                new Vector3(0.20f, 0.44f, 0.23f), "pants");
            BodyBox(_hipR, new Vector3(0f, -0.22f, 0f),
                new Vector3(0.20f, 0.44f, 0.23f), "pants");
            _shinL = MakeLimb(_hipL, new Vector3(0f, -0.46f, 0f), "ShinL");
            _shinR = MakeLimb(_hipR, new Vector3(0f, -0.46f, 0f), "ShinR");
            BodyBox(_shinL, new Vector3(0f, -0.20f, 0f),
                new Vector3(0.17f, 0.40f, 0.20f), "primary");
            BodyBox(_shinR, new Vector3(0f, -0.20f, 0f),
                new Vector3(0.17f, 0.40f, 0.20f), "primary");
            BodyBox(_shinL, new Vector3(0f, -0.43f, 0.06f),
                new Vector3(0.19f, 0.10f, 0.34f), "shoe");
            BodyBox(_shinR, new Vector3(0f, -0.43f, 0.06f),
                new Vector3(0.19f, 0.10f, 0.34f), "shoe");

            // Thruster particles under the boots.
            _thrusterFx = MakeParticles(_player.transform,
                new Vector3(0f, 0.15f, -0.1f),
                new Color(0.65f, 0.90f, 1f, 0.8f), 0.22f, 0.4f, 6f, 120, 18f,
                rot: new Vector3(180f, 0f, 0f));
            SetEmission(_thrusterFx, false);
        }

        private Transform MakeLimb(Transform parent, Vector3 pos, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            return go.transform;
        }

        private void BuildGauntlets()
        {
            if (!PlayerModelEnabled) return; // v0.1.6: model removed
            BuildGauntlet(-1f);
            BuildGauntlet(1f);
        }

        private void BuildGauntlet(float side)
        {
            var root = new GameObject(side < 0 ? "GauntletL" : "GauntletR");
            root.transform.SetParent(_head, false);
            root.transform.localPosition = new Vector3(0.30f * side, -0.32f, 0.55f);
            root.transform.localRotation = Quaternion.Euler(18f, -8f * side, 0f);
            Transform g = root.transform;

            void Part(Vector3 pos, Vector3 size, string role, Vector3 rot)
            {
                GameObject part = Box(g, pos, size, Mat(Color.white, 0.6f),
                    false, rot, "GauntletPart");
                part.GetComponent<Renderer>().shadowCastingMode =
                    UnityEngine.Rendering.ShadowCastingMode.Off;
                _gauntletParts.Add(new BodyPart
                {
                    Renderer = part.GetComponent<Renderer>(),
                    Role = role
                });
            }
            // Forearm shell, wrist, hand, fingers, palm emitter.
            Part(new Vector3(0f, 0f, -0.16f), new Vector3(0.15f, 0.15f, 0.34f),
                "primary", Vector3.zero);
            Part(new Vector3(0f, 0.055f, -0.16f), new Vector3(0.16f, 0.05f, 0.30f),
                "accent", Vector3.zero);
            Part(new Vector3(0f, 0f, 0.05f), new Vector3(0.13f, 0.11f, 0.12f),
                "dark", Vector3.zero);
            Part(new Vector3(0f, -0.01f, 0.16f), new Vector3(0.14f, 0.06f, 0.14f),
                "primary", new Vector3(12f, 0f, 0f));
            for (int i = 0; i < 4; i++)
                Part(new Vector3(-0.048f + i * 0.032f, -0.03f, 0.26f),
                    new Vector3(0.026f, 0.035f, 0.09f), "dark",
                    new Vector3(24f, 0f, 0f));
            Part(new Vector3(-0.085f * side, -0.02f, 0.17f),
                new Vector3(0.035f, 0.04f, 0.10f), "dark",
                new Vector3(10f, 24f * side, 0f));
            GameObject palm = Sphere(g, new Vector3(0f, -0.045f, 0.17f), 0.045f,
                Mat(Color.white, 0.4f), name: "Palm");
            palm.GetComponent<Renderer>().shadowCastingMode =
                UnityEngine.Rendering.ShadowCastingMode.Off;
            if (side < 0) _palmL = palm.GetComponent<Renderer>();
            else _palmR = palm.GetComponent<Renderer>();
        }

        private void SetChestGlowScale(float scale)
        {
            if (_chestGlow != null)
                _chestGlow.transform.localScale = Vector3.one * (0.13f * scale);
        }

        private void ApplyBodySuit(int mark)
        {
            if (!PlayerModelEnabled) return; // v0.1.6: no body
            bool suited = mark > 0;
            Color primary = suited ? SuitColors[mark]
                : new Color(0.22f, 0.24f, 0.30f);          // dark shirt
            Color accent = suited ? SuitAccent[mark]
                : new Color(0.16f, 0.17f, 0.20f);
            Color dark = suited ? SuitAccent[mark] * 0.7f
                : new Color(0.12f, 0.12f, 0.14f);
            Color cloth = suited ? SuitColors[mark]
                : new Color(0.22f, 0.24f, 0.30f);
            Color pants = suited ? SuitColors[mark]
                : new Color(0.18f, 0.19f, 0.24f);
            Color shoe = suited ? SuitAccent[mark]
                : new Color(0.14f, 0.13f, 0.12f);
            float rough = suited ? 0.45f : 0.9f;
            float metal = suited ? 0.85f : 0f;
            string tex = suited ? "suit" : null;

            Material RoleMat(string role)
            {
                switch (role)
                {
                    case "accent": return Mat(accent, rough, metal, 0f, tex);
                    case "dark": return Mat(dark, rough, metal, 0f, tex);
                    case "cloth": return Mat(cloth, 0.9f, 0f);
                    case "pants": return Mat(pants, rough, metal, 0f, tex);
                    case "shoe": return Mat(shoe, rough, metal, 0f, tex);
                    default: return Mat(primary, rough, metal, 0f, tex);
                }
            }
            foreach (BodyPart part in _bodyParts)
                part.Renderer.sharedMaterial = RoleMat(part.Role);
            foreach (BodyPart part in _gauntletParts)
                part.Renderer.sharedMaterial = suited
                    ? RoleMat(part.Role)
                    : Mat(part.Role == "primary"
                        ? new Color(0.80f, 0.62f, 0.50f)   // skin forearm/hand
                        : new Color(0.22f, 0.24f, 0.30f), 0.85f);
            Material palmMat = !suited
                ? Mat(new Color(0.80f, 0.62f, 0.50f), 0.85f)
                : mark == 1
                    ? Mat(new Color(1f, 0.52f, 0.14f), 0.25f, 0f, 3f)   // flamethrower
                    : Mat(new Color(0.65f, 0.92f, 1f), 0.2f, 0f, 3.4f); // repulsor
            if (_palmL != null) _palmL.sharedMaterial = palmMat;
            if (_palmR != null) _palmR.sharedMaterial = palmMat;
            if (_chestGlow != null) _chestGlow.SetActive(suited);
            // Mark I is bulky, Mark II sleek.
            float bulk = mark == 1 ? 1.15f : mark == 2 ? 0.96f : 1f;
            if (_bodyRoot != null)
                _bodyRoot.localScale = new Vector3(bulk, 1f, bulk);
        }

        private void UpdateBody(float dt, bool flying, float wishLen, float speed)
        {
            if (!PlayerModelEnabled) return; // v0.1.6: no body
            _moveAmount = Mathf.MoveTowards(_moveAmount,
                wishLen > 0.1f && _controller.isGrounded ? 1f : 0f, dt * 6f);
            _flightAmount = Mathf.MoveTowards(_flightAmount,
                flying ? 1f : 0f, dt * 3.5f);
            _walkPhase += dt * speed * 1.55f * _moveAmount;

            float swing = Mathf.Sin(_walkPhase) * 32f * _moveAmount;
            float kneeL = Mathf.Max(0f, -Mathf.Sin(_walkPhase)) * 42f * _moveAmount;
            float kneeR = Mathf.Max(0f, Mathf.Sin(_walkPhase)) * 42f * _moveAmount;
            float trail = 38f * _flightAmount; // legs stream behind in flight
            float airBend = _controller.isGrounded ? 0f : 14f;

            _hipL.localRotation = Quaternion.Euler(-swing + trail, 0f, 0f);
            _hipR.localRotation = Quaternion.Euler(swing + trail, 0f, 0f);
            _shinL.localRotation = Quaternion.Euler(
                kneeL + airBend - trail * 0.35f, 0f, 0f);
            _shinR.localRotation = Quaternion.Euler(
                kneeR + airBend - trail * 0.35f, 0f, 0f);
            float armSwing = swing * 0.7f;
            float armTrail = 24f * _flightAmount;
            _armL.localRotation = Quaternion.Euler(armSwing + armTrail, 0f, 4f);
            _armR.localRotation = Quaternion.Euler(-armSwing + armTrail, 0f, -4f);
            // Lean into flight pitch a little.
            _bodyRoot.localRotation = Quaternion.Euler(
                _flightAmount * Mathf.Clamp(_pitch, -40f, 40f) * 0.35f, 0f, 0f);
        }
    }
}

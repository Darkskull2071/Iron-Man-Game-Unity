using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace IronManGame
{
    /// <summary>
    /// GPU forge fire (v0.1.9): a compute shader
    /// (Resources/Shaders/ForgeFire.compute) simulates every
    /// particle — buoyancy, sway, taper, respawn — and
    /// ForgeFire.shader draws them as instanced billboards
    /// straight from the same buffer. The CPU sets three
    /// uniforms and dispatches once per frame.
    ///
    /// Counts by F2 tier: Low 768, Medium 3072, High 6144
    /// (v0.1.11: count up, particle size halved in the
    /// compute shader — 2048 big additive billboards stacked
    /// into an overexposed white egg).
    ///
    /// Fallback contract: Initialize() returns false (no compute
    /// support, shader/compute failed to load, any exception)
    /// and the caller keeps the old CPU ParticleSystem fire.
    /// The CPU fire is only disabled after this returns true.
    /// </summary>
    public class GpuForgeFire : MonoBehaviour
    {
        // STRUCT LAYOUT CONTRACT — must match ForgeFire.compute
        // and ForgeFire.shader exactly: 12 floats, 48 bytes,
        // float3s on 16-byte boundaries, no hidden padding.
        [StructLayout(LayoutKind.Sequential)]
        private struct Particle
        {
            public Vector3 Position; // 12
            public float Life;       // 4
            public Vector3 Velocity; // 12
            public float MaxLife;    // 4
            public float Seed;       // 4
            public float Size;       // 4
            public float Kind;       // 4 (0 flame, 1 ember)
            public float Pad;        // 4
        }

        private const int Stride = 48; // sizeof(Particle), audited
        private const int ThreadGroupSize = 64;

        private ComputeShader _compute;
        private int _kernel = -1;
        private Material _material;
        private Mesh _quad;
        private ComputeBuffer _particles;
        private ComputeBuffer _args;
        private Bounds _bounds;
        private Vector3 _emitterPos;
        private Vector3 _emitterHalf;
        private int _count;
        private bool _active;
        private bool _needsReset;

        public bool Active => _active;

        /// <summary>Try to bring the GPU fire up. False = caller
        /// keeps the CPU particle fire.</summary>
        public bool Initialize(Vector3 emitterPos, Vector3 emitterHalf)
        {
            try
            {
                // v0.1.18: HDRP gets its own ForwardOnly
                // variant of the billboard shader
                // (ForgeFireHDRP.shader); the compute sim is
                // shared. If either shader fails to load or
                // compile, Initialize returns false and the
                // CPU ParticleSystem fire keeps running.
                if (!SystemInfo.supportsComputeShaders)
                    return false;
                _compute = Resources.Load<ComputeShader>(
                    "Shaders/ForgeFire");
                Shader shader = Resources.Load<Shader>(
                    IronManGame.HdrpActive
                        ? "Shaders/ForgeFireHDRP"
                        : "Shaders/ForgeFire");
                if (_compute == null || shader == null
                    || !shader.isSupported)
                    return false;
                _kernel = _compute.FindKernel("CSMain");
                if (_kernel < 0)
                    return false;

                _emitterPos = emitterPos;
                _emitterHalf = emitterHalf;
                _bounds = new Bounds(
                    emitterPos + Vector3.up * 1.2f,
                    new Vector3(4f, 5f, 4f));
                _material = new Material(shader);
                _material.hideFlags = HideFlags.HideAndDontSave;
                _material.renderQueue = 3000; // before the shaft
                // HDRP exposure/ACES eats more energy than the
                // built-in path; scale up so flame cores clear
                // the 1.1 bloom threshold without clipping white.
                _material.SetFloat("_Intensity",
                    IronManGame.HdrpActive ? 2.2f : 1.0f);
                _quad = BuildQuad();
                SetCount(3072); // Medium; ApplyQuality adjusts
                _active = true;
                return true;
            }
            catch (Exception)
            {
                ReleaseBuffers();
                _active = false;
                return false;
            }
        }

        /// <summary>F2 tier: 0 Low, 1 Medium, 2 High.</summary>
        public void SetQuality(int qualityLevel)
        {
            if (!_active) return;
            int count = qualityLevel == 0 ? 768
                : qualityLevel == 2 ? 6144 : 3072;
            if (count != _count)
                SetCount(count);
        }

        private void SetCount(int count)
        {
            ReleaseBuffers();
            _count = count;
            _particles = new ComputeBuffer(count, Stride);
            _args = new ComputeBuffer(1, 5 * sizeof(uint),
                ComputeBufferType.IndirectArguments);
            // indexCountPerInstance, instanceCount, startIndex,
            // baseVertex, startInstance.
            _args.SetData(new uint[]
                { 6, (uint)count, 0, 0, 0 });
            _compute.SetBuffer(_kernel, "_Particles", _particles);
            _material.SetBuffer("_Particles", _particles);
            _needsReset = true; // stagger ages on first dispatch
        }

        private void Update()
        {
            if (!_active || _particles == null) return;
            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            _compute.SetFloat("_DeltaTime", dt);
            _compute.SetFloat("_SimTime", Time.time);
            _compute.SetVector("_EmitterPos", _emitterPos);
            _compute.SetVector("_EmitterHalf", _emitterHalf);
            _compute.SetInt("_Count", _count);
            _compute.SetFloat("_Reset", _needsReset ? 1f : 0f);
            _needsReset = false;
            int groups = (_count + ThreadGroupSize - 1)
                / ThreadGroupSize;
            _compute.Dispatch(_kernel, groups, 1, 1);

            // HDRP shader takes camera axes + time as uniforms
            // (built-in shader ignores the extra sets).
            Camera cam = Camera.main;
            if (cam != null)
            {
                _material.SetVector("_CamRight",
                    cam.transform.right);
                _material.SetVector("_CamUp",
                    cam.transform.up);
            }
            _material.SetFloat("_FireTime", Time.time);

            Graphics.DrawMeshInstancedIndirect(
                _quad, 0, _material, _bounds, _args, 0, null,
                ShadowCastingMode.Off, false, 0, null);
        }

        private void OnDestroy()
        {
            _active = false;
            ReleaseBuffers();
            if (_material != null) DestroyImmediate(_material);
            if (_quad != null) DestroyImmediate(_quad);
        }

        private void ReleaseBuffers()
        {
            if (_particles != null)
            {
                _particles.Release();
                _particles = null;
            }
            if (_args != null)
            {
                _args.Release();
                _args = null;
            }
        }

        private static Mesh BuildQuad()
        {
            var mesh = new Mesh { name = "ForgeFireQuad" };
            mesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(0.5f, -0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f),
            };
            mesh.uv = new[]
            {
                new Vector2(0f, 0f), new Vector2(1f, 0f),
                new Vector2(1f, 1f), new Vector2(0f, 1f),
            };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.bounds = new Bounds(Vector3.zero,
                new Vector3(2f, 2f, 2f));
            return mesh;
        }
    }
}

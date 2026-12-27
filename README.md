# Iron Man Game — Unity Port v0.1.28

## v0.1.28

Hotfix: menu compile — UiBuilder manual-button registry stored the MakeButton UnityAction in a System.Action field, which does not implicitly convert (CS0029), so v0.1.27 did not compile. The callback is now wrapped in a lambda. Whole project audited for UnityAction/System.Action and similar delegate mismatches; no others found.

## v0.1.27

Hotfix: menu input — title buttons unclickable and Enter dead even with Active Input Handling = Both. Menus now use EventSystem-independent manual hit-testing (RectTransform screen rects, manual hover, click dedupe vs uGUI); title also starts on A; every delivered key/mouse press logs once to Console ("key: Return") and the debug line shows state, last key and mouse position, warning "no input seen - click Game view" after 10 s idle on title; each Update section is try/catch-isolated with first-exception logging and state transitions log; editor guard focuses the Game view on entering Play so legacy Input actually reaches the game.

## v0.1.26

Hotfix: movement input — cave rendered and objective showed but WASD/mouse were dead in-game. All legacy axis reads now go through a SafeAxis wrapper (a missing axis in the local InputManager threw every frame inside UpdateLook, aborting Update before movement ran); WASD/arrows read directly as fallback; mouse-look falls back to mouse-position delta; click/focus re-locks the cursor during play; full-screen UI panels no longer eat clicks; EventSystem forced to the legacy StandaloneInputModule; tiny state/version debug line top-right.

## v0.1.25

Hotfix: input enforcement — editor guard sets the real serialized `activeInputHandler` property to Both with Console readback; scene skybox/missing-script cleanup strengthened.

## v0.1.24

**Console cleanup.** Ambient static-colour reflection miss accepted
(HDRP 17 has no such field; fills/probe carry ambient, RenderSettings
slate set directly). Procedural Sky cleared unconditionally in editor
guard + at runtime. Missing-script components stripped from runtime
objects on Play (they were never in the saved scene).


**Hotfix: menu text/font.** Title buttons rendered as blank blue
rectangles — the built-in font lookup returned null, so every label
was invisible. UiFont now falls back LegacyRuntime.ttf -> Arial.ttf
-> OS fonts (Segoe UI/Arial/Helvetica) and logs which font loaded.
Buttons restyled dark translucent with a selected state. Material
render queues clamped to HDRP's 2449 cap.


**Hotfix: input handling (again), decisively.** Root cause:
the auto-updater overwrote ProjectSettings.asset while the
editor held PlayerSettings in memory; Unity saved its
in-memory copy (Input System package) back over the file,
reverting Active Input Handling after every update. Fixes:
updater now skips ProjectSettings.asset / InputManager.asset
/ ProjectVersion.txt; a complete Unity 6 ProjectSettings.asset
ships for fresh installs (m_ActiveInputHandler: 2 Both,
m_ActiveColorSpace: 1 Linear); the editor guard re-enforces
both on load and before every Play, and logs every Input-ish
property name if enforcement ever misses. InputManager.asset
already ships all 16 axes (Horizontal/Vertical/Mouse/Jump/
Fire/Submit/Cancel/Pad*). Also fixes CS0111 duplicate
SStep across partial files (v0.1.21 compile error).

## v0.1.21

**FastNoise terrain + texture upgrade + navmesh readiness**
(the Unity-repo picks, minus suit effects — Tucker said no
suit things yet, so no VFX Graph package either).

- **FastNoiseLite terrain** (Assets/Scripts/FastNoiseLite.cs,
  single-file C# following Auburn's FastNoiseLite design,
  MIT): seeded OpenSimplex2-style gradient noise, fBm/ridged/
  ping-pong fractals, cellular Voronoi, domain warp. The flat
  valley ground box is now a 128x96 heightfield mesh with
  rolling hills, flattened at the tunnel mouth/path corridor,
  workshop pad and landing beacon, rising toward the boundary
  ridges. Dirt path is a terrain-hugging ribbon. Distant
  mountains are ridged-noise displaced. Trees/grass cluster
  by noise density (groves + clearings); boulders and valley
  pickups sit on the terrain. F2 Low hides half the grass.
- **Material Maker-style PBR textures**: procedural maps
  upgraded to 512px with per-kind node recipes — cave rock
  (fBm + voronoi crack carve + strata), base floor (plates,
  grout, rivets, cracks), brushed metal/suit (streaks + panel
  seams), wood grain, new grass/dirt kinds. Albedo is tinted
  (mineral patches, grout darkening), and albedo/normal/
  metallic-smoothness/AO all derive from one cached height
  field so they stay in register, HDRP MaskMap + Standard
  packing both. Real Material Maker exports can replace
  these later; also fixed a latent bug where Mathf.SmoothStep
  (an interpolation) was used as a GLSL smoothstep mask in
  the PBR worn/damp factors.
- **NavMesh readiness** (Assets/Scripts/NavGraph.cs): no
  guards yet, per Tucker. A 20-node authored waypoint graph
  (base chamber/forge/storage/hall/crossroads/scrap/fuel
  rooms, escape tunnel, valley path, workshop, beacon) with
  A* pathfinding + line-of-sight smoothing, built at startup
  (Console logs node count). No com.unity.ai.navigation
  package: runtime NavMesh baking would add a download +
  reflection surface to a code-built, auto-updated world;
  the graph is deterministic and matches the layout exactly.
  When guards arrive they call FindPath; swapping internals
  for NavMesh.CalculatePath later won't change callers.

Quest, HUD rule (Mark II+), updater unchanged.

## v0.1.20

Hotfix: suit bay structure removed (it blocked the chamber-to-forge
walkway/sightline; Mark I stand now flush on the chamber south wall,
no blue frame), forge fire emitter moved to the forge mouth front
(flames were occluded inside the forge geometry), CPU particles get
a procedural radial sprite (no more white squares), HDRP ambient
field-name candidates updated, editor guard clears deprecated
Procedural Sky + missing scripts from the saved scene and enforces
input handling more robustly.

## v0.1.18

**GPU fire particles (HDRP).** The compute-simulated forge fire
(ForgeFire.compute: buoyancy, sway, taper, respawn, embers) stood
down under HDRP since v0.1.12 because its billboard shader was
built-in-RP only; the CPU ParticleSystem fire ran instead. Now
Assets/Resources/Shaders/ForgeFireHDRP.shader renders the same
particle buffer as instanced billboards in an HDRP ForwardOnly
transparent pass — same procedural teardrop sprite and
white-yellow -> orange -> deep-red ramp, intensity scaled for
HDRP exposure so cores clear the 1.1 bloom threshold. Counts by
F2 tier unchanged (Low 768 / Medium 3072 / High 6144, the
v0.1.11 anti-white-egg tuning). CPU fire still disables only
after GPU init succeeds, and returns automatically if the shader
or compute fails to load. No new packages — nothing extra to
import on update. Also: FindObjectsOfType deprecation and
PlayerBody unreachable-code warnings cleaned up.

## v0.1.17

**Hotfix: input handling.** The minimal ProjectSettings.asset
shipped in v0.1.16 let Unity default active Input handling to
the Input System package, but the game reads legacy
UnityEngine.Input — Console flooded with InvalidOperationException
and controls were dead. Now `m_ActiveInputHandler: 2` (Both:
legacy Input + Input System package, which HDRP depends on),
enforced on editor load by Assets/Editor/LinearColorSpace.cs
via SerializedObject (no public PlayerSettings setter exists).
ProjectSettings also explicit now: product/company name,
1920x1080, fullscreen, run in background. Unity may ask to
restart the editor after the input-handler change — say yes.
Also fixes two v0.1.16 compile errors where inline comments
ate punctuation (HdrpSetup.cs missing comma, WorldBuilder.cs
commented-out closing paren); project swept for the pattern.

## v0.1.16

**Linear color space + new tunnel cave base.** Root cause of the
dark HDRP lighting found in the Console: "HDRP doesn't support
Gamma mode" — the project had no ProjectSettings.asset and
defaulted to Gamma. Now ships ProjectSettings.asset with
`m_ActiveColorSpace: 1` (Linear) plus an editor script that
forces Linear on load and clears the deprecated Procedural Sky.
Lighting re-tuned down to sane HDRP values for Linear (fixed
EV 7.0, point scale 400 cd/unit, spot 6,000 cd, flashlight
2,500 cd, slate ambient back to scale). Unity will reimport
assets once after the update; restart the editor if prompted.

**New cave from Tucker's tunnel model** (modular tunnel kit,
GLB converted to OBJ modules in Assets/Models/tunnel_*.obj;
credit: tunnel model provided by Tucker). Layout: door straight
-> crossroads with scrap/fuel side chambers -> hall with
workbench + reactor dock -> main chamber (spawn) with ONE
Mark I suit bay, forge alcove and storage alcove. The full
v0.1.12 cave treatment carried over: PBR stone/floor maps,
wet-rock smoothness, sconces + hanging lamps, forge fire +
embers, dust motes, shaft spot + volumetric fog, puddles, dirt
decals, rubble/scree, cables, crates/props, holo-blue emissive
accents, reflection probe, slate ambient + bounce fills.
Static MeshColliders per module; procedural cave kept as
fallback if the model fails to load. Quest flow unchanged
(reactor -> Mark I -> escape -> Mark II/III outside -> rings
-> beacon).

**Roadmap:** a house area later for building/displaying
Mark II/III (the cave base keeps only the Mark I bay).

## v0.1.15

**Hotfix: HDRP lighting round 2.** v0.1.14 was still far too
dark (sconce pools visible, cave black, no shaft). Overshoot
this time: FIXED exposure EV 4.25 as primary (automatic may not
have applied), point-light scale 300 → 900 cd per authored unit
(sconces ~1,530 cd), crack spot 6,000 → 20,000 cd, flashlight
8,000 cd, slate ambient another ~3x, indirect multiplier 2.5,
bounce fills stronger/wider, emissive intensity up, rock albedo
lightened. Volume override field names now try candidate
fallbacks per parameter (HDRP 17 name shifts) and the Console
logs which names landed. Cloud type corrected to volumetric.

## v0.1.14

**Hotfix: HDRP exposure/lighting.** First HDRP run on the Ally
was essentially black (only particles visible): fixed exposure
EV 9.5 plus dim physical lights (sun 15,000 lux, sconces ~94 cd)
is far too dark for a cave. Now: automatic exposure clamped
EV 3.5–11 (fixed fallback EV 6.5), sun 90,000 lux, moon 900,
point-light scale 55 → 300 cd per authored unit (sconces
~510 cd), crack spot 6,000 cd, flashlight 2,500 cd, slate
ambient scaled up ~5x, indirect multiplier 1.8. Camera volume
layer mask forced to Everything so the global Volume cannot be
ignored. Reflection misses in HDRP setup are now logged to the
Console by name, and any missing-script components are logged
with their GameObject names (scene GUIDs verified: Main.unity
only references IronManGame, matching its .meta). Built-in
fallback path unchanged.

## v0.1.13

**Hotfix: SSAO shader passes.** The v0.1.12 push missed the
updated `PostFX.shader`, so the built-in fallback path Blitted
SSAO passes 5/6 into a 5-pass shader ("Invalid pass number").
The 7-pass shader (SSAO + blur) now ships, and PostFX.cs guards
on `material.passCount` so a stale shader can never error again.
HDRP path unchanged (native SSAO). Keep importing HDRP; this
hotfix auto-updates like any other.

## v0.1.12

**HDRP migration + cinematic polish.** The game now runs on
HDRP (High Definition Render Pipeline) 17.0.3, tuned for the
ROG Ally Z1 at 1080p/60 (Medium): no ray tracing, MSAA off
with TAA, modest shadow atlas, half-budget volumetric fog.
Tucker's call, delivered in this update with no separate
branch.

**After the update installs — do this:**
1. Stop Play.
2. Unity will download and import the HDRP package (this is a
   large download; give it time on a slow connection). Let it
   finish compiling.
3. Restart the Unity editor (close and reopen the project) so
   the pipeline switch is clean.
4. Open `Assets/Scenes/Main.unity`, press Play. Title should
   read Version 0.1.12.
If HDRP has not imported yet, the game still runs on the old
built-in renderer as a fallback — restart after import to get
HDRP. The Console logs "HDRP active" when it is on.

**How it works:** `Assets/Scripts/HdrpSetup.cs` creates the
HDRP pipeline asset and a global Volume in code (reflection,
so scripts compile before/during package import): Physically
Based Sky, native volumetric clouds, volumetric fog, ACES
tonemapping, bloom threshold 1.1 / intensity 0.22, SSAO,
vignette, fixed exposure, slate #101824 ambient. The cave sun
shaft is now a local volumetric fog volume lit by the crack
SpotLight (soft shadows) — no fake cone. Materials are
HDRP/Lit with MaskMap-packed PBR (wet rock smoothness base
~0.6, map-modulated), physical light units throughout (sun
in lux, points in candela), one-shot box reflection probe.
Forge fire uses the CPU particle system with HDRP particle
shaders (the GPU compute fire's custom shader is built-in-RP
only; sim code kept for a future rewrite). Gameplay, quest,
HUD, updater and day/night cycle are unchanged; F2 quality
now switches FXAA (Low) / TAA (Medium/High), sconce halves
and fire counts.

**Polish checklist included:** slate shadow fill + fake-GI
bounce fills (no crushed blacks), god-ray artifact fixes on
the fallback path, wet-rock glints, puddles, dirt decals,
merged rubble/scree at stalagmite/wall bases, floor power
cables, desaturated grey-brown rock.

## v0.1.11

**Lighting balance pass.** Tucker's v0.1.10 video showed the
cave near-black away from the sun shaft (props floating in
void, sconce pools tiny) and the GPU forge fire as an
overexposed white egg. Fixes: trilight ambient day colours up
~45% with intensity 1.12 → 1.25 (night floor up only slightly,
so night stays darker); rock/floor albedo lightened
(0.40 → 0.52 rock, 0.42 → 0.54 floor); wall sconces
1.15 → 1.70 intensity, range 7.5 → 11; hanging lamps
1.30 → 1.60 / range 13; tunnel lamps 1.1 → 1.45 / range 12.
Forge fire: particle size halved (0.30–0.62 → 0.15–0.32),
count up (768 / 3072 / 6144 by F2 tier), tighter spawn,
cooler colour ramp (orange/red dominate, pale yellow only at
the base, peak HDR 2.15 → 1.55), stronger noise erosion.
Bloom threshold 0.80 → 0.95, intensity 0.55 → 0.45 (Medium);
exposure 1.35 → 1.28 so the shaft doesn't double-lift.
Emissive trims: sconce bulbs 2.8 → 2.2, hanging bulbs
2.4 → 2.0, tunnel bulbs 3.2 → 2.4, coals 2.6 → 2.0,
reactor/ring/beacon glows 3.2 → 2.6.

**Real sun god rays.** The crepuscular rays are no longer
just a fake additive cone laid over the scene: PostFX now
does screen-space volumetric light scattering — a radial
blur of the bright sky/sun toward the sun's actual screen
position (48 samples Medium, half res), with dark rock
occluding, so rays emanate from the real sun disc through
the roof crack and are carved by its edges. Fades when the
sun leaves the frame and with sun elevation (warm at sunset,
gone at night). The old cone mesh stays at ~25% intensity
as a faint dust-volume hint for when the sun is off-screen.

## v0.1.10

**Hotfix: sky shader compile fix.** v0.1.9's atmospheric sky
used the GLSL name `fract()` where HLSL/D3D11 wants `frac()`,
so the sky rendered pink/magenta through the roof crack.
Fixed all three occurrences and audited every shader/compute
file (SkyAtmosphere, PostFX, LightShaft, ForgeFire shader +
compute) for other GLSL-isms — none found; the rest already
used HLSL `frac`/`lerp`/`tex2D`. Also a small brightness
lift (exposure 1.25 → 1.35, ambient intensity 1.05 → 1.12)
since the cave still read dark away from the sun shaft.

## v0.1.9

**Brighter cave.** The cave read a touch too dark, so one
coherent lift: PostFX exposure 1.10 → 1.25, trilight ambient
colours up ~15% with intensity 1.05, hanging lamps 1.15 → 1.30,
wall sconces 1.0 → 1.15, forge light 1.9 → 2.1. Sun and
crepuscular shaft untouched; the ACES shoulder keeps emissive
highlights and bloom from blowing out, and the title screen
stays moody.

**GPU particle forge fire.** The forge fire is now simulated
entirely on the GPU: a compute shader
(`Assets/Resources/Shaders/ForgeFire.compute`) runs buoyancy,
curl-ish sway, inward taper into the hood and respawn for every
particle, and `ForgeFire.shader` draws them as instanced
camera-facing billboards straight from the same buffer —
procedural teardrop flame sprite with noise erosion, colour
ramping white-yellow → orange → deep red, plus ember sparks
(one particle in eight) flickering up the chimney. Counts by
F2 tier: Low 512, Medium 2048, High 4096. If compute shaders
are unavailable or anything fails to load, the old CPU
ParticleSystem fire stays on — it's only switched off once the
GPU sim is confirmed running. This is also the big test of the
automatic updater: launch, and v0.1.9 should install itself.

**Atmospheric scattering, real sun, volumetric clouds,
day/night cycle.** The sky is now a custom shader
(`Assets/Resources/Shaders/SkyAtmosphere.shader`): simplified
analytic Rayleigh + Mie scattering (phase functions and
optical-depth extinction), a real limb-darkened sun disc that
blooms, a moon disc, and hash stars at night. The old emissive
sky plug over the roof crack is renderer-disabled (collider
kept), so looking up through the rock shows the actual sky —
and the sun itself when it lines up. Clouds are a raymarched
volumetric slab in the same shader: FBM value-noise density,
height shading, silver lining toward the sun, drifting with
time, tinted white by day, orange at sunset, dark at night;
they occlude the sun and stars. F2 tiers set the march cost
(Low 8 steps/2 octaves, Medium 16/3, High 20/3). One clock in
`Assets/Scripts/DayNight.cs` drives everything: a full day is
10 minutes of gameplay, starting at 10:00 every launch so the
title screen keeps its established look (the clock pauses on
menus). The sun light becomes moonlight at night with shadows
throughout; ambient and fog follow the sky palette with a blue
night floor so nothing goes pitch black — sconces and forge
carry the cave after dark. The crepuscular shaft and sun spot
fade with sun elevation, warm at sunset, gone at night, back
in the morning. The sun path is stylised (fixed azimuth, the
one the shaft was authored for) so the fake shaft and the real
sun patch through the crack never drift apart. If the sky
shader fails to load, Unity's procedural sky is used and the
cycle still rotates the light.

## v0.1.8

**Procedural cave geometry.** The visible cave is now generated
meshes instead of primitive slabs: four noise-displaced wall
panels, a displaced ceiling with a real hole at the roof crack
(same position/size, so the sun, crepuscular shaft and floor
patch line up exactly as before), a gently undulating floor
that stays flat under the workshop, and noise-displaced
stalactite/stalagmite cones. Deterministic noise, so the cave
is identical every launch. Gameplay is untouched: the old box
colliders remain (invisible), so bounds, quest anchors, spawn,
door and tunnel behave exactly as in v0.1.7. The shell casts
two-sided shadows so sunlight still only enters through the
crack.

**Cave wall lights.** Warm sconces are now mounted in the rock
walls — eight around the cave, two in the tunnel. Each is a dark
metal backplate, arm and cone shade with an emissive bulb that
blooms like the hanging lamps, plus a shadowless warm point
light pooling on the wall and floor, with a gentle per-light
flicker. The cave stays moody; the walls just have lit pockets
now. F2 tiers: Low runs half the sconce lights (bulbs stay
emissive) with pixelLightCount 2, Medium runs all of them at 8,
High at 12. Small update on purpose — it's also the test that
the new API-based auto-updater finds and installs an update
immediately on launch, no clicking and no stale-cache lag.

## v0.1.7

**Bloom and color grading.** The forge, lamps, reactor, sky
through the roof crack and the unibeam now actually glow, and
the whole scene gets a filmic grade. Built-in RP has no
post-processing stack in this project (and no package was
added — downloads on the Ally stay small), so it's a custom
shader (`Assets/Resources/Shaders/PostFX.shader`) driven from
`OnRenderImage` by `Assets/Scripts/PostFX.cs`: soft-knee
threshold prefilter at half res, 13-tap downsample chain,
additive tent upsample, then a composite with ACES filmic
tonemapping, slight saturation/contrast lift, a subtle warm
tint, vignette, and a light FXAA (MSAA can't be relied on once
an image effect owns the camera target). The camera renders
HDR so emissives above 1.0 feed the bloom instead of clipping.
Threshold/intensity are tuned conservative so the crepuscular
shaft doesn't blow out. F2 tiers: Low = 3 bloom levels /
gentler glow, Medium = 4, High = 5; every tier stays graded.
The HUD and menus are a screen-space overlay, so they stay
crisp and ungraded; the cave behind the title screen is
graded. If the shader ever fails to load, PostFX disables
itself and the game runs ungraded rather than black.

**Updater reliability fix (still v0.1.7).** The title check
kept saying "up to date" because raw.githubusercontent's CDN
served a stale manifest despite cache-busting (second time —
v0.1.5 too). The updater now fetches `updates/latest.json`
through the GitHub API first (no CDN cache; base64 contents
response), falling back to the cache-busted raw URL only if
the API fails. The status line now shows both versions —
"Up to date (v0.1.7, latest v0.1.7)" — so any future stale
answer explains itself. One-time bootstrap: a v0.1.6 copy
can't find this update on its own, so replace
`Assets/Scripts/Updater.cs` with the fixed drop-in once, then
Play — the title check via API finds v0.1.7 and auto-installs
the rest.

## v0.1.6

**Full PBR maps, player model removed, fully automatic updates,
crepuscular rays.**

- **Crepuscular rays:** god rays now stream through the cave roof
  crack — nested additive light shafts along the sun direction
  with silhouette edge fade, length fade, and slow animated
  streaks (custom `IronMan/LightShaft` shader in
  `Assets/Resources/Shaders/`), plus the dust motes drifting in
  the beam. Built-in RP has no volumetrics, so this is a fake,
  but a soft one: no hard cone outline, no collider, no shadow.
  F2 Low keeps the outer glow + core and thins the dust;
  Medium/High add the mid cone and four slim ray streaks.

- **PBR texture maps:** every procedural surface now also gets a
  metallic/smoothness map (Unity Standard packing: RGB metallic,
  A smoothness) and an ambient-occlusion map, both generated in
  code from the same height field as the albedo and normal map —
  no binary assets. Worn high spots on metal/suit go smoother and
  more metallic, damp low patches on rock/floor pick up a slight
  sheen, wood grain ridges polish, crevices darken with AO. The
  maps encode relative variation and multiply the per-material
  metallic/roughness values. Kenney OBJ models keep their baked
  colors without PBR maps, as before.
- **Player model removed** at Tucker's request: no visible body,
  legs, arms or gauntlets in first person (and therefore no
  player shadow in the sun patch). Weapons and flight effects are
  camera-relative and unchanged. The old construction code is kept
  dormant in `PlayerBody.cs` in case he wants it back.
- **Fully automatic updater:** on the title screen a newer version
  now downloads and installs itself — no UPDATE click. Progress
  shows in the status line; when it finishes, stop Play and press
  Play again. Offline or failed checks never block START, installs
  never happen mid-gameplay, START waits only during the actual
  install, and failures fall back to the manual UPDATE button.
  Cache lag (the v0.1.5 "up to date" incident) is fought with a
  GUID cache-bust, no-cache headers, and one silent re-check
  ~25 s after an "up to date" answer. Standalone builds still open
  the download page instead of self-patching.

## v0.1.5

## v0.1.5

**Soft directional shadows.** The sun's PCF soft shadows are now
tuned deterministically in code per F2 tier instead of inheriting
whatever the editor's QualitySettings happened to be: Low =
1024 map / 55 m / 2 cascades, Medium (default) = 2048 / 90 m /
4 cascades, High = 4096 / 140 m / 4 cascades, StableFit
projection, soft edges on every tier (Low drops resolution, not
softness). Bias is tuned for the normal-mapped rock (no acne, no
peter-panning feet). Caster cleanup: mountains, grass tufts and
glowing bulbs no longer cast; ceiling slabs, rim rocks, pillars,
trees, workshop and your body still do, so the roof-crack sun
patch keeps its dappled soft edge. Honest limit: built-in RP soft
shadows are PCF, not contact-hardening — blur grows with distance
from the camera cascade, near edges stay fairly defined.
Delivered through the in-game updater: Play → UPDATE → stop Play
→ Play again.

## v0.1.4

**Normal mapping.** Every procedural surface — cave rock, floor,
tunnel, mountains, workshop walls, crates, door/metal, and the
suits — now has a tangent-space normal map generated in code from
the same height field as its albedo grain (Sobel gradient, seamless
tiling, shared per surface kind, no binary assets). Rock and floor
bump strongest but stay fully matte; metal and suit bump is subtle.
Custom cone/rock/torus meshes gained UVs + tangents so the maps
light correctly. Kenney OBJ models keep their baked vertex
colors/colormap without normal maps (no tangent guarantee there).
Delivered through the in-game updater: Play → UPDATE on the title
screen → stop Play → Play again.

Fan-made homage adventure game, ported from the Godot version (v0.1.11).
Spawn in a cave, build the Mark I from scrap, burn through the steel
door, escape past the turrets, then build Mark II and Mark III in the
outside workshop and fly the rings to the beacon.

No Marvel assets, logos or dialogue. Models are Kenney CC0
(www.kenney.nl) — license files in `Assets/Models/`.

## v0.1.3

**Buttons actually work now.** The code-built UI never created an
`EventSystem`, so uGUI buttons (START included) received no clicks —
the title screen looked fine but couldn't be played past. The UI
builder now creates an EventSystem + StandaloneInputModule, labels
no longer eat raycasts, and Enter / the A button also starts the
game from the title screen. If you're on v0.1.2, its updater can
pull this in-game (CHECK FOR UPDATES → UPDATE), or drop in the
changed scripts manually.

## v0.1.2

**Auto-updater.** The title screen checks
`updates/latest.json` in this repo on launch (and via the new
**CHECK FOR UPDATES** button). If a newer version exists, an
**UPDATE** button appears: one click downloads the repo zip, backs
up every file it overwrites into `update-backup/`, and installs
over the project — files are only overwritten, never deleted, so
your local `colormap.png` survives. Then stop Play and press Play
again. In a standalone build the button opens the download page
instead (a running build can't patch itself).

Bootstrap note: v0.1.1 has no updater, so install v0.1.2 manually
once (zip or drop in the changed scripts). From v0.1.2 onward,
updates arrive in-game.

## v0.1.1

Fixes a first-Play `MissingComponentException`: the HUD root object
now gets a `RectTransform` (all code-built UI objects do), so the
Console stays clean.

## What you need

- **Unity Hub** + **Unity 6 LTS (6000.0.x)** — the project was authored
  for 6000.0.23f1; any 6000.0 LTS should open it. Install the
  **Mac Build Support** and/or **Windows Build Support** modules in Hub
  if you want standalone builds (e.g. for the ROG Ally).
- No paid assets, no extra packages to buy. The only package is
  Unity's own uGUI (`com.unity.ugui`) plus built-in modules, listed in
  `Packages/manifest.json` — Unity downloads them on first open.

## How to open

1. Unzip somewhere permanent.
2. Unity Hub → **Add** → select the `iron-man-game-unity` folder.
3. Open the project. First import takes a minute (packages + assets).
4. Open `Assets/Scenes/Main.unity` if it isn't already open.
5. Press **Play**.

The scene contains a single **Bootstrap** object — the entire world,
player, UI and audio are built from code at runtime, exactly like the
Godot version. To make a standalone build: File → Build Settings →
add `Main` scene → choose Mac or Windows → Build.

## Controls

| Action | Keyboard / Mouse | Controller (Xbox / ROG Ally) |
| --- | --- | --- |
| Move | WASD | Left stick |
| Look | Mouse | Right stick |
| Sprint | Shift | Left stick click |
| Jump / fly (hold) | Space | A (tap jump, hold fly) or left trigger |
| Build / interact | E | X |
| Cycle suit | Q | Y |
| Flamethrower / repulsors | Left mouse | Right trigger (RB fallback) |
| Mark III unibeam | Hold + release right mouse | Hold + release B |
| Flashlight | F | LB |
| Quality (Low/Med/High) | F2 | — |
| Fullscreen | F11 | — |
| Pause | Esc | Start |

Note: trigger axis numbers can vary by pad/driver under Unity's legacy
input. If the triggers don't respond on the Ally, RB fires and holding
A flies — both always work.

## What's ported from Godot v0.1.11

- Title screen (centered), pause with **MAIN MENU**, death/win screens,
  controls panel
- The new cave: real sunlight through a roof crack (shadow-casting
  ceiling + rim rocks), dust in the beam, hanging lamps, forge with
  fire/crackle, workbench, suit frame that assembles as you build,
  generator, crystals, chest/crates/cot, drums
- Quest chain: 3 power cells → mini reactor → 4 scrap → plating →
  2 fuel → Mark I → burn the steel door → tunnel turrets (Kenney
  models, tracking heads) → escape → Mark II (flight, repulsors,
  icing above 30 m) → Mark III (chargeable unibeam) → 3 flight rings
  → landing beacon
- **No HUD until Mark II**; cycling back to Mark I hides it again
- Player body visible when you look down, recolored per suit
  (clothes / bulky grey Mark I / silver Mark II / red-gold Mark III),
  walk-cycle leg swing, flight lean, camera gauntlets
- Real Kenney CC0 models (turrets, drums, generator, screens,
  crystals, chest, crates, bedroll, hammer, scrap panels)
- No red glow balls — fuel/medkit read as real objects
- Procedural sound: cave drips, forge loop + crackle, generator hum,
  clanks, servos, repulsor zap, flamethrower, alarm, footsteps
- Q suit cycling, health regen, checkpoints/respawn, F2 quality tiers,
  60 fps cap

## Technical choices

- **HDRP** (v0.1.12+, was built-in RP): pipeline asset and
  Volume created in code via reflection, Ally-tuned. The
  built-in path remains as an automatic fallback until the
  HDRP package imports.
- **Models**: Unity has no built-in glTF importer, so the Kenney GLBs
  were converted to OBJ (in `Assets/Models/`, plus runtime copies in
  `Assets/Resources/Models/*.obj.txt`) and loaded by a small runtime
  parser (`ObjModelLoader.cs`) with materials baked into the files.
  No glTFast dependency needed. The turret was split into base + head
  so the head can track you.
- **Input**: legacy Input Manager axes are defined in
  `ProjectSettings/InputManager.asset` (keyboard/mouse + gamepad).
- **Audio**: fully synthesized in code (`ProceduralAudio.cs`), no
  audio files.

## Known limits / differences from the Godot version

- **Auto-updater works in the editor** (v0.1.2+): it installs over
  the project folder, like the Godot version did. A standalone
  build can't overwrite itself while running, so there the UPDATE
  button opens the download page. The Godot version lives in the
  separate Iron-man-game repo; this repo is the Unity port.
- HDRP provides volumetric fog/clouds, bloom and SSAO. The
  custom built-in shaders (PostFX, sky, light shaft, GPU fire)
  only run on the fallback path.
- This port was written and statically verified without a Unity
  install in the build environment — first Play press is the real
  test. If the Console shows errors, screenshot them and they'll get
  fixed in the next zip.

## Project layout

```
Assets/
  Scenes/Main.unity          single bootstrap scene
  Scripts/
    IronManGame.cs           state, movement, quest, combat
    WorldBuilder.cs          cave / tunnel / valley / workshop (code-built)
    PlayerBody.cs            first-person body + gauntlets
    UiBuilder.cs             menus + Mark II HUD (uGUI, code-built)
    Updater.cs               title-screen auto-updater (GitHub manifest)
    ObjModelLoader.cs        runtime OBJ loader for Kenney models
    ProceduralAudio.cs       synthesized SFX
  Models/                    Kenney CC0 OBJs + colormap + licenses
  Resources/Models/          runtime copies the loader reads
Packages/manifest.json       uGUI + built-in modules only
ProjectSettings/             version, build scenes, input axes
```

## GitHub copy note

This repo ships `colormap.png` base64-encoded as
`colormap.png.b64.txt` (our push path is text-only). The runtime
loader decodes it automatically — nothing to do. If you have the
zip version, the plain PNG is included and used directly.

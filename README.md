# Iron Man Game — Unity Port v0.1.23

## v0.1.23 — the cave from Iron Man 1 (film-inspired)

- Tucker: "THE CAVE FROM IRON MAN 1". Cave rebuilt in
  Blender (`Tools/blender_cave.py`) as an original homage —
  no Marvel assets. Darker rough faceted rock, buttress
  ribs, alcove lintels over the workshop/cot/storage,
  worn floor slabs, rubble corners, dense stalactites,
  skylight shaft kept. Chamber 10x10 m, vault ~4.9 m;
  model 16,843 verts / 25,620 tris, 4 submeshes.
- Interior furnished again (`InteriorPropsEnabled = true`):
  workbench, suit-assembly frame with chains/hooks, brick
  forge + anvil, generator + battery, Stark Industries
  crates, barrels, cot + lantern, shelves, suit stands,
  pickups and tunnel turrets (hugging the walls) return —
  quest is playable again.
- New film dressing: overhead cable runs to the hanging
  work lamps, welding gas tanks, red tool chest, leaning
  armour plates, blueprints, workshop stool, floor cable
  coils, tripod work light aimed at the suit frame.
- Tunnel unchanged and clear: 4.0 x 3.8 m arched bore,
  wall lamps to the daylight pad; tunnel crates removed
  so nothing blocks the bore. Particles stay removed;
  v0.1.22 lamp lighting unchanged.

## v0.1.22 — brand-new lamp lighting

- Tucker: "build brand new lighting for the lamps". The old
  procedural lamp/sconce registration is gone; every cave
  sconce, tunnel wall lamp and hanging/workshop lamp now runs
  through one new system (`Assets/Scripts/LampLighting.cs` +
  `Assets/Resources/Shaders/LampGlow.shader`).
- Each lamp: SpotLight pool aimed out of the shade (soft
  inner/outer cone) + short-range PointLight spill at the
  bulb, emissive bulb tracking the flicker, billboard glow
  sprite, additive volumetric cone and radial floor pool,
  all with soft depth fade. No colliders.
- Per-lamp colour temperature (2400-3200 K look), smooth
  flicker with a rare short dip, intensity easing up at
  night / down by day with the day-night clock, tunnel lamps
  still pulse red under alarm. Tunnel pools step toward the
  daylight exit.
- Particles removed (Tucker: "remove it" / "the
  particles"): no dust motes, haze sheets, sparks,
  flame/smoke/thruster/weld/pad particles or GPU forge fire
  spawn in cave/tunnel (`ParticlesEnabled = false`; lamp
  glow/cones/pools are meshes and stay). F2 tiers unaffected
  apart from no longer scaling dust.
- Ally performance: nearest-lamp budgets per F2 tier —
  Low 4 spots/no cones, Medium 6 spots + 3 points + cones,
  High 8 spots + 5 points + cones with soft shadows on the
  2 nearest spots. Culled lamps keep emissive bulb, glow and
  a faint pool so the path out still reads.

## v0.1.21 — tunnel rebuilt in Blender

- Tucker: "tunnel isnt fixed make a tunnel in blender". The old
  tunnel was the big-cave tunnel grids non-uniformly scaled
  down (~3.2 m wide, ~3.4 m tall) with sculpt displacement in
  the bore, 26 stalactites hanging into it, arch rocks
  intruding at both mouths, exterior walls starting narrower
  than the bore, hanging lamps + sconce arms in the walkway,
  and invisible bounds (2.8 m mouth) narrower than the mesh.
- New tunnel is explicit Blender geometry authored in final
  metres (`Tools/blender_cave.py`): arched tube 4.0 m wide x
  3.8 m tall (vertical walls to 1.9 m, elliptical arch), flat
  floor strip, flared mouths with cut-rock jamb/lintel frames,
  zero sculpt displacement in the bore, no stalactites/rocks
  inside, exterior rock cheeks flaring to the daylight pad.
- Invisible safety bounds widened to sit just outside the bore
  (mouth 4.1 x 3.85, tunnel sides x +-2.05, ceiling 3.85);
  the tube MeshCollider is the real collision. Lamps moved to
  the tunnel walls; warning lamp lifted above the lintel.
- Chamber unchanged: 10x10 m, empty except the bench.

## v0.1.20 — empty cave, except the bench

- Tucker: "remove everything, empty cave" + "except the bench".
  All interior items are gone: forge, suit frame, beam frame,
  generator, Stark crates, barrels, shelves, cot, chest, suit
  stands, crystals, puddles/scree, hanging lamps, pickups and
  turrets no longer spawn.
- Kept: the 10x10 Blender cave + collider, the workbench in the
  NW corner (interact prompt/build function intact), wall
  sconces, lamp-lined tunnel, outside daylight pad, spawn,
  menus/HUD/audio/PostFX/day-night.
- Tunnel fix: the escape pad's primitive CapsuleCollider
  ignored its flat Y scale and formed a 2.9 m tall invisible
  dome sealing the tunnel exit; replaced with a thin box
  collider. Centreline verified clear cave -> pad.
- Note: with no pickups the quest build stages cannot progress
  (bench will ask for power cells that aren't there). Nothing
  crashes; all systems stay in code behind
  `InteriorPropsEnabled = false` in IronManGame.cs — flip it to
  true to bring the furnished cave back.

## v0.1.19 — cleanup pass + interior tidy

- Interior decluttered and reorganized in the 10x10 chamber:
  workshop corner aligned (narrower bench, suit frame clear of
  the tunnel mouth, beam-frame lamps centred), Stark Industries
  crates in one neat aligned stack, barrels in an aligned pair,
  one tidy shelf unit with gridded items, cot/chest/suit stands
  squared up, generator on the west wall.
- Removed redundant/clipping/floating props (overlapping boxes,
  inert missiles, floating crystal/box), shrank puddles to the
  corners, scree tucked against walls only, hanging lamps in an
  aligned set, pickups laid out in neat perimeter rows (same
  counts). Centre floor and spawn -> workshop -> tunnel paths
  are clear. No gameplay, quest, anchor or trigger changes.
- Cleanup: stale layout comments corrected, .gitignore covers
  screenshots/blend backups/temp files, old zips archived,
  editor temp screenshots removed, Console clean.

## v0.1.18 — 10x10 cave, lamp tunnel to the outside

- Blender cave shrunk again to a 10x10 m chamber, ~4.9 m vault,
  dark faceted rock, workshop packed into the NW corner
  (bench, suit frame, brick forge + anvil, beam frame lamps),
  suit stands NE, cot/generator/storage compact, spawn
  (0,0.1,4.2), bench (-2.9,-4.15).
- Tunnel (z -5..-12.6, ~3.2 m wide, ~3.4 m tall) lined with
  hanging lamps + wall sconces guiding out to daylight: it
  opens onto an outside ledge with the escape pad at z=-14.6
  under open sky (bounded vista, no open world). Turrets,
  pickups and triggers rescaled; skylight shaft kept subtle.
- Stacked olive/grey military crates stencilled
  "STARK INDUSTRIES" (procedural texture, fan homage) in east
  storage, plus an open crate of scrap by the workshop.

## v0.1.17 — small dark cave, workshop in corner

- Blender cave halved: 22x19 m chamber, ~7.8 m vault, tunnel z -9.5..-24, pad z=-21.5, spawn (0,0.1,7.5), bench (-5.5,-6.5).
- Dark grey-brown faceted rock, dim ambient/fog; lamps and forge are warm pools of light; skylight shaft subtle.
- Workshop tucked in NW corner: bench, suit frame, brick forge + anvil, beam frame with cone lamps, green crates. Cot/storage south, suit stands NE, turrets/pickups/triggers rescaled.

## v0.1.16

**Cave sculpted in Blender.** Tucker approved sculpting the
cave in Blender and sent a reference: low-poly faceted rock
cave, warm tan/brown walls with darker grey edges, open
workshop under a wooden beam frame with hanging cone lamps,
brick forge with anvil, stacked green crates, cot at the side,
warm lamp light against a dark cave.

- **One Blender model.** `Tools/blender_cave.py` (headless
  bpy, Blender 4.2.23 LTS) builds the whole cave as a single
  sculpted mesh — chamber, vault + skylight, wet band, floor,
  tunnel, stalactites/stalagmites, columns, tunnel-mouth arch,
  ledges/ramps — with noise displacement, corrective smooth
  and flat/faceted normals. Exported to
  `Assets/Resources/Models/cave.obj.txt` (17,158 verts,
  28,136 tris, rock/rockDark/wetRock/floor submeshes,
  world-scale UVs) and loaded at runtime with a MeshCollider.
  The .blend source is kept beside the project, not in the zip.
- **Same layout.** Anchors unchanged from v0.1.15 (spawn,
  bench, suit frame, forge, stands, tunnel, pad, skylight),
  so quest, sun shaft, lighting and audio line up as before.
- **Reference dressing.** Wooden beam frame + hanging cone
  lamps over the workshop, brick courses on the forge front,
  stacked green crates and inert storage props east, warm
  flat-colour cave materials (no noise texture — clean facets).
- **Loader.** OBJ parser now handles full v/vt/vn face
  triples (Blender split normals/UVs); Kenney models unchanged.

## v0.1.15

**Cave rebuilt from scratch — bigger, more realistic.**
Tucker asked to scrap the old cave and chose bigger/more
realistic. Quest, audio, PostFX, menus and updater are
unchanged; the world geometry/layout is new.

- **Scale.** Main chamber 44x38 m (was 30x26), vaulted
  ceiling peaking ~15.5 m (was flat 7.2 m), larger skylight
  crack with a longer sun shaft landing centre-cave.
- **One whole model.** The cave shell is a single
  runtime-generated mesh model (chamber + tunnel, material
  submeshes, MeshCollider), not an assembly of boxes/slabs:
  noise-displaced organic walls/vault/floor, darker glossy wet-rock band on
  the lower walls, neutral grey-brown PBR rock, stalactites
  from the vault, stalagmites, four floor-to-vault columns,
  natural arch over the tunnel mouth, scree, puddles.
- **Zones.** Wake alcove south (cot platform, chest,
  shelves), workshop north-west (bench, suit frame,
  generator), forge east with chimney into the vault,
  suit stands north-east, storage ledges west/east with
  ramps you can climb, crystal clusters in the corners.
- **Tunnel.** Longer arched escape tunnel (z -19..-48,
  10 wide, 9 tall) with wet bands, hanging lamps, turrets
  repositioned, escape pad at z=-44.5. Steel door stays
  removed; no open world, no guards.
- **Lighting/perf.** Fixture lights, sconces, bounce fills,
  dust/haze and fog retuned for the bigger volume; one
  shadow light, distance-culled points, F2 tiers unchanged.

## v0.1.14

**Polish pass.** Tucker chose polish over new systems.
- **Motion blur.** Cheap rotation-delta directional blur in
  PostFX (no velocity buffer, no history ghosting): off on
  F2 Low, subtle Medium, stronger High. Still camera stays
  crisp; title/pause/teleport frames never smear.
- **Sound.** Procedural audio rebalanced end to end:
  soft-clip + per-clip peak targets (no more clipping),
  cave ambience bed, richer forge/hum loops, 3 s welding
  sizzle matching build FX, build/equip clanks, UI
  click/hover, objective sting, metal footsteps in suits,
  pause ducking, M to mute.
- **Menus.** Consistent panels/accent rules, button
  hover/selected states that actually register, explicit
  wrap-around controller navigation with pre-selected
  buttons, corrected controls list, font fallback that
  can never return null.
- **Warnings.** PlayerBody CS0162 unreachable-code warnings
  fixed properly (dormant player model gated by a
  non-const flag; model still off).

## v0.1.13

**Cave-focused: procedural lighting, dust/haze, opening
sequence, real sun rays — and the open world removed.**
Tucker asked for generated lights around torches/lamps/
machinery, volumetric fog feel, an opening sequence (wake
in the cave → discover the workshop → build the armor),
more realistic rays with the sun actually used, and removal
of the whole open-world area.

- **Open world gone.** Valley terrain, trees, mountains,
  clouds, outside workshop, flight rings and beacon deleted
  (visuals and colliders). The tunnel now ends in rock with
  a lit escape pad. Mark II/III build at the cave workbench
  (suit stands moved inside; tech cores/extra scrap
  relocated into cave + tunnel), escape = reach the pad in
  Mark I, finale = reach it again in Mark III.
- **Procedural lighting.** Every fixture (sconces, hanging
  lamps, tunnel lamps, forge, generator status light,
  workbench monitors, crystals, suit stands, pad) is a
  shadowless point light with per-fixture flicker/pulse,
  distance-culled for the ROG Ally (tighter on F2 Low).
- **Volumetric feel.** Drifting dust motes through cave +
  tunnel, faint haze sheets, warmer/denser cave fog, and
  brighter dust inside the sun shaft. F2 tiers scale it.
- **Opening sequence.** START fades from black with cave
  ambience and distant machinery, slow pan revealing the
  workshop, ~3.2 s, any key/click skips. Building a stage
  now runs welding sparks/light, machinery hum and
  holographic ring/panels around the suit frame.
- **Sun actually used + realistic rays.** The directional
  sun sweeps azimuth through the day (10:00 start matches
  the old look), raking through the roof crack so the
  shadow pool moves across the floor; shaft meshes, sun
  spot and shaft dust rotate onto the live sun direction.
  God-ray mask threshold raised above every lamp/bulb with
  4-tap averaging, so lamps no longer stamp dotted halos;
  cone hint softened further. Procedural lamps fill the
  cave when the sun is low.

## v0.1.12

**Black blocking door removed.** Tucker sent a screenshot of
the dark cave with the steel door reading as a big black slab
filling the north doorway and asked for it removed. The
SteelDoor visual and its collider are gone; the doorway and
tunnel passage are open from the start. Quest adjusted to
match: building Mark I (stage 6) now points straight at
escaping through the tunnel (objective/hints updated, turret
alarm starts at Mark I instead of on door destruction, and
the escape trigger only counts once Mark I is built, so
wandering out early does not skip the build stages). Warning
lamp above the doorway stays. Everything else is v0.1.11
(pre-HDRP built-in pipeline).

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
Spawn in a small dark cave, build the Mark I from scrap, escape
through the lamp-lined tunnel past the turrets to the outside
pad, then build Mark II and Mark III at the cave workshop and
reach the pad again.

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
| Mute | M | — |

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
  2 fuel → Mark I → escape through the open tunnel → tunnel turrets (Kenney
  models, tracking heads) → tunnel-end pad → Mark II (flight,
  repulsors) → Mark III (chargeable unibeam) → tunnel-end pad
- **No HUD until Mark II**; cycling back to Mark I hides it again
- No visible player body (removed v0.1.6; dormant code kept in
  PlayerBody.cs)
- Real Kenney CC0 models (turrets, drums, generator, screens,
  crystals, chest, crates, bedroll, hammer, scrap panels)
- No red glow balls — fuel/medkit read as real objects
- Procedural sound: cave drips, forge loop + crackle, generator hum,
  clanks, servos, repulsor zap, flamethrower, alarm, footsteps
- Q suit cycling, health regen, checkpoints/respawn, F2 quality tiers,
  60 fps cap

## Technical choices

- **Built-in Render Pipeline** (not URP): zero package risk when
  authoring blind, and it runs well on an M2 Air / ROG Ally. Lighting
  is real-time: one shadow-casting sun + point/spot fills, trilight
  ambient so the cave is moody, never pitch black.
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
- No true volumetric fog / SSAO (those were Godot Forward+
  features). Built-in RP approximation: dust volumes, haze
  sheets, cave fog, screen-space god rays + a sun spot pool.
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
    WorldBuilder.cs          cave interior / tunnel / workshop
    DayNight.cs              sun/sky day-night cycle
    PostFX.cs                bloom, grade, god rays, motion blur
    GpuForgeFire.cs          GPU compute forge fire
    PlayerBody.cs            dormant first-person body (off)
    UiBuilder.cs             menus + Mark II HUD (uGUI, code-built)
    Updater.cs               title-screen auto-updater (GitHub manifest)
    ObjModelLoader.cs        runtime OBJ loader (Kenney + cave)
    ProceduralAudio.cs       synthesized SFX
  Models/                    Kenney CC0 OBJs + colormap + licenses
  Resources/Models/          runtime copies the loader reads
  Resources/Shaders/         sky / PostFX / shaft / forge shaders
Tools/blender_cave.py        Blender cave sculpt script
Packages/manifest.json       uGUI + built-in modules only
ProjectSettings/             version, build scenes, input axes
```

## GitHub copy note

This repo ships `colormap.png` base64-encoded as
`colormap.png.b64.txt` (our push path is text-only). The runtime
loader decodes it automatically — nothing to do. If you have the
zip version, the plain PNG is included and used directly.

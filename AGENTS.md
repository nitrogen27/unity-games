# WolfMini Agent Notes

Primary Unity project: use the repository root at `/Users/kirillionov/unity-games`.
Do not treat the nested `WolfE1M1TwoRoomsUnity` folder as the main project unless a later user explicitly asks for it.

## MASTER SPEC

WolfMini is a small Unity first-person Wolfenstein3D-style demo scene. It is not a full clone, not a full game, and not an attempt to recreate all original systems.

The target experience is a compact handmade E1M1-style environment:

- Handmade rooms and corridors inspired by the E1M1 feel.
- Upper/lower floor layout with the upper floor at `y = 0` and lower floor at `y = -3`.
- A visible stair opening connecting the two elevations.
- Doors and a simple HUD are in scope.
- Pixelated retro presentation is in scope.
- Grid cell size is `2` Unity units.
- Wall height is `2` Unity units.
- Player eye height is `0.9` Unity units.
- HUD target layout is `640x80`.
- Enemies, weapons, combat, AI, pickups-as-gameplay, scoring, progression, and full-game systems are out of scope unless a later user explicitly changes the spec.

## Implementation Rules

- Keep the project focused on a small playable demo scene, not a complete Wolfenstein3D clone.
- Preserve the authored scale constants: cell size `2`, wall height `2`, eye height `0.9`, upper floor `y = 0`, lower floor `y = -3`, HUD `640x80`.
- Prefer handmade room/blockout authoring for the scene shape. Do not replace the target with a full imported original map.
- Keep verticality limited and readable: the stair opening must clearly connect the upper and lower floor.
- Doors should support the demo-scene feel without expanding into broader game progression.
- Preserve the pixelated retro style when touching visuals, materials, textures, UI, or camera presentation.
- Do not add enemies, weapons, combat loops, full inventory, full level progression, or complete-game systems as part of WolfMini work.
- Keep changes tightly scoped to the requested area. Avoid unrelated refactors, asset churn, scene rewrites, or generated-file noise.
- Do not overwrite user or teammate work. Inspect existing files before editing and preserve unrelated changes.
- For documentation-only tasks, do not change gameplay code, scenes, assets, materials, textures, project settings, or scripts.

## PR Checklist

- The change stays within the WolfMini scope: a small Unity first-person demo scene, not a full clone.
- The MASTER SPEC values are preserved: cell size `2`, wall height `2`, eye height `0.9`, upper `y = 0`, lower `y = -3`, HUD `640x80`.
- The scene intent remains handmade E1M1-style rooms with upper/lower floor structure, stair opening, doors, HUD, and pixelated retro presentation.
- No enemies, weapons, combat, AI, full-game progression, or unrelated gameplay systems were added.
- No gameplay code, scenes, assets, or scripts were changed unless the task explicitly requested implementation work.
- Only files in the requested/owned scope were edited.
- Existing teammate/user changes were not reverted or overwritten.
- If implementation files were changed, relevant Unity/editor validation or tests were run and the results are noted in the PR.
- If this is documentation-only, the PR states that no runtime validation was required.

## LIGHTING POLICY — REAL SOURCES ONLY

User requirement (2026-12-31): no auxiliary light sources anywhere in this project. This applies to every scene, prefab, runtime component, renderer, platform, quality preset and fallback path, including the nested Unity project.

- Only authored physical emitters are allowed: actual lamps, the player's real flashlight, emissive surfaces, the sun and the external sky/environment. An analytic light may represent an actual fixture, but its energy must be counted once.
- Do not create or retain point, spot, area or directional lights to imitate indirect illumination, reflected light, ambient fill, window sky spill, rim lighting, or to conceal rendering defects. Runtime lights named `Diffuse return (runtime)` and the artificial `Window skylight (raster)` spot are examples of prohibited helpers.
- Compute diffuse bounce and specular reflections from the real emitters, scene geometry and material response. A physically based sky/environment is allowed; an extra local light standing in for sky entering a window is not. Cached or baked lighting must derive from the real emitters and respect the supported occlusion changes.
- Do not replace prohibited helper lights with fake emissive meshes, glow decals, reflection quads or unoccluded additive shader terms serving the same purpose. Artistic lighting adjustments must modify the real sources, materials or exposure.
- Real geometry must block both direct and indirect light. Door closure, moving occluders, light changes and visibility changes must invalidate affected lighting/history data. Reject asynchronous results from obsolete scene states; do not keep an old bounce patch or reflection visible merely while waiting for a newer GPU result.
- Fix the visibility, light-transport or temporal-reconstruction cause of an artifact. Do not mask it with extra lights, delayed fades, arbitrary ambient illumination or excessive bloom.
- Existing helper-light implementations violate this policy and must be replaced when their lighting path is corrected; do not treat them as an accepted baseline or introduce them as a performance fallback.
- For lighting changes, inspect both serialized and runtime-created sources. Verify source isolation and the enter/leave/close-door sequence with a stationary camera as well as a moving camera. Check that blocked paths produce no residual illumination and that diffuse bounce does not create an artificial punctual specular highlight. Report actual runtime verification separately from static code review.

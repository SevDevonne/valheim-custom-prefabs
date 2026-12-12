# C175.57 — Underside biome overlays

Extends C175.56 to blend the **rendered undersides** of terrain and Water tiles, in addition to top surfaces and exposed side faces.

- `BiomeOverlay.cs`: copy the inverted underside triangles from the existing `shellMesh` and render them with the receiving tile's neighbouring-biome texture mask.
- Read the actual underside vertices through `shellRenderer.transform`. Preserve original triangle winding so the overlay faces downward.
- Extend underside seam vertices on their own plane by the existing 20 mm render-only overlap.
- Apply only face-normal clearance to underside overlays, with **no extra world-Y height compensation** that would pull them into the tile.
- Preserve C175.56 side-face blending, C175.55 slope gradient calculation, Snow/Lava native offsets, snapping, sculpting, collision, Water shore behaviour and Hammer selection.

**Not runtime verified:** Shader-specific depth and texture projection on undersides may still need adjustment. Side/underside textures continue to use the existing XZ projection rather than triplanar sampling.

Tests: `python tests/verify_c17556_side_blending.py`, `python tests/verify_c17557_undersides.py`.

---

# C175.56 — Receiver-side edge blending and slope-to-floor seam geometry

Built from C175.55 with no native terrain, snapping, sculpt, collider, gradient,
Water, or Hammer selection changes.

- `BiomeOverlay.cs`: include the already-generated exposed perimeter side meshes
  in each receiver's transparent biome overlay. Normal terrain uses
  `terrainSideMeshes`; Lava uses only the side triangles of its native
  `shellMesh` (the underside is deliberately excluded). All faces share the
  receiver's existing alpha mask, native source capture, and render ordering.
- When extending a top overlay 20 mm across an accepted shared edge, extrapolate
  its Y along the receiving triangle's own plane. Previously the extension
  changed X/Z only, so it could bend away from a 45°/63° slope and reveal a
  wedge at a slope-to-flat boundary.
- The C175.55 receiver-surface-distance fade remains intact. The new side faces
  are visual only; no changes to snapping, mesh geometry, or colliders.

Known limitations: the exposed side receives an XZ-projected neighbouring
texture (matching the top mask); this is not a true triplanar material blend.
Snow/Lava shader depth may still differ from the CPU mesh. Compile and test
in-game, especially with slope-to-floor joins, steep slopes, and Lava sides.

Tests:
- `python tests/verify_c17555_surface_fade.py`
- `python tests/verify_c17556_side_blending.py`

---

# C175.55 — Receiver-surface-aligned slope gradients

Based on C175.54. The incoming biome is still captured from the neighbour's
native material. Its gradient distance is now calculated along the receiving
piece's mesh triangle rather than across flat world XZ. Thus a 45° receiver
uses its own 45° surface, and a 63° receiver uses its own 63° surface,
regardless of the neighbouring source slope.

Implementation (`src/TerrainPrefabs/BiomeOverlay.cs`):
- Rasterize the receiving mesh's world-space top-triangle height derivatives
  into the same atlas grid as the blend alpha.
- Use horizontal edge separation plus the receiving face's height change to
  measure surface-distance falloff.
- Preserve the original concave opacity curve, Snow weighting, Water shoreline
  opacity, native Snow/Lava offsets, snap geometry, Hammer selection, and
  collider/sculpt meshes.
- Recalculate slope data only when an overlay layer is rebuilt; release it
  with the layer. Pixels not covered by a receiver top triangle fall back to
  the prior horizontal metric.

This does not replace the world-XZ source-colour capture projection, fix
unblended exposed side faces, or resolve all depth-buffer flicker. Those
require separate rendering changes. No in-game validation or C# compilation
was possible in this environment.

Test: `python tests/verify_c17555_surface_fade.py`.

---

# Valerius Custom Prefabs — C175.54

Targeted refinement on top of C175.53.

Changes:
- increased seam capture resolution from 192 to 256
- increased render-only seam overlap from 12 mm to 20 mm to better cover residual boundary lines
- made Snow receiver blending stronger by reducing the incoming-weight exponent from 0.78 to 0.62
- made Snow receiver falloff more concave so the transition eases out more smoothly from the seam
- made Snow as a source recede slightly faster on non-Snow receivers so its outgoing blend is less blocky
- kept Water shoreline behaviour and Hammer click behaviour from C175.53

Verification:
- source sanity check script: `verify_render_pipeline.py`
- only `README.md` is included as Markdown documentation

# C175.53 — Hammer click-through and Water fade

- Hammer biome icon fallback now selects on mouse-button release, not press. Variant selections delay closing the vanilla Hammer menu until the selection click has fully ended and one further frame has elapsed. This targets pieces being placed accidentally when clicked in the selection UI.
- Water receivers use a 0.95 m minimum shoreline fade width, and a 0.85 exponent instead of the ordinary land 0.55 exponent. A single land source remains fully opaque on Water at the seam and fades continuously toward zero. The Lava material itself, land-to-land gradients and native offsets are unchanged.
- The line at Lava/Water boundaries remains a potential rendering-depth/capture limitation; this version does not claim to eliminate it.
- Source/numerical checks pass. C# compilation and runtime behaviour not verified here.

# C175.52 — Slope overlay depth stability

Based on C175.51. Only `src/TerrainPrefabs/BiomeOverlay.cs` changes in production.

- Offset each temporary overlay triangle by one **geometric face normal**, rather than three different smoothed vertex normals. This keeps the projected triangle parallel to its source face and prevents the overlay itself from bending through a slope.
- Use 8 mm face-normal clearance for overlays; remove the separate 4 mm world-Y offset on ordinary terrain. The Snow and Lava material-profile height compensations remain unchanged.
- Retain C175.50 seam overlap, C175.49 Snow and Water blending, C175.51 Hammer icon selection, and the existing fade curve.
- No collider, snap, original mesh, sculpt, or material-profile edits.

This targets one verified source-level cause of depth intersections; whether it eliminates all in-game flickering is **unverified**. The remaining shader-specific depth behaviour may require a dedicated overlay shader.

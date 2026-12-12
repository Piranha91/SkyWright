# Havok bone pose: a bone's scale is not applied

This note records what the game does with the scale a Havok skeleton or clip stores on a bone, as measured in the running game, and what SkyWright's motion reader does with it. The rule has one owner in code, `HavokBonePose` in `src/SkyWright.Engine/NifMotion.cs`; clips, reference poses and every blend of them pose a bone through it.

## The rule

Measured on SkyrimSE 1.7.104 on 2026-12-11 (run folder `2026-12-11-bone-scale-rule`).

- The scale stored on a bone, in a skeleton's reference pose or in a clip, is not applied. That holds when the three numbers are equal, when they differ, and when one is negative.
- The node takes the pose's translation and rotation and keeps the NIF node's own scale.
- Nodes then compose as ordinary NIF transforms. A parent's bone scale multiplies neither its child's offset nor the child's part.
- Collision on a bone moves with its node and is not scaled.

So a part on a bone is drawn at the size the NIF stores. The vanilla Dwemer fire pillar's hatch bones carry the scale (1.5, 1.5, 2.0), and the game draws each hatch slab 68.07 long, its length in the NIF, not 102.1.

## What it was shown for

Constant scales, on an animated activator's rigid parts and on one actor's bone nodes:

- one bone scaled (2.4, 1.2, 3.0), in the skeleton and in the clip: the part keeps its NIF size;
- the vanilla scale (1.5, 1.5, 2.0), and an even scale: the same;
- a negative number on x or on y: nothing is mirrored and nothing is scaled;
- a child bone under a parent scaled (1.5, 2.5, 0.75) or (2, 2, 2): the child sits at its own offset, unscaled, and its part keeps its NIF size;
- an object dropped on a collision box attached to a scaled bone: it comes to rest on the unscaled box;
- a vanilla actor whose clips scale an arm bone (0.6, 1, 1): the bone's child sits at its unscaled offset, and every arm node reads scale 1.

## What it was not shown for

| Case | What SkyWright does |
|---|---|
| A clip whose scale on a bone changes while it plays | The reader refuses the mesh with one sentence naming the animation and the bone (`HavokClip.ScaleChange`). No placement and no bound is given. |
| A behaviour graph that can blend two sources (clips, or the skeleton's reference pose) holding one bone at different constant scales | The bone's scale changes during the blend, so it is the same case: the reader refuses the mesh with one sentence naming the two sources and the bone (`HavokClip.BlendScaleChange`). A graph can blend when it has more than one state or a blender. |
| A bone the behaviour graph drives whose NIF node has its own scale other than 1 | The reader refuses the mesh with one sentence naming the node and its scale (`HavokBonePose.OwnScaleRefusal`). No placement and no bound is given. A scale within 1e-6 of 1 (`HavokBonePose.OwnScaleRounding`, a float-rounding allowance, not a measured threshold) counts as 1 and is posed with the NIF's number. |
| A constant scale on the root bone, a negative z, a negative number inside a chain | Placed by the rule above. Not separately measured. |

Both scale-change rows use one test for "the same scale" (`HavokClip.SameScale`): two values within 1e-5 of the larger one, on each axis (`HavokClip.ScaleRounding`). It is a float-rounding allowance, not a measured threshold. It cannot move a placed part, because a Havok scale is not applied to placement at all; it only decides between refusing a mesh and placing it. In the vanilla game's graph meshes the largest rounding-level difference is 2.5e-6 of the value and the smallest real one is 4.4e-3.

**Skinned meshes are placed by this rule without having been observed.** The measurement read bone nodes, rigid shapes and one collision box. The drawn vertices of a skinned mesh were not observed. SkyWright poses a skinned vertex from the same bone transforms (`NifMotion.Skinned`), so a skinned mesh on a scaled Havok bone is placed by the rule above, with no observation behind that step.

Also outside the measurement: which parent a bone follows when the skeleton and the NIF disagree, NIF controller sequences (a separate system that can carry node scale), ragdoll poses and actor collision, and game versions other than 1.7.104, Skyrim VR included.

## Tests

`proofprobe --only swept-review` holds the measured numbers and the two refusals, entered through the real readers: cases S14-1a to S14-1k (one bone), S14-2a to S14-2d (parent and child), S14-4a to S14-4e and S6-1c (the refusals, each sentence word for word), S15-3a to S15-3f (the blend refusal and the same-scale allowance).

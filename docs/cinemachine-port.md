# Cinemachine collision port

The adapted source is Cinemachine 3.1.8 at commit `d4eb4f2b90295cdd615a49d5cbbc89f9f0fa46d5`. Unity-derived code carries the [Unity Companion Cinemachine Code License](../licenses/Unity-Cinemachine.txt). Luma Lens's own integration remains under the repository's MIT license.

| Pinned reference | Luma Lens |
| --- | --- |
| `Predictor.StandardDamp` | `CinemachineCollision.StandardDamp` preserves epsilon, the 1% residual coefficient and the return of the amount applied. |
| `PreserveLineOfSight`, `PullCameraInFrontOfNearestObstacle`, `RuntimeUtility.SphereCastIgnoreTag` → `RaycastIgnoreTag` | `CinemachineCollision.PullCameraInFrontOfNearestObstacle` and `CinemachineQuery.FocusRay` use the actual native focus, zero radius, minimum ray distance and normal slush. Bounded nonallocating queries select the nearest accepted hit. The slush correction is projected onto the native orbit. |
| Deoccluder Body stage and `VcamExtraState` | `CinemachineCollision.Deoccluder` ports the occlusion timer, three distance-hold methods, damping-time transition and two previous-distance estimates. Signed orbit displacement transports with the orbit direction, preserving its magnitude without rotating the camera. The reference's previous world camera position is only needed to write the virtual-camera rotation bypass, which the native orbit transport replaces. |
| `DecollideCamera` | `CinemachineCollision.CandidateOrder.DecollideCamera` retains capsule discovery, per-collider ray resolution and farthest-first processing. The lens-derived radius bounds discovery and the reference resolution distance. Actual eye and near-plane queries confirm contact. Off-axis endpoint contacts without a ray-based resolution distance can remain unresolved. |
| `ApplySmoothingAndDamping` | `CinemachineCollision.Decollider` ports the separate hold, outward damping and both previous-distance estimates. The terrain displacement and virtual-camera orientation adjustments are omitted. |
| Native integration | `CinemachinePlacement` runs the visual stage before the physical one and applies the resulting distance along the native orbit. `CameraClearance` supplies frame identity, unscaled game time, the live lens and the existing collider classifier. Repeated placement can check contact without advancing the timers. The v1.0.11 solver runs only when Legacy is selected in F1. |

The Development build samples the final endpoint for telemetry. It reports occupied and unknown endpoints without changing the camera position. The Cinemachine pipeline does not sweep camera movement between frames, and its output is not a guarantee of continuous clearance.

The deterministic replay tests use the recorded lamp-post and stone-fence boxes and sampled camera poses. They execute the production placement decisions with modeled physics and compare both modes. Other tests use modeled ground, walls, ceilings, slopes and stairs. They do not execute Unity PhysX or substitute for gameplay validation.

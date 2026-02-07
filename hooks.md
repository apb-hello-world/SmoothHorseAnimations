# Tainted Grail: Fall of Avalon — Mount Animation System Hooks

## CRITICAL FINDING: Mount uses STANDARD Unity Animator, NOT Animancer

The mount/horse animation system uses **Unity's standard `Animator` component** — NOT Animancer.
Animancer is used for the **hero (player character)** animations only. The horse itself uses `Animator` with
parameters set via `Animator.SetFloat()`, `Animator.SetInteger()`, `Animator.SetBool()`, `Animator.SetTrigger()`.

The hero's riding animation (when mounted) uses Animancer via `ARHeroAnimancer` — but the horse's own
locomotion/gallop/idle animations are pure `Animator`.

---

## Primary Assembly

**TG.Main.dll** (8.7 MB) — contains ALL mount code.
`Assembly-CSharp.dll` is a 33KB stub with only VFX/template utilities. Irrelevant for mounts.

---

## Namespace & Core Classes

### Mount System: `Awaken.TG.Main.Fights.Mounts`

| Class | Type | Purpose |
|-------|------|---------|
| `VMount` | `View<MountElement>` (MonoBehaviour) | **THE main mount controller** — handles movement, physics, animation parameter updates, Update/LateUpdate |
| `VMountAnimator` | Plain C# class (not MonoBehaviour) | Wraps `Animator`, sets parameters every frame in `Update()` |
| `MountElement` | `Element<Location>` (model/data) | Mount domain model — handles mount/dismount logic, spawns VMount |
| `MountComponents` | `MonoBehaviour` | Serialized references (saddle, colliders, dismount locations) |
| `MountData` | `Template` (ScriptableObject) | All tuning values (speeds, accel, turning, jump, etc.) |
| `MountAttachment` | `MonoBehaviour` | Scene attachment that defines mount template + hero animation overrides |
| `MountSpawner` | `Element<Location>` | Spawns mount Location from `MountSpawnerAttachment` |
| `MountSpawnerAttachment` | `MonoBehaviour` | Scene object that triggers mount spawning |
| `MountHeroSeeker` | Plain C# class | AI pathfinding for horse seeking hero (when summoned) |
| `MountAction` | `AbstractLocationAction` | The "Mount" / "Steal" interaction action |
| `VCMountHorseArmor` | `ViewComponent<Location>` | Toggles armor mesh visibility |
| `MountPetAction` | (in same namespace) | Pet interaction |
| `MountTalkAction` | (in same namespace) | Talk interaction |

### Related: `Awaken.TG.Main.Fights.FPP`

| Class | Purpose |
|-------|---------|
| `VMountEventsListener` | `View<MountElement>` — receives animation events (`TriggerAnimationEvent`, `PlayClip`, `Neigh`) |

### Related: `Awaken.TG.Main.Heroes.MovementSystems`

| Class | Purpose |
|-------|---------|
| `MountedMovement` | `HeroMovementSystem` — Hero's movement while mounted. Loads hero animation overrides for TPP riding |

### Related: `Awaken.TG.Main.Utility.Animations.ARAnimator`

| Class | Purpose |
|-------|---------|
| `ARHeroAnimancer` | `AnimancerComponent` — Hero's animation system (NOT used for mount itself) |

---

## Mount GameObject Structure

When a mount is spawned, the following components are present on the GameObject:

**On root GameObject:**
- `VMount` (View/MonoBehaviour) — added dynamically via `t.gameObject.AddComponent<VMount>()`
- `VMountEventsListener` — added dynamically via `t.gameObject.AddComponent<VMountEventsListener>()`
- `MountComponents` (serialized in prefab)
- `MountAttachment` (serialized in prefab)
- `ARFmodEventEmitter` (required, audio)
- `CharacterController` (in children — for physics movement)
- `Seeker` (A* Pathfinding — added by MountHeroSeeker at runtime)

**In children:**
- `Animator` component — found by `GetComponentInChildren<Animator>()`
- `CharacterController` — found by `GetComponentInChildren<CharacterController>()`
- `VCMountHorseArmor` — found by `GetComponentInChildren<VCMountHorseArmor>()`

**Key child Transforms (from MountComponents):**
- `MountingParent` — where the hero is parented when mounted
- `DynamicSaddlePosition` — bone-driven saddle position (used for hero placement)
- `AheadWallDetectionPoint` — raycast origin for wall detection
- `WalkThroughCollider` — toggled when horse is still
- `InteractionCollider` — interaction collider
- `dismountLocations[]` — array of Transform dismount points

---

## Animation System Details

### VMountAnimator — The Key Class

`VMountAnimator` is a **plain C# class** (NOT a MonoBehaviour). It is created and owned by `VMount`.

**Constructor:**
```csharp
// Awaken.TG.Main.Fights.Mounts.VMountAnimator
public VMountAnimator(VMount mount)
{
    _mount = mount;
    _animator = _mount.GetComponentInChildren<Animator>();  // Standard Unity Animator!
    HandleIdleAnimation();  // starts async idle cycle
}
```

**Animator Parameters (all use standard Animator hash IDs):**

| Parameter Name | Type | Hash Variable | What It Controls |
|---------------|------|---------------|------------------|
| `"Horizontal"` | Float | `Horizontal` | Turning velocity * 0.5 |
| `"Vertical"` | Float | `Forward` | Running velocity * 0.5 |
| `"State"` | Integer | `AnimState` | Current animation state enum |
| `"Grounded"` | Bool | `Grounded` | Whether mount is grounded (with 0.2s buffer) |
| `"LastState"` | Integer | `LastAnimState` | Previous animation state |
| `"IsJumping"` | Bool | `IsJumping` | Whether mount is in a jump |
| `"RandomIdle"` | Integer | (string) | Idle animation variant (0=default, 1-3=custom, 4=rearing) |
| `"Transform"` | Trigger | `TransformTrigger` | Transform/shapeshift trigger |
| `"Pet"` | Trigger | `PetTrigger` | Pet animation trigger |

**Animation States (VMountAnimator.State enum):**

| State | Value | Condition |
|-------|-------|-----------|
| Idle | 0 | Horse is mostly still |
| Locomotion | 1 | Horse is moving |
| Jump | 2 | Jump in progress |
| Fall | 3 | Airborne, not jumping |
| Swim | 4 | In water |
| Fly | 6 | Flying mount |
| Neigh | 7 | Breaking ahead of wall |
| Death | 10 | Mount death |

### VMountAnimator.Update(float deltaTime) — CALLED EVERY FRAME

```csharp
public void Update(float deltaTime)
{
    UpdateMidairTimer(deltaTime);
    bool grounded = _midairTime <= 0.2f;
    _animator.SetBool(Grounded, grounded);
    _animator.SetBool(IsJumping, _mount.IsInJump());
    _animator.SetFloat(Forward, _mount.AnimatorParams.x);    // smoothed running velocity
    _animator.SetFloat(Horizontal, _mount.AnimatorParams.y);  // smoothed turning velocity
    // Then state transitions based on mount state...
    UpdateState(newState);
}
```

### VMount.ProcessUpdate(float deltaTime) — Update Loop

```csharp
private void ProcessUpdate(float deltaTime)
{
    UpdateAnimatorParams(deltaTime);    // smooths _animatorParams toward target
    HandleMovement(deltaTime);          // physics movement
    _animator.Update(deltaTime);        // calls VMountAnimator.Update
    UpdateSaddlePosition(deltaTime);    // adjusts saddle/hero position
    UpdateMountedHero(deltaTime);       // moves hero to mount position
    TiltMountToSlope(deltaTime);        // rotates mount to match terrain
    MakeMovementSound();                // noise system
}
```

### VMount.ProcessLateUpdate(float deltaTime) — LateUpdate Loop

```csharp
private void ProcessLateUpdate(float deltaTime)
{
    base.Target.ParentModel.SafelyMoveTo(_transform.position);  // sync model position
    UpdateWalkThroughCollider();
    if (MountedHero != null)
    {
        ClampMountedHeroRotation();     // limits hero rotation on mount
        CancelMountRotationOnHero();    // compensates for mount turning
    }
}
```

**IMPORTANT:** Update and LateUpdate are NOT standard Unity callbacks. They are registered via:
```csharp
base.Target.ParentModel.GetOrCreateTimeDependent()
    .WithUpdate(ProcessUpdate)
    .WithLateUpdate(ProcessLateUpdate)
    .WithTimeComponentsOf(base.gameObject);
```
This is the game's custom timing system (`Awaken.TG.Main.Timing.ARTime`).

---

## Animator Parameter Smoothing (THE JITTER SOURCE)

The `_animatorParams` are smoothed in `VMount.UpdateAnimatorParams()`:

```csharp
private void UpdateAnimatorParams(float deltaTime)
{
    float targetForward = RunningVelocity * 0.5f;
    _animatorParams.x = MoveTowards(_animatorParams.x, targetForward, 
        deltaTime * Data.horseVerticalAnimatorUpdateSpeed);   // default 10
    
    float speedFactor = lerp(1, 3, Remap(RunningVelocity, 5, 10, 0, 1));
    float targetTurning = TurningVelocity * 0.5f;
    _animatorParams.y = MoveTowards(_animatorParams.y, targetTurning,
        deltaTime * (accel ? Data.horseHorizontalAccelerationAnimatorUpdateSpeed   // default 5
                          : Data.horseHorizontalDecelerationAnimatorUpdateSpeed)   // default 3
        * speedFactor);
}
```

Then in `VMountAnimator.Update()`:
```csharp
_animator.SetFloat(Forward, _mount.AnimatorParams.x);
_animator.SetFloat(Horizontal, _mount.AnimatorParams.y);
```

The parameters are already smoothed before being sent to the Animator. The jitter likely comes from
the **Animator blend tree transitions** or from the **saddle position update** reading bone positions
that are evaluated mid-frame.

---

## Exact Harmony Hook Points

### 1. PRIMARY HOOK: VMount.ProcessUpdate (for bone smoothing setup)

**Target:** `Awaken.TG.Main.Fights.Mounts.VMount.ProcessUpdate`
- Signature: `private void ProcessUpdate(float deltaTime)`
- Type: Postfix (after animation is evaluated and saddle position updated)
- Purpose: Capture bone transforms after animation update, before rendering

### 2. PRIMARY HOOK: VMount.ProcessLateUpdate (for bone smoothing application)

**Target:** `Awaken.TG.Main.Fights.Mounts.VMount.ProcessLateUpdate`
- Signature: `private void ProcessLateUpdate(float deltaTime)`
- Type: Postfix
- Purpose: Apply smoothed bone transforms after all game logic

### 3. ALTERNATIVE HOOK: VMountAnimator.Update (if intercepting animator params)

**Target:** `Awaken.TG.Main.Fights.Mounts.VMountAnimator.Update`
- Signature: `public void Update(float deltaTime)`
- Type: Prefix or Postfix
- Purpose: Could intercept/override Animator parameter values

### 4. MOUNT CREATION HOOK: MountElement.Init (to attach our smoothing component)

**Target:** `Awaken.TG.Main.Fights.Mounts.MountElement.Init`
- Signature: `private void Init()`
- Type: Postfix
- Purpose: The `Init()` method calls `ParentModel.OnVisualLoaded()` which adds VMount component.
  We need to attach our smoothing MonoBehaviour to the same GameObject.
  **NOTE:** The visual is loaded asynchronously, so we must hook VMount.OnInitialize instead.

### 5. BETTER MOUNT CREATION HOOK: VMount.OnInitialize

**Target:** `Awaken.TG.Main.Fights.Mounts.VMount.OnInitialize`
- Signature: `protected override void OnInitialize()`
- Type: Postfix
- Purpose: At this point, all components are available. The Animator is found, VMountAnimator is
  created, and the mount is ready. We can:
  - Get `_animator` field from VMountAnimator (via reflection or Traverse)
  - Add our bone-smoothing MonoBehaviour
  - Get references to all bones in the Animator's skeleton

### 6. MOUNT/DISMOUNT HOOKS:

**Mount:** `Awaken.TG.Main.Fights.Mounts.VMount.ToggleMountState`
- Signature: `public void ToggleMountState(bool mounted)`
- Purpose: Know when player mounts/dismounts to enable/disable smoothing

**Dismount:** `Awaken.TG.Main.Fights.Mounts.MountElement.Dismount`
- Signature: `public void Dismount()`
- Purpose: Clean dismount detection

### 7. ANIMATION STATE HOOK: VMountAnimator.UpdateState

**Target:** `Awaken.TG.Main.Fights.Mounts.VMountAnimator.UpdateState`
- Signature: `public void UpdateState(VMountAnimator.State newState)`
- Purpose: Know when animation state changes (e.g., Idle → Locomotion → Jump)

---

## Mount Lifecycle

### Spawning
1. `MountSpawnerAttachment` exists in scene with template reference
2. `MountSpawner.SpawnMount()` instantiates mount Location from template
3. `MountElement.Init()` is called → registers `OnVisualLoaded` callback
4. When visual loads: `VMount` and `VMountEventsListener` are added as components
5. `VMount.OnInitialize()` runs:
   - Gets `MountComponents`, `CharacterController`, armor
   - Registers `ProcessUpdate` and `ProcessLateUpdate` with timing system
   - Creates `MountHeroSeeker` and `VMountAnimator`
   - `VMountAnimator` constructor finds `Animator` in children

### Mounting
1. Player interacts → `MountAction.OnStart()` → `MountElement.Mount(hero)`
2. `Hero.TrySetMovementType<MountedMovement>()` — switches hero movement system
3. Hero transform is parented to `VMount.MountingParent`
4. `VMount.ToggleMountState(true)` — enables mounted state
5. Player input is registered on VMount

### During Ride
- `VMount.ProcessUpdate()` every frame: movement, animation params, saddle position
- `VMount.ProcessLateUpdate()` every frame: position sync, hero rotation clamping
- `VMountAnimator.Update()` every frame: sets Animator parameters

### Dismounting
1. `MountElement.Dismount()` called (from input, death, cutscene, etc.)
2. Hero moves to dismount location
3. Hero returns to default movement system
4. Hero transform unparented from mount
5. `VMount.ToggleMountState(false)` — disables mounted state

### Death/Despawn
- `VMount.OnDisable()` → calls `Target.Dismount()`
- `VMount.OnDiscard()` → calls `Target.Dismount()`, unregisters Update/LateUpdate

---

## Key Fields for Harmony (Reflection/Traverse Targets)

### VMount fields:
```csharp
private VMountAnimator _animator;          // the animator wrapper
private MountComponents _components;        // serialized component refs
private Transform _transform;              // cached transform
private bool _mounted;                     // is hero mounted
private float _runningVelocity;            // current running speed
private float _turningVelocity;            // current turning speed
private Vector2 _animatorParams;           // smoothed animator parameters
private VHeroController _mountedHeroController;  // mounted hero controller
```

### VMountAnimator fields:
```csharp
private VMount _mount;                     // reference to VMount
private Animator _animator;                // THE Unity Animator component
```

### MountComponents fields (SerializeField):
```csharp
public Transform MountingParent;           // hero parent point (saddle)
public Transform DynamicSaddlePosition;    // bone-driven saddle position
public Collider InteractionCollider;
public Collider WalkThroughCollider;
public Transform AheadWallDetectionPoint;
public Vector3 InitialSaddleToSpineOffset;
```

---

## Recommended Modding Approach

### Strategy: LateUpdate Bone Transform Smoothing

1. **Hook `VMount.OnInitialize()`** (Postfix) — When a mount is created:
   - Get the `Animator` from `VMountAnimator._animator` (Traverse)
   - Find all bone `Transform`s in the Animator's skeleton
   - Add a custom `MonoBehaviour` component to the mount GameObject

2. **The custom MonoBehaviour** should:
   - In `LateUpdate()` (standard Unity, runs after all game LateUpdates):
     - Read current bone positions/rotations
     - Smooth them using exponential moving average or similar
     - Apply smoothed values
   - Keep a buffer of previous frame bone transforms
   - Use `Time.deltaTime` for framerate-independent smoothing

3. **Alternative: Hook `VMount.ProcessLateUpdate()`** (Postfix):
   - This runs in the game's timing system
   - Apply bone smoothing after the game's own LateUpdate logic
   - This is safer as it runs in the same timing context

4. **Saddle/Hero position smoothing**:
   - `UpdateSaddlePosition()` reads `DynamicSaddlePosition.position` which is a bone position
   - This is where jitter is most visible (hero bouncing on horse)
   - Could smooth `MountingParent.position` in LateUpdate

### Important Notes:
- The Animator is on a **child** of the mount root, not the root itself
- The mount uses `CharacterController.Move()` for physics, NOT Rigidbody
- The game's timing uses a custom system (`GetOrCreateTimeDependent`), not standard `Update()`
- `VMount` and `VMountAnimator` are in TG.Main.dll, so that's the assembly to reference

---

## Hero Animation on Mount (Animancer-based)

The hero's riding animation uses Animancer (NOT the standard Animator):
- `MountAttachment.mountedHeroOverridesRef` loads `ARHeroStateToAnimationMapping`
- This is applied to `ARHeroAnimancer.ApplyOverrides()` when perspective is TPP
- Hero states include `HeroStateType.HorseRidingMovement` (170) and `CustomHorseRidingMovement` (171)
- The hero animation is separate from mount animation — smoothing the mount bones should be sufficient

---

## Files Reference

All source files are decompiled to:
`~/projects/SmoothHorseAnimations/decompiled/TG.Main/Awaken.TG.Main.Fights.Mounts/`

DLLs for building the mod are in:
`~/projects/SmoothHorseAnimations/lib/`
- TG.Main.dll (8.7MB) — main game assembly, contains ALL mount code
- Assembly-CSharp.dll (33KB) — stub, not needed for mount mod
- UnityEngine.CoreModule.dll — Transform, GameObject, MonoBehaviour
- UnityEngine.AnimationModule.dll — Animator
- Animancer.dll — only for hero animation reference, NOT needed for mount smoothing
- 0Harmony.dll — BepInEx Harmony for patching

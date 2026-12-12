# Real-Time SIMD-Accelerated XPBD Soft-Body Engine

A high-performance, real-time 2D soft-body physics engine built in C# (.NET 8 SIMD) and integrated with Godot 4. Designed specifically for complex, deformable organic entities, this engine combines Extended Position-Based Dynamics (XPBD), hardware vectorization, Data-Oriented Architecture (Structure of Arrays), and thermal/electrical diffusion networks into a unified multi-threaded simulation.

---

## Performance & Empirical Benchmarks

Tested on an **AMD Ryzen 7 7800X3D** simulating **10,044 soft-body cells** across **81 active entities** (creatures and dynamic debris chunks) running **4 substeps per frame**:

```
=== SOFT-BODY PHYSICS (81 Creatures/Debris | 10,044 Cells | 4 Substeps/Frame) ===
  • Setup & Steering Forces     : ~0.53 ms
  • XPBD Radial Spring Solvers  : ~2.20 ms  (4 SIMD passes over ~30k+ springs)
  • Spatial Grid Inter-Collision: ~0.80 ms  (O(N) multi-threaded surface collisions)
  • SDF Environmental Forces    : ~0.70 ms  (Continuous distance/gradient queries)
  • SIMD Velocity Integration   : ~0.20 ms  (256-bit AVX2 vector prediction & derivation)
─────────────────────────────────────────────────────────────────────────────────
  TOTAL SUBSTEP PHYSICS TIME    : 3.59 ms – 4.20 ms / frame
=================================================================================
```

> **Key takeaway:** The entire multi-threaded physics pipeline (including 4 XPBD substeps, broadphase/narrowphase collisions, SDF walls, and vector integration for over 10,000 dynamic nodes) executes in **under 4.5 ms per frame**, consuming less than 27% of a standard 60 FPS frame budget.

---

## Technical Highlights

- **Data-Oriented Architecture (SoA)**: Complete departure from object-oriented node layouts for simulation data. Positions, velocities, health, temperature, and constraints reside in contiguous memory arrays for maximum cache locality and SIMD alignment.
- **Hardware Vectorization (.NET 8 SIMD)**: Core integration, velocity derivation, XPBD spring solvers, and angular hinge constraints are fully vectorized using 256-bit (`Vector256<float>`) and 128-bit (`Vector128<float>`) SIMD intrinsics.
- **Sub-Step XPBD Formulation**: Implements Extended Position-Based Dynamics with compliance ($\tilde{\alpha} = \frac{\alpha}{\Delta t^2}$) for time-step-independent stiffness, asymmetric impulse clamping (preventing explosive decompression), and relative spring-axis velocity damping.
- **Cluster-Based Shape Matching**: 2D Procrustes/Polar Decomposition shape matching operating over strided hex clusters with progressive non-linear stretch resistance.
- **Graph Topology & Structural Severance**: Real-time graph connectivity checks via multi-threaded flood fill. When structural cells perish, bodies automatically segment into independent physics entities (`DebrisChunks`) with zero memory reallocation.
- **Anisotropic SDF Wall Dynamics**: Smooth Signed Distance Field (SDF) continuous wall collisions featuring dynamic proximity cushioning, elastic restitution, and anisotropic fluid drag (dot-product projection comparing facing angle to velocity vector).
- **GPU MultiMesh Instancing**: Draw-call batching of thousands of deforming soft-body cells rendered via a single Godot `MultiMeshInstance2D` paired with custom GLSL shaders for dynamic visual feedback (damage, heat glows, electrical charges).

---

## Architectural Deep Dive

### Data-Oriented Engine Design (Structure of Arrays)

Traditional node-based soft-body implementations suffer from heavy cache missing due to pointer-chasing across individual `Node2D` or `RigidBody2D` instances. This engine decouples simulation state entirely into centralized **Structure of Arrays (SoA)** data stores:

```
┌────────────────────────────────────────────────────────────────────────┐
│                          CELL DATA STORE (SoA)                         │
├─────────────────┬─────────────────┬──────────────────┬─────────────────┤
│  Position[]     │  Velocity[]     │  InvMass[]       │  Temperature[]  │
│ [Vec2, Vec2...] │ [Vec2, Vec2...] │ [float, float..] │ [float, float..]│
└─────────────────┴─────────────────┴──────────────────┴─────────────────┘
```

- **`CellDataStore`**: Holds hot spatial, dynamic, and thermal properties in contiguous primitive arrays (`Span<float>`).
- **`SpringDataStore`**: Flattened index pairs (`CellAIndex`, `CellBIndex`) and scalar properties (`RestingLength`, `BaseStiffness`).
- **`ConstraintDataStore`**: Triplet indices (`CellA`, `CellB`, `CellC`) for angular hinge constraints.
- **`ClusterDataStore`**: Flattened offset/length indices mapping local rest positions for $O(1)$ shape-matching sweeps.

---

## Vectorized SIMD Physics Pipeline (`PhysicsSIMDKernels.cs`)

The physics simulation runs across multiple substeps (default: 4 substeps per physics frame) using multithreaded SIMD kernels.

```
                           PHYSICS SUBSTEP LOOP
 ┌──────────────────────────────────────────────────────────────────────┐
 │                                                                      │
 │  1. Integrate & Predict    ──►  AVX2 Parallel SIMD (Vector256)       │
 │  2. Solve XPBD Springs     ──►  4-Lane Vectorized SIMD (Vector128)   │
 │  3. Angular Constraints    ──►  Vectorized Hinge Constraints         │
 │  4. Shape Matching (SoA)   ──►  Cluster Procrustes Transformation    │
 │  5. Inter-Cell Collisions  ──►  Spatial Hash Broadphase              │
 │  6. SDF Environment Forces ──►  Continuous Distance Field Solver     │
 │  7. Derive Velocities      ──►  Position-Difference Division         │
 │  8. Axis Spring Damping    ──►  Relative Velocity Damping Pass       │
 │                                                                      │
 └──────────────────────────────────────────────────────────────────────┘
```

### 1. Vectorized Integration & Velocity Derivation

Position integration and velocity predictions process 4 cells (8 floats) simultaneously using 256-bit registers:

$$\mathbf{v}_{i} = (\mathbf{v}_{i} + \mathbf{a}_{i} \Delta t) \cdot \gamma_{\text{drag}}$$

$$\mathbf{x}_{i}^{\text{prev}} = \mathbf{x}_{i}, \quad \mathbf{x}_{i} = \mathbf{x}_{i} + \mathbf{v}_{i} \Delta t$$

Using `MemoryMarshal.Cast<Vector2, float>()`, arrays are reinterpreted as float spans without memory allocations:

```csharp
// Zero-allocation SIMD vectorization over contiguous memory spans
Vector256<float> vVel   = Vector256.LoadUnsafe(ref vel[idx]);
Vector256<float> vAccel = Vector256.LoadUnsafe(ref accel[idx]);
Vector256<float> vPos   = Vector256.LoadUnsafe(ref pos[idx]);

vVel = Vector256.Add(vVel, Vector256.Multiply(vAccel, vSubDelta));
vVel = Vector256.Multiply(vVel, vDamp);
vPos = Vector256.Add(vPos, Vector256.Multiply(vVel, vSubDelta));
```

### 2. Substep-Invariant XPBD Spring Solver

Spring constraints are solved using Extended Position-Based Dynamics with compliance:

$$\Delta \lambda = \frac{-C(\mathbf{x})}{w_1 + w_2 + \frac{\alpha}{\Delta t^2}}$$

To maintain numerical stability under severe crushing or high-velocity swimming forces, impulses are clamped asymmetrically:

```csharp
// Vectorized XPBD Delta Lambda Calculation with Asymmetric Impulse Clamping
Vector128<float> vConstraintC  = Vector128.Subtract(vLength, vRestLen);
Vector128<float> vCompliance   = Vector128.Divide(Vector128.Create(1.0f), vEffStiff);
Vector128<float> vAlphaTilde   = Vector128.Divide(vCompliance, vDt2);

Vector128<float> vDeltaLambda  = Vector128.Divide(
    Vector128.Negate(vConstraintC), 
    Vector128.Add(vWSum, vAlphaTilde)
);

// Clamp: Compression (+500) prevents explosions; Tension (-3000) allows smooth tail pulls
vDeltaLambda = Vector128.Min(Vector128.Max(vDeltaLambda, vMinImpulse), vMaxImpulse);
```

### 3. Spring-Axis Relative Velocity Damping

Standard global velocity damping restricts creature swimming speeds. This engine isolates damping strictly to relative motion along individual spring axes:

$$\mathbf{v}_{\text{rel}} = \mathbf{v}_A - \mathbf{v}_B, \quad v_{\text{norm}} = \mathbf{v}_{\text{rel}} \cdot \hat{\mathbf{n}}$$

$$\mathbf{J}_{\text{damp}} = \frac{v_{\text{norm}} \cdot \beta}{w_A + w_B} \hat{\mathbf{n}}$$

This eliminates high-frequency internal recoil oscillations without sacrificing forward swimming momentum.

---

## Environmental Interaction & Anisotropic Drag (`CreatureForceManager.cs`)

Environment collisions rely on continuous spatial queries against a Signed Distance Field (SDF).

```
                            SDF COLLISION & DRAG SOLVER
  
            Cave Wall Boundary (SDF = 0)
   ~~~~~~~~/~~~~~~~~~~~~~~~~────────────────────────────────────────
          /   ▲
         /    │ SDF Gradient Normal n
        /     │ 
       /   ┌──┴──┐
      /    │ Cell│ ◄─── Proximity Cushion (2.5x Radius)
     /     └──┬──┘
    /         │ Contact Normal Force + Dynamic Bounce
   /          ▼
  /     Anisotropic Drag Decomposition:
 /      • Dot product between Cell Facing & Velocity vector
/       • Perpendicular Drag  (high resistance) vs. Parallel Drag (low resistance)
```

1. **Proximity Cushioning**: Pre-contact force deceleration active within a $2.5\times$ radius threshold.
2. **Elastic Restitution**: Calculates normal velocity reflection upon contact:
   $$\mathbf{v}_{\text{reflect}} = -\mathbf{n} \cdot (1 + e) (\mathbf{v} \cdot \mathbf{n})$$
3. **Anisotropic Hydrodynamic Drag**: Computes the dot product between cell orientation and velocity vector, applying distinct drag coefficients for parallel vs. perpendicular motion:
   $$C_{\text{drag}} = C_{\text{perp}} \cdot \sqrt{1 - (\mathbf{u} \cdot \mathbf{v})^2} + C_{\text{para}} \cdot |\mathbf{u} \cdot \mathbf{v}|$$

---

## Biological Systems & Physical Networks (`CreatureSystemsManager.cs`)

Beyond pure mechanics, soft-body entities simulate thermal, electrical, and biomass conduction across their underlying spring topology graph:

- **Graph Conduction**: Differential transport equations solved over spring links:
  $$I_{\text{heat}} = \frac{T_A - T_B}{R_{\text{heat}, A} + R_{\text{heat}, B}}$$
- **Radiated Thermal AoE**: Active `HeatPump` cells project a dynamic spatial heat field affecting nearby entities, taking team interactions into account.
- **Dynamic Fragmentation (Severance)**: When cells perish from overheating, mechanical impact, or damage, a flood-fill connectivity check isolates graph islands. Severed segments are seamlessly swapped out into dynamic `DebrisChunk` instances without disrupting main body memory indices.
- **Blueprint Regrowth**: Creatures retain a hex-grid blueprint structure, allowing lost cells to regrow dynamically over time when out of combat.

---

## Rendering Pipeline

```
  ┌───────────────────┐      MemoryMarshal Cast      ┌──────────────────────┐
  │ CellDataStore     │ ───────────────────────────► │ _multimeshBuffer[]   │
  │ (Positions, Color)│   (Zero-Copy Direct Cast)    │ (Packed 12-Float Transform)
  └───────────────────┘                              └──────────┬───────────┘
                                                                │
                                                    RenderingServer.MultimeshSetBuffer
                                                                │
                                                                ▼
                                                     Godot MultiMeshInstance2D
                                                     (Single Draw-Call Shader)
```

Visual representation bypasses standard Godot node transforms entirely:
- **Zero-Allocation Buffer Transfers**: Cell positions, diameters, health colors, temperature glows, and electrical charges are packed directly into a flat `float[]` buffer.
- **Single Draw-Call Instancing**: Hundreds of deforming cells per creature are drawn in a single draw call via `MultiMeshInstance2D`.
- **Custom CanvasItem Shader**: Custom GLSL fragment shader handles smooth edge anti-aliasing, internal lighting masks, dynamic heat-to-color mapping, and electrical voltage highlights.

---

## Project Structure

```
├── Core/
│   ├── CellDataStore.cs        # SoA storage for cell positions, physics, & thermal state
│   ├── SpringDataStore.cs      # SoA storage for XPBD radial springs
│   ├── ConstraintDataStore.cs  # SoA storage for angular hinge constraints
│   ├── ClusterDataStore.cs     # SoA storage for shape-matching clusters
│   ├── SpatialGrid.cs          # Fast spatial hashing broadphase for inter-body collisions
│   ├── HexGrid.cs              # Axial-to-world coordinate transformations
│   └── MemoryMarshalExtensions.cs # Zero-copy memory reinterpret casting utilities
│
├── Creatures/
│   ├── Creature.cs             # Soft-body entity container, input processing, & rendering
│   ├── CreatureBuilder.cs      # Hexagonal blueprint generator & topology binder
│   ├── CreatureSystemsManager.cs # Multi-layer conduction networks & thermal AoE
│   └── Physics/
│       ├── CreaturePhysicsManager.cs # Substep orchestrator, profiler, & execution loop
│       ├── PhysicsSIMDKernels.cs     # Vectorized (.NET SIMD) physics kernels
│       └── CreatureForceManager.cs   # SDF wall collision solver & fluid drag

├── CreatureEditor/
│   ├── EditorRoot.cs           # Editor scene controller
│   ├── DrawingCanvas.cs        # Blueprint drawing surface
│   └── BlueprintController.cs  # Hex blueprint construction & validation
│
├── UI/
│   ├── MainMenu.cs             # Main menu scene controller
│   └── CreatureDataBus.cs      # Autoload: blueprint save/load & scene handoff
│
└── World/
    ├── SpaceWorld.cs           # Root world node
    ├── WorldGridManager.cs     # Hex grid management
    ├── WorldGridData.cs        # Grid data containers
    └── WorldSDFData.cs         # SDF wall data for environmental collision
```

---

## License

Released under the [MIT License](LICENSE). The engine has no third-party runtime dependencies — only the Godot .NET SDK.

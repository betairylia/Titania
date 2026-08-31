# Titania (Prologue)

**Titania** is an in-development open-world voxel exploration game.

This repository currently features an early prototype and creative mode playground, acting as an integration testbed and technical showcase for the [Caelix](https://github.com/betairylia/Caelix) voxel engine.

## Prerequisites

- **Unity**: `6000.5.6f1` (Unity 6) or compatible version
- **Render Pipeline**: Universal Render Pipeline (URP)
- **Local Packages**: Cloned repositories of the Caelix package family

## Setup & Installation

### 1. Workspace Layout
Caelix is decoupled into modular packages, and the current project expects local package dependencies. A recommended workspace layout looks like:

```text
workspace/
├── Titania/
├── Caelix-family/
│   ├── Caelix/
│   ├── Caelix-Core/
│   ├── Caelix-physics/
└── └── com.jiaozi158.unity-physically-based-sky-urp/  # <-- This does not belongs to Caelix;
                                                             Only used for sky rendering
```

### 2. Configure Package References
If your local directory layout differs, update `Packages/manifest.json` to point `file:` references to your actual local clone paths:

```json
{
  "dependencies": {
    "ink.irylia.caelix": "file:../../Caelix-family/Caelix",
    "ink.irylia.caelix.core": "file:../../Caelix-family/Caelix-Core",
    "ink.irylia.caelix.physics": "file:../../Caelix-family/Caelix-physics",
    "com.jiaozi158.unity-physically-based-sky-urp": "file:../../Caelix-family/com.jiaozi158.unity-physically-based-sky-urp"
  }
}
```

### 3. Open the Project
1. Open the project in **Unity Hub** using **Unity 6 (6000.5+)**.
2. Let Unity resolve package dependencies and compile shaders.
3. Open `Assets/Caelix/Scenes/SampleScene.unity` and enter Play Mode.

---

## Related Repositories

- [Caelix-Core](https://github.com/betairylia/Caelix-Core) — Basic voxel data layouts + I/O.
- [Caelix-physics](https://github.com/betairylia/Caelix-physics) — Voxel fork of Unity Physics.
- [Caelix](https://github.com/betairylia/Caelix) — Custom voxel rendering & physics engine backend.
- [UnityPhysicallyBasedSkyURP (fork)](https://github.com/betairylia/UnityPhysicallyBasedSkyURP) — URP atmospheric scattering with distant planets.

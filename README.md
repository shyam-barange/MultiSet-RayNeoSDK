# MultiSet Wearable SDK — RayNeo X3 Pro

A Unity sample app that runs **MultiSet VPS** (Visual Positioning System) on the **RayNeo X3 Pro** AR glasses, world-locking content against a pre-built map and tracking scanned 3D objects.

The X3 Pro has no ARFoundation (`ARCameraManager` / `ARSession` do not exist on this device), so this project sources camera frames and the 6DoF head pose from the **RayNeo OpenXR ARDK** instead, and feeds them into the glasses-agnostic MultiSet SDK.

---

## Table of contents

1. [How it works](#how-it-works)
2. [Requirements](#requirements)
3. [Step 1 — Authentication (clientId / clientSecret)](#step-1--authentication-clientid--clientsecret)
4. [Step 2 — Set your Map Code / Object Codes](#step-2--set-your-map-code--object-codes)
5. [Step 3 — Match the query-image orientation to your map](#step-3--match-the-query-image-orientation-to-your-map)
6. [Scenes](#scenes)
   - [Entry](#entry-scene)
   - [Localization](#localization-scene)
   - [ObjectTracking](#objecttracking-scene)
7. [Build & run](#build--run)
8. [Testing in the Editor without glasses](#testing-in-the-editor-without-glasses)
9. [Troubleshooting](#troubleshooting)

---

## How it works

The SDK is split in two, so that porting to another headset never means touching MultiSet code:

| Layer | Lives in | Responsibility |
|---|---|---|
| **Device drivers** | `RayNeoLocalizationDriver`, `RayNeoObjectTrackingDriver`, `FrameCaptureManager` (app source) | Everything RayNeo-specific: opening the RGB camera, reading the SLAM head pose, deriving camera intrinsics. |
| **MultiSet SDK** | `MultiSetWearableSDK.dll` (`WearableLocalizationManager`, `WearableObjectTrackingManager`) | Everything device-agnostic: authentication, the VPS query, the pose math, placing content. |

The contract between them is one call. A driver assembles a frame + intrinsics + camera pose and hands it over:

```
FrameCaptureManager  ──(JPEG + width/height)──▶  RayNeoLocalizationDriver
                                                        │
                                     builds LocalizationInput { frameJpeg,
                                                                intrinsics,
                                                                cameraPose }
                                                        ▼
                                          WearableLocalizationManager
                                             .RequestLocalization(input)
                                                        │
                                            POST /v1/vps/map/query-form
                                                        ▼
                                       on poseFound → positions "Map Space"
```

Once VPS returns a pose, the manager places the **`Map Space`** (or **`ObjectSpace`**) GameObject in the world. Anything you parent under it is now world-locked to the real environment.

**To port this to different glasses, you replace only the two `RayNeo*Driver` files.** The DLL never changes.

---

## Requirements

- **Unity 2022.3.62f1**
- **RayNeo OpenXR Unity ARDK 1.1.2** — a *local* package. `Packages/manifest.json` points at an absolute path:
  ```json
  "com.unity.xr.rayneo.openxr": "file:/Users/<you>/Downloads/RayNeo/RayNeo OpenXR Unity ARDK"
  ```
  **On a new machine you must update this path**, or the project will not compile.
- A **MultiSet developer account** → https://developer.multiset.ai
- Android build target: **ARM64**, minSdk/targetSdk **30**. Launcher activity is `com.rayneo.openxradapter.UnityOpenXrActivity` (RayNeo's, not Unity's default).

---

## Step 1 — Authentication (clientId / clientSecret)

Nothing will localize until the SDK authenticates. Credentials live in a single ScriptableObject.

1. **Get your credentials.** Sign in to the [MultiSet developer console](https://developer.multiset.ai) and create an SDK client. You'll be given a **Client ID** and a **Client Secret**.

2. **Open the config asset:**
   ```
   Assets/Multiset/Resources/MultiSetConfig.asset
   ```
   > It **must** stay inside a `Resources/` folder — it's loaded at runtime via `Resources.Load<MultiSetConfig>("MultiSetConfig")`. Moving it out breaks authentication.

3. **Fill in the fields** in the Inspector:

   | Field | Value |
   |---|---|
   | `Base URL` | `https://api.multiset.ai` (leave as-is unless MultiSet tells you otherwise) |
   | `Client Id` | paste from the console |
   | `Client Secret` | paste from the console |

4. **Verify before you build.** The config's custom Inspector has a **Verify Credentials** button. Click it — it calls the auth endpoint and reports success or failure right in the Inspector. Do this now; it turns a confusing on-device failure into a two-second Editor check.

### What happens at runtime

`MultisetSdkManager` (in the `MultisetSdkManager` prefab, present in every feature scene) authenticates against `/v1/m2m/token` on scene load, then broadcasts the result on the `"AuthCallBack"` event. The feature managers subscribe to it and gate every request on success, showing their `loader` object until the callback lands.

Two things worth knowing:

- **Leave `runtimeAuthentication` OFF** on the `MultisetSdkManager` prefab (it ships as `false`). It's the flag that says "the app will authenticate itself later." Turning it on means nobody authenticates, and the loader spins forever.
- **A successful auth can still 403 on queries.** Auth succeeding only proves the credentials are *valid* — not that they belong to the account that owns the map. A 403 on a VPS query means the map/object belongs to a different account than the `clientId` you pasted.

---

## Step 2 — Set your Map Code / Object Codes

A **Map Code** identifies a map you built and uploaded in the MultiSet console. An **Object Code** identifies a scanned object. They're set per-scene, on the manager component.

### Localization → Map Code

1. Open `Assets/Multiset/Scenes/Localization/Localization.unity`.
2. Select the **MapLocalizationManager** GameObject.
3. On the **Wearable Localization Manager** component, paste your map's code into **`Map Code`**.

### ObjectTracking → Object Codes

1. Open `Assets/Multiset/Scenes/ObjectTracking/ObjectTracking.unity`.
2. Select the **ObjectTrackingManager** GameObject.
3. On the **Wearable Object Tracking Manager** component, fill in the **`Object Codes`** array — **up to 10** codes. Every code you list is queried in one request; the first match wins.

Leave a code empty and the manager will log a missing-code error and refuse to send the request.

---

## Step 3 — Match the query-image orientation to your map

**This is the single most common cause of `poseFound: false`.** Read it before you touch anything else.

VPS matches your live camera frame against the images the map was built from. If the frame you send is rotated differently than the map's build orientation, matching fails — even with perfect credentials and perfect intrinsics.

On **`FrameCaptureManager`** (inside the `MapLocalizationManager` / `ObjectTrackingManager` prefabs):

| Field | Meaning |
|---|---|
| `Localization Rotate` | Rotation applied to the frame **sent to VPS**. **Per-map — this is the one you tune.** |
| `Localization Mirror` | The raw X3 Pro sensor frame is mirrored. Leave **ON** to send an un-mirrored image — VPS will not match a mirrored frame. |

Both scenes ship with `Localization Rotate = 270`, which produces a **720×960 portrait** query frame — correct for a **portrait-built map**.

- Map built in **portrait** → `270`
- Map built in **landscape** → `0`

A landscape frame against a portrait map fails to match no matter what else you fix. If a new map won't localize, **check its build orientation and set `Localization Rotate` first** — before adjusting camera intrinsics.

To see exactly what's being sent, tick **`Save Localization Frame To Disk`**. It writes the precise `query_*.jpg` that went to the server; pull it and confirm its dimensions match the orientation you expect. Turn it back off for production — it costs a synchronous file write on every capture.

---

## Scenes

Three scenes, each self-contained. **Each feature gets its own scene on purpose:** the SDK's event bus only reliably supports one `"AuthCallBack"` listener, so putting two feature managers in one scene breaks authentication silently.

Build order (`File → Build Settings`):

```
0  Assets/Multiset/Scenes/Dashboard/Entry.unity
1  Assets/Multiset/Scenes/Localization/Localization.unity
2  Assets/Multiset/Scenes/ObjectTracking/ObjectTracking.unity
```

### A note on input: there is no pointer

The UI Canvas is parented under the head camera, so it travels with your gaze and **a LaserBeam / EventSystem raycast cannot reliably hit its buttons.** All interaction is therefore driven by the **temple touchpad**.

Two gestures are claimed by the system and must never be rebound: **long press** opens the system toolbar. Everything below is built on single tap, double tap and swipes.

---

### Entry scene

`Assets/Multiset/Scenes/Dashboard/Entry.unity` — the launcher menu.

A head-locked vertical list of buttons: **Localization**, **Navigation**, **ObjectTracking**, **Exit**. Driven by **`GridMenuTouchNavigator`**, which layers a touch-driven focus highlight over the buttons:

| Gesture | Action |
|---|---|
| **Swipe up** | move focus to the previous button |
| **Swipe down** | move focus to the next button |
| **Single tap** | activate the focused button |

Focus clamps at the top and bottom (no wrap-around). Left/right swipes are ignored. Buttons call `SampleSceneCtrl.OnBtnClick(sceneName)` to load the scene, and `CloseApp()` to quit.

---

### Localization scene

`Assets/Multiset/Scenes/Localization/Localization.unity` — the core VPS demo: world-lock content to a pre-built map.

**Setup:** paste your **Map Code** onto `WearableLocalizationManager` (see [Step 2](#step-2--set-your-map-code--object-codes)), and confirm `Localization Rotate` matches the map's build orientation (see [Step 3](#step-3--match-the-query-image-orientation-to-your-map)).

**Controls** — owned by **`SceneTouchRouter`**:

| Gesture | Action |
|---|---|
| **Single tap** | capture a frame and run the VPS query |
| **Double tap** | return to the Entry scene |

**What happens on a tap:**

1. `FrameCaptureManager` grabs the live RGB frame and encodes the VPS query JPEG.
2. `RayNeoLocalizationDriver` attaches the FOV-derived intrinsics and the current SLAM head pose.
3. `WearableLocalizationManager` POSTs the query and, on `poseFound`, positions **Map Space**.
4. **Map Space** becomes active and everything parented under it is now world-locked.

**Author your content as children of the `Map Space` GameObject.** It starts inactive and is revealed only after the first successful localization.

> **You must walk a few steps before your first capture.** The X3 Pro's SLAM (`FFVINS`) is visual-*inertial*: it only leaves `INITIALIZING` after **translational motion**. Standing still or turning your head is not enough. Capturing before it initializes gives you an uninitialized drift pose, and your content lands in the wrong place — *even though VPS reported high confidence*. The manager gates on this by default (`Require Slam Tracking Success`) and will toast "Move around to start tracking".

To also render the map's mesh, use the **MapMeshDownloader** component — it fetches the map's GLB in the Editor so you can see the space you're localizing against.

---

### ObjectTracking scene

`Assets/Multiset/Scenes/ObjectTracking/ObjectTracking.unity` — recognize and track scanned 3D objects.

**Setup:** fill in the **Object Codes** array on `WearableObjectTrackingManager` (up to 10; see [Step 2](#step-2--set-your-map-code--object-codes)).

**Controls** are identical to the Localization scene (`SceneTouchRouter`):

| Gesture | Action |
|---|---|
| **Single tap** | capture a frame and run the object query |
| **Double tap** | return to the Entry scene |

**What happens on a tap:** same pipeline as Localization, but the request goes to `/v1/vps/object/query` with your list of object codes. For each object found above the confidence threshold, the manager creates (or reuses) a child container under the **`ObjectSpace`** GameObject, keyed by object code, and places it at the detected pose.

`ObjectMeshHandler` then downloads each tracked object's GLB, loads it, parents it under that object's container, and swaps its materials to the outline/occlusion shader. Meshes stay hidden until that specific object is actually tracked.

Two knobs worth knowing:

| Field | Meaning |
|---|---|
| `Confidence Check` / `Confidence Threshold` | Reject low-confidence matches. Default threshold `0.3`. |
| `Object Codes` | Up to 10. All are queried in a single request. |

> The same orientation rule from [Step 3](#step-3--match-the-query-image-orientation-to-your-map) applies: **`Localization Rotate` must match how the object was scanned.**

To pull an object's mesh into the Editor, use the **ObjectMeshDownloader** component's **Download Mesh** button.

---

## Build & run

1. Set credentials ([Step 1](#step-1--authentication-clientid--clientsecret)) and your map/object codes ([Step 2](#step-2--set-your-map-code--object-codes)).
2. `File → Build Settings → Android → Build`.

---

## License

The MultiSet SDK source under `Assets/Multiset/MultiSetSDK/` is covered by the **MultiSet License** and carries a redistribution notice — treat it as read-only. See [www.multiset.ai](https://www.multiset.ai) for license details.

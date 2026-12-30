# My Custom Base (MCB) by Enzo

## 1.15.15 — 2026-12-30

- **MCB measures and reports nothing before you answer its card.** The test of your download speed (25 MB, up to 125 MB on a fast line)
  and the sharing of its timings started by themselves; both now wait for "Got it", and the card says so. "Turn off" turns them off
  too. Their own switches are in Preferences > MCB > Downloads.
- Unity reloads scripts faster with MCB installed, and large model files are checked faster.
- MCB's own tests no longer install with it.
- Needs Orbiters Toolkit 0.5.43.

## 1.15.14 — 2026-12-28

- **Ears, hair, cheeks and whiskers keep following the face tracking on Rexouium 1.7.** Rexouium 1.7 hangs them on "HeadGRP", which
  its face tracking moves; Ultirex V5, made on Rexouium 1.6, has them on the head, and MCB moved them there. A bone your avatar holds
  through a helper bone the version doesn't know now stays on it, in the version's pose, and the version's own animations follow it
  there. To get it on an avatar that already has the version: go back to the base, then install the version again.
- **A version's modes work on those bones too.** Ultirex V5's dog ears did nothing on Rexouium 1.7, without a word; they now give the
  ears V5's exact shape, and switching them off gives yours back.
- **Installing a version with its own meshes freezes Unity much less** (Ultirex V5 on Rexouium 1.7: 10 s before, 4 s now). The avatar
  comes out the same.
- **MCB opens faster on an avatar.** It checks the packages it needs in the background, and the gallery's pictures come in one after
  the other instead of freezing Unity.
- Needs Orbiters Toolkit 0.5.39.

## 1.15.13 — 2026-12-28

- A sign-in that has ended is no longer reported to Orbiters as a problem; MCB still asks you to sign in again.

## 1.15.12 — 2026-12-27

- **Selecting an avatar no longer counts as editing it.** Each click wrote the version's source files to the avatar again,
  even when nothing had changed: the scene became unsaved, an Undo step was added, and every other tool refreshed.
- Inspector tabs hidden behind another tab no longer load MCB until you look at them.
- Needs Orbiters Toolkit 0.5.37.

## 1.15.11 — 2026-12-27

- **Toes no longer flip when they curl.** Ultirex V5 brings toe animations written for Rexouium 1.6, whose toes are rolled 180° from Rexouium 1.7's: on a 1.7, curling the toes turned them upside down. The build now turns a version's own animations to the avatar's bones when the version was made on another original. Upload the avatar again to get it.
- **Creators: flex shapes missing from Dynamic normals are added when the version is built.** A flex or muscle blendshape the version's own animations move, which turns the shading of large areas it does not move (a flex later split in left and right halves), gets its normals recalculated with the chosen ones. Versions already published need to be built and published again.

## 1.15.10 — 2026-12-24

- When the base's original model is missing from the project, or no version exists for it, MCB says so in its window as before and no longer sends it as an error report.

## 1.15.9 — 2026-12-23

- The **Dev Environment** switch in Advanced Settings says that it is for development only: the tools then talk to a server on your computer instead of Orbiters.
- A creator whose profile picture is gone no longer puts a warning in the Console: the picture is left out, as before.
- Diagnostics are sent from Warning up. Needs Orbiters Toolkit 0.5.31.

## 1.15.8 — 2026-12-22

- MCB compiles again with VRChat SDK 3.7.0, its oldest supported one (two VRC constraint sources gave their offsets only from 3.7.x on).
- **Clothing and props keep their toggles in uploads optimized by My Avatar.** The version's build step ran before VRCFury and the build never took in the FX VRCFury made after it, so My Avatar's Big optimization renamed the objects without the toggles (everything toggled on in game stayed hidden). Needs Orbiters Toolkit 0.5.29, which takes in controllers added after the build's copies were made.
- **Face tracking comes back after migrating an older release.** When migrating a release made before MCB (Ultinova V1) takes its face tracking out with the rest of its setup, installing a version then shows the same "Face tracking" warning as a setup made for another body: it says the face tracking came out with the release's setup and offers **Set up face tracking**, which adds VRChat face tracking made for this body through My Avatar in one Undo step; it uses none of the avatar's parameter memory. Without My Avatar, the warning says to install it. Going back to the original base clears it.
- **An avatar keeps its asset when several originals share a version.** With Novabeast V1.0 and V1.2 both imported, an avatar that installed Ultinova from V1.2 no longer loses Ultinova in the gallery: an installed version's meshes stand for the original they were installed on, not the first original that built them.
- The legacy release notice no longer says installing migrates automatically when the gallery can't offer a version yet: it asks to migrate first.

## 1.15.7 — 2026-12-17

- **Lip sync and blinking keep working on the new body.** When a version's face names its visemes differently (Rexouium 1.7's `Viseme_AA`, Ultirex V5's `AA_V_AA`), installing it points the avatar's visemes, jaw flap and eyelids at the version's own shapes, so VRCFury's Blendshape Optimizer no longer removes them. Going back restores the avatar's own exactly; Undo and Redo do too.
- **Face tracking made for the previous body is fixed in one click.** The warning names the old face tracking object and the body ("70 of the 79 face shapes it moves aren't on Ultirex", the same numbers My Avatar's card shows, from one shared check), with the missing shapes in its tooltip. **Replace face tracking** swaps in VRChat face tracking made for this body through My Avatar, in one Undo step; the old one stays in the scene, left out of uploads. A short confirmation then says what to do next, with **Undo**, **Open in My Avatar** and VRChat's face tracking guide. When something needs your say first (a download, a review, an old setup carrying something else), My Avatar's face tracking card opens instead and asks. Without My Avatar, the warning says to install it. Nothing is replaced on its own at install.
- The warning is read from the avatar as it is: it shows again whenever MCB's window opens (after Unity restarts too) while the face tracking still doesn't fit, goes away by itself once it does, and comes back with Undo. My Avatar's own legacy template (renamed to the body's shapes at upload) never raises it.
- The note about other animations is calmer: an info note naming the controllers that move the shapes (belly, gestures, cheek squish), with the shapes themselves in its tooltip.
- Warnings name the asset ("Ultinova"), never the version's title.
- The face tracking warning only appears for real face tracking (what brings the tracked values to the avatar, the same definition My Avatar uses). Controllers that only read whether tracking is on or react to it (Novabeast's FX, Druffle's gestures and blinking) go to the calm note.
- When face tracking is merged into the avatar's own FX, only shapes moved by layers that read tracked values count as face tracking; the avatar's other lost shapes (Ultinova's smile and fur toggles, Rexouium 1.6's correctives) go to the calm note, and the warning stays away when no face tracking shape is lost.
- The same warning said again while it is hidden shows again.
- ReFit no longer lists meshes left out of uploads (a replaced face tracking's debug display) as clothing, and its list follows a replace, Undo and Redo without reopening MCB.
- Visemes and the jaw flap follow when lip sync uses them; a name not in use stays exactly as it is (no visemes stay no visemes). Eyelids always keep their shape, so an index never ends up on another shape. What an install changed always comes back on going back, even after lip sync or eye look were switched meanwhile, and a field set by hand on the version stays yours. A shape is always found from the avatar's own name, so a version that lacked it in between no longer leaves it empty.
- On an avatar that is a prefab instance, these changes are kept as its overrides: saving and reopening the scene no longer undoes them.
- Warnings (including the face tracking one and its button) also show while a saved version is applied offline. The face tracking card checks itself a moment after a change to its avatar only (a few milliseconds, not on every edit in the scene), comes back if the old setup does (Remove, Undo), and goes for good on OK or with the next version.
- Another avatar placed under the avatar is no longer counted as part of it.

## 1.15.6 — 2026-12-16

- MCB now validates the avatar's `mcb logic` root at apply time, in the Inspector, and before build. When `mcb logic` or required mode targets are missing, MCB offers a targeted **Restore MCB logic** action that restores missing objects from the installed version while keeping your other edits.
- When `mcb logic` has been renamed or duplicated, MCB names the affected mode and leaves the avatar untouched instead of overwriting or guessing, and disabled mode options no longer block builds when their targets are absent.

## 1.15.5 — 2026-12-14

- Installing a version with several meshes (Ultirex V5's feathers) no longer warns about objects that are not bones.

## 1.15.4 — 2026-12-13

- **A version whose skeleton adds or moves bones installs again** when the outfit links to one of those bones: MCB
  checks the rig against what the version brings.
- **Builds no longer upload a wrong mode value.** The modes' blendshape weights are set again just before VRCFury's
  Blendshape Optimizer, so a shape it bakes keeps the mode's value. If another tool bakes a mode's shape at a value MCB
  cannot vouch for, or removes an object the modes turn on, the build stops and says which one and what to do.
- Links on objects left out of uploads (EditorOnly) no longer block an install.
- Custom veins: if a material cannot be unlocked, the switch stays on and nothing on the other materials changes; it is
  saved as off only once the veins are gone.
- A base model imported after MCB looked for it is found without restarting Unity.
- If Unity stops while MCB measures a base, the temporary model copies are removed at the next start, and the step
  that stopped Unity is not tried again.
- An install stopped because the avatar lacks a bone is no longer sent as an error report.

## 1.15.3 — 2026-12-12

- **Fixed: building a version of a very large custom base made Unity crash.** Measuring the base stats of a body with a
  lot of blendshape data (Ultirex V5.1: about 130,000 vertices and 500 blendshapes) stopped Unity while it measured the
  download size. The download size of such a base is now left out, with a line in MCB's window saying why, and the build
  and upload go on. The blendshape, triangle, material and mesh memory figures are still measured and sent, and the asset
  page simply shows no download size.
- If Unity ever stops while MCB measures a base, MCB does not measure those meshes again: the next build goes through
  without a download size.

## 1.15.2 — 2026-12-12

- **Custom veins switch off everywhere.** Switching custom veins off now takes them off every material of the body
  (bodies with several materials, such as Rexouium, kept them on some), and each material keeps its own normal map and
  any feature you switched on since the install.
- **Custom veins show on Poiyomi Toon 8 and 9.** On a locked material (Poiyomi's Lock In), where veins can't show, MCB
  says so and offers **Unlock and re-apply**.
- **Your avatar's rig is checked before an install and before each build.** When the version's logic follows bones
  your rig doesn't have (a rig not set to Humanoid, a renamed bone), MCB says what to change instead of stopping with
  VRCFury's error. Rigs VRCFury handles on its own, such as one without a Chest bone, still build.
- **Objects left by UltiPaw next to MCB's own** no longer stop VRCFury's build: they are left out of builds, and MCB's
  window has a card to remove them (inside the avatar's prefab, they are switched off and left out instead).
- **A base model moved to another folder is found again** by its name and content. When it is really missing, MCB says
  so once, with how to get it back, instead of at every refresh.
- After installing another version, warnings about the previous version's body no longer stay in the window.
- Fixed: setting sliders to their default values when fewer values were saved than sliders, the armature debug view's
  material, warnings about the body renderer at every install, and an error when no base model was found.

## 1.15.1 — 2026-12-12

- **Your face tracking after installing a version.** When the version's body does not have the blendshapes your face
  tracking moves (Ultirex V5 is made on Rexouium 1.6: a Rexouium 1.7 face tracking prefab moves shapes it does not
  have), MCB says so right after the install, in its Warnings panel: how many, which ones, and what to do (set face
  tracking up again for the new body, for example with My Avatar's Face tracking card, or go back to the original base).
  Other animations of yours that move shapes the new body lacks are listed apart.
- **Fixed: "Preprocess Callback Failed … VersionCustomizationLockHook" when building.** A blendshape optimizer that runs
  before MCB (VRCFury's Blendshape Optimizer, included in Rexouium 1.7's scenes) baked a mode's blendshape into the
  mesh, and the build stopped with no explanation. The build now goes on. You only get a message when the result
  differs from the mode you picked, and it says what to do. An object or mesh another tool removed no longer stops
  the build either.
- **Fixed: "Spine hierarchy incorrect" after installing a version on an avatar with another skeleton.** Ultirex V5
  carries its neck and shoulders on an upper chest bone that Rexouium 1.7's humanoid does not map, and VRChat refused
  the avatar at Build & Test. MCB now maps that bone as the upper chest.
- **When MCB has to stop a build, it says why.** A window names the step, the cause, that nothing was uploaded, and
  what to do; the same text goes to Orbiters' error reports.

## 1.15.0 — 2026-12-10

- **Base stats: what your custom base costs compared with the original.** When you build a version, MCB measures the
  original base and yours the same way: download size, mesh memory, triangles, blendshapes and bones. The result
  page shows the figures before you upload, and the version's page on Orbiters shows them to buyers. Only the base
  meshes are measured: textures, materials, clothing and accessories on your avatar never count.
- **The comparison is fair whatever your import settings.** The original is measured with mesh compression off and
  Read/Write on, so a local setting on the original FBX cannot make your base look lighter or heavier than it is.
- **Submit base stats** adds the figures to a version you published before, without changing anything else in it.
  It is refused, with the reason in plain words, if the version changed on Orbiters since your build.
- **Never a partial or wrong figure.** If a mesh cannot be read or the two models do not match up, MCB publishes the
  version without stats and says why. Cancelling a measurement sends nothing, and an upload never fails because of
  stats.
- Temporary measurement files left behind when Unity closes mid-measurement are removed at the next start.

## 1.14.9 — 2026-12-08

- **A version installs on an avatar whose armature is in other units** (Rexouium 1.7's alternate Digi prefab has its
  armature at scale 100). MCB used to refuse it. The version's meshes, bones, modes and animation offsets are now
  converted to the avatar's units, once, in a copy kept beside the downloaded version; the avatar looks and measures
  the same as on a model in metres. At upload, the version's animations are converted on the build copy only: no file
  of the project changes. An armature stretched unevenly or mirrored is still refused, with a message naming the object.
- **A version's mesh that has the name of a folder object of the avatar installs beside it** (the tail of Rexouium 1.7,
  whose 'TailMesh' object holds two tails): the base's meshes in that folder are switched off, and come back on going back.
- **Going back gives the avatar exactly as it was, with constraints.** Unity and VRChat evaluate the avatar's
  constraints themselves before MCB records the pose and before clothing is fitted, so clothing no longer shifts on an
  avatar with an aim or parent constraint, and a constraint added, removed or changed while a version is installed is
  honoured. Nothing outside the avatar is moved.
- **Undo then Redo of an install gives the whole installed version back**, and Undo the whole base.
- **An armature placed under an object of yours** (a stand, a scaled holder) keeps its place when a version installs.
- **Values of My Custom Base pasted from another avatar** are taken over by the avatar's own objects when it is a copy
  of it; from a different avatar, MCB stops and says to undo the paste, instead of acting on the other avatar.
- Going back from a version is faster on large avatars (about 10 seconds instead of 45 on Rexouium 1.7).
- Needs the Orbiters Toolkit 0.5.13.

## 1.14.8

- The card at the bottom of the page that says error reports are on is now Orbiters Toolkit's shared one (the same look
  and words; the choice it saved before is kept). With each report, MCB's latest log lines before it (at most 40, Info
  included, masked like the report) now go too, with MCB's, Unity's and the operating system's versions and the
  versions of the Orbiters, VRChat SDK, VRCFury, shader and avatar build packages in the project. MCB takes no stack trace for its
  Info lines: below the level sent, a line only joins that trail. Needs the Orbiters Toolkit 0.5.9.

## 1.14.4 — 2026-11-20

- **Custom veins no longer offers to install Poiyomi Toon in a project that already has Poiyomi.** The card only knew
  Poiyomi Toon 9: with Poiyomi Toon 10, Poiyomi Pro or Poiyomi's files under Assets it said "Poiyomi Toon is not
  installed in the project", and **Install Poiyomi Toon** put version 9 beside the one in place. Poiyomi 10 keeps its
  editor in a package of its own, so the project had two copies of it (duplicate ThryAssemblyDefinition and
  ThryExternal assemblies), nothing compiled and uploads failed. The offer now shows only when the project has no
  Poiyomi shader and no Poiyomi editor at all. If you pressed the button before: update Poiyomi Toon again in the
  Creator Companion, which removes the old copy.
- **Install Poiyomi Toon installs Poiyomi Toon 10** (it was 9), with the editor package Poiyomi 10 needs. The list of
  what will be installed shows both before anything changes.

## 1.14.3 — 2026-11-20

- **A version that brings its own skeleton installs on another base than the one it was made on** (Ultirex V5 on a
  Rexouium 1.7 avatar, HD or Digitigrade). MCB asked for the base's original model ("MCB needs the base's original
  model in this project (RexouiumRig1.6...)"), then stopped on "no bone matching 'Armature/Hips/Belly'": it took the
  newer base for a personal edit of the old one and tried to move it onto that model first. When none of the version's
  original models is in the project, or the avatar lacks bones of that original, the version now installs on the body
  as it is: the bones it needs are added, clothing and accessories stay where they are, and going back puts everything
  back, a sculpted or scene-only mesh included. Personal edits of an original and releases from before MCB (Ultirex
  V4) are migrated as before.
- On a Digitigrade rig the body no longer comes out with its legs apart, and the avatar keeps its own humanoid: MCB
  reused the first humanoid definition it had generated for a mesh on every later avatar, whatever their bones. Each
  avatar now gets one made from its own bone mapping (a new file the next time a version is installed or uploaded).
- An avatar whose model was exported in another unit than the version (armature at scale 100) is refused with a
  message that says so, where everything on its bones used to change size. A body MCB migrated installs as it did.
- An object that is not a mesh where a version puts one (a folder named `TailMesh` holding two tails) is named in the
  message, with what to rename.
- The mouth and blink of an uploaded avatar stay with a recent VRCFury: MCB now needs Orbiters Toolkit 0.5.3, which
  keeps the visemes and eyelid shapes VRCFury 1.1475 moves into face tracking sets (an accessory linked to the body's
  visemes made the uploaded body lose all of them).
- An answer from the server that misses the asset's releases is treated as no answer ("MCB could not check your
  avatar's custom body with the server") instead of "nothing recognised".
- For creators: generating a logic prefab works with VRCFury 1.1475 ("VRCFury is required for logic prefabs" while it
  was installed).

## 1.14.2 — 2026-11-16

- **An avatar with Ultirex V5 installed uploads again.** The upload stopped with "You are trying to save a Prefab with
  a missing script ... 'mcb logic'" then "AssetBundle was not built": V5's logic holds a small MCB script that every
  project knew under a different ID, so Unity could not load it and refuses to save an avatar in that state. MCB now
  ships that script with its ID. Nothing to reinstall: after the update the script on **mcb logic** loads by itself.
- A version's logic that holds a script your project does not have (a tool only its creator has) no longer blocks the
  upload either: such scripts are left out of the uploaded copy, with a warning that names the objects. Your scene is
  not changed.

## 1.14.1 — 2026-11-14

- **Toggles switch off again on an avatar with a version that has modes** (Ultirex V5 on any Rexouium, stock or
  migrated). The build's "MCB Modes" layer always played a state with Write Defaults off; on an avatar that uses Write
  Defaults on, that kept Unity from putting toggled things back, so every VRCFury toggle turned on and never off. The
  state now follows the avatar's own Write Defaults. Nothing to reinstall: the layer is rebuilt at every upload and
  Play mode test.
- **MCB's warnings and errors are sent to Orbiters unless you turn that off** (they were sent only after an opt-in
  under Advanced Settings, which nobody found). The inspector says so once, with **Got it** and **Turn off**; nothing
  is sent before that card has been shown, and a choice made earlier with **Share MCB diagnostics** is kept. What is
  removed before sending is unchanged (tokens, e-mail addresses, VRChat ids, account and computer names, folder paths).
  Needs Orbiters Toolkit 0.5.1.
- Going back to the base and installing again no longer adds copies of copies of the stock clips
  ("Toe_Idle_Joints L (Avatar) (Avatar).anim"): Orbiters Toolkit 0.5.1 keeps one copy per avatar and clip. Copies
  already in a project stay.

## 1.12.24 — 2026-11-10

- **Going back to the original base gives you back the avatar you had.** An avatar migrated from a release made before
  MCB (Ultirex V4) went back to the default base model instead. The migration now remembers what the avatar had (its
  meshes, bone poses, materials, shape values, FX controller, parameters and menus) and switches the old release's
  objects off instead of deleting them; going back to the original base restores all of it. Migrating again reuses the
  copies of your controller and menus, so what you changed in them stays. Avatars migrated with an earlier version
  have nothing recorded: they still go back to the default base model.

## 1.12.23 — 2026-11-09

- **Resetting to the original base keeps your face and body shapes.** A reset put the original meshes back without
  setting their blendshapes, so Unity kept the version's values by slot: after Ultirex V5, the snout length landed on
  the muscles and other values on visemes. Every shape is now set by name: the version's own shapes go back to what
  the original base had, the rest keep your value. Applying the version again also brings back a migrated release's own
  shapes ("arcane correction", "flooof"), which the reset used to forget.

## 1.12.22 — 2026-11-09

- **Clothing skinned straight to a moved bone stays on the body too.** After 1.12.21 kept hair and props in place when a
  version moves a bone's pivot (Ultirex V5's Head), a mesh of your own weighted directly to that bone (a hood on Head)
  still rose with it. Its bind poses are now corrected so every vertex stays where it was; the corrected mesh is a copy
  in Assets/MCB/rebound (a model's own mesh is never changed), switched in the apply's or reset's Undo step.

## 1.12.21 — 2026-11-09

- **Your shape values survive migrating an old release.** The original model lacks a release's own shapes ("orbit ears
  wide"), so migrating dropped their values and the next apply set the version's defaults instead. The migration now
  remembers the old model's values and the next apply sets them back.
- **A mode that is off leaves your own value.** A toggle's blendshape (Ultirex V5's dog ears sets EarsSmall) went to 0
  while the toggle was off, erasing the ear size you had set. It now keeps yours; the other choice of an exclusive
  category (male, not female) still sets 0.
- **Hair and props stay on the head when a version moves a bone's pivot.** Ultirex V5 raises Head and moves its child
  bones back down: your objects under it (a hair's root, horns, contacts) rose with the pivot. After an apply or a reset
  they now move as the bone's own child bones did; where a version reshapes a part (a longer arm), they follow the bone.

## 1.12.20 — 2026-11-09

- **Your animations follow the bones a version moves.** A version can move the avatar's bones (Ultirex V5 puts TopFut
  between the knee and the ankle): animations of your own that reached them by their former paths (the toe curl layers
  of an Ultirex V4 project) stopped working. After an apply or a reset, MCB now rewrites those paths with Orbiters
  Toolkit's animation paths (shared clips are copied for this avatar, package and model clips are left as they are) and
  tells which ones it could not change. Requires Orbiters Toolkit 0.4.13.

## 1.12.19 — 2026-11-09

- **Applying after migrating a release made before MCB works.** The migration left MCB's base models naming the legacy
  model, and an inspector open during it kept that in its own copy: the apply then rebuilt the armature from the legacy
  model and failed ("could not safely restore the canonical FBX armature pose"). The migration now names the original base
  model instead, an open inspector detects its base models again, and every apply or reset reads the component's current
  base models first.

## 1.12.18 — 2026-11-09

- **Migrating a release made before MCB no longer leaves the gallery "Discovering" for good.** After *Migrate avatar*
  the gallery started a discovery for the avatar's new models without recording them, dropped the answer as stale and
  never ended the loading state; it now refreshes like any model change.
- **No half migrations.** When a renderer the original base has (Body…) uses a model that is neither the original nor
  one of the release's registered models, *Migrate avatar* changes nothing and names that model, instead of migrating
  only the recognised parts (a separate tail) and leaving the body custom.
- **Large versions publish to production.** Packages over 90 MB are uploaded in 64 MB parts, then named by the usual
  publish request, so they pass the 100 MB request limit in front of the production server (needs the matching server).
- MCP `mcb_authoring`: `install {assetId, version}` (a member's Download and Apply from the gallery), `server_asset`,
  `discord_access`, `discord_roles` and `add_discord_rule`.

## 1.12.17 — 2026-11-01

- Orbiters Toolkit's shared UI classes are `orbiters-*` (they were named after N4N0's former name): MCB's gallery cards,
  sections, version chips and switches follow. Requires Orbiters Toolkit 0.4.11.

## 1.12.16 — 2026-10-29

- **A version change removes only what MCB installed.** Applying, resetting or applying a saved custom version deleted
  every object named "mcb logic" or "debug" anywhere under the avatar, whoever made it (another tool's Debug object, a
  creator's own hierarchy). It now removes instances of a version's logic prefab (from MCB's own folder, or missing since
  that version folder went away) and of the armature debug prefab, never the avatar root. A logic prefab that was
  unpacked, or copied with Instantiate, is no longer recognized and stays.
- **Downloads have a byte budget.** A version download stops, without retrying, once the answer grows past the size its
  listing gives (plus room for the ZIP headers), a mesh package or mesh blob past its exact size, and anything else past
  8 GB, instead of filling the disk before a check after the download.

## 1.12.15 — 2026-10-26

- Requires Orbiters Toolkit 0.4.7. Version validation builds with VRCFury 1.1434 as an upload does.
- A custom base's Inspector shows the asset it applied (not the one picked last in the project), and Update from Mixer's
  Hierarchy applies it, or shows "Retry update" with the reason when it cannot start.

## 1.12.14 — 2026-10-24

- MCB records its release checkpoints and ReFit's generated files through Mixer Git, which comes with Mixer 0.2 (Unit
  Git became part of Mixer): the optional dependency is Mixer 0.2, and Advanced settings shows the Mixer Git connector.
- MCB's Mixer bridge (`MCB.Mixer.Editor`) builds with Mixer 0.2 again: its version range stopped before 0.2.0, so while
  Mixer edited the body MCB read the working copy again and listed no custom base ("No matching avatar assets were
  found for this avatar").

## 1.12.13 — 2026-10-23

- MCB finds the avatar's custom base while Orbiters Mixer edits its meshes. A mesh in a Mixer session shows a working
  copy that is no asset: MCB found no model file behind the body and listed no custom base ("No matching avatar assets
  were found for this avatar", on any server, however often you reconnected), and it took an outfit's FBX for the base
  model, which ReFit then offered as the original base. MCB now reads each mesh's model file through the working copy
  (`AvatarSceneMeshProvenanceService.ModelPathOf`, with Mixer 0.1.1 or later); the avatar's base FBX list puts itself
  right the next time MCB's Inspector shows it.
- Mixer's Hierarchy shows **Update** beside the avatar's custom base when MCB's server recommends a newer version than
  the one applied (from the version list MCB read last, read again in the background when there is none). Clicking it
  opens the avatar in MCB's Inspector, which applies that version with its usual confirmation and progress, as its
  version list does. Needs Orbiters Toolkit 0.4.2.

## 1.12.12 — 2026-10-21

- **Export FBX** in a version's details (beside See differences, on versions that ship meshes) saves the version's
  model as an FBX file without applying it. A version that replaces the model (XOR or HDiff) gives the very file its
  creator published, decoded from your original model and checked against its hash; a version of advanced meshes gives
  the avatar's meshes from its models as the version makes them. The version must be downloaded, and the avatar must
  have the original model the version was made for.

- A version built while the avatar sits under another object in the scene records its renderers from the avatar's
  root, where applying a version looks them up: such versions apply (they stopped with "Cannot find the avatar
  renderer"). The create form, the mesh suggestions and the version comparison read the same root.

- With Orbiters Mixer: a custom base's corrective shapes show in Mixer's blendshape list (the Skinned Mesh Renderer
  inspector's target button): the shape a corrective fixes, the corrective fixing a shape and the custom blendshape
  scaling it, from the applied version and from the BlendShape factor links set by hand.

- Work run to its end at once (the deterministic health checks, tests) no longer waits for Unity to finish compiling or
  importing, which it cannot do meanwhile: a script saved during such a run hung the editor for good (`MCBWork.EditorBusy`).
- **Share MCB diagnostics** now goes through Orbiters Toolkit's shared reporter: any account's Orbiters token, VRChat
  cookies, license and API keys, %40 e-mails, VRChat ids, names and user paths with spaces are masked before anything is
  cut; a project path keeps its file, line and reason; a varying warning goes once an hour; exceptions are sent as
  errors; tests' logs are never sent. The tooltip says what is sent.
- **Export FBX** beside Apply in the ReFit option writes the re-fitted assets as they look fitted (the fit applied, the
  version's blendshapes kept at their weights) with their armature to one FBX file that Unity and Blender import as it
  is. Requires Orbiters Toolkit 0.4.1.
- Blender export imports no longer overwrite each other. Each custom base has its own folder, named after its stable
  id instead of the asset's name (`Assets/MCB/generated/blenderExports/<base id>`, `blenderAdvancedExports~/<base id>`,
  `blenderPreviews/<base id>`), so two avatars of one asset, or two bases of the same name, no longer replace each
  other's custom FBX and Avatar. Each import is named after the export's content (`NN_<target>-<hash>.fbx`, 16 hex
  digits, under Windows' 259-character limit), so it never overwrites an earlier import: Undo goes back to the previous
  custom FBX, and importing the same export twice reuses the first copy.
- The copies imports leave behind are cleaned up: once per editor session (30 s after start), and with **Flush
  Removable Data**, the imported exports, Avatars and advanced-mesh previews nothing uses any more go to the Recycle
  Bin, and so do the advanced-mesh export copies. Only MCB's own file names in those folders are touched. A copy stays
  while a saved scene, prefab or asset uses it, while an open avatar does (unsaved changes and the creator's entries
  included), and for the rest of the session once an import used or made it, so Undo still finds it.
- A manifest can only name FBX files in its own export folder: absolute paths, `..`, links and device names are
  refused, so a crafted manifest can no longer copy another file of the computer into `Assets` (and into the next
  version's upload).
- Mixer and Blender edits that were committed are in the versions built after them. Building a version writes the
  meshes Mixer committed on the base's renderers into a new custom FBX of their model, with Orbiters Toolkit's FBX
  export: every object, mesh, blendshape and material slot name of the model, the committed meshes in place of theirs
  (`Assets/MCB/generated/blenderExports/<base id>/NN_<target>-<hash>.fbx`). The model's entry names that FBX from then
  on, so the version holds what the avatar shows, with advanced meshes (XOR or not) and with FBX patches alike. Taking
  the same meshes again reuses the file.
- The build's confirmation names those meshes and offers **Build with them** (the default) or **Build without them**,
  and the warnings say what was taken. Builds without a dialog take them too: MCP's `mcb_authoring` build lists them in
  `takenFromAvatar` and its draft names the new custom FBX. A mesh still being edited in Mixer or Blender stops the
  build until it is committed or reverted. Armature edits (another rest pose, weights on bones the model lacks) and
  models imported with a Scale Factor other than 1 or Convert Units off are refused, with the way in: Export for MCB
  in Blender, then import the export on the Blender card. The Blender card says which meshes the next build takes in.
- Publishing a version built earlier asks first when the avatar shows Mixer meshes its entries do not hold (committed
  after the build, left out of it, or still in a Mixer session): **Publish as built** or cancel and build again. MCP's
  publish preview says the same in `avatarBeyondVersion`.
- The import is safer: a model without a target goes to the creator's first source file (never a SOURCE file the
  creator does not use), several models without a target or two models for one target are refused, a model whose FBX
  leaves out meshes Unity keeps out of Blender (Mixer's `missingUnityTargetMeshNames`) is refused naming them, instead
  of removing them from the base, XMuscles correctives
  are part of the import's Undo step (a failure leaves the avatar unchanged), a failed rollback no longer hides the
  import's own error, the status warns when no renderer took the new meshes, the copied FBX is readable from its first
  import (the version build no longer imports it again to turn Read/Write on), and no full asset refresh runs.
- Mixer's Export for MCB groups meshes as the Blender card does: a base on a child object of the avatar is found, an
  inactive outfit copy of a base mesh is no longer exported with it, Blender learns a changed target at once, and the
  FBX mesh names are read again only once Unity imports the FBX again. Advanced-mesh previews get their dynamic normals
  for avatars placed under another object, and switching the legs-apart option makes a new preview.
- **Import the newest export** goes away once that export is imported, shows only on the base it was made for, and is
  kept per project folder. The Blender card looks up the base's renderers every 3 s and after hierarchy changes instead
  of every half second, builds once per action, and a failure in Mixer's part (or in any inspector section) no longer
  hides the rest of the form. MCB's Mixer integration only compiles with Mixer 0.1.x.
- Building a version turns Read/Write on in the creator's model import settings when they lack it (since 1.12.9): the
  advanced mesh payload reads the meshes.
- Leftovers of the Blender sync that 1.12.11 removed are no longer used: `Assets/MCB/blenderProjects` (its `.blend`
  files make Unity start Blender on every import), `Library/MCB/BlenderSync`, `Library/MCB/BlenderSyncRollback` and
  `Library/MCB/BlenderLaunch`. MCB leaves them alone (a `.blend` may hold your work): delete them once you no longer need
  them.

- The Blender card's **Revert** asks first when the mesh holds Mixer edits not committed, or while Blender edits it:
  Revert also sends the original mesh back to a linked Blender (its positions, shapes and weights; UVs and what was made
  in Blender stay), and a Blender editing the mesh keeps that edit and offers to send it again or take Unity's (Mixer's
  Blender extension of this release). The tooltip and the confirmation say so.
- A Blender export import on an avatar placed under another object gives the new Avatar to that avatar's own Animator
  (no Animator is added to the object above it) and only touches that avatar's renderers. So do Apply Custom FBX, Apply
  Custom Avatar and Generate Avatar in the creator mode. Mixer's Export for MCB keeps each avatar's meshes with its own
  base when several avatars share a parent, and a prop beside them belongs to none.
- The Blender card's messages belong to their base: a failed import of one base no longer shows on another's card, and
  a Mixer message no longer rebuilds every open MCB inspector. An import waits while a version is built, downloaded or
  applied, and says so. The newest export's manifest is read again only when it changes.
- When only some renderers take the imported meshes, the import's status names those that kept their previous meshes
  instead of saying the avatar was updated.
- Undo and Redo of a version switch put back only the files the switch changed, and only while they are as the switch
  left them: an FBX exported again or import settings changed since stay as they are (the Console names them), and
  another base's dynamic normals in the same folder are left alone.
- With Orbiters Mixer, corrective shapes are listed for avatars placed under another object and for a base on a child
  object; an avatar of the same name without MCB no longer shows them, and an animation-only link no longer shows on
  unrelated meshes. BlendShape factor links set by hand in Advanced Mode name their mesh from the avatar, as the build
  reads them.
- The health checks' deliberate failures are no longer sent as diagnostics, and logs below the level sent no longer
  take a stack trace.
- The cleanup of advanced-mesh copies reads scenes and prefabs in pieces instead of whole (they can be hundreds of MB).

## 1.12.11 — 2026-10-19

- Blender goes through Orbiters Mixer: the Blender card of the creator mode opens the scene in Blender with Mixer's link
  (optional dependency `orbiters.mixer`), shows which of the base's meshes Blender or Mixer is editing, and commits or
  reverts those edits. MCB's own Blender sync (the MCB Blender add-on, per-base Blender projects, Magic Sync, the live
  preview and its inbox) is gone, with its Advanced mode settings.
- Blender exports still come back through their manifest: **Import Blender export…** picks a manifest.json and makes
  each exported model the creator's custom FBX for its target (with a generated Avatar) or an advanced-mesh payload
  preview; XMuscles correctives arrive the same way. Imports land under `Assets/MCB/generated/blenderExports/<base>`.
- Mixer tells Blender which meshes belong to which target FBX of the base, so the Mixer extension's **Export for MCB**
  writes that manifest; when it does, the Blender card offers **Import the newest export**.

## 1.12.10 — 2026-10-19

- Requires Orbiters Toolkit 0.4.0: Blender executables are found by the Toolkit's `BlenderInstalls` (the chosen executable is now EditorPrefs `Orbiters.Blender.Executable`).

## 1.12.9 — 2026-10-13

- Cleaning up generated meshes after a reset or a version switch no longer trusts file dates (a checkout writes files in
  any order): it follows every scene, prefab and asset of the project to what it uses, through controllers and the
  animations they play, keeps each file's references in Library so the next cleanup reads only what changed, runs in
  the background with Unity's progress bar (Cancel stops it) and moves unused meshes to the Recycle Bin. A mesh an open
  animation swaps in, and one that comes back after being missing, are kept.
- The version buttons can no longer stay disabled: a path too long for Windows, an unusable folder or a locked FBX when
  a download starts says why and ends the apply, and so does a local build that isn't complete.
- Removing copied veins only takes MCB's own copies (in the version folders, or the texture MCB recorded when it applied
  veins): a creator's own veins stay.
- An exported version no longer carries your computer's paths (in `version.json` and the build manifest), and exporting
  no longer rewrites the version folder's files.
- **Fill from Parent** finds the parent's avatar for each model file, takes the logic prefab from the logic package as
  imported, keeps the blendshapes when the parent has none, asks before replacing what the form holds, and its note
  updates once the parent is downloaded.
- MCP `update_listing` sends the avatar's original FBX paths when it names a new base, and base registration errors
  show the server's message.
- Version validation builds with Orbiters Toolkit's shared VRCFury settings and, as an upload does, skips VRCFury on
  avatars without VRCFury components.
- The Magic Sync Prod/Dev buttons are gone from Advanced settings (the website no longer makes those tokens): sign in
  with Discord or Telegram.
- Needs Orbiters Toolkit 0.3.22.

## 1.12.8 — 2026-10-11

- **Fill from Parent** next to the creator form's Parent Version: fills the new version with the parent's model files,
  avatars, logic prefab, blendshapes and correctives, custom veins, dynamic normals, suggest realistic, advanced mesh,
  HDiff and customization options. The version number, scope, title and changelog stay. A field is only ever set, never
  cleared: published versions do not carry the creator's local files, so the logic prefab, avatar and veins texture
  come from the parent's downloaded version folder, and a note under the dropdown names what could not be filled.
- An original base no longer shows as one of the releases published before per-model patch files (UltiPaw 1.0.0 to
  1.0.6): their expected model hash was the original's, so every untouched original "matched" one and showed it as
  installed after a reset.
- Resetting or switching away from an advanced version took minutes (174 s on a large project): the cleanup of its
  generated meshes searched every scene, prefab and asset of the project, recursively, for references. It now reads
  only the files saved since those meshes were created, skips mesh assets, and follows direct references.
- Custom veins are removed on reset and on switching to a version without them when the material holds a copy of the
  veins texture, such as the one My Avatar's texture optimization makes in its own folder. Veins are recognised by
  content, not only by their location under `Assets/MCB`.
- After a failed **Download and Apply** (for instance a version whose files are missing on the server), the version
  buttons were rebuilt while the download still counted as running and stayed greyed out. They are usable again.
- The creator window no longer leaks its MCB editor on every script reload. Each leaked editor stayed alive with its
  version fetches, hashing and event subscriptions; editors left by earlier reloads are destroyed when the window
  reopens.

## 1.12.7 — 2026-10-11

- Fix **Extraction failed: Could not find a part of the path** when downloading a version into a project at an ordinary
  path (about 40 characters, e.g. `D:\VRChat Stuff\Unity Projects\Ultinova`): the download's staging folder added a
  42-character suffix to an already long version folder, past the 259 characters Unity can use on Windows. Staging
  and replaced folders now add 18 characters at most (Orbiters Toolkit 0.3.21).
- Hashes in MCB's local names are cut to 16 hex digits (`MCBUtils.PathHash`): version folders
  (`u1.0.0d1.0.0-60281cc859dc167a`, was `u1.0.0d1.0.0-source-<64 digits>`), generated advanced meshes and their humanoid
  Avatars, refit caches, and the files a build makes for its other originals. Ultinova's longest version file now
  needs 128 characters past the project folder instead of 188. Nothing is migrated: a version downloaded with an
  earlier MCB is downloaded again when applied (an avatar using it offers **Download and Update** to the same version
  once), saved versions exported before are not recognised, and refits saved for versions that are not applied are
  not found again.
- Before downloading, MCB checks that the version's files fit at the project's location; if not, it says how many
  characters shorter the project's folder path must be instead of failing after the download.
- A saved version exported from a creator's build of several originals installs offline for each of them. The
  server's entry used to win over the local copy of a non-primary original and pointed at that original's own folder,
  so MCB downloaded it again. A published version whose local build no longer holds the original now downloads the
  original's own copy instead of reporting "This local build is incomplete".
- Exporting a saved version keeps the version folder's own `version.json`. It was rewritten with the row's metadata:
  exporting one original's view of a creator's build replaced the build's metadata, hid the build from MCB and made the
  package unrecognisable on import.
- Applying or resetting no longer logs "Shader … is not supported" errors for avatars whose shader MCB never puts veins
  on (lilToon, a missing shader): there is nothing of MCB's to remove there.
- Advanced versions use the avatar's own copy of their original as the pose source when it sits at another path (a
  moved or renamed package folder). For another original (Novabeast V1.2 under a version built on V1.0) the payload's
  own skeleton stays the pose, now an information line instead of two warnings on every apply.
- Restoring pre-MCB backups stages its copies under hidden names (`~`), so Unity no longer imports them, and leaves
  stray `.meta` files, during the restore's refresh. The original-base backup's temporary copy has a short name too.
- Requires Orbiters Toolkit 0.3.21.

## 1.12.6 — 2026-10-10

- The sliders MCB adds to the menu get Orbiters' gauge icon (`OrbitersMenuIcons.Slider`, from Orbiters Toolkit).

## 1.12.5 — 2026-10-09

- The account row and its sign-in buttons are Orbiters Toolkit's (`OrbitersAccountElement`), as in My Avatar: MCB's own
  account and sign-in modules are gone. Signing out still asks first. The sign-in buttons now show in the account row
  under the banner instead of a card above the gallery. MCB still reads the signed-in creator's details (whether Orbiters
  trusts them, for a new custom base's protection settings).
- Source FBX files are taken from a `.unitypackage` through Orbiters Toolkit's `UnityPackageReader`, the one reader every
  Orbiters tool shares: the package's structure is checked as strictly as before an import (tar checksums, record names,
  one GUID per path), and each FBX is hashed while it is extracted instead of being read again afterwards.
- The server address comes only from Orbiters Toolkit: `MCBUtils`' unused `SERVER_BASE_URL`, `API_BASE_URL`,
  `TOKEN_ENDPOINT` and its own copy of the development switch's key are gone.
- The bone position offsets find the avatar's MCB component with the blendshape links' lookup instead of a copy of it;
  the unused `BlendShapeLinkService.ApplyVersionLinks` is gone.
- Requires Orbiters Toolkit 0.3.19.

## 1.12.4 — 2026-10-08

- Fix avatars placed under another object in the scene (an "Avatars" folder object) losing their armature and meshes on
  version apply or reset: the avatar root is now the object with the avatar descriptor, never the top of the scene.
- Fix switching from one FBX version to another leaving models the first one patched and the next one does not (a head
  FBX patched by A only kept A's bytes, and a later reset missed it): those models get their original bytes and import
  settings back first.
- Reset puts back each model's own import settings, kept (as `<model>.fbx.originalimport~`) before a version first gave
  it its own Avatar. Models the version never touched (hair, props, generic models) are left as they are; before, every
  base FBX was switched to the version folder's humanoid Avatar.
- Fix HDiff versions failing to apply, and creators' patches falling back to full XOR files, when the project or avatar
  folder has non-ASCII characters (Japanese Booth folders, accented user names): paths reach HDiff as UTF-8.
- Original-base backups are written to a temporary file, verified and then moved into place; a reset refuses a backup
  whose bytes differ from the ones recorded when it was made, and a damaged cached original key is replaced. When the
  base package was re-imported while a version was applied, the newly imported original replaces the stale backup (the
  old one is kept aside) instead of being overwritten by it.
- Fix "default avatar.asset" not built for a version when the creator's FBX had an original-base backup.
- Applied advanced versions stay recognised after a Unity editor upgrade (their shared meshes sit in a folder named
  after the editor version they were made with).
- **Delete local files** refuses while the version is applied or its files are used (scenes, assets, a model's Avatar).
- Plain advanced versions made of several FBX models reset every model their renderers come from, not only the first.
- A replaced renderer the user deleted or renamed no longer blocks every reset or switch of an XOR advanced version: the
  others are restored and a "Renderers skipped" warning names it (as plain versions already did).
- Creators can no longer build an XOR advanced version while their base FBX is not its original: reset it first.
- Reset and **Clear cache** remove the generated advanced meshes and humanoid Avatars nothing uses any more (decrypted
  meshes no longer stay in the project); those a version switch's Undo still needs are kept.
- Undoing a version switch older than the last five, whose files MCB no longer keeps, leaves the files as they are and
  says so instead of silently restoring only the scene.
- Custom veins removal only takes off MCB's own veins texture and the keywords and toggles MCB switched on: a detail
  normal map, `_NORMALMAP` or `USE_NORMAL_MAPS` set by the user or My Avatar stays.
- Version switches wait while a refit runs on the avatar (My Avatar or the ReFit panel). A fit taken back in any tool
  stays taken back after switching versions, and only fits made for a version are saved with it.
- Mode locks run before the clothing links at upload, so refitted clothing, Follow Body Blendshapes and accessories take
  the locked values too; a mode that overrides animations a later build step added (face tracking) logs a warning.
- Version downloads interrupted by a script reload no longer leave their files in the system temp folder.
- The version list is read from the cache while a version is applied (it was always fetched again, and empty offline).
- Version compare checks the original model before decoding and the decoded model against its hash.
- The MCB build step also finds the custom base component on a child of the avatar. The live animator controller no
  longer picks My Avatar's face tracking test copy.
- Requires Orbiters Toolkit 0.3.18.

## 1.12.3 — 2026-10-07

- Fix legs folded inward in VRChat on versions exported from a posed armature (Ultirex 5.1, whose model has its legs
  spread 26° in a star pose): the avatar's humanoid definition now rests at the pose its meshes are bound in, which is
  where applying the version puts the limbs, instead of the model's exported pose. Partial meshes (feathers) no longer
  decide it: the payload whose meshes weigh on the most humanoid bones defines the avatar. Avatars get the corrected
  definition at their next upload or version apply.
- Fix eyes that move the wrong blendshapes in VRChat after a version changed the face mesh: the avatar descriptor's
  eyelid blendshapes (blink, looking up, looking down) are indices into the mesh, and Ultirex's mesh has "Throat" and
  "TailSkinny" where Rexouium had "LookUp" and "LookDown". Applying or resetting a version now keeps them on the same
  shapes by name (a shape the new mesh lacks is turned off). Avatars that already have a version applied: apply it again.
- Fix twisted feet in VRChat on versions whose model rolled bones the base's animations rotate (Ultirex 5.1: its toes
  rest up to 180° turned from Rexouium's, so the toe curl of Rexouium and of the Ultirex logic turned the paws over).
  At upload, rotation animations written for the original base model (the base FBX with the avatar's skeleton) turn
  each bone the same way from its rest pose on the version's skeleton. Animations made for the version stay as they are.
- Fix a prop's model taken for the avatar's base model: Adjerry91's face tracking template adds a debug panel with its own
  FBX, and the detected base FBX files listed it first, so versions could treat it as the model they apply to and the
  upload stripped its blendshapes. Detection now lists the model with the avatar's skeleton first (the FBX with the most
  of the avatar's bones, then the one its meshes are skinned to) and leaves out model files with none of them (bone-less
  panels, static props). Avatars made of several models keep every model that carries the skeleton.
- Physic and Squishy chains are tuned per version: a version can store its PhysBone pull, momentum (spring), stiffness,
  gravity, immobile and angle limits (`physicSettings`, `squishySettings` in its customization). Versions that store
  none keep the values used so far.
- The About window is now the Toolkit's shared one (requires Orbiters Toolkit 0.3.17).

## 1.12.2 — 2026-10-07

- Fix "Unsupported conversion of vertex data (format 0 to 4, dimensions 4 to 4)" in builds of versions with twisting bones (Ultirex): Unity logged it when a twist gave a vertex more than four bone influences. Both twists were applied already; the build now writes the weights without the error.
- XMuscles: undoing **Build rig on this avatar** removes its contacts and constraints cleanly; Unity no longer warns that a component "had become dangling during an undo operation".
- Faster version list: the applied version is worked out once when the avatar's meshes or versions change, not for every row on every refresh, and a refresh adds an undo step or an unsaved change only when MCB's state actually changed. Hidden MCB inspectors no longer ask the server for the account state.
- Quieter Console: the apply, native mesh and dynamic normals timings now follow Advanced Options › Log in Console (off by default), and with it on, cache hits, account refreshes and version-state checks are no longer logged on every refresh. Warnings and errors are unchanged.
- Fix the wording of the message shown when you do not own the MCB.

## 1.12.1 — 2026-10-06

- Unencrypted versions keep the original base's pose: switching a T-posed Rexouium to Ultirex 5.1 no longer leaves it in the star pose of the Ultirex FBX. The arms, hands, fingers, legs and feet point like the original base model; bone lengths, hips, spine and head stay the version's.
- XMuscles: **Build rig on this avatar** places each contact where Blender measured it (XMuscle Orbit Helper API 2): a receiver and sender along the muscle's stretch, and for twisting muscles a receiver on a pivot an Aim constraint keeps along the twisting bone, so it reads the twist alone (2D blend tree). Exports from another helper API are not stored.
- Requires Orbiters Toolkit 0.3.14.

## 1.12.0 — 2026-10-05

- Physic: creators name a version's secondary-motion bones with "physic" and turn on Support physic in the version form. Users switch Physic on in the version options (off by default). On, the build gives the chains always-on PhysBones, one per parent bone, that every player simulates; off, the build removes those bones and moves their weights to the parent.
- Squishy interaction, the same way: bones named with "interaction" (a chain of two) and Support squishy in the version form; on, players' hands squash them and they spring back (PhysBone squish with collision), off, the build removes them.
- The parameter graph of the Sliders card is gone: XRay Gizmos 0.2.8 shows the avatar budget over the Scene view, with the custom base's share including the PhysBones its build adds and the bones it removes.
- Modes are folded by default in the version form.
- The avatar's own animations keep working on bones a version moves to another parent: the build copy's controllers follow the moved bones.
- Authoring drafts can set the realistic material suggestion.
- Fix hidden MCB editors left by interrupted operations raising errors after every script reload.
- Fix versions with twisting bones uploading without any mesh (Ultirex 5.0.1 was invisible to everyone): the build copied every mesh that listed the twisted bone, in memory, after VRCFury had saved its files, and the SDK's save of the avatar dropped them. Only meshes weighted to the bone are copied now, once for all its twists, and the build saves them (Orbiters Toolkit 0.3.13).
- Authoring drafts build with their own source and custom models, also on an avatar that has a version applied.
- Uploads leave out the custom base's unused blendshapes: the ones no animation, viseme, eyelid or MMD dance uses are removed from its meshes, and one set to a weight is baked in. Ultirex went from 697 MB (over VRChat's 500 MB limit) to 266 MB uncompressed, 106 MB to download. Play mode keeps every shape.
- About credits Prefabulous Universal (MIT), which the twisting bones are adapted from.
- Requires Orbiters Toolkit 0.3.13.

## 1.11.1 — 2026-10-05

- The version timeline, gallery cards, safe archive extraction, package hashing, content trust prompts and uploads now come from Orbiters Toolkit 0.3.12, shared with My Avatar's asset gallery. No change in behaviour intended.

## 1.11.0 — 2026-10-05

- Protection belongs to the custom base asset: trusted creators can verify a Discord role and publish one unencrypted package for every original base, with Discord role access managed from Create custom base and the asset's Edit panel. Requires the matching Orbiters backend.
- Modes replace genres: pick-one and combinable categories with blendshape, object and animation rules, a new Modes card for users, and choices remembered per asset (cleared when returning to the original base).
- Material slots follow their names across original layouts, with hidden original pieces, fallback materials and a folded summary in the creator form.
- Fix stretched necks and heads after a version moved bones: Avatar assignment and rebinds keep the version's skeleton pose.
- Reset and version switches restore the original FBX hierarchy and pose, ignore same-named logic objects, and keep the avatar's own original model.
- Custom veins apply to and are removed from every material instantly; custom base blendshape values are remembered across a reset.
- Differences viewer: realistic distances when a version splits meshes, original materials in their slot order without version veins.
- ReFit no longer lists meshes the applied version adds; Blendshapes appear above Sliders; the base row names the original base.

## 1.10.4 — 2026-10-03

- Generate and reuse the native custom base humanoid definition for preview, Play Mode and avatar upload, preventing repeated armature corrections.
- Preserve clothing placement in mesh comparison and reuse prepared original-body data for ReFit.
- Fix player compilation of the embedded Blender addon and keep the MCB editor assembly out of player builds.

## UI Toolkit migration

MCB editor UI is transitioning to Unity UI Toolkit with the shared styled surfaces used by the gallery and account modules. New UI elements and changes to existing UI should be built with UI Toolkit and the package USS style sheets instead of adding new IMGUI blocks.

## What MCB keeps on your Orbiters account

When you use a custom base while signed in, Orbiters keeps a list of the avatar projects it is on, so your setup can be found again in
another copy of the project: random ids for the project, the computer's Unity and the avatar, the MCB and Unity versions, the paths of the
avatar's models inside the project and the names of the packages they came from. No model, picture or folder outside the project is sent.

## About and third-party notices

**About** in the bottom toolbar (next to Advanced Options and Blendshape Links) shows MCB's version and license and the
third-party software it ships with (HDiffPatch with libdivsufsort, CocoTools, YUCP Dev Tools, Prefabulous Universal,
Zstandard, zlib, bzip2, the LZMA SDK and LZ4), each with its license. The texts live in `Editor/Plugins/Hdiff/THIRD_PARTY_NOTICES.md`.

## See a version's differences

The expanded card of a version that ships meshes shows **Mesh updated · See differences**. It opens a window with the
avatar turning in 3D, before and after the version, so creators see what it does to their avatar before applying it:

- **Slider** wipes between before and after with a handle, **Side by side** turns both together, **Overlay** shows the
  version with its former shape as an x-ray ghost. Holding Space shows the before side.
- **Changes** makes the surface that moves glow, from amber (a little) to magenta (the most); **Clay** shows the shape
  alone; **Textured** uses the avatar's own materials, each on the submesh of its slot name (`MaterialSlotNames`), whatever
  submesh order each model has. The clothes button adds the avatar's other renderers.
- It compares the version with **the version before it** in its history (the parent its creator chose, else the highest
  published version below it for the same original), or with the **original** base for its first version. **Original**
  and **your avatar now** are offered too only when they show other meshes: the avatar now when it has another version or
  customization. Parts are shown with the renderer's blendshape values, and each version's new blendshapes at the value
  its creator chose.
- The list of meshes that change flies the camera to each change; blendshapes added, reshaped or removed are listed.
- **Apply** goes through the usual confirmation. The versions it reads are downloaded first when needed; when the
  version before cannot be downloaded or read, the original takes its place and the window says why.

Reading changes nothing in the project: FBX replacements are decoded in memory (HDiff through a temporary file in
`Library/MCB/HdiffTemp`), advanced meshes are decrypted and parsed in memory (or read from the cache an earlier apply
left), and the models are read with Toolkit's `FbxReader`. `VersionActions.ResolveModelPatches` locates a downloaded
version's patches without creating backups; `VersionMeshComparison` pairs them with the avatar's renderers and measures
the change with Toolkit's `MeshComparison`.

## Small accessories on the body (beta)

Advanced Options › Blendshape processing › **Keep Small Accessories On The Body** (beta) adds Toolkit's Follow Body
Blendshapes to the avatar root: piercings, studs and other small rigid accessories on the skin move and tilt with the
body's blendshapes (muscles, versions) at upload and in Play Mode.

## Banners

The Orbiters server applies the banner effect (blur and fade toward `#303030` over the lower third, the same for web and
Unity uploads). The Photoshoot therefore uploads the banner as rendered and shows it with the effect applied locally
(Toolkit's `PhotoshootService.ApplyBannerEffect`), then the server's image once the upload returns. This needs a server
with the banner pipeline (asset field `mcbBannerEffectVersion`).

## XMuscles (experimental)

Correctives baked with XMuscles in Blender (XMuscle Orbit Helper) come with each Blender export (`manifest.xmuscle`)
and are kept on the custom base per exported mesh (`MuscleCorrectiveStore`). The Creator panel shows them with their
contact cost; **Build rig on this avatar** (`MuscleDriverGenerator`) turns each sensor the bake measured (XMuscle Orbit
Helper API 2) into a proximity receiver and a point sender where Blender measured them: the muscle's stretch, from its
origin to its insertion, and for a muscle whose drivers read a twist, a receiver on a pivot that a VRC Aim constraint
keeps along the twisting bone (up held by its parent), so it reads the twist alone. A 1D blend tree (2D Freeform
Cartesian with a twist) puts each corrective fully on at the readings its baked distances give, inside one Direct blend
tree, with a VRCFury Full Controller. Contacts run on every client and scale with the avatar; a VRC Raycast would only
hit the wearer's own colliders on the wearer's client (and colliders are PC only), so others would not see the muscles.
Exports from another XMuscle Orbit Helper API are not stored. Publishing the rig with a version waits for the prototype
check in Gesture Manager and VRChat.

## Custom base FBX backup invariant

MCB custom base versions are applied over the original/default base FBX. If the default base is `A` and custom bases are `B` or `C`, then `*.fbx.originalbase` (next to the FBX) is always the preserved copy of `A`.

- Applying a custom FBX or version creates `*.fbx.originalbase` only when it is missing.
- Existing `*.fbx.originalbase` files must not be overwritten, deleted, or moved during apply/reset flows.
- Resetting to Base Default copies `*.fbx.originalbase` back over `*.fbx` while keeping `*.fbx.originalbase` in place.
- The only valid state without `*.fbx.originalbase` is the untouched default-base state where `*.fbx` is already `A`.
- XOR `.bin` patches are computed against `A`, so version switching depends on `*.fbx.originalbase` remaining the original default source.

## Editor health checks

MCB includes deterministic editor health checks for risky apply/reset behavior. They are menu-driven checks, not Unity Test Runner edit-mode tests, so they are meant to stay fast enough to run during local development.

Run all deterministic checks from Unity:

1. Open `Tools > My Custom Base (MCB) > Health Checks`.
2. Click `All Deterministic`.
3. Check the Console if the dialog reports a failure.

Individual checks are also available in the same menu:

- `Native Mesh Payload`
- `Version Apply Reset Invariants`

For batch-mode validation, run Unity with `MCBEditorHealthChecks.RunAllOrThrow`:

```powershell
& "C:\Program Files\Unity\Hub\Editor\2022.3.22f1\Editor\Unity.exe" `
  -batchmode `
  -quit `
  -projectPath "H:\metaverse\unity projects\MCB Test" `
  -executeMethod MCBEditorHealthChecks.RunAllOrThrow `
  -logFile "Logs\mcb-health-checks.log"
```

Run these checks when touching version apply/reset code, FBX backup handling, native mesh payloads, advanced mesh paths, dynamic normals, material mutations, slider creation, blendshape preservation, or applied-version caches.

## Testing SSL failures on Windows

The easiest way to test MCB's connectivity failure UI is now built into the package.

1. Open an avatar with the `My Custom Base` component.
2. Enable `Advanced Mode`.
3. In `Connectivity Simulation`, set `API simulation` to:
   - `SSL Failure` to force requests to `https://wrong.host.badssl.com`
   - `Transport Failure` to force requests to `https://127.0.0.1:1`
4. Click `Retry connectivity check` or reopen the inspector.
5. Optionally click `Open connectivity tests` to run the standalone diagnostics window against the simulated target.

`SSL Failure` is the fast path if you specifically want certificate validation errors. `Transport Failure` is useful when you only want to verify the "cannot connect" report UI.

Turn `API simulation` back to `Off` when you want the package to use the real `api.orbiters.cc` / `dev.api.orbiters.cc` endpoints again.

## Manual fallback

If you still want to force a real local hostname mismatch on Windows outside the built-in simulation, the reliable manual approach is:

1. Map `api.orbiters.cc` or `dev.api.orbiters.cc` to `127.0.0.1` in `hosts`.
2. Run a local HTTPS listener on port `443`.
3. Present a certificate for a different hostname, such as `localhost`.

That will produce a genuine TLS hostname/certificate error for the real MCB host names.

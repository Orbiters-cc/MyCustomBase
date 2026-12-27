---
title: Configure MCB Version Customization
section: How To
order: 90
audience: creator, dev
stage: alpha
id: orbiters.mcb.version-customization
domain: mcb
type: how-to
owner: orbiters-mcb
lastVerified: 2026-11-12
relations: orbiters.mcb.original-base-versions, orbiters.tools.mcb-operating-contract
---

# Configure MCB Version Customization

**Create MCB Version** groups version settings in cards: supported original bases,
material slots, dynamic normals, modes, twisting bones, physic and squishy interaction. Each card summarizes its
state and expands only when you edit it. Settings are saved with the built version.
Protection and Discord role access belong to the custom base asset.

**Release status:** local development implementation. These package and backend
changes and the Ultirex port have not been published or deployed. This guide does
not announce a release.

## Protection and access

Protection is set on the custom base asset, and every version follows it. Trusted
creators and Orbiters administrators see **Protection and access** in **Create
custom base**, and in the asset's **Edit** panel (saved immediately):

- **Verify a Discord role**: only members holding one of the asset's Discord role
  rules can download its versions. The owner and administrators can always download
  them. A version cannot be published until the asset has at least one rule.
- **Protect with XOR encryption**: on by default. Each supported original receives
  its own copy, encrypted with that original model, so only owners of the original
  can use it. You can turn it off only while **Verify a Discord role** is on.

With XOR protection off, MCB builds one unencrypted package for every original.
It applies to any avatar with the version's skeleton, including avatars that
already use another custom base built on the same original. Users download and
apply it exactly like an encrypted version. **Supported original bases** and
**Support new version** are hidden: there is no per-original copy to choose.

An unencrypted package carries its model's own rest pose, which can differ from the
original's (Ultirex's FBX is in a star pose). When it is applied, MCB turns the arms,
hands, fingers, legs and feet to point like the original base model the avatar is on,
so switching from a T-posed base keeps the T-pose. Bone lengths, the hips, the spine,
neck and head stay the version's.

Unencrypted versions need advanced mesh replacement. MCB stores very large meshes
in one codec (ZSTD) so a package stays below the 600 MB upload limit.

The Discord role is the only download check for an unencrypted version: choose an
ownership role that proves the member owns the original base.

If you change the asset's protection, rebuild unpublished versions: publishing a
version built with the previous protection is refused.

### Discord role access

A rule gives an access level to members who hold an **ownership role** in a Discord
server, and gives them the **destination role** in a server you manage. These are
the same rules as the asset's Access tab on Orbiters. Add them under **Discord role
access** in **Create custom base** (created right after the asset) or in the asset's
**Edit** panel (saved immediately).

Server and role lists are searchable. Only named roles appear: name a server's roles
on Orbiters from the asset's Access tab (**Missing a role?**). The destination
server needs a connected bot with Manage Roles.

A member without the required role sees **Requires the … Discord role** instead of
the download button.

## Installing and going back keep your avatar as it was

<alpha>
Local unreleased package change.

**Your pose is kept.** Before a version is installed, MCB records every object of the avatar: its parent, its place
among its siblings, whether it is switched on, its position, rotation and scale, where it sits relative to the avatar,
the avatar's renderers and its Animator's Avatar. Your posing is measured against the model your skeleton comes from:
your custom body's own model, the base model, or the prefab your avatar is an instance of (a creator's authored pose),
whichever reproduces your skeleton (most of its bones unchanged). Each bone you posed away from it (a raised hip, a turned
arm, a scaled chest, a bent tail, a toe turned by a hundredth of a degree) keeps that change, measured on the avatar as a
whole, on top of the version's pose: a bone the version does not change stays exactly where you had it, and a bone the
version reshapes takes the version's pose with your adjustment on top, whatever the version's bone orientation. If no
model reproduces your skeleton, the version keeps its own pose and the log says so. The reference found at the first
install stays with the avatar, also once its prefab is unpacked.

**Clothing and props stay where they are.** Objects that are not the version's own (hair, props, contacts, clothing
bones, outfits), switched on or not, keep their place on the avatar, also on a bone the version moves or turns. A mesh
skinned to such a bone (a hoodie, a jacket) keeps its shape: MCB rebinds one copy of it per avatar in `Assets/MCB/rebound`,
reused by later installs and kept after going back (an Undo step can still point at it).

**Going back is exact.** Going back to the original base puts every object the install changed back to its parent,
order, state and pose from before the install (also after a Unity restart), the Animator's Avatar included (also none),
and references to files missing from your project (a buyer's prefab without some of its files) as they were. If you
moved something while the version was installed, it stays where you put it; a bone you adjusted keeps the adjustment.
Installing again, or switching versions, first goes back this way and then installs from a fresh record, so nothing
builds up over repeated installs; this works the same on a custom body MCB migrated. An install is one Undo step and so
is going back. When an install or going back fails, the avatar is put back as it was and the message says that nothing
was changed. Materials MCB put custom veins on get their values back through Unity once the last avatar using them goes
back; a material never makes going back fail.

**Objects that are not the avatar's own are left alone.** MCB finds the avatar's own armature through the Animator's
humanoid Hips and the bones the body is skinned to, never by the name "Armature", and as many levels above the Hips as
the base model has it (an armature under a `Model` object is found where it is and never moved). A full copy of the base
used as an outfit (with its own `Armature` and `Body`), clothing bones nested in the armature, a spare `Armature (1)` or
an empty `Body (old)` are never taken for the avatar's own. A renamed armature (`Armature.004`), a renamed body
(`Body.001`) or a body moved under another object (a `Meshes` folder) is used where it is; renderer objects are never
moved. A bone a version adds is always created by MCB, even when clothing has a bone with that name: MCB's bone comes
first among the same-named objects, so animations find it, and the log names yours. When two objects could both be the
same bone or body, MCB changes nothing and names them, so you can rename the one that belongs to clothing.

**Prefabs.** Unity cannot move a bone inside a prefab instance. When a version moves a bone of the avatar (Ultirex puts
each ankle under a `TopFut` bone), MCB unpacks only the outermost prefab instance holding it, keeping nested prefabs
(outfits) linked. The avatar's own prefab instance stays unpacked after going back.
</alpha>

## Supported original bases

With XOR protection, the card lists the originals registered for the asset. Select
**Choose** to search and select them; each receives its own encrypted copy, and your
selection is reused for the next version.

Without XOR protection, avatars need the bones that every registered original
shares. Bones only some originals have, such as whiskers or a reparented chest bone,
are created when the version is applied. Accessory models registered as originals
(for example head feathers only) do not narrow this skeleton.

## Material slots

Unity keeps materials by submesh index. MCB matches them by the material slot names
the model files declare. Each custom slot takes the avatar's material from the
original slot of the same name, whatever piece layout the user's original has.
Blender's `.001` duplicate suffixes are ignored.

The card is folded by default and summarizes the matched, changed and hidden slots;
select its header to open it. It lists every custom renderer and slot. Change a slot's original slot when
the custom model's slot name is misleading; changed slots are highlighted. **Match
by names** clears your choices. For example, the Ultirex Body slot named `BodyMatt`
holds the claws and teeth, so it maps to `MiscMatt`.

- **Hidden original pieces**: renderers of the user's original model that the custom
  model replaces, such as separate claws or eye meshes of an all-pieces original.
  Applying hides them; resetting shows them again. Only renderers of the avatar's
  original model are hidden, never clothing. **Hide pieces the custom model
  replaces** adds the original's pieces missing from the custom model. Type piece
  names from other original versions and press Enter.
- **Fallback materials**: materials for slots an original lacks, such as reduced
  Quest models. Add them to the logic prefab's dependencies.

Custom renderers missing from the user's avatar are created next to its original
pieces. Resetting or switching versions restores the original materials and carries
materials the user changed on custom slots back to the original slots of the same
name.

## Modes

Modes let users switch parts of the version in MCB: a genre, dog ears, a body
modification. Modes belong to categories:

- **Pick one** categories, such as **Genre**, hold exactly one active mode. Mark the
  one new users receive with **Make default**.
- **Combine** categories, such as **Body modification**, let users turn each mode on
  or off. **On by default** decides the state new users receive.

Select **Add a genre**, **Add a body modification** or **Add a category**, then **Add
mode** in a category. Each mode has three lists:

- **Blendshapes**: select **Add blendshapes**, choose a mesh, search and select any
  number of its blendshapes, then **Add selected at 100**. Adjust each value with its
  slider or field. A blendshape any mode sets returns to 0 unless an active mode sets
  it.
- **Objects**: drop an object from the avatar or the logic prefab on **Add an object**
  and choose **Enabled** or **Disabled**. Logic objects use the installed
  `mcb logic/` prefix. Objects keep their original state unless an active mode sets
  them.
- **Animations**: drop an animation clip on **Add an animation**, such as the toggle
  animation the original avatar used. Its first frame applies while the mode is on:
  bone poses, blendshapes and objects. The clip ships with the version.

For example, Ultirex has a **Genre** category (Male, Female) whose Female mode sets
`Body` / `ulti female` to `100` and enables `mcb logic/Dynamics/BreastPhysics_female`,
and a **Body modification** category whose **Dog ears** mode plays the ear pose
animation of the original Floppy Ears toggle.

Users switch modes in the installed version's **Modes** card: a tile per mode, a
check on the active genre and a switch on combinable modes. The avatar changes as
soon as they select a tile. Choices are remembered per asset across version changes:
modes keep their state when the next version has a mode with the same **Stable ID**,
a missing genre falls back to the default, and new modes start with their default.
Keep IDs stable when only changing a label.

Modes are fixed in the built avatar. MCB removes competing animation curves for the
blendshapes and objects active modes set (and everything a **Pick one** category sets)
and adds a final constant override on the build copy. Bone poses from animations stay
in the avatar's scene pose, so the avatar's own animations of those bones keep
working. Modes are not in-game toggles.

## Dynamic normals

Select **Set up dynamic normals** to choose, for each custom mesh, the blendshapes
that recalculate their normals. The searchable picker is the one ReFit uses.
**Flexings** and **Muscles** select names containing `flex` or `muscle`; they only
add to the explicit selection. Shapes such as `ulti female` or `belly suck` can be
selected without naming rules. Missing selected shapes fail validation.

When a version with selected shapes is built, MCB also adds the flex and muscle shapes
its logic's animations move on the same meshes whose own normals are plainly wrong: they turn the
normals of more than a quarter of the mesh without moving it. The Console names them;
the selection itself does not change.

## Twisting bones

Select **Set twisting bones** to open the custom model as a ghost with its skeleton.
Click bones on the model or in the **Bones** list; **Weighted only** limits the
list to bones that deform a mesh, and the search finds any bone. **Symmetry**
selects the mirrored bone too. Drag to turn and scroll to zoom.

Each selected bone needs the bone it aims at and an up reference. A bone with exactly
one child aims at it; other bones need an explicit choice. Expand a bone to pick
them, choose the **Ultirex**, **Linear** or a **Custom** weight curve, and change the
up direction. **Confirm** saves; **Cancel** leaves the version unchanged.

Twists are generated only on the upload/play copy, after VRCFury merges clothing
armatures. Every skin weighted to the bone is processed, including clothing; skins
that only list the bone keep their mesh. Each bone adds a skinned bone, an up helper
and a VRC aim constraint.

Bone paths are matched first. Originals that reparent a named joint resolve it
through one unique skinned bone of that name; ambiguous matches fail.

A version may move bones to another parent, as Ultirex puts each ankle under a
`TopFut` bone. The avatar's own animations of those bones keep working: the upload
and play copy's controllers follow the moved bones.

## Physic

Bones whose name contains `physic` (any case) are secondary-motion chains: muscles or
soft parts that react to the avatar's movement, such as `Left triceps physic` or
`Left ass physic base` with its `Left ass physic tip`. Every bone of a chain needs the
word, its tip included. Select **Support physic** to let users of the version turn
them on; the card lists the chains found in the custom models.

Users switch **Physic** in the version options; it is off by default. When on, the
build adds PhysBones to the chains. Chains that share a parent bone share one
PhysBone rooted at that parent, which stays still. These PhysBones are always enabled
and depend on no synced parameter, so every player in the world simulates them. When
off, the build removes the chains' bones and moves their weights to the nearest
remaining parent, so the avatar carries no extra bones. A bone that another component
uses, such as a contact, a constraint or a PhysBone of the logic, is kept.

Each switch shows how many PhysBones it adds or how many bones it removes. Orbiters
Toolkit shows the whole avatar against VRChat's PC limits in its **Avatar budget** panel
over the Scene view, with the custom base's share apart from the avatar's. Players who
hide Very Poor avatars see none of an avatar's PhysBones, colliders and contacts: keep
PhysBones and contacts within 32 each for the motion to reach them.

## Squishy interaction

Bones whose name contains `interaction` (any case) are squishy chains of two bones, a
base and a tip, such as `Left thigh interaction base` and `Left thigh interaction tip`:
soft parts players can press. A bone named with both `interaction` and `physic` is
squishy. Select **Support squishy** to let users of the version turn them on; the card
lists the chains found in the custom models.

Users switch **Squishy** in the version options; it is off by default, independent of
**Physic**. When on, the build adds PhysBones that collide with players' hands: a touch
squashes the chain (PhysBone squish) and it springs back, without stretching. Grabbing
and posing are off. As for physic, chains that share a parent share one always-enabled
PhysBone that depends on no synced parameter. When off, the build removes the bones and
moves their weights to the nearest remaining parent.

## Unused blendshapes

Uploads leave out the custom base's blendshapes that nothing uses: a shape stays when
an animation of the avatar drives it (sliders, modes, correctives, gestures, clothing
links), when the avatar descriptor uses it (visemes, jaw flap, eyelids), or when it is
a standard MMD morph on `Body`, which dance worlds animate by name. A removed shape that
is set to a weight is baked into the mesh, so the avatar looks the same. Clothing keeps
all its shapes, and play mode keeps every shape.

A sculpted body carries most of its size in blendshapes: Ultirex's 380 unused shapes
took 448 MB and put it over VRChat's 500 MB uncompressed limit. Without them, it
uploads at 266 MB (106 MB to download).

## Reuse an existing store asset

A custom base version belongs to an Orbiters asset. If a listing already exists
with Gumroad or Jinxxy integration, reuse that asset ID instead of creating a second
listing. Link its avatar base as well as its original source files.

## Local preview and publishing

**See differences** reads a complete local build directly. An incomplete local build
asks you to rebuild; it does not request an unpublished download.

Publishing checks the immutable build. If a source file such as the logic prefab
changed after the build, MCB names it and offers to publish the stored build or
cancel; rebuild to include the change. Encrypted versions with several originals
upload each original as a separate package through the source-support endpoint;
an unencrypted version is one package.

<audience include="dev">

## MCP authoring

With MCP for Unity connected, use `mcb_authoring`. It uses the current MCB login;
requests and responses never contain a token.

| Action | Result |
| --- | --- |
| `inspect` | Scene target IDs, local version identities and draft/registration schemas. |
| `create_base` | Register a new custom base, or set `data.existingAssetId` to link original support to an owned listing. |
| `import_fbx` | Import an FBX into a new `Assets/` path; differing existing content is rejected. |
| `configure` | Save a typed draft: asset, source/custom models, logic prefab, version metadata, exposed shapes, customization (`physic` included), `customVeins` (a texture path) and `suggestRealistic` (renderer paths). |
| `build` | Build the saved draft into a local artifact; returns its identity, protection and required skeleton size. |
| `apply` / `reset` | Apply the exact local version identity to the target avatar, or reset it. |
| `set_mode` | Turn an installed mode on (`enabled`, default true) or off by stable ID; a **Pick one** category switches by turning another mode on. |
| `set_asset_protection` | Set an owned asset's protection: `data` `{ "assetId": 7, "protection": { "xor": false, "discordRole": true } }`. |
| `preview_publish` | Validate and fingerprint an artifact; return its files and a confirmation code. |
| `confirm_publish` | Publish the unchanged artifact after explicit user approval of the preview. |
| `status` | Poll the job ID of a pending operation. |
| `build_logic` | From a reference avatar prefab (its transforms and contacts) and an FX controller, write a logic prefab: each contact keeps its place and follows its bone through a `Target Bones` proxy that a VRCFury Armature Link merges into the avatar's bone (single-source Parent Constraints become proxies too); a Full Controller merges the FX (menu, parameters, global parameters, path rewrites). `pruneAgainst` removes clip bindings that resolve nowhere (run it on extracted copies). |
| `prepare_custom_model` | Keep the custom FBX renderers whose paths the original base has (`renames` for others), without materials and with every shape at 0. |
| `validate` | Build a hidden clone of the applied avatar with VRCFury and MCB's build steps; report proxies that did not merge into bones, contact parameters missing from the built controllers, unresolved animation paths and the SDK performance figures. |
| `update_listing` | Owner: turn a listing into a custom base (wizard installation, `custom_base` template) with an optional new name, description and avatar base (`avatarBaseId`, or `avatarBaseName` to find or create one). |
| `set_media` | Owner: upload the asset's gallery thumbnail and/or banner from PNG or JPEG files (`thumbnailPath`, `bannerPath`), as the photoshoot panel does. |
| `set_legacy_releases` | Owner: register releases distributed before MCB: `{ label, customModelHashes, cleanup: { objects, layers, parameters, rendererMap } }`. |
| `find_legacy` / `migrate_legacy` | Recognise an avatar built from a legacy release (server `identify` answers `kind: "legacy"`) and migrate it in one Undo step: renderers from the legacy model use the original base model again (bones remapped, blendshape weights kept by name), the release's objects are removed, and copies of the FX controller, expression parameters and menus without its layers and parameters replace the originals. MCB's gallery offers the same as a **Migrate avatar** notice. |
| `set_environment` | `{ environment: "development" \| "production" }`; `inspect` reports the current one. Each environment keeps its own login. `Assets/MCB/assets/<asset id>` records the environment its versions were built for (`mcb-environment.txt`) and refuses builds and publications from the other one, since asset ids differ between environments. |

`build` always uses the saved draft, even when an open creator form loaded another
version meanwhile. Builds follow the protection of the draft's asset. A trusted
creator sets it with `set_asset_protection` or `create_base` (`protection` in the
registration); the server rejects it for other creators, and rejects unencrypted or
Discord-verified uploads while the asset has no Discord role rule.

Build, apply, reset, import and registration return pending jobs. Keep polling the
same job after a client timeout. A Unity domain reload clears in-memory jobs, so
inspect local artifacts before retrying. Confirmation codes expire after 15 minutes,
are single-use, and are invalidated when the artifact changes. Obtain human approval
before `confirm_publish`.

Material slots are matched by name. A model imported without materials (Material Creation Mode: None, e.g.
Novabeast) still names its slots from the FBX file: `MaterialSlotNames` reads them and matches each submesh to the
file slot with the same triangle count, because Unity orders submeshes differently from the file (and from one
re-export of a base to the next).

Typed `extraCustomization` entries are `modes` (`categories` with `exclusive`;
`options` with `category`, `default`, `blendshapes`, `gameObjects` and `animations`
as clip GUIDs), `twistBones`,
`dynamicNormalBlendshapes`, `rendererLayout` (`renderers` with slot names per
submesh, `hide`, `fallbacks` with material GUIDs) and the `physic` flag. Unknown sibling entries survive
serialization. Assets carry `protection`; version metadata records the `protection` it was built with and, for unencrypted versions,
`skeleton` (required bone names); the server lists `discordRoleGranted` and
`discordRoles` for the signed-in member, skips the original-model hash check for
unencrypted downloads, and matches them in discovery by the avatar's transform names.

The twist weight-distribution implementation derives from Haï's MIT-licensed
Prefabulous Universal; the package includes its license and attribution.

</audience>


### Installing on a personal custom body

When an avatar's own body comes from another model than the base's original files, installing a version first downloads
it, then, in the same step as the install, records the body and puts the original base meshes on it (its own bones are
kept). A stock avatar is recognised from its model files' names and never needs the server's answer or any hashing.
For a custom body, sign in so MCB can check the versions offered for its original base, and import the base's original
model package in the project: MCB looks for it among the avatar's models and the project models named like an original
(never the whole project) and, when it is missing, says which file it needs. A body that only lives in the scene is saved
in `Assets/MCB/migrated` and migrated. If anything fails after this preparation started, the body is put back before the
error is shown.

A body on another base than the one the version was made on is not migrated when the version brings its own skeleton
(every model change is a plain advanced mesh: nothing is keyed to or patched onto the base's original file) and the
server recognises no older release of the asset on the avatar. "Another base" means none of the version's original
models is in the project, or the avatar lacks bones that original's body is skinned to (Rexouium 1.7 under a version
made on Rexouium 1.6: no `Belly`). The version then installs on the body as it is, as on a stock avatar: the bones it
needs and the avatar lacks are created under their parent at the version's rest pose, bones it places elsewhere follow
it, the pieces it hides are those of the avatar's own model, the limbs the body hangs on keep the base's pose (on a
Digitigrade rig those are not the humanoid's Planti_* legs), and going back puts every object, renderer and mesh back
from the pose ledger, a sculpted or scene-only mesh included. A personal edit of an original (the original in the
project, all of its bones on the avatar) is migrated as described above. Without signing in MCB cannot tell such a body
from an older release, so it asks to sign in first; an incomplete answer from the server is refused like a failed one.
An avatar whose armature is at another scale than the version's skeleton (a model exported in centimetres) is refused
before the version writes a bone; a body MCB migrated installs as it always did.

Going back to the original base brings back the personal body: meshes (an empty one stays empty), materials (empty slots
included), the Animator's Avatar and the descriptor's controllers, parameters and menus, but only slots that still hold
what MCB put there; a controller or menu you chose since stays. A migrated avatar with no version installed shows **Put
my body back** in the gallery. If no release is recognised, preparation performs no release cleanup: existing animator
layers, parameters and objects stay. A recognised release supplies its cleanup as before.

Discovery's `sourceFiles` may contain only a matching original set. The editor uses all `sourceVersions` when checking supported originals, with `sourceFiles` used by `OriginalBaseLibrary.Versions` when no version groups are present. A version's selected source files alone cannot establish every supported original.


### Recognising a release from its FX controller

If no model hash matches, MCB can recognise a release from its trimmed FX layer names. At least 60 percent must be present, and at least eight names (every name for lists shorter than eight). The release with the most matching names wins; ties favour the shorter list. Empty lists and avatars without an FX controller do not match. Recognition chooses the cleanup and gallery notice; an unrecognised personal body still migrates without cleanup.

The editor sends `assetId` to identify and reads definitions from optional `asset.legacyReleases`. Without that field there is no content recognition. This server response is required for content recognition and is not yet deployed. No avatar layer names are sent to the server.

#if UNITY_EDITOR
using VRC.SDKBase;
#endif
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;

// The conversion an installed version's meshes and skeleton were put in the avatar's armature units with (a
// centimetre rig), recorded when it was installed: builds, modes and going back read it here. factor 0: the version is
// in the avatar's own units.
[Serializable]
public sealed class AppliedUnits
{
    public string armaturePath;
    public float factor;
    public Vector3 position;
    public Quaternion rotation = Quaternion.identity;
    public string sourceHash;
    public string key;
    // The avatar's armature the conversion was made for.
    public Transform armature;
    // The avatar's renderers the install put the version's meshes on: what they show tells whether this record is the
    // install of this avatar (values pasted from another avatar bring that avatar's units along).
    public List<InstalledRenderer> renderers = new List<InstalledRenderer>();
}

// A renderer an install put a version's mesh on: where it was (its path from the avatar's root) and the mesh it got.
[Serializable]
public sealed class InstalledRenderer
{
    public SkinnedMeshRenderer renderer;
    public string path;
    public Mesh mesh;
}

// A face shape the avatar's descriptor named (a viseme, the jaw flap, an eyelid: slot "viseme aa", "jaw", "eyelid 0")
// that an installed version's mesh lacks: MCB named the version's own shape for it (set, "" for none), and going back to a
// mesh with the person's own shape names that again.
[Serializable]
public sealed class DescriptorShapeMemory
{
    public string slot;
    public string own;
    public string set;
}

// Represents a blendshape with a default value in creator mode.
[Serializable]
public class CreatorCorrectiveBlendshapeEntry
{
    public CorrectiveActivationType toFixType = CorrectiveActivationType.Blendshape;
    public string toFix;
    public CorrectiveActivationType fixedByType = CorrectiveActivationType.Blendshape;
    public string fixedBy;
}

[Serializable]
public class CreatorBlendshapeEntry
{
    public string name;
    public string defaultValue;
    public bool isSlider;
    public bool isSliderDefault;
    public List<CreatorCorrectiveBlendshapeEntry> correctiveBlendshapes = new List<CreatorCorrectiveBlendshapeEntry>();
}

[Serializable]
public class BlendShapeFactorLinkEntry
{
    public bool enabled = true;
    public string targetRendererPath;
    public CorrectiveActivationType toFixType = CorrectiveActivationType.Blendshape;
    public string toFix;
    public CorrectiveActivationType fixedByType = CorrectiveActivationType.Blendshape;
    public string fixedBy;
    public string factorParameterName;
}

[Serializable]
public class CreatorModelFileBuildEntry
{
    public GameObject customFbx;
    public string externalCustomFbxPath;
    public Avatar customBaseAvatar;
}

[Serializable]
public class AnimationPositionOffsetEntry
{
    public string sourceFbxPath;
    public string bonePath;
    public Vector3 offset;
}

[Serializable]
public class AvatarPathOverrideEntry
{
    public int sourceModelFileId;
    public string referenceSourcePath;
    public string referenceHash;
    public string localTargetPath;
    public string localTargetGuid;
    public string preMcbBackupToken;
    public string sourceImportKind;
    public string sourcePackagePath;
}

// This component is a pure data container for an avatar that has been modified
// by the custom base workflow. It holds only the state that needs to be saved with the scene/prefab.
[AddComponentMenu("Orbiters/My Custom Base (MCB)")]
public class MyCustomBase : MonoBehaviour
#if UNITY_EDITOR
    , IEditorOnly
#endif
{
    private const int ComponentAddedSceneMeshEffectLoops = 1;

    // --- USER CONFIGURATION ---
    [Tooltip("If checked, you must manually assign the FBX file below. If unchecked, the tool will try to find it automatically.")]
    public bool specifyCustomBaseFbx = false;

    [Tooltip("The base FBX file for this avatar. Used to find compatible custom base versions.")]
    public List<GameObject> baseFbxFiles = new List<GameObject>();

    [HideInInspector] public string mcbInstanceId = "";
    [HideInInspector] public string mcbComponentId = "";
    [HideInInspector] public string mcbServerInstanceId = "";
    [HideInInspector] public List<AvatarPathOverrideEntry> avatarPathOverrides = new List<AvatarPathOverrideEntry>();

    // --- APPLIED STATE ---
    [Tooltip("The version information of the custom base modification that is currently applied to this avatar's FBX.")]
    [HideInInspector] public CustomBaseVersion appliedCustomBaseVersion = null;

    [HideInInspector] public int appliedCustomBaseAssetId = 0;
    [Tooltip("Display name of the applied custom base, for other tools (My Avatar) to show.")]
    [HideInInspector] public string appliedCustomBaseName = "";
    [HideInInspector] public string appliedCustomBaseVersionString = "";
    [HideInInspector] public string appliedCustomBaseDefaultAviVersion = "";
    [HideInInspector] public string appliedCustomBaseSourceVersionKey = "";
    [HideInInspector] public string appliedCustomBaseDeliveryMode = "";
    // The revision of the applied version's files when they were installed (0: installed before revisions, counts as 1).
    [HideInInspector] public int appliedCustomBaseRevision = 0;

    [Tooltip("Stores the current values of the custom blendshape sliders.")]
    [HideInInspector] public List<float> blendShapeValues = new List<float>();

    [Tooltip("Stores user-customized blendshape values that override defaults (keys: blendshape names).")]
    [HideInInspector] [SerializeField] public List<string> customBlendshapeOverrideNames = new List<string>();
    
    [Tooltip("Stores user-customized blendshape values that override defaults (values: custom values).")]
    [HideInInspector] [SerializeField] public List<float> customBlendshapeOverrideValues = new List<float>();

    [Tooltip("When enabled, version switching preserves blendshape weights by name across mesh changes.")]
    [HideInInspector] [SerializeField] public bool preserveBlendshapeValuesOnVersionSwitch = true;

    [HideInInspector] [SerializeField] public bool preserveBlendshapeValuesOnVersionSwitchInitialized = false;

    [Tooltip("Enable/disable dynamic normals recalculation for blendshapes.")]
    [HideInInspector] public bool useDynamicNormals = true;

    [Tooltip("Use an A-Pose instead of T-Pose for dynamic normal calculations to prevent thigh clipping.")]
    [HideInInspector] public bool useAPoseForDynamicNormals = true;

    [Tooltip("The name of the sliders sub-menu in the VRChat expressions menu.")]
    [HideInInspector] public string slidersMenuName = "MCB sliders";

    [Tooltip("Whether the sliders GameObject is active or inactive (overriding version defaults).")]
    [HideInInspector] [SerializeField] public bool useCustomSlidersState = false;

    [Tooltip("The user-customized active state of the sliders GameObject.")]
    [HideInInspector] [SerializeField] public bool customSlidersState = true;

    [Tooltip("Whether slider selection overrides the version defaults.")]
    [HideInInspector] [SerializeField] public bool useCustomSliderSelection = false;

    [Tooltip("Stores user-customized slider selection by blendshape name.")]
    [HideInInspector] [SerializeField] public List<string> customSliderSelectionNames = new List<string>();

    [Tooltip("Persistent blendshape factor links that are applied to VRCFury built controllers during preprocess.")]
    [HideInInspector] [SerializeField] public List<BlendShapeFactorLinkEntry> blendShapeFactorLinks = new List<BlendShapeFactorLinkEntry>();

    [Tooltip("Serialized cache of applied version blendshape definitions used for build-time corrective links.")]
    [HideInInspector] [SerializeField] public List<CreatorBlendshapeEntry> appliedVersionBlendshapeLinksCache = new List<CreatorBlendshapeEntry>();

    [Tooltip("Serialized cache of applied version bone position offsets used to compensate animation clips at build time.")]
    [HideInInspector] [SerializeField] public List<AnimationPositionOffsetEntry> appliedVersionAnimationPositionOffsetsCache = new List<AnimationPositionOffsetEntry>();

    [HideInInspector] [SerializeField] public int pendingSceneMeshDotEffectLoops = 0;

    // --- CREATOR MODE PERSISTENT DATA ---
    [HideInInspector] public bool isCreatorMode = false;
    [HideInInspector] public GameObject customFbxForCreator;
    [HideInInspector] public Avatar customBaseAvatarForCreatorProp;
    [HideInInspector] public List<CreatorModelFileBuildEntry> modelFileBuildEntries = new List<CreatorModelFileBuildEntry>();
    [HideInInspector] public GameObject avatarLogicPrefab;
    [HideInInspector] public bool useAdvancedMeshReplacementForCreator = true;
    [HideInInspector] public bool useHdiffFbxDeltaForCreator = true;
    [HideInInspector] public bool includeCustomVeinsForCreator = false;
    [HideInInspector] public Texture2D customVeinsNormalMap;
    [HideInInspector] public bool includeDynamicNormalsBodyForCreator = false;
    [HideInInspector] public bool includeDynamicNormalsFlexingForCreator = false;
    [HideInInspector] public VersionCustomization creatorCustomization = new VersionCustomization();
    // Trusted creators can publish one plain package verified by a Discord role instead of per-original XOR payloads.
    [HideInInspector] public string creatorAuthoringDraftJson;
    [HideInInspector] public VersionCustomization appliedCustomization = new VersionCustomization();
    [HideInInspector] public List<GameObject> nativeMeshGeneratedBones = new List<GameObject>();
    [HideInInspector] public List<NativeMeshOriginalParent> nativeMeshOriginalParents = new List<NativeMeshOriginalParent>();
    [HideInInspector] public List<GameObject> nativeGeneratedRenderers = new List<GameObject>();
    [HideInInspector] public List<NativeRendererOriginalState> nativeRendererOriginalStates = new List<NativeRendererOriginalState>();
    // The avatar's own original models while a version is applied. An unencrypted version names only the model it was
    // built from, so neither its source files nor the asset's may stand in for this avatar's originals.
    [HideInInspector] public List<GameObject> versionOriginalModels = new List<GameObject>();
    [HideInInspector] public List<ModeChoice> modeChoices = new List<ModeChoice>();
    [HideInInspector] public List<BlendshapeMemory> blendshapeMemory = new List<BlendshapeMemory>();
    [HideInInspector] public LegacyOriginal legacyOriginal = new LegacyOriginal();
    // The person's own pose, hierarchy and renderer state from before the installed version (restored on going back).
    [HideInInspector] public PoseLedger poseLedger = new PoseLedger();
    // The armature units the installed version was put in (see AppliedUnits).
    [HideInInspector] public AppliedUnits appliedUnits = new AppliedUnits();
    // The descriptor's face shapes an installed version's mesh lacks, with the version's own named instead (see DescriptorShapeMemory).
    [HideInInspector] public List<DescriptorShapeMemory> descriptorShapes = new List<DescriptorShapeMemory>();
    // The model (or prefab) this avatar's skeleton comes from, as found by its first install: its rest is the reference
    // the person's posing is measured against (also once the avatar's prefab is unpacked).
    [HideInInspector] public GameObject poseReference;
    [HideInInspector] public List<PoseReferenceBone> poseReferenceRest = new List<PoseReferenceBone>();
    // Materials an installed version put custom veins on (each records its values from before, see MaterialService).
    [HideInInspector] public List<Material> veinMaterials = new List<Material>();
    // What each of those materials had before the veins (MaterialService's record), restored through the Material API.
    [HideInInspector] public List<VeinMaterialRecord> veinRecords = new List<VeinMaterialRecord>();
    // Physic of versions that support it (secondary-motion PhysBones). Off: the build strips those bones instead.
    [HideInInspector] public bool physicEnabled;
    // Squishy chains of versions that support them. Off: the build strips those bones instead.
    [HideInInspector] public bool squishyEnabled;
    [HideInInspector] public List<ModeOriginalObject> modeOriginalObjects = new List<ModeOriginalObject>();
    [HideInInspector] public List<ModeOriginalShape> modeOriginalShapes = new List<ModeOriginalShape>();
    [HideInInspector] public List<ModeOriginalProperty> modeOriginalProperties = new List<ModeOriginalProperty>();
    [HideInInspector] public bool includeSuggestRealisticForCreator = false;
    [HideInInspector] public List<string> suggestRealisticMeshPathsForCreator = new List<string>();
    [HideInInspector] public List<CreatorBlendshapeEntry> customBlendshapesForCreator = new List<CreatorBlendshapeEntry>();
    // XMuscles correctives baked in Blender, as the exports reported them (see MuscleCorrectiveStore).
    [HideInInspector] public MuscleCorrectiveSet muscleCorrectives = new MuscleCorrectiveSet();

    private void Reset()
    {
        pendingSceneMeshDotEffectLoops = ComponentAddedSceneMeshEffectLoops;
    }
}

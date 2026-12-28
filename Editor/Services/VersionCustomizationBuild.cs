using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Orbiters.Toolkit.Editor.Animations;
using Orbiters.Toolkit.Editor.VRChat;
using Orbiters.Toolkit.Editor.VRChat.Attachments;
using Orbiters.Toolkit.Editor.VRChat.BlendShapes;
using Orbiters.Toolkit.Editor.VRChat.Build;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDKBase.Editor.BuildPipeline;

/// <summary>
/// Capture on the build copy before armature merges; lock the modes' values after the correctives and before the clothing
/// links (which then copy the locked values onto clothing too); apply the rest (re-oriented bones, twists, pruning, physic)
/// after every animation-adding step.
/// </summary>
public static class VersionCustomizationBuild
{
    private sealed class Property
    {
        public Transform Target;
        public Type Type;
        public string Name;
        public float Value;
        // Where it was and the weight it had when the build began, for the lock to tell what became of it.
        public string Path;
        public float Captured;
    }
    private sealed class Plan
    {
        public readonly List<Property> Properties = new List<Property>();
        public readonly List<TwistBoneService.Target> Twists = new List<TwistBoneService.Target>();
        // Chain kinds the version supports: true adds PhysBones to their chains, false strips them.
        public readonly Dictionary<PhysicService.Kind, bool> Chains = new Dictionary<PhysicService.Kind, bool>();
        public readonly Dictionary<PhysicService.Kind, PhysBoneSettings> Settings = new Dictionary<PhysicService.Kind, PhysBoneSettings>();
        // The custom base's renderers: the blendshapes nothing uses leave their meshes.
        public readonly List<SkinnedMeshRenderer> Base = new List<SkinnedMeshRenderer>();
        // Bones resting in another frame than on the original base model: animations written for that model are turned.
        public Dictionary<Transform, BoneFrameRetarget.Frame> Frames = new Dictionary<Transform, BoneFrameRetarget.Frame>();
        // The same for the model the version was made on, where its bones rest otherwise than the avatar's original: the
        // version's own animations were written for it.
        public Dictionary<Transform, BoneFrameRetarget.Frame> VersionFrames = new Dictionary<Transform, BoneFrameRetarget.Frame>();
        public bool Reorients => Frames.Count > 0 || VersionFrames.Count > 0;
        // The locked values the avatar's own animations write, right after VRCFury built them: others are added later by
        // build steps (face tracking, correctives) that the lock then overrides.
        public HashSet<(string, Type, string)> OwnAnimated;
        public bool Locked, Applied;
    }
    // The build's plan (BuildContext.State): Capture makes it, the later steps of the same build read it.
    private sealed class Planned { public Plan Plan; }
    // Re-exported bone rolls (Ultirex V5.1's toes: 100–180°); pose differences kept by the version stay well below.
    private const float ReorientedAngle = 20f;
    // Objects whose build applied MCB's plan already: building one again (Play Mode builds the scene's avatar, which then
    // keeps what the first build did) changes nothing more. Only this verdict outlives a build.
    private static readonly ConditionalWeakTable<GameObject, Plan> AppliedBuilds = new ConditionalWeakTable<GameObject, Plan>();

    // The plan of the build of avatar under way (a caller running the steps by hand gets a build of its own), or null.
    private static Plan PlanOf(GameObject avatar) => BuildContext.Of(avatar)?.State<Planned>().Plan;

    public static void Capture(GameObject avatar)
    {
        if (AppliedBuilds.TryGetValue(avatar, out _)) return;
        var owner = avatar.GetComponentInChildren<MyCustomBase>(true);
        if (owner == null || owner.appliedCustomBaseAssetId <= 0) return;
        FollowHeldBones(avatar.transform);
        var plan = new Plan();
        plan.Base.AddRange(MCBReFitIntegration.GetCustomBaseRenderers(owner));
        plan.Frames = ReorientedBones(owner, avatar.transform, plan.Base);
        plan.VersionFrames = VersionReorientedBones(owner, avatar.transform, plan.Base);
        BuildContext.For(avatar).State<Planned>().Plan = plan;
        var config = owner.appliedCustomization;
        if (config == null)
        {
            if (plan.Reorients) AttachmentAnimationBuild.Prepare(avatar);
            return;
        }
        config.Validate();
        if (config.modes.options.Count > 0)
        {
            // Bone poses and other animated values were applied to the scene with the modes; the build keeps them.
            // Blendshapes and objects are locked against the avatar's own animations.
            var enabled = ModeService.EnabledIds(owner);
            McbLogicHealth.ValidateForBuild(owner, avatar.transform, config.modes, enabled);
            var modes = ModeService.BuildPlan(avatar.transform, config.modes, enabled);
            foreach (var shape in modes.LockedShapes)
            {
                var target = AvatarPaths.Renderer(avatar.transform, shape.mesh)?.transform;
                if (target == null) continue;
                var renderer = target.GetComponent<SkinnedMeshRenderer>();
                int index = renderer != null && renderer.sharedMesh != null ? renderer.sharedMesh.GetBlendShapeIndex(shape.name) : -1;
                var property = new Property { Target = target, Type = typeof(SkinnedMeshRenderer), Name = "blendShape." + shape.name,
                    Value = ModeService.ShapeValue(owner, modes, shape, renderer), Path = AnimationUtility.CalculateTransformPath(target, avatar.transform),
                    Captured = float.NaN };
                plan.Properties.Add(property);
                // The build copy takes the mode's weight now, before any blendshape optimizer bakes shapes nothing animates
                // (VRCFury's, at -10000): whatever bakes it bakes the mode's value, not the scene's.
                Settle(renderer, index, property);
            }
            foreach (string path in modes.LockedObjects)
            {
                var target = AvatarPaths.Find(avatar.transform, path);
                if (target == null) continue;
                bool active = modes.Objects[path] ?? owner.modeOriginalObjects.FirstOrDefault(o => o.target == target.gameObject)?.active ?? target.gameObject.activeSelf;
                plan.Properties.Add(new Property { Target = target, Type = typeof(GameObject), Name = "m_IsActive", Value = active ? 1 : 0, Path = path });
            }
        }
        foreach (var twist in config.twistBones) plan.Twists.Add(TwistBoneService.Resolve(avatar.transform, twist));
        foreach (var kind in PhysicService.Kind.All)
            if (kind.SupportedBy(config)) { plan.Chains[kind] = kind.EnabledOn(owner); plan.Settings[kind] = kind.SettingsOf(config); }
        var moved = MovedBones(owner, avatar.transform);
        // Own every authored controller graph too, including avatars that do not use VRCFury. Stripping physic keeps
        // its meshes in that build data.
        if (plan.Properties.Count > 0 || plan.Chains.ContainsValue(false) || moved.Count > 0 || plan.Reorients)
        {
            var build = AttachmentAnimationBuild.Prepare(avatar);
            // The version reparented these bones; the avatar's own animations still use their former paths.
            build.Moved(moved);
        }
    }

    /// <summary>
    /// Gives the build copy the modes' blendshape weights again right before VRCFury builds it (its Blendshape Optimizer
    /// bakes every shape no animation moves yet): a step since <see cref="Capture"/> may have changed them.
    /// </summary>
    public static void Settle(GameObject avatar)
    {
        var plan = PlanOf(avatar);
        if (plan == null || plan.Locked) return;
        foreach (var property in plan.Properties.Where(p => p.Type == typeof(SkinnedMeshRenderer)))
        {
            var renderer = property.Target != null && property.Target.IsChildOf(avatar.transform) ? property.Target.GetComponent<SkinnedMeshRenderer>() : null;
            int index = renderer != null && renderer.sharedMesh != null ? renderer.sharedMesh.GetBlendShapeIndex(property.Name.Substring("blendShape.".Length)) : -1;
            // Baked since Capture by a step before this one: at a weight nobody can tell now, so the lock stops the build.
            if (renderer != null && renderer.sharedMesh != null && index < 0) property.Captured = float.NaN;
            Settle(renderer, index, property);
        }
    }

    // Sets the mode's weight on the build copy's shape and records it: what an optimizer bakes from here on.
    private static void Settle(SkinnedMeshRenderer renderer, int index, Property property)
    {
        if (renderer == null || index < 0) return;
        renderer.SetBlendShapeWeight(index, property.Value);
        property.Captured = renderer.GetBlendShapeWeight(index);
    }

    /// <summary>
    /// The version's own animations name its bones by its own skeleton's paths: those the avatar keeps elsewhere (Rexouium
    /// 1.7's ears, on "HeadGRP") are given where they are, in the logic's Full Controllers on the build copy. Before VRCFury:
    /// it merges the animations, and one of a path that is not there plays nothing. <see cref="VersionUnitsBuild"/> puts their
    /// values below what holds the bone.
    /// </summary>
    internal static void FollowHeldBones(Transform avatar)
    {
        var held = NativeMeshPayloadService.HeldBones(avatar);
        if (held.Count == 0) return;
        foreach (var logic in McbLogicHealth.DirectLogicRoots(avatar))
            foreach (var (component, _, kind) in VrcFury.Features(logic.gameObject))
            {
                if (kind != "FullController") continue;
                using var serialized = new SerializedObject(component);
                var rules = serialized.FindProperty("content.rewriteBindings");
                if (rules == null || !rules.isArray) continue;
                // After the logic's own rules, which VRCFury applies first, one after the other.
                // The deepest bones first: once a bone's parent has its path on the avatar, no rule knows the bone any more.
                foreach (var bone in held)
                {
                    rules.arraySize++;
                    var rule = rules.GetArrayElementAtIndex(rules.arraySize - 1);
                    rule.FindPropertyRelative("from").stringValue = bone.VersionPath;
                    rule.FindPropertyRelative("to").stringValue = bone.Path;
                    rule.FindPropertyRelative("delete").boolValue = false;
                }
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
        MCBLogger.Log($"[MCB] The version's animations follow {held.Count} bone(s) your avatar keeps on its own holder: {string.Join(", ", held.Select(h => h.Bone.name))}.");
    }

    /// <summary>Bones the applied version moved to another parent, with the path they had on the original avatar.</summary>
    internal static List<(Transform target, string formerPath)> MovedBones(MyCustomBase owner, Transform root)
    {
        var original = new Dictionary<Transform, Transform>();
        foreach (var record in owner.nativeMeshOriginalParents)
            if (record?.target != null && record.parent != null && record.target.IsChildOf(root)) original[record.target] = record.parent;
        string Former(Transform t, int depth)
        {
            if (depth > 256) throw new InvalidOperationException("The recorded original skeleton has a parent cycle at " + t.name + ".");
            var parent = original.TryGetValue(t, out var recorded) ? recorded : t.parent;
            return parent == null || parent == root ? t.name : Former(parent, depth + 1) + "/" + t.name;
        }
        return original.Keys.Select(t => (t, Former(t, 0))).Where(m => m.Item2 != AnimationUtility.CalculateTransformPath(m.t, root)).ToList();
    }

    /// <summary>
    /// The custom base's bones whose frame turned from the original base model's (the base FBX with its skeleton), compared in the
    /// avatar's applied pose: a re-exported model can roll bones while keeping their shape, and the avatar's animations,
    /// written for the original, store absolute rotations. Humanoid bones are posed through muscles and stay out.
    /// </summary>
    internal static Dictionary<Transform, BoneFrameRetarget.Frame> ReorientedBones(MyCustomBase owner, Transform root, IEnumerable<SkinnedMeshRenderer> renderers)
    {
        var bones = BaseBones(root, renderers);
        return Turned(FramesFrom(OriginalRest(owner, bones), root, bones));
    }

    /// <summary>
    /// The custom base's bones whose frame turned from the model the version was made on (the humanoid Avatar it ships), when
    /// the avatar's own original rests them otherwise: Ultirex V5's toe animations are written for Rexouium 1.6, whose toes
    /// are rolled 180° from its own and from Rexouium 1.7's, and turned the toes over on a 1.7.
    /// </summary>
    internal static Dictionary<Transform, BoneFrameRetarget.Frame> VersionReorientedBones(MyCustomBase owner, Transform root, IEnumerable<SkinnedMeshRenderer> renderers)
    {
        var none = new Dictionary<Transform, BoneFrameRetarget.Frame>();
        string folder = VersionUnitsBuild.VersionFolder(owner);
        var madeOn = folder != null ? AssetDatabase.LoadAssetAtPath<Avatar>(MCBUtils.CombineUnityPath(MCBUtils.ToUnityPath(folder), MCBUtils.DEFAULT_AVATAR_NAME)) : null;
        if (madeOn == null) return none;
        var bones = BaseBones(root, renderers);
        return VersionFrames(ThroughHolders(RestOf(madeOn), NativeMeshPayloadService.HeldBones(root)), OriginalRest(owner, bones), root, bones);
    }

    // The version's animations of a bone the avatar keeps on its own holder are below that holder by now (VersionUnitsBuild):
    // the holder is no turn of the bone's frame.
    internal static Dictionary<string, (Quaternion parent, Quaternion bone)> ThroughHolders(Dictionary<string, (Quaternion parent, Quaternion bone)> rest,
        IEnumerable<NativeMeshPayloadService.HeldBone> held)
    {
        foreach (var bone in held)
            if (rest.TryGetValue(bone.Bone.name, out var at)) rest[bone.Bone.name] = (at.parent * bone.Holder.Rotation, at.bone);
        return rest;
    }

    internal static Dictionary<Transform, BoneFrameRetarget.Frame> VersionFrames(Dictionary<string, (Quaternion parent, Quaternion bone)> madeOn,
        Dictionary<string, (Quaternion parent, Quaternion bone)> originalRest, Transform root, List<Transform> bones)
    {
        var original = FramesFrom(originalRest, root, bones);
        return Turned(FramesFrom(madeOn, root, bones)
            .Where(f => !original.TryGetValue(f.Key, out var own) || Differ(own.Left, f.Value.Left) || Differ(own.Right, f.Value.Right))
            .ToDictionary(f => f.Key, f => f.Value));
    }

    private static bool Differ(Quaternion a, Quaternion b) => Quaternion.Angle(a, b) > ReorientedAngle;

    private static Dictionary<Transform, BoneFrameRetarget.Frame> Turned(Dictionary<Transform, BoneFrameRetarget.Frame> frames) =>
        frames.Where(f => Differ(f.Value.Left, Quaternion.identity) || Differ(f.Value.Right, Quaternion.identity)).ToDictionary(f => f.Key, f => f.Value);

    private static List<Transform> BaseBones(Transform root, IEnumerable<SkinnedMeshRenderer> renderers) =>
        renderers.Where(r => r != null).SelectMany(r => r.bones).Where(b => b != null && b != root && b.IsChildOf(root)).Distinct().ToList();

    // The base model with this skeleton: a manually listed or recorded model can be a prop (a face tracking debug panel).
    private static Dictionary<string, (Quaternion parent, Quaternion bone)> OriginalRest(MyCustomBase owner, IEnumerable<Transform> bones)
    {
        var model = AvatarBaseModels.WithSkeleton(owner.baseFbxFiles, bones);
        if (model == null) return new Dictionary<string, (Quaternion parent, Quaternion bone)>();
        Quaternion Rest(Transform t) => Quaternion.Inverse(model.transform.rotation) * t.rotation;
        return model.GetComponentsInChildren<Transform>(true).Where(t => t.parent != null).GroupBy(t => t.name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (Rest(g.First().parent), Rest(g.First())), StringComparer.Ordinal);
    }

    /// <summary>
    /// Each bone's rest rotation and its parent's, relative to the model's root, from the pose a humanoid Avatar was made in.
    /// </summary>
    internal static Dictionary<string, (Quaternion parent, Quaternion bone)> RestOf(Avatar avatar)
    {
        // The parents' names are in the asset only: SkeletonBone keeps them internal.
        var skeleton = new SerializedObject(avatar).FindProperty("m_HumanDescription.m_Skeleton");
        var bones = new Dictionary<string, (string parent, Quaternion local)>(StringComparer.Ordinal);
        for (int i = 0; skeleton != null && i < skeleton.arraySize; i++)
        {
            var bone = skeleton.GetArrayElementAtIndex(i);
            string name = bone.FindPropertyRelative("m_Name").stringValue;
            if (!bones.ContainsKey(name)) bones[name] = (bone.FindPropertyRelative("m_ParentName").stringValue, bone.FindPropertyRelative("m_Rotation").quaternionValue);
        }
        Quaternion Rest(string name, int depth)
        {
            if (depth > 256) throw new InvalidOperationException("The skeleton of " + avatar.name + " has a parent cycle at " + name + ".");
            // The first bone is the model itself: rests are relative to it.
            return string.IsNullOrEmpty(name) || !bones.TryGetValue(name, out var bone) || string.IsNullOrEmpty(bone.parent)
                ? Quaternion.identity : Rest(bone.parent, depth + 1) * bone.local;
        }
        return bones.Where(b => !string.IsNullOrEmpty(b.Value.parent))
            .ToDictionary(b => b.Key, b => (Rest(b.Value.parent, 0), Rest(b.Key, 0)), StringComparer.Ordinal);
    }

    private static Dictionary<Transform, BoneFrameRetarget.Frame> FramesFrom(Dictionary<string, (Quaternion parent, Quaternion bone)> authored, Transform root, IEnumerable<Transform> bones)
    {
        var frames = new Dictionary<Transform, BoneFrameRetarget.Frame>();
        var animator = root.GetComponent<Animator>();
        var humanoid = new HashSet<string>(animator != null && animator.avatar != null && animator.avatar.isHuman
            ? animator.avatar.humanDescription.human.Select(h => h.boneName) : Enumerable.Empty<string>(), StringComparer.Ordinal);
        Quaternion Rest(Transform t) => Quaternion.Inverse(root.rotation) * t.rotation;
        foreach (var bone in bones)
            if (!humanoid.Contains(bone.name) && bone.parent != null && authored.TryGetValue(bone.name, out var before))
                frames[bone] = BoneFrameRetarget.Frame.Between(before.parent, before.bone, Rest(bone.parent), Rest(bone));
        return frames;
    }

    // After VRCFury: its merged controllers (the logic's own animations included) are build copies by now.
    // The clips turned leave the list.
    private static void Reorient(GameObject avatar, List<AnimationClip> clips, Dictionary<Transform, BoneFrameRetarget.Frame> frames)
    {
        if (frames.Count == 0) return;
        var byPath = new Dictionary<string, BoneFrameRetarget.Frame>(StringComparer.Ordinal);
        foreach (var pair in frames)
            if (pair.Key != null && pair.Key.IsChildOf(avatar.transform)) byPath[AnimationUtility.CalculateTransformPath(pair.Key, avatar.transform)] = pair.Value;
        int changed = clips.RemoveAll(clip => BoneFrameRetarget.Retarget(new[] { clip }, byPath) > 0);
        if (changed > 0) MCBLogger.Log("[MCB] " + changed + " animations follow the custom base's re-oriented bones (" + string.Join(", ", frames.Keys.Where(k => k != null).Select(k => k.name).Take(6)) + (frames.Count > 6 ? "…" : "") + ").");
    }

    /// <summary>Notes which locked values the avatar's own animations write, once VRCFury built them (see <see cref="Lock"/>).</summary>
    public static void Survey(GameObject avatar)
    {
        var plan = PlanOf(avatar);
        if (plan == null || plan.Locked || plan.Properties.Count == 0) return;
        var locked = new HashSet<(string, Type, string)>(plan.Properties.Where(p => p.Target != null && p.Target.IsChildOf(avatar.transform))
            .Select(p => (AnimationUtility.CalculateTransformPath(p.Target, avatar.transform), p.Type, p.Name)));
        plan.OwnAnimated = new HashSet<(string, Type, string)>(Animated(avatar).Where(locked.Contains));
    }

    private static IEnumerable<(string, Type, string)> Animated(GameObject avatar) =>
        BlendShapeLinkEngine.CollectBuiltControllers(avatar).SelectMany(c => c.animationClips).Where(c => c != null).Distinct()
            .SelectMany(AnimationUtility.GetCurveBindings).Select(b => (b.path, b.type, b.propertyName));

    /// <summary>
    /// Locks the enabled modes' blendshapes and objects: the renderers' weights, no other animation writing them, and a
    /// constant override layer. Runs before the clothing links (refits, Follow Body Blendshapes, accessories), so they copy
    /// the locked values onto the clothing shapes too.
    /// </summary>
    public static void Lock(GameObject avatar)
    {
        var plan = PlanOf(avatar);
        if (plan == null || plan.Locked) return;
        var properties = new Dictionary<(string, Type, string), float>();
        // What would upload otherwise than the modes say (a shape baked at another weight, an object the mode turns on that
        // another step removed): the build stops before anything is locked, saying what and what to do.
        var wrong = plan.Properties.Select(p => Unlockable(avatar, p, out _, out bool stops) is string message && stops ? message : null).Where(m => m != null).ToList();
        if (wrong.Count > 0) throw new AvatarProblemException(string.Join(" ", wrong));
        foreach (var property in plan.Properties)
        {
            // What another tool took away before the lock cannot be locked: Rexouium 1.7's scenes carry VRCFury's Blendshape
            // Optimizer, which bakes every shape no animation moves yet at -10000, the modes' ones at the weight Capture and
            // Settle gave them (nothing to say); a mesh another step merged keeps the weight it had then (said).
            string gone = Unlockable(avatar, property, out int index, out _);
            if (gone != null)
            {
                if (gone.Length > 0) Debug.LogWarning(gone, avatar);
                continue;
            }
            string path = AnimationUtility.CalculateTransformPath(property.Target, avatar.transform);
            properties[(path, property.Type, property.Name)] = property.Value;
            if (property.Type == typeof(GameObject)) property.Target.gameObject.SetActive(property.Value > .5f);
            else property.Target.GetComponent<SkinnedMeshRenderer>().SetBlendShapeWeight(index, property.Value);
        }
        var controllers = BlendShapeLinkEngine.CollectBuiltControllers(avatar).ToArray();
        var overridden = new HashSet<(string, Type, string)>();
        foreach (var clip in controllers.SelectMany(c => c.animationClips).Where(c => c != null).Distinct())
        {
            // Remove all competing writers, including additive layers. A final override writes the fixed values once.
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                var key = (binding.path, binding.type, binding.propertyName);
                if (!properties.ContainsKey(key)) continue;
                AnimationUtility.SetEditorCurve(clip, binding, null);
                if (plan.OwnAnimated != null && !plan.OwnAnimated.Contains(key)) overridden.Add(key);
            }
        }
        // Animations other build steps added (My Avatar's face tracking, another tool's layers) lose to the mode: say so.
        foreach (var key in overridden)
            Debug.LogWarning("[MCB] The enabled modes keep " + (key.Item2 == typeof(GameObject) ? "object '" + key.Item1 + "' " + (properties[key] > .5f ? "on" : "off")
                : "blendshape '" + key.Item3.Substring("blendShape.".Length) + "' of '" + key.Item1 + "' at " + properties[key]) +
                ", which a build step after VRCFury also animates (face tracking or another tool): the mode overrides those animations.", avatar);
        foreach (var controller in controllers.Where(c => properties.Count > 0))
        {
            var clip = new AnimationClip { name = "MCB Modes", hideFlags = HideFlags.HideInHierarchy };
            foreach (var property in properties)
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(property.Key.Item1, property.Key.Item2, property.Key.Item3), AnimationCurve.Constant(0, 1, property.Value));
            var machine = new AnimatorStateMachine { name = "MCB Modes", hideFlags = HideFlags.HideInHierarchy };
            if (AssetDatabase.Contains(controller)) { AssetDatabase.AddObjectToAsset(clip, controller); AssetDatabase.AddObjectToAsset(machine, controller); }
            var state = machine.AddState("Locked modes"); state.motion = clip; state.writeDefaultValues = UsesWriteDefaults(controller); machine.defaultState = state;
            controller.AddLayer(new AnimatorControllerLayer { name = "MCB Modes", stateMachine = machine, defaultWeight = 1, blendingMode = AnimatorLayerBlendingMode.Override });
        }
        plan.Locked = true;
    }

    /// <summary>
    /// Why <paramref name="property"/> cannot be locked on this build (a message saying what the avatar uploads with, or ""
    /// when it changes nothing), or null when it can; <paramref name="index"/> is the blendshape's index then.
    /// <paramref name="stops"/>: the avatar would upload otherwise than the mode says, so the build must stop.
    /// </summary>
    private static string Unlockable(GameObject avatar, Property property, out int index, out bool stops)
    {
        index = -1;
        stops = false;
        string where = property.Path ?? property.Target?.name ?? "?";
        if (property.Type == typeof(GameObject))
        {
            if (property.Target != null && property.Target.IsChildOf(avatar.transform)) return null;
            // Off is what the mode wants: gone is the same.
            if (property.Value <= .5f) return "";
            stops = true;
            return "Another build step removed object '" + where + "', which the enabled modes turn on, before MCB locks the modes: the avatar would " +
                   "upload without it. Remove or change the tool that deletes that object, or pick other modes in MCB.";
        }
        string shape = property.Name.Substring("blendShape.".Length);
        var renderer = property.Target != null && property.Target.IsChildOf(avatar.transform) ? property.Target.GetComponent<SkinnedMeshRenderer>() : null;
        if (renderer == null || renderer.sharedMesh == null)
            return "[MCB] The version's mode value for blendshape '" + shape + "' was not applied: another build step removed or merged mesh '" + where +
                   "' before MCB locks the modes. It had the mode's weight then, but nothing keeps the avatar's animations from changing it.";
        index = renderer.sharedMesh.GetBlendShapeIndex(shape);
        if (index >= 0) return null;
        // Baked into the mesh at the weight Capture and Settle gave the build copy: the mode's own value.
        if (!float.IsNaN(property.Captured) && Mathf.Abs(property.Captured - property.Value) < .5f) return "";
        stops = true;
        return "Blendshape '" + shape + "' of '" + where + "' was baked into the mesh " + (float.IsNaN(property.Captured) ? "at a weight MCB did not set"
                   : "at " + property.Captured.ToString("0.#")) + " instead of the mode's " + property.Value.ToString("0.#") + " by a tool that runs before MCB's modes " +
               "(a blendshape optimizer): the avatar would upload with the wrong shape. Turn that tool's optimizing of '" + shape + "' off (or let it run after " +
               "VRCFury), then build again.";
    }

    // The lock's state follows the controller's Write Defaults, as VRCFury set them for the avatar before this layer was
    // added. A Write Defaults off state that always plays keeps Unity from putting the controller's Write Defaults on
    // animations back to their rest values: on such an avatar every VRCFury toggle turned on and never off again (Ultirex V5
    // on a stock Rexouium and on a migrated Ultirex V4, 2026-11-14). Its clip writes every value it locks, so the setting
    // changes nothing for those. Direct blend trees and additive layers always use Write Defaults on: they don't count.
    private static bool UsesWriteDefaults(AnimatorController controller)
    {
        int on = 0, off = 0;
        var machines = new Stack<AnimatorStateMachine>(controller.layers
            .Where(l => l.syncedLayerIndex < 0 && l.blendingMode != AnimatorLayerBlendingMode.Additive && l.stateMachine != null).Select(l => l.stateMachine));
        var seen = new HashSet<AnimatorStateMachine>();
        while (machines.Count > 0)
        {
            var machine = machines.Pop();
            if (!seen.Add(machine)) continue;
            foreach (var child in machine.states)
            {
                if (child.state == null || child.state.motion is BlendTree tree && tree.blendType == BlendTreeType.Direct) continue;
                if (child.state.writeDefaultValues) on++; else off++;
            }
            foreach (var sub in machine.stateMachines) if (sub.stateMachine != null) machines.Push(sub.stateMachine);
        }
        return on >= off;
    }

    public static void Apply(GameObject avatar)
    {
        var plan = PlanOf(avatar);
        if (plan == null || plan.Applied) return;
        Lock(avatar);
        if (plan.Reorients)
        {
            // A clip was written for one model: the ones turned for the version's are not turned again for the avatar's.
            var clips = BlendShapeLinkEngine.CollectBuiltControllers(avatar).SelectMany(c => c.animationClips).Where(AttachmentAnimationBuild.IsBuildData).Distinct().ToList();
            Reorient(avatar, clips, plan.VersionFrames);
            Reorient(avatar, clips, plan.Frames);
        }
        // The animations are final from here: the unused blendshapes leave the meshes before the twist and physic copy them.
        TwistBoneService.Generate(avatar, plan.Twists, PruneBlendShapes(avatar, plan));
        // After armature links: clothing merged onto the chains is rebound with the body.
        var stripped = plan.Chains.Where(pair => !pair.Value).Select(pair => pair.Key).ToList();
        if (stripped.Count > 0) PhysicService.Strip(avatar, stripped, AttachmentAnimationBuild.Prepare(avatar).Keep);
        foreach (var pair in plan.Chains.Where(pair => pair.Value)) PhysicService.AddPhysBones(avatar, pair.Key, plan.Settings[pair.Key]);
        plan.Applied = true;
        AppliedBuilds.Remove(avatar);
        AppliedBuilds.Add(avatar, plan);
    }

    // Several hundred MB on a sculpted body (Ultirex: 380 unused shapes, 448 MB), over VRChat's upload limits. Play mode
    // keeps them: it uploads nothing and enters faster.
    private static Dictionary<SkinnedMeshRenderer, Mesh> PruneBlendShapes(GameObject avatar, Plan plan)
    {
        var copies = new Dictionary<SkinnedMeshRenderer, Mesh>();
        if (EditorApplication.isPlayingOrWillChangePlaymode) return copies;
        int removed = 0;
        foreach (var renderer in plan.Base.Where(r => r != null && r.sharedMesh != null && r.transform.IsChildOf(avatar.transform)))
        {
            int before = renderer.sharedMesh.blendShapeCount;
            var copy = BlendShapePruning.Prune(avatar, renderer);
            if (copy == null) continue;
            removed += before - copy.blendShapeCount;
            copies.Add(renderer, copy);
        }
        if (removed > 0) MCBLogger.Log("[MCB] " + removed + " unused blendshapes left the custom base's meshes (" + copies.Count + " renderers).");
        return copies;
    }
}

// MCB's steps in Orbiters' build (Toolkit's AvatarBuildPipeline), each in the phase the Toolkit keeps where its SDK
// callback ran: the capture (formerly -10105: before ReFit's kept fits, which shared the number and ran second, and the
// Toolkit's attachments -10100), the survey (-9500: after VRCFury and the Toolkit's reading of the animations it built,
// before My Avatar's -9010), the apply (-8800: after Follow Body Blendshapes and the accessories' finish, before My
// Avatar's -1100). A phase is a place among every tool's callbacks, so the steps name no other step. The lock (-8970) and
// the correctives (-9000) stay SDK callbacks: no phase sits between My Avatar's -9005 and ReFit's -8960.
internal static class McbBuildSteps
{
    /// <summary>Whether a step that stops the build also says why in a window (the SDK's own only names the step). Tests turn it off.</summary>
    internal static bool ShowFailures = !Application.isBatchMode;

    /// <summary>
    /// Runs one of MCB's build steps. One that fails stops the build (the avatar would upload half changed) and says what
    /// failed and what to do, in the console, in Orbiters' issue reports and, building from the SDK panel, in a window.
    /// </summary>
    internal static bool Run(Action<GameObject> step, GameObject avatar)
    {
        try { step(avatar); return true; }
        catch (Exception ex)
        {
            string message = Failure(step.Method.Name, ex);
            if (ex.GetBaseException() is AvatarProblemException)
            {
                // The person's avatar needs a change (its rig): said in the console and the window, recorded as an event
                // (fixed words, nothing of the avatar), not sent as an error of MCB's.
                Debug.Log(message, avatar);
                EditorIssueReporter.Reporter.Event("Build stopped for the avatar to change: " + step.Method.Name);
            }
            else
            {
                Debug.LogException(ex);
                // To Orbiters' issue reports with its cause (Debug.LogException alone never reached them), and to the console
                // (MCBLogger writes there only when its console output is on).
                MCBLogger.LogError(message, avatar);
                if (!MCBLogger.IsEnabled()) Debug.LogError(message, avatar);
            }
            if (ShowFailures) EditorUtility.DisplayDialog("MCB stopped the build", message.Substring("[MCB] ".Length), "OK");
            return false;
        }
    }

    /// <summary>The text of a failed step: what MCB was doing, why it failed, that nothing was uploaded, and what to do.</summary>
    internal static string Failure(string what, Exception ex)
    {
        string doing, retry = "build again";
        switch (what)
        {
            case nameof(VersionCustomizationBuild.Capture): doing = "reading the custom base's settings"; retry = "open MCB once (it checks the installed version), then build again"; break;
            case nameof(VersionCustomizationBuild.Settle): doing = "giving the build the modes' blendshape weights"; break;
            case nameof(VersionCustomizationBuild.Survey): doing = "reading the animations VRCFury built"; break;
            case nameof(VersionCustomizationBuild.Lock): doing = "locking the version's modes (genre, body modifications)"; retry = "pick the modes again in MCB, then build again"; break;
            case nameof(VersionCustomizationBuild.Apply): doing = "finishing the custom base (twist bones, unused blendshapes, physics)"; break;
            case nameof(McbAvatarChecks.CheckRig): doing = "checking your avatar's rig for the version's logic"; retry = "build again once the rig is fixed"; break;
            case nameof(McbAvatarChecks.LeaveOutUltiPawLeftovers): doing = "leaving UltiPaw's old objects out of the build"; retry = "remove them in MCB's window, then build again"; break;
            default: doing = what; break;
        }
        string cause = ex.GetBaseException().Message?.Trim() ?? "";
        // It follows a colon: "settings: the recorded…" (a name such as "VRCFury" keeps its capital).
        if (cause.Length > 1 && char.IsUpper(cause[0]) && char.IsLower(cause[1])) cause = char.ToLowerInvariant(cause[0]) + cause.Substring(1);
        return "[MCB] The build stopped while MCB was " + doing + ": " + (string.IsNullOrEmpty(cause) ? ex.GetType().Name : cause.TrimEnd('.')) +
               ". Nothing was uploaded and the avatar in the scene is unchanged: " + retry + ". If it stops again, send this message on Orbiters' Discord.";
    }
}

// Where its SDK callback ran: it shared -10105 with ReFit's kept fits and the SDK ran MCB's first (the Toolkit's phase
// of that name records how that is known), so before them, and before the attachment copies of the next phase.
internal sealed class VersionCustomizationCaptureHook : BuildStep
{
    public override BuildPhase Phase => BuildPhase.BeforeRefitKeptFits;
    public override string Owner => "MCB";
    public override bool Run(BuildContext context) => McbBuildSteps.Run(VersionCustomizationBuild.Capture, context.Avatar);
}

// Last before VRCFury (-10000), whose Blendshape Optimizer bakes the shapes no animation moves: the modes' weights again.
internal sealed class VersionCustomizationSettleHook : BuildStep
{
    public override BuildPhase Phase => BuildPhase.LastBeforeVrcFury;
    public override string Owner => "MCB";
    public override bool Run(BuildContext context) => McbBuildSteps.Run(VersionCustomizationBuild.Settle, context.Avatar);
}

// After VRCFury (-10000) built the avatar's animations and the Toolkit read them (the phase before this one), before face
// tracking (-9010) and the correctives (-9000): the phase the Toolkit keeps where this ran as an SDK callback (-9500).
internal sealed class VersionCustomizationSurveyHook : BuildStep
{
    public override BuildPhase Phase => BuildPhase.AfterBuiltAnimations;
    public override string Owner => "MCB";
    public override bool Run(BuildContext context) => McbBuildSteps.Run(VersionCustomizationBuild.Survey, context.Avatar);
}

// After the correctives (-9000), before the clothing links copy body curves: ReFit (-8960), Follow Body Blendshapes
// (-8950) and accessories (-8900). An SDK callback: no phase of Orbiters' build sits there.
internal sealed class VersionCustomizationLockHook : IVRCSDKPreprocessAvatarCallback
{
    public int callbackOrder => -8970;
    public bool OnPreprocessAvatar(GameObject avatarGameObject) => McbBuildSteps.Run(VersionCustomizationBuild.Lock, avatarGameObject);
}

// After every animation-adding step (the accessories follow the body in the phase before this one): pruning must see the
// final animations. The phase the Toolkit keeps where this ran as an SDK callback (-8800).
internal sealed class VersionCustomizationApplyHook : BuildStep
{
    public override BuildPhase Phase => BuildPhase.Versions;
    public override string Owner => "MCB";
    public override bool Run(BuildContext context) => McbBuildSteps.Run(VersionCustomizationBuild.Apply, context.Avatar);
}

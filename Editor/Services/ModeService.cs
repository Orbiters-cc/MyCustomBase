using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// The user's version modes (genre, dog ears, ...): which are on, applying them to the avatar in the editor, restoring
/// the avatar on reset, and the values the build locks.
/// </summary>
public static class ModeService
{
    /// <summary>What the enabled modes set. Blendshapes, objects and animated values keep the avatar's own state unless an
    /// enabled mode sets them (null): a person's own ear size stays while the dog ears toggle that also sets it is off.
    /// A blendshape of an exclusive category's option is 0 while another option of it is on.</summary>
    public sealed class Plan
    {
        public readonly Dictionary<(string mesh, string name), float?> Shapes = new Dictionary<(string, string), float?>();
        public readonly Dictionary<string, bool?> Objects = new Dictionary<string, bool?>(StringComparer.Ordinal);
        public readonly Dictionary<EditorCurveBinding, float?> Properties = new Dictionary<EditorCurveBinding, float?>();
        // Locked in the build against other animations: everything an exclusive category declares, and what enabled
        // options of other categories set. Animated values (bone poses) are kept in the scene instead.
        public readonly HashSet<(string mesh, string name)> LockedShapes = new HashSet<(string, string)>();
        public readonly HashSet<string> LockedObjects = new HashSet<string>(StringComparer.Ordinal);
    }

    public static ModeChoice Choice(MyCustomBase owner) => owner.modeChoices.FirstOrDefault(c => c.assetId == owner.appliedCustomBaseAssetId);

    public static List<string> EnabledIds(MyCustomBase owner) => Enabled(owner.appliedCustomization?.modes, Choice(owner));

    /// <summary>Known options keep the user's choice, new ones their default; an exclusive category always has exactly one on.</summary>
    public static List<string> Enabled(ModeConfiguration config, ModeChoice choice)
    {
        if (config?.options == null || config.options.Count == 0) return new List<string>();
        var on = new HashSet<string>(config.options.Where(o => choice != null && choice.known.Contains(o.id) ? choice.enabled.Contains(o.id) : o.enabledByDefault).Select(o => o.id));
        foreach (var category in config.categories.Where(c => c.exclusive))
        {
            var members = config.options.Where(o => o.category == category.id).ToList();
            if (members.Count == 0) continue;
            var keep = members.FirstOrDefault(o => on.Contains(o.id)) ?? members.FirstOrDefault(o => o.enabledByDefault) ?? members[0];
            foreach (var member in members) on.Remove(member.id);
            on.Add(keep.id);
        }
        return config.options.Where(o => on.Contains(o.id)).Select(o => o.id).ToList();
    }

    public static void Set(MyCustomBase owner, string id, bool enabled)
    {
        var config = owner.appliedCustomization?.modes ?? throw new InvalidOperationException("This version has no modes.");
        var option = config.options.FirstOrDefault(o => o.id == id) ?? throw new ArgumentException("Unknown mode: " + id);
        var on = EnabledIds(owner);
        if (config.IsExclusive(option))
        {
            if (!enabled) return; // Choose another option of the category instead.
            on.RemoveAll(other => config.options.First(o => o.id == other).category == option.category);
            on.Add(id);
        }
        else
        {
            on.Remove(id);
            if (enabled) on.Add(id);
        }
        // Resolve everything first; a missing reference must not partially switch the avatar.
        ValidateTargets(AvatarPaths.Root(owner), config, on);
        OwnReferences.Adopt(owner);
        Undo.RecordObject(owner, "Change MCB mode");
        Remember(owner, config, on);
        Apply(owner);
    }

    private static void Remember(MyCustomBase owner, ModeConfiguration config, List<string> on)
    {
        var choice = Choice(owner);
        if (choice == null) { choice = new ModeChoice { assetId = owner.appliedCustomBaseAssetId }; owner.modeChoices.Add(choice); }
        choice.enabled = on.Distinct().ToList();
        choice.known = choice.known.Union(config.options.Select(o => o.id)).ToList();
        EditorUtility.SetDirty(owner);
    }

    public static AnimationClip Clip(string guid)
    {
        string path = AssetDatabase.GUIDToAssetPath(guid);
        return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
    }

    public static void ValidateTargets(Transform root, ModeConfiguration config) => ValidateTargets(root, config, null);

    public static void ValidateTargets(Transform root, ModeConfiguration config, ICollection<string> enabledIds)
    {
        if (config?.options == null) return;
        var logicReport = McbLogicHealth.Inspect(root, config, enabledIds, enabledOnly: enabledIds != null);
        if (!logicReport.IsOk) throw new AvatarProblemException(logicReport.GuidanceMessage);

        var enabled = enabledIds != null ? new HashSet<string>(enabledIds, StringComparer.Ordinal) : null;
        var held = NativeMeshPayloadService.HeldBones(root);
        foreach (var option in config.options)
        {
            if (option == null) continue;
            bool required = enabled == null || enabled.Contains(option.id);
            string label = string.IsNullOrWhiteSpace(option.label) ? option.id : option.label;
            foreach (var shape in option.blendshapes)
            {
                if (!required) continue;
                var smr = AvatarPaths.Renderer(root, shape.mesh) ?? throw new AvatarProblemException($"Mode '{label}': '{shape.mesh}' must resolve to exactly one object; it has 0 matches.");
                if (smr?.sharedMesh == null || smr.sharedMesh.GetBlendShapeIndex(shape.name) < 0)
                    throw new AvatarProblemException($"Mode '{label}': missing blendshape '{shape.mesh}/{shape.name}'.");
            }
            foreach (string path in option.gameObjects.Select(state => NativeMeshPayloadService.OnAvatar(held, state.path)))
            {
                if (required)
                {
                    try { AvatarPaths.Resolve(root, path); }
                    catch (InvalidOperationException ex) { throw new AvatarProblemException($"Mode '{label}': {ex.Message}"); }
                }
                else if (config.IsExclusive(option))
                {
                    // A disabled exclusive option's missing object is already absent, but duplicates are still ambiguous.
                    if (HasDuplicatePath(root, path))
                        throw new AvatarProblemException($"Mode '{label}': '{path}' matches more than one object on this avatar.");
                }
            }
            foreach (string guid in option.animations)
                if (required && Clip(guid) == null) throw new AvatarProblemException($"Mode '{label}': its animation is missing from this project.");
        }
    }

    private static bool HasDuplicatePath(Transform root, string path)
    {
        if (root == null || string.IsNullOrEmpty(path)) return false;
        var current = new List<Transform> { root };
        foreach (string segment in path.Split('/'))
        {
            var next = new List<Transform>();
            foreach (var parent in current)
            {
                for (int i = 0; i < parent.childCount; i++)
                {
                    var child = parent.GetChild(i);
                    if (child != null && string.Equals(child.name, segment, StringComparison.Ordinal)) next.Add(child);
                }
            }
            if (next.Count > 1) return true;
            if (next.Count == 0) return false;
            current = next;
        }
        return current.Count > 1;
    }

    /// <summary>
    /// What the modes set, at the paths the avatar has: the version names its bones by its own skeleton's paths, and an avatar
    /// may keep some on a holder of its own (<see cref="NativeMeshPayloadService.HeldBones"/>).
    /// </summary>
    public static Plan BuildPlan(Transform root, ModeConfiguration config, ICollection<string> enabled)
    {
        var plan = new Plan();
        if (config?.options == null) return plan;
        var held = NativeMeshPayloadService.HeldBones(root);
        foreach (var option in config.options)
        {
            bool on = enabled.Contains(option.id);
            bool exclusive = config.IsExclusive(option);
            void SetShape(string mesh, string name, float value)
            {
                var key = (mesh, name);
                if (!plan.Shapes.ContainsKey(key)) plan.Shapes[key] = null;
                // An exclusive category's other choice means the shape is meant away (male, not female): 0. A toggle that
                // is off (dog ears) leaves the avatar's own value.
                if (on) plan.Shapes[key] = value;
                else if (exclusive && !plan.Shapes[key].HasValue) plan.Shapes[key] = 0;
                if (on || exclusive) plan.LockedShapes.Add(key);
            }
            void SetObject(string path, bool active)
            {
                if (!plan.Objects.ContainsKey(path)) plan.Objects[path] = null;
                if (on) plan.Objects[path] = active;
                if (on || exclusive) plan.LockedObjects.Add(path);
            }
            foreach (var shape in option.blendshapes) SetShape(shape.mesh, shape.name, shape.value);
            foreach (var state in option.gameObjects) SetObject(NativeMeshPayloadService.OnAvatar(held, state.path), state.active);
            foreach (var clip in option.animations.Select(Clip).Where(c => c != null))
                foreach (var authored in AnimationUtility.GetCurveBindings(clip))
                {
                    float value = AnimationUtility.GetEditorCurve(clip, authored).Evaluate(0);
                    var binding = authored;
                    binding.path = NativeMeshPayloadService.OnAvatar(held, authored.path);
                    if (binding.type == typeof(SkinnedMeshRenderer) && binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal))
                        SetShape(binding.path, binding.propertyName.Substring("blendShape.".Length), value);
                    else if (binding.type == typeof(GameObject) && binding.propertyName == "m_IsActive")
                        SetObject(binding.path, value > .5f);
                    else
                    {
                        if (!plan.Properties.ContainsKey(binding)) plan.Properties[binding] = null;
                        if (on) plan.Properties[binding] = value;
                    }
                }
        }
        return plan;
    }

    public static void Apply(MyCustomBase owner)
    {
        var config = owner.appliedCustomization?.modes;
        if (config?.options == null || config.options.Count == 0) return;
        var root = AvatarPaths.Root(owner);
        var enabled = EnabledIds(owner);
        ValidateTargets(root, config, enabled);
        var plan = BuildPlan(root, config, enabled);
        Undo.RecordObject(owner, "Apply MCB modes");
        // What the modes move or switch: going back compares the person's edits against it.
        var touched = plan.Objects.Keys.Concat(plan.Properties.Keys.Select(b => b.path)).Distinct(StringComparer.Ordinal)
            .Select(path => AvatarPaths.Find(root, path)).Where(t => t != null).Distinct().ToList();
        VersionPoseLedgerService.VersionWrites(owner, root, touched, false);
        foreach (var shape in plan.Shapes)
        {
            var smr = AvatarPaths.Renderer(root, shape.Key.mesh);
            int index = smr != null && smr.sharedMesh != null ? smr.sharedMesh.GetBlendShapeIndex(shape.Key.name) : -1;
            if (index < 0) { MCBLogger.LogWarning($"[MCB] A mode sets '{shape.Key.mesh}/{shape.Key.name}', which this avatar does not have."); continue; }
            var original = owner.modeOriginalShapes.FirstOrDefault(s => s.target == smr && s.name == shape.Key.name);
            if (original == null) owner.modeOriginalShapes.Add(original = new ModeOriginalShape { target = smr, name = shape.Key.name, value = smr.GetBlendShapeWeight(index) });
            Undo.RecordObject(smr, "Apply MCB modes");
            smr.SetBlendShapeWeight(index, shape.Value ?? original.value);
            EditorUtility.SetDirty(smr);
        }
        foreach (var state in plan.Objects)
        {
            var target = AvatarPaths.Find(root, state.Key)?.gameObject;
            if (target == null) { MCBLogger.LogWarning($"[MCB] A mode sets '{state.Key}', which this avatar does not have."); continue; }
            var original = owner.modeOriginalObjects.FirstOrDefault(o => o.target == target);
            if (original == null) { original = new ModeOriginalObject { target = target, active = target.activeSelf }; owner.modeOriginalObjects.Add(original); }
            Undo.RecordObject(target, "Apply MCB modes");
            target.SetActive(state.Value ?? original.active);
            EditorUtility.SetDirty(target);
        }
        var values = new Dictionary<EditorCurveBinding, float>();
        var fromVersion = new HashSet<EditorCurveBinding>();
        foreach (var property in plan.Properties)
        {
            var binding = property.Key;
            var original = owner.modeOriginalProperties.FirstOrDefault(p => Matches(p, binding));
            if (original == null)
            {
                if (!AnimationUtility.GetFloatValue(root.gameObject, binding, out float current)) continue; // Not on this avatar.
                original = new ModeOriginalProperty { path = binding.path, type = binding.type.AssemblyQualifiedName, property = binding.propertyName, value = current };
                owner.modeOriginalProperties.Add(original);
            }
            values[binding] = property.Value ?? original.value;
            if (property.Value.HasValue) fromVersion.Add(binding);
        }
        // What a conversion wrote beside what a mode sets (see below) is given back, and is the avatar's own again unless it is written again.
        var givenBack = new List<ModeOriginalProperty>();
        foreach (var kept in owner.modeOriginalProperties)
        {
            var type = Type.GetType(kept.type);
            if (type == null || plan.Properties.Keys.Any(b => Matches(kept, b))) continue;
            values[EditorCurveBinding.FloatCurve(kept.path, type, kept.property)] = kept.value;
            givenBack.Add(kept);
        }
        // All that is known from before the modes, while what is given back is let go of below: a turn takes every axis of it.
        var originals = owner.modeOriginalProperties.ToList();
        float? Before(EditorCurveBinding binding) => originals.FirstOrDefault(p => Matches(p, binding))?.value
            ?? TurnBefore(originals, root, binding)
            ?? (AnimationUtility.GetFloatValue(root.gameObject, binding, out float current) ? current : (float?)null);
        var written = InAvatarUnits(root, values, fromVersion, Before);
        owner.modeOriginalProperties.RemoveAll(p => givenBack.Contains(p) && !written.Any(b => Matches(p, b)));
        // Components a conversion adds (under a turned armature, below a holder) are kept like the others, to give them back.
        foreach (var binding in written.Where(b => !owner.modeOriginalProperties.Any(p => Matches(p, b))))
            if (Before(binding) is float before)
                owner.modeOriginalProperties.Add(new ModeOriginalProperty { path = binding.path, type = binding.type.AssemblyQualifiedName, property = binding.propertyName, value = before });
        // A bone a mode turns by angles: the quaternion another mode (off) or conversion left would win over them (Write).
        foreach (var bone in written.Concat(fromVersion).Where(b => b.type == typeof(Transform)).GroupBy(b => b.path))
            if (bone.Any(b => b.propertyName.StartsWith("localEulerAngles", StringComparison.Ordinal)) && !bone.Any(IsQuaternion))
                foreach (var binding in values.Keys.Where(b => b.path == bone.Key && IsQuaternion(b)).ToList()) values.Remove(binding);
        Write(root, values, "Apply MCB modes");
        VersionPoseLedgerService.VersionWrites(owner, root, touched, true);
        EditorUtility.SetDirty(owner);
    }

    /// <summary>A shape's value with the enabled modes: the one an enabled mode sets, else the avatar's own (as before the modes).</summary>
    public static float ShapeValue(MyCustomBase owner, Plan plan, (string mesh, string name) key, SkinnedMeshRenderer target)
    {
        if (plan.Shapes.TryGetValue(key, out var set) && set.HasValue) return set.Value;
        var original = owner.modeOriginalShapes.FirstOrDefault(s => s.target == target && s.name == key.name);
        if (original != null) return original.value;
        int index = target != null && target.sharedMesh != null ? target.sharedMesh.GetBlendShapeIndex(key.name) : -1;
        return index >= 0 ? target.GetBlendShapeWeight(index) : 0f;
    }

    public static void Restore(MyCustomBase owner)
    {
        // Values pasted from another avatar: what the modes switched there is switched back on this avatar's own objects.
        OwnReferences.Adopt(owner);
        Undo.RecordObject(owner, "Restore MCB modes");
        foreach (var original in owner.modeOriginalObjects)
            if (original.target != null) { Undo.RecordObject(original.target, "Restore MCB modes"); original.target.SetActive(original.active); }
        foreach (var original in owner.modeOriginalShapes)
            // A renderer the person deleted is a destroyed object, not null: ?. would read it.
            if (original.target != null && original.target.sharedMesh != null)
            {
                int index = original.target.sharedMesh.GetBlendShapeIndex(original.name);
                if (index >= 0) { Undo.RecordObject(original.target, "Restore MCB modes"); original.target.SetBlendShapeWeight(index, original.value); }
            }
        var root = AvatarPaths.Root(owner);
        var values = new Dictionary<EditorCurveBinding, float>();
        foreach (var original in owner.modeOriginalProperties)
        {
            var type = Type.GetType(original.type);
            if (type != null) values[EditorCurveBinding.FloatCurve(original.path, type, original.property)] = original.value;
        }
        Write(root, values, "Restore MCB modes");
        owner.modeOriginalObjects.Clear(); owner.modeOriginalShapes.Clear(); owner.modeOriginalProperties.Clear();
        EditorUtility.SetDirty(owner);
    }

    public static void Install(MyCustomBase owner, CustomBaseVersion version)
    {
        Undo.RecordObject(owner, "Apply MCB modes");
        owner.appliedCustomization = VersionCustomization.Read(version?.extraCustomization);
        owner.appliedCustomization.Validate();
        var config = owner.appliedCustomization.modes;
        if (config.options.Count > 0)
        {
            // A choice this version cannot honour (an unknown genre) becomes its default and persists on later switches.
            ValidateTargets(AvatarPaths.Root(owner), config);
            Remember(owner, config, EnabledIds(owner));
            Apply(owner);
        }
        EditorUtility.SetDirty(owner);
    }

    /// <summary>
    /// A mode's animations move bones on the version's skeleton (they are the version's by definition: its own mode
    /// configuration names them): on an avatar whose armature is in other units (a centimetre rig) the bone positions they
    /// set, and the turns of the bones right under a turned armature, are converted like the version's skeleton was
    /// (<see cref="VersionUnitsBuild"/> says why only those). The avatar's own values (what a mode leaves alone) are in its
    /// units already. Under a turned armature one axis of the avatar takes several of the version's, so every axis of such
    /// a bone is written (the components the mode leaves alone at <paramref name="original"/>, the avatar's value from
    /// before the modes); the same goes for a bone the avatar keeps on a holder of its own
    /// (<see cref="NativeMeshPayloadService.HeldBones"/>), whose values are put below that holder. Returns every binding it wrote to <paramref name="values"/>: those must be restored like the others.
    /// </summary>
    internal static HashSet<EditorCurveBinding> InAvatarUnits(Transform root, Dictionary<EditorCurveBinding, float> values, ICollection<EditorCurveBinding> fromVersion,
        Func<EditorCurveBinding, float?> original = null)
    {
        var (units, armature) = NativeMeshPayloadService.UnitsOf(root);
        var heldBones = NativeMeshPayloadService.HeldBones(root);
        var written = new HashSet<EditorCurveBinding>();
        if (units == null && heldBones.Count == 0) return written;
        string[] position = { "m_LocalPosition.x", "m_LocalPosition.y", "m_LocalPosition.z" };
        string[] rotation = { "m_LocalRotation.x", "m_LocalRotation.y", "m_LocalRotation.z", "m_LocalRotation.w" };
        string[] euler = { "localEulerAnglesRaw.x", "localEulerAnglesRaw.y", "localEulerAnglesRaw.z" };
        string[] scale = { "m_LocalScale.x", "m_LocalScale.y", "m_LocalScale.z" };
        foreach (var group in fromVersion.Where(b => b.type == typeof(Transform)).GroupBy(b => b.path).ToList())
        {
            var bone = AvatarPaths.Find(root, group.Key);
            var held = bone != null ? heldBones.FirstOrDefault(h => h.Bone == bone) : null;
            int depth = units == null ? 0 : VersionUnitsBuild.Depth(armature, bone, held);
            if (depth <= 0 && held == null) continue;
            bool turns = depth == 1 && VersionUnitsBuild.Turns(units);
            float Before(string property, float now)
            {
                var binding = EditorCurveBinding.FloatCurve(group.Key, typeof(Transform), property);
                return (original != null ? original(binding) : null) ?? now;
            }
            List<EditorCurveBinding> Set(string[] names) => group.Where(b => Array.IndexOf(names, b.propertyName) >= 0).ToList();
            void Write(string[] names, List<EditorCurveBinding> set, bool all, Func<int, float> value)
            {
                foreach (var b in all ? names.Select(name => EditorCurveBinding.FloatCurve(group.Key, typeof(Transform), name)) : set)
                {
                    values[b] = value(Array.IndexOf(names, b.propertyName));
                    written.Add(b);
                }
            }

            if (held != null)
            {
                // The pose of the bone the avatar has, as the version sees it; what the mode sets, over it; and back below the holder.
                var p = bone.localPosition; var r = bone.localRotation; var s = bone.localScale; var a = bone.localEulerAngles;
                var places = Set(position); var turned = Set(rotation); var angled = Set(euler); var sized = Set(scale);
                var before = angled.Count > 0 ? Quaternion.Euler(Before(euler[0], a.x), Before(euler[1], a.y), Before(euler[2], a.z))
                    : new Quaternion(Before(rotation[0], r.x), Before(rotation[1], r.y), Before(rotation[2], r.z), Before(rotation[3], r.w)).normalized;
                var pose = held.Holder.Above(new Vector3(Before(position[0], p.x), Before(position[1], p.y), Before(position[2], p.z)), before,
                    new Vector3(Before(scale[0], s.x), Before(scale[1], s.y), Before(scale[2], s.z)));
                if (depth > 0) pose.position = units.VersionPosition(depth, pose.position);
                if (turns) pose.rotation = Quaternion.Inverse(units.rotation) * pose.rotation;
                foreach (var b in places) pose.position[Array.IndexOf(position, b.propertyName)] = values[b];
                foreach (var b in sized) pose.scale[Array.IndexOf(scale, b.propertyName)] = values[b];
                if (angled.Count > 0)
                {
                    var e = pose.rotation.eulerAngles;
                    foreach (var b in angled) e[Array.IndexOf(euler, b.propertyName)] = values[b];
                    pose.rotation = Quaternion.Euler(e);
                }
                else if (turned.Count > 0)
                {
                    foreach (var b in turned) pose.rotation[Array.IndexOf(rotation, b.propertyName)] = values[b];
                    pose.rotation = pose.rotation.normalized;
                }
                if (depth > 0) pose.position = units.Position(depth, pose.position);
                if (turns) pose.rotation = units.rotation * pose.rotation;
                pose = held.Holder.Below(pose.position, pose.rotation, pose.scale);
                // Under uneven scales a turn changes the scale and the reverse.
                bool both = !held.Holder.Even && turned.Count + angled.Count + sized.Count > 0;
                if (places.Count > 0) Write(position, places, true, i => pose.position[i]);
                if (angled.Count > 0) { var e = pose.rotation.eulerAngles; Write(euler, angled, true, i => e[i]); }
                if (turned.Count > 0 || both && angled.Count == 0) Write(rotation, turned, true, i => pose.rotation[i]);
                if (sized.Count > 0 || both) Write(scale, sized, true, i => pose.scale[i]);
                continue;
            }

            var moved = Set(position);
            if (moved.Count > 0)
            {
                var p = bone.localPosition;
                var local = new Vector3(Before(position[0], p.x), Before(position[1], p.y), Before(position[2], p.z));
                local = units.VersionPosition(depth, local);
                foreach (var b in moved) local[Array.IndexOf(position, b.propertyName)] = values[b];
                local = units.Position(depth, local);
                Write(position, moved, turns, i => local[i]);
            }
            if (turns)
            {
                var turn = units.rotation;
                var r = bone.localRotation;
                var turned = Set(rotation);
                if (turned.Count > 0)
                {
                    var q = Quaternion.Inverse(turn) * new Quaternion(Before(rotation[0], r.x), Before(rotation[1], r.y), Before(rotation[2], r.z), Before(rotation[3], r.w));
                    foreach (var b in turned) q[Array.IndexOf(rotation, b.propertyName)] = values[b];
                    q = turn * q;
                    Write(rotation, turned, true, i => q[i]);
                }
                var angled = Set(euler);
                if (angled.Count > 0)
                {
                    var now = bone.localEulerAngles;
                    var e = (Quaternion.Inverse(turn) * Quaternion.Euler(Before(euler[0], now.x), Before(euler[1], now.y), Before(euler[2], now.z))).eulerAngles;
                    foreach (var b in angled) e[Array.IndexOf(euler, b.propertyName)] = values[b];
                    e = (turn * Quaternion.Euler(e)).eulerAngles;
                    Write(euler, angled, true, i => e[i]);
                }
            }
        }
        return written;
    }

    // A turn from before the modes, kept as angles and asked as a quaternion or the reverse: the one that was kept, as asked. The
    // bone's turn now may be a mode's.
    private static float? TurnBefore(List<ModeOriginalProperty> originals, Transform root, EditorCurveBinding binding)
    {
        if (binding.type != typeof(Transform)) return null;
        bool quaternion = IsQuaternion(binding);
        if (!quaternion && !binding.propertyName.StartsWith("localEulerAngles", StringComparison.Ordinal)) return null;
        string other = quaternion ? "localEulerAngles" : "m_LocalRotation.";
        var kept = originals.Where(p => p.path == binding.path && p.property.StartsWith(other, StringComparison.Ordinal) && Type.GetType(p.type) == typeof(Transform)).ToList();
        var bone = kept.Count > 0 ? AvatarPaths.Find(root, binding.path) : null;
        if (bone == null) return null;
        int Axis(string property) => "xyzw".IndexOf(property[property.Length - 1]);
        if (quaternion)
        {
            var angles = bone.localEulerAngles;
            foreach (var p in kept) angles[Axis(p.property)] = p.value;
            return Quaternion.Euler(angles)[Axis(binding.propertyName)];
        }
        var turn = bone.localRotation;
        foreach (var p in kept) turn[Axis(p.property)] = p.value;
        return turn.normalized.eulerAngles[Axis(binding.propertyName)];
    }

    private static bool IsQuaternion(EditorCurveBinding binding) =>
        binding.type == typeof(Transform) && binding.propertyName.StartsWith("m_LocalRotation.", StringComparison.Ordinal);

    private static bool Matches(ModeOriginalProperty original, EditorCurveBinding binding) =>
        original.path == binding.path && original.property == binding.propertyName && Type.GetType(original.type) == binding.type;

    /// <summary>Writes animated values: transform components directly, other properties by sampling a constant clip.</summary>
    private static void Write(Transform root, Dictionary<EditorCurveBinding, float> values, string undo)
    {
        var sampled = new AnimationClip { hideFlags = HideFlags.HideAndDontSave };
        bool sample = false;
        try
        {
            foreach (var group in values.GroupBy(v => v.Key.path))
            {
                var target = AvatarPaths.Find(root, group.Key) ?? (group.Key.Length == 0 ? root : null);
                if (target == null) continue;
                var transformValues = group.Where(v => v.Key.type == typeof(Transform)).ToDictionary(v => v.Key.propertyName, v => v.Value);
                if (transformValues.Count > 0)
                {
                    Undo.RecordObject(target, undo);
                    float Get(string name, float fallback) => transformValues.TryGetValue(name, out float value) ? value : fallback;
                    var p = target.localPosition; var s = target.localScale; var q = target.localRotation; var e = target.localEulerAngles;
                    target.localPosition = new Vector3(Get("m_LocalPosition.x", p.x), Get("m_LocalPosition.y", p.y), Get("m_LocalPosition.z", p.z));
                    target.localScale = new Vector3(Get("m_LocalScale.x", s.x), Get("m_LocalScale.y", s.y), Get("m_LocalScale.z", s.z));
                    if (transformValues.Keys.Any(k => k.StartsWith("m_LocalRotation.", StringComparison.Ordinal)))
                        target.localRotation = new Quaternion(Get("m_LocalRotation.x", q.x), Get("m_LocalRotation.y", q.y), Get("m_LocalRotation.z", q.z), Get("m_LocalRotation.w", q.w)).normalized;
                    else if (transformValues.Keys.Any(k => k.StartsWith("localEulerAngles", StringComparison.Ordinal)))
                        target.localEulerAngles = new Vector3(Get("localEulerAnglesRaw.x", e.x), Get("localEulerAnglesRaw.y", e.y), Get("localEulerAnglesRaw.z", e.z));
                    EditorUtility.SetDirty(target);
                }
                foreach (var other in group.Where(v => v.Key.type != typeof(Transform)))
                {
                    var component = other.Key.type == typeof(GameObject) ? (UnityEngine.Object)target.gameObject : target.GetComponent(other.Key.type);
                    if (component != null) Undo.RecordObject(component, undo);
                    AnimationUtility.SetEditorCurve(sampled, other.Key, AnimationCurve.Constant(0, 1, other.Value));
                    sample = true;
                }
            }
            if (sample) sampled.SampleAnimation(root.gameObject, 0);
        }
        finally { UnityEngine.Object.DestroyImmediate(sampled); }
    }
}

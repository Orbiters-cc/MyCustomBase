#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// The scene objects My Custom Base remembers (the pose ledger, the armature a version was converted for, the objects the
/// modes switched, the meshes it added) belong to the avatar it sits on, and MCB only ever acts on that avatar. Copying the
/// component's values from another avatar (Paste Component Values) brings that avatar's objects along. Everything under
/// this avatar's root is this avatar's, whatever components its objects carry (an outfit with an avatar descriptor of its
/// own); a reference is another avatar's when it lies under another root object with its own descriptor or My Custom Base
/// that does not hold this avatar. Each one is taken over as this avatar's object at the same place under the avatar (the same names down from the
/// avatar, children of the same name in their order); when this avatar has no such object, nothing is changed and the
/// person is told what to do. Objects above or beside the avatar that belong to no other avatar (a stand holding it set as
/// a renderer's root bone) are the person's own and stay as recorded. A reference that is gone (the other avatar deleted)
/// where the record keeps the path it had is taken over by that path. Duplicating an avatar (Ctrl+D) already points
/// everything at the copy. The units the version went on in are part of the decision too
/// (<see cref="NativeMeshPayloadService.CheckRecordedUnits"/>): pasted from an avatar in other units, they are not this
/// avatar's. This one decision serves installing, going back, changing a mode and building.
/// </summary>
internal static class OwnReferences
{
    // What a record holds of other avatars: the references that become this avatar's, and those this avatar has no place for.
    private sealed class Plan
    {
        public Transform root;
        public string other;
        public readonly List<(string property, UnityEngine.Object own)> changes = new List<(string, UnityEngine.Object)>();
        public readonly List<string> unmatched = new List<string>();

        public InvalidOperationException Refusal() => new InvalidOperationException(
            $"My Custom Base on '{root.name}' still points at {unmatched.Count} object(s) of another avatar ('{other}'), such as " +
            $"'{unmatched[0]}', that this avatar does not have in the same place. This happens when its values are pasted from " +
            "another avatar. Nothing was changed. Undo the paste (Ctrl+Z), or duplicate the installed avatar instead (Ctrl+D), " +
            "which keeps everything pointing at the copy's own objects.");
    }

    private static Plan PlanFor(MyCustomBase owner, SerializedObject serialized)
    {
        var plan = new Plan { root = AvatarPaths.Root(owner) };
        var property = serialized.GetIterator();
        while (property.Next(true))
        {
            if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
            var value = property.objectReferenceValue;
            var transform = TransformOf(value);
            if (transform == null || EditorUtility.IsPersistent(value) || transform.IsChildOf(plan.root)) continue;
            var otherRoot = OtherAvatar(plan.root, transform);
            if (otherRoot == null) continue;
            plan.other = plan.other ?? otherRoot.name;
            var own = Matching(plan.root, value, otherRoot);
            if (own == null) plan.unmatched.Add(PathFrom(otherRoot, transform));
            else plan.changes.Add((property.propertyPath, own));
        }
        // References that are gone (an install always sets these), where the record keeps the path they had: this avatar's
        // object at that path.
        var units = owner.appliedUnits;
        if (units != null)
        {
            if (units.factor > 0f && units.armature == null && !string.IsNullOrEmpty(units.armaturePath))
            {
                var armature = NativeMeshPayloadService.AtPath(plan.root, units.armaturePath);
                if (armature != null) plan.changes.Add(("appliedUnits.armature", armature));
            }
            for (int i = 0; i < (units.renderers?.Count ?? 0); i++)
            {
                var installed = units.renderers[i];
                if (installed == null || installed.renderer != null || installed.path == null) continue;
                var renderer = NativeMeshPayloadService.RendererAt(plan.root, installed.path);
                if (renderer != null) plan.changes.Add(($"appliedUnits.renderers.Array.data[{i}].renderer", renderer));
            }
        }
        return plan;
    }

    /// <summary>
    /// Points every object <paramref name="owner"/> remembers from another avatar at this avatar's object at the same
    /// place, recorded for Undo. Throws, changing nothing, when one has no such object.
    /// </summary>
    /// <returns>How many references were taken over.</returns>
    public static int Adopt(MyCustomBase owner)
    {
        if (owner == null) return 0;
        var serialized = new SerializedObject(owner);
        var plan = PlanFor(owner, serialized);
        if (plan.unmatched.Count > 0) throw plan.Refusal();
        NativeMeshPayloadService.CheckRecordedUnits(owner, plan.root);
        if (plan.changes.Count == 0) return 0;
        foreach (var change in plan.changes) serialized.FindProperty(change.property).objectReferenceValue = change.own;
        serialized.ApplyModifiedProperties();
        MCBLogger.Log(plan.other != null
            ? $"[MCB] My Custom Base on '{plan.root.name}' pointed at {plan.changes.Count} object(s) of '{plan.other}' or objects that are gone (its values were pasted from there): they now point at this avatar's own objects."
            : $"[MCB] My Custom Base on '{plan.root.name}' pointed at {plan.changes.Count} object(s) that are gone: they now point at this avatar's own objects at the same paths.");
        return plan.changes.Count;
    }

    /// <summary>
    /// Throws, as <see cref="Adopt"/> does, when <paramref name="owner"/> remembers objects of another avatar this avatar
    /// has no place for: what it recorded is not this avatar's, and nothing may act on it (a build converting in its units).
    /// Nothing is written.
    /// </summary>
    public static void Verify(MyCustomBase owner)
    {
        if (owner == null) return;
        var plan = PlanFor(owner, new SerializedObject(owner));
        if (plan.unmatched.Count > 0) throw plan.Refusal();
        NativeMeshPayloadService.CheckRecordedUnits(owner, plan.root);
    }

    /// <summary>
    /// <paramref name="reference"/> as this avatar's object: itself when it is under <paramref name="root"/> or belongs to no
    /// other avatar, else this avatar's object at the same place under the other avatar, else null. Nothing is written.
    /// </summary>
    public static T Own<T>(Transform root, T reference) where T : UnityEngine.Object
    {
        var transform = TransformOf(reference);
        if (transform == null || root == null) return null;
        if (transform.IsChildOf(root)) return reference;
        var otherRoot = OtherAvatar(root, transform);
        return otherRoot == null ? reference : Matching(root, reference, otherRoot) as T;
    }

    private static Transform TransformOf(UnityEngine.Object value) =>
        value is Component component && component != null ? component.transform :
        value is GameObject gameObject && gameObject != null ? gameObject.transform : null;

    // The root of the other avatar a transform outside this one lies under: the nearest object at or above it with an
    // avatar descriptor or My Custom Base, unless that object holds this avatar too (then it is around it, not another
    // avatar). Null when it lies under no other avatar.
    private static Transform OtherAvatar(Transform root, Transform transform)
    {
        for (var t = transform; t != null; t = t.parent)
        {
            if (t.GetComponent<VRC.SDK3.Avatars.Components.VRCAvatarDescriptor>() == null && t.GetComponent<MyCustomBase>() == null) continue;
            return root.IsChildOf(t) ? null : t;
        }
        return null;
    }

    private static string PathFrom(Transform root, Transform transform) =>
        transform == root ? root.name : AnimationUtility.CalculateTransformPath(transform, root);

    // The object at the same place under root as value is under foreignRoot: at every level the child of that name (the
    // same one in order among children of that name, when there are as many), and
    // for a component the same component of that object (the same type, the same one of several).
    private static UnityEngine.Object Matching(Transform root, UnityEngine.Object value, Transform foreignRoot)
    {
        var transform = TransformOf(value);
        // Each step down: the child's name, which of the children of that name it is, and how many there are.
        var steps = new List<(string name, int index, int count)>();
        for (var t = transform; t != foreignRoot; t = t.parent)
        {
            if (t == null || t.parent == null) return null;
            var named = Named(t.parent, t.name);
            steps.Insert(0, (t.name, named.IndexOf(t), named.Count));
        }
        var current = root;
        foreach (var step in steps)
        {
            // Children of the same name match in their order, when this avatar has as many of them.
            var named = Named(current, step.name);
            if (named.Count != step.count) return null;
            current = named[step.index];
        }
        if (value is GameObject) return current.gameObject;
        if (value is Transform) return current;
        var type = value.GetType();
        int index = Array.IndexOf(transform.GetComponents(type), value);
        var candidates = current.GetComponents(type);
        return index >= 0 && index < candidates.Length && candidates.Length == transform.GetComponents(type).Length ? candidates[index] : null;
    }

    private static List<Transform> Named(Transform parent, string name) =>
        Enumerable.Range(0, parent.childCount).Select(parent.GetChild).Where(c => c.name == name).ToList();
}
#endif

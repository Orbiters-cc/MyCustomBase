#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.LowLevel;

/// <summary>
/// Lets the engine evaluate the constraints now, the way a frame does: VRChat's constraint stages and Unity's constraint
/// manager, in the player loop's order. The editor runs them only at moments of its own (not while it is in the
/// background), so after an install's writes the bones constraints drive would move later, at the next frame Unity draws,
/// and clothing fitted before that would not follow. Whatever the constraint (kind, axes, offsets, weights, sources,
/// up objects, VRChat's freeze or target transform), its result is the engine's own: nothing is re-implemented.
/// The engine's stages evaluate every constraint loaded in the editor, not only the avatar's: everything they change
/// outside the avatar (an object another constraint drives, in any loaded scene, a preview scene or a hidden object, and
/// that constraint's own settings) is put back exactly as it was, without Undo and without marking anything changed. The
/// next frame the editor draws evaluates those constraints itself, with the same engine code.
/// </summary>
internal static class ConstraintEvaluation
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    /// <summary>Evaluations before a chain of constraints that still moves is taken for a cycle that never settles.</summary>
    public const int MaxPasses = 32;
    private static bool warned;

    /// <summary>
    /// Evaluates every constraint once (a frame's constraint stages). Returns the objects under <paramref name="root"/>
    /// the avatar's constraints moved, beyond float noise; their change is on the undo stack. Nothing outside the avatar
    /// keeps a change.
    /// </summary>
    public static List<Transform> Run(Transform root) => Run(root, out _);

    /// <param name="putBack">Objects and constraints outside the avatar the evaluation changed and that were put back.</param>
    public static List<Transform> Run(Transform root, out int putBack)
    {
        putBack = 0;
        var moved = new List<Transform>();
        if (root == null || EditorApplication.isPlayingOrWillChangePlaymode) return moved;
        var driven = Own(root);
        if (driven.Length == 0) return moved;
        var steps = Steps(out string problem);
        if (problem != null && !warned)
        {
            warned = true;
            MCBLogger.LogWarning("[MCB] The avatar's constraints could not all be evaluated before clothing is fitted (" + problem
                                 + "): a bone a constraint drives may move once Unity draws the next frame.");
        }
        if (steps.Count == 0) return moved;
        Register(root);
        var before = driven.Select(t => (position: t.position, rotation: t.rotation, scale: t.lossyScale)).ToArray();
        var elsewhere = Elsewhere.Take(root);
        Undo.RecordObjects(driven, "Evaluate constraints");
        try { foreach (var step in steps) step(); }
        finally { putBack = elsewhere.PutBack(); }
        for (int i = 0; i < driven.Length; i++)
        {
            var t = driven[i];
            if (t == null) continue;
            float size = Mathf.Max(1e-3f, before[i].scale.magnitude);
            if (Vector3.Distance(t.position, before[i].position) <= 1e-7f && Quaternion.Angle(t.rotation, before[i].rotation) <= 1e-4f
                && (t.lossyScale - before[i].scale).magnitude <= 1e-6f * size) continue;
            EditorUtility.SetDirty(t);
            moved.Add(t);
        }
        return moved;
    }

    /// <summary>Evaluates until nothing moves (a chain settles whatever its order). Returns the objects moved.</summary>
    public static List<Transform> Settle(Transform root) => Settle(root, out _);

    /// <summary>
    /// Evaluates until nothing moves (a chain settles whatever its order). Returns the objects moved. Constraints that
    /// never settle (a cycle: A follows B, which follows A with an offset, moves on every evaluation) are left as they were
    /// before: after <see cref="MaxPasses"/> evaluations every object the avatar's constraints drive is put back exactly
    /// where it was (as the editor last showed it), <paramref name="settled"/> is false and nothing is returned.
    /// </summary>
    public static List<Transform> Settle(Transform root, out bool settled)
    {
        settled = true;
        var moved = new List<Transform>();
        if (root == null) return moved;
        var start = Own(root).ToDictionary(t => t, Local.Of);
        for (int pass = 0; pass < MaxPasses; pass++)
        {
            var now = Run(root);
            if (now.Count == 0) return moved;
            foreach (var t in now) if (!moved.Contains(t)) moved.Add(t);
        }
        settled = false;
        int back = Local.PutBack(start, "Evaluate constraints");
        MCBLogger.LogWarning($"[MCB] Some of the avatar's constraints never settle (they follow each other in a loop: {string.Join(", ", moved.Take(6).Select(t => t.name))}): "
                             + $"MCB left the {back} object(s) they drive where they were. Unity keeps moving them on every frame it draws.");
        return new List<Transform>();
    }

    /// <summary>The objects under <paramref name="root"/> the avatar's own active constraints drive.</summary>
    private static Transform[] Own(Transform root) =>
        VersionPoseLedgerService.Driven(root).Keys.Where(t => t != null && (t == root || t.IsChildOf(root))).ToArray();

    /// <summary>A transform's local pose, bit for bit.</summary>
    internal readonly struct Local
    {
        public readonly Vector3 position; public readonly Quaternion rotation; public readonly Vector3 scale;
        private Local(Transform t) { position = t.localPosition; rotation = t.localRotation; scale = t.localScale; }
        public static Local Of(Transform t) => new Local(t);
        public bool Is(Transform t) => t.localPosition.Equals(position) && t.localRotation.Equals(rotation) && t.localScale.Equals(scale);

        /// <summary>
        /// Puts every transform back where it was; with <paramref name="undo"/>, on the undo stack. Returns how many moved.
        /// Only the values that changed are written, each bit for bit: a transform nothing moved is not touched at all.
        /// A rotation goes back through its serialized value: Unity's rotation setter normalises what it is given, which
        /// changes the last bit of most rotations (the engine's own evaluation can too).
        /// </summary>
        public static int PutBack(Dictionary<Transform, Local> poses, string undo = null)
        {
            int count = 0;
            foreach (var pair in poses)
            {
                var t = pair.Key;
                if (t == null || pair.Value.Is(t)) continue;
                if (undo != null) Undo.RecordObject(t, undo);
                Write(t, pair.Value.position, pair.Value.rotation, pair.Value.scale);
                count++;
            }
            return count;
        }

        /// <summary>
        /// Writes a local pose bit for bit, only the values that differ. A rotation goes through its serialized value:
        /// Unity's rotation setter normalises what it is given, which changes the last bit of many rotations (even one it
        /// gave). It is written as the transform's saved data, not through a SerializedObject, which would record every
        /// value of an object of a prefab instance that differs from the prefab as an override. Record the transform for
        /// Undo first when the write must be undoable.
        /// </summary>
        public static void Write(Transform t, Vector3 position, Quaternion rotation, Vector3 scale)
        {
            if (!t.localPosition.Equals(position)) t.localPosition = position;
            if (!t.localRotation.Equals(rotation)) EditorJsonUtility.FromJsonOverwrite(WithRotation(EditorJsonUtility.ToJson(t), rotation), t);
            if (!t.localScale.Equals(scale)) t.localScale = scale;
        }

        // A transform's saved data with another m_LocalRotation (floats written so they read back bit for bit).
        private static string WithRotation(string json, Quaternion rotation)
        {
            const string key = "\"m_LocalRotation\":{";
            int start = json.IndexOf(key, StringComparison.Ordinal);
            int end = start < 0 ? -1 : json.IndexOf('}', start);
            if (end < 0) throw new InvalidOperationException("A transform's saved data has no rotation.");
            string F(float v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            return json.Substring(0, start) + key + "\"x\":" + F(rotation.x) + ",\"y\":" + F(rotation.y) + ",\"z\":" + F(rotation.z)
                + ",\"w\":" + F(rotation.w) + json.Substring(end);
        }
    }

    /// <summary>
    /// What the engine's stages may change outside the avatar: the objects outside it an active constraint drives (one
    /// outside it, or one of the avatar's own), and the settings of the active constraints outside it (an unlocked
    /// constraint updates its own offsets). A constraint switched off, or its object hidden, moves nothing and is left out;
    /// nothing inside the avatar is ever taken, whatever constraint names it (the engine's result there is the evaluation).
    /// Taken before the stages run; after them only what they changed is written back, recording no override on an
    /// object of a prefab instance (see <see cref="Local.Write"/>).
    /// </summary>
    private sealed class Elsewhere
    {
        private readonly Dictionary<Transform, Local> poses = new Dictionary<Transform, Local>();
        private readonly List<(Behaviour constraint, string settings)> constraints = new List<(Behaviour, string)>();

        public static Elsewhere Take(Transform root)
        {
            var taken = new Elsewhere();
            bool Inside(Transform t) => t == root || t.IsChildOf(root);
            foreach (var constraint in Loaded())
            {
                if (!Moves(constraint)) continue;
                var target = constraint is VRC.Dynamics.VRCConstraintBase vrc && vrc.TargetTransform != null ? vrc.TargetTransform : constraint.transform;
                if (!Inside(constraint.transform)) taken.constraints.Add((constraint, EditorJsonUtility.ToJson(constraint)));
                if (target != null && !Inside(target) && !taken.poses.ContainsKey(target)) taken.poses[target] = Local.Of(target);
            }
            return taken;
        }

        // Whether the engine evaluates a constraint at all: enabled on an active object, and switched on.
        private static bool Moves(Behaviour constraint) => constraint.isActiveAndEnabled && (constraint is VRC.Dynamics.VRCConstraintBase vrc
            ? vrc.IsActive : constraint is IConstraint unity && unity.constraintActive);

        public int PutBack()
        {
            int count = Local.PutBack(poses);
            foreach (var (constraint, settings) in constraints)
            {
                if (constraint == null || EditorJsonUtility.ToJson(constraint) == settings) continue;
                EditorJsonUtility.FromJsonOverwrite(settings, constraint);
                count++;
            }
            return count;
        }

        // Every Unity and VRChat constraint in the editor's memory that the engine evaluates (not those in assets).
        private static IEnumerable<Behaviour> Loaded() =>
            Resources.FindObjectsOfTypeAll<PositionConstraint>().Cast<Behaviour>()
                .Concat(Resources.FindObjectsOfTypeAll<RotationConstraint>())
                .Concat(Resources.FindObjectsOfTypeAll<ScaleConstraint>())
                .Concat(Resources.FindObjectsOfTypeAll<ParentConstraint>())
                .Concat(Resources.FindObjectsOfTypeAll<AimConstraint>())
                .Concat(Resources.FindObjectsOfTypeAll<LookAtConstraint>())
                .Concat(Resources.FindObjectsOfTypeAll<VRC.Dynamics.VRCConstraintBase>())
                .Where(c => c != null && !EditorUtility.IsPersistent(c));
    }

    // The PreLateUpdate entries that evaluate constraints, in the player loop's order: VRChat's (constraints and the
    // avatar dynamics stages around them, which run its constraints before and after PhysBones) and Unity's native
    // constraint manager.
    private static List<Action> Steps(out string problem)
    {
        problem = null;
        var steps = new List<Action>();
        bool unity = false;
        PlayerLoopSystem loop;
        try { loop = PlayerLoop.GetCurrentPlayerLoop(); }
        catch (Exception ex) { problem = "the player loop could not be read: " + ex.Message; return steps; }
        foreach (var system in loop.subSystemList ?? Array.Empty<PlayerLoopSystem>())
        {
            if (system.type == null || system.type.Name != "PreLateUpdate" || system.subSystemList == null) continue;
            foreach (var entry in system.subSystemList)
            {
                if (entry.type == null) continue;
                if (entry.updateDelegate != null && (entry.type.FullName ?? "").StartsWith("VRC.", StringComparison.Ordinal))
                    steps.Add(new Action(entry.updateDelegate));
                else if (entry.type.Name == "ConstraintManagerUpdate" && entry.updateFunction != IntPtr.Zero)
                {
                    // The entry holds the address of the native update function's pointer.
                    var function = Marshal.ReadIntPtr(entry.updateFunction);
                    if (function == IntPtr.Zero) continue;
                    steps.Add((Action)Marshal.GetDelegateForFunctionPointer(function, typeof(Action)));
                    unity = true;
                }
            }
        }
        if (!unity) problem = "Unity's constraint manager is not in the player loop";
        return steps;
    }

    // VRChat registers a constraint with its manager on a frame of its own: one added or enabled since (the version's,
    // an object the install just created) would not be evaluated.
    private static void Register(Transform root)
    {
        try
        {
            var manager = typeof(VRC.Dynamics.VRCConstraintBase).Assembly.GetType("VRC.Dynamics.VRCConstraintManager");
            var initialized = manager != null ? manager.GetProperty("IsInitialized", Static) : null;
            var registered = manager != null ? manager.GetMethod("IsConstraintRegistered", Static) : null;
            var register = manager != null ? manager.GetMethod("RegisterConstraint", Static) : null;
            if (initialized == null || registered == null || register == null || !(bool)initialized.GetValue(null)) return;
            foreach (var constraint in root.GetComponentsInChildren<VRC.Dynamics.VRCConstraintBase>(true))
                if (constraint.isActiveAndEnabled && !(bool)registered.Invoke(null, new object[] { constraint }))
                    register.Invoke(null, new object[] { constraint });
        }
        catch (Exception ex)
        {
            if (warned) return;
            warned = true;
            MCBLogger.LogWarning("[MCB] VRChat constraints added since the last frame could not be evaluated now: " + ex.Message);
        }
    }
}
#endif

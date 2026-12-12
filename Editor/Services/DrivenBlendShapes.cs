using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

/// <summary>
/// The blendshapes an avatar's own setup moves on its meshes, read before a version replaces them and checked after: a
/// version's body may not have them. Ultirex V5 (made on Rexouium 1.6) lacks the Unified Expressions shapes Rexouium 1.7's
/// face tracking template moves (JawOpen, MouthClosed...): installed on a Rexouium 1.7, its face tracking moved nothing,
/// and nothing said so.
/// </summary>
internal static class DrivenBlendShapes
{
    /// <summary>One mesh's shapes the avatar moves; those moved by face tracking in <see cref="FaceTracking"/> too.</summary>
    internal sealed class Driven
    {
        public string Path;
        public Mesh Mesh;
        public readonly HashSet<string> Shapes = new HashSet<string>(StringComparer.Ordinal);
        public readonly HashSet<string> FaceTracking = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>The ones the descriptor moves (visemes, eyelids, native face tracking).</summary>
        public readonly HashSet<string> Descriptor = new HashSet<string>(StringComparer.Ordinal);
    }

    /// <summary>Shapes a version's mesh no longer has, on one renderer.</summary>
    internal sealed class Lost
    {
        public string Path;
        public List<string> Shapes = new List<string>();
        public List<string> FaceTracking = new List<string>();
        public int FaceTrackingBefore;
    }

    /// <summary>
    /// The shapes of each skinned mesh under <paramref name="root"/> that something on the avatar moves: an animation any
    /// of its controllers or components reaches (playable layers, Animators, and the controllers and clips VRCFury and
    /// Modular Avatar components merge at build time, which are not built yet), or its descriptor (visemes, eyelids, native
    /// face tracking). Read on the scene's avatar, before an install.
    /// </summary>
    internal static List<Driven> Capture(Transform root)
    {
        var result = new List<Driven>();
        if (root == null) return result;
        var byPath = Bound(root);
        var descriptor = root.GetComponent<VRCAvatarDescriptor>();
        foreach (var renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            var mesh = renderer.sharedMesh;
            if (mesh == null || mesh.blendShapeCount == 0) continue;
            var driven = new Driven { Path = AnimationUtility.CalculateTransformPath(renderer.transform, root), Mesh = mesh };
            var names = new HashSet<string>(Enumerable.Range(0, mesh.blendShapeCount).Select(mesh.GetBlendShapeName), StringComparer.Ordinal);
            if (byPath.TryGetValue(renderer.name, out var animated))
                foreach (var pair in animated.Where(p => names.Contains(p.Key)))
                {
                    driven.Shapes.Add(pair.Key);
                    if (pair.Value) driven.FaceTracking.Add(pair.Key);
                }
            if (descriptor != null) NamedBy(descriptor, renderer, names, driven);
            if (driven.Shapes.Count > 0) result.Add(driven);
        }
        return result;
    }

    // Shapes the avatar's clips animate, by the renderer name their path ends with (components' clips are relative to where
    // they merge: the renderer's own name is what they share), each with whether face tracking moves it.
    private static Dictionary<string, Dictionary<string, bool>> Bound(Transform root)
    {
        var byPath = new Dictionary<string, Dictionary<string, bool>>(StringComparer.Ordinal);
        foreach (var (clip, faceTracking) in Clips(root))
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                if (binding.type != typeof(SkinnedMeshRenderer) || !binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) continue;
                string name = binding.path.Substring(binding.path.LastIndexOf('/') + 1);
                if (!byPath.TryGetValue(name, out var shapes)) byPath[name] = shapes = new Dictionary<string, bool>(StringComparer.Ordinal);
                string shape = binding.propertyName.Substring("blendShape.".Length);
                shapes[shape] = shapes.TryGetValue(shape, out bool was) && was || faceTracking;
            }
        return byPath;
    }

    /// <summary>
    /// What each captured mesh's shapes became once a version replaced the mesh: the ones its new mesh lacks that something
    /// still moves (the previous version's logic, which the install removed, no longer counts).
    /// </summary>
    internal static List<Lost> Missing(Transform root, IEnumerable<Driven> before)
    {
        var lost = new List<Lost>();
        if (root == null || before == null) return lost;
        Dictionary<string, Dictionary<string, bool>> now = null;
        foreach (var driven in before)
        {
            var renderer = (string.IsNullOrEmpty(driven.Path) ? root : root.Find(driven.Path))?.GetComponent<SkinnedMeshRenderer>();
            var mesh = renderer != null ? renderer.sharedMesh : null;
            // Gone, or the same mesh: nothing of the version's to compare.
            if (mesh == null || mesh == driven.Mesh) continue;
            now = now ?? Bound(root);
            now.TryGetValue(renderer.name, out var animated);
            // Still moved: by an animation the avatar has now, or by the descriptor (visemes, eyelids, native face tracking).
            bool Moved(string shape) => animated != null && animated.ContainsKey(shape) || driven.Descriptor.Contains(shape);
            var missing = driven.Shapes.Where(s => mesh.GetBlendShapeIndex(s) < 0 && Moved(s)).OrderBy(s => s, StringComparer.Ordinal).ToList();
            if (missing.Count == 0) continue;
            lost.Add(new Lost { Path = driven.Path, Shapes = missing, FaceTracking = missing.Where(driven.FaceTracking.Contains).ToList(), FaceTrackingBefore = driven.FaceTracking.Count });
        }
        return lost;
    }

    /// <summary>One warning per mesh, for MCB's window and the issue reports; empty when nothing was lost.</summary>
    internal static IEnumerable<string> Messages(IEnumerable<Lost> lost, string versionTitle)
    {
        string version = string.IsNullOrEmpty(versionTitle) ? "this version" : versionTitle;
        foreach (var mesh in lost)
        {
            int other = mesh.Shapes.Count - mesh.FaceTracking.Count;
            if (mesh.FaceTracking.Count > 0)
                yield return "Face tracking: " + mesh.FaceTracking.Count + " of the " + mesh.FaceTrackingBefore + " blendshapes your face tracking moves on “" +
                             mesh.Path + "” are not on " + version + "'s body (" + Some(mesh.FaceTracking) + "), so they will not move. " +
                             "This body has its own face shapes: set face tracking up again for it (My Avatar's Face tracking card uses them), " +
                             "or go back to the original base to keep the face tracking you had.";
            if (other > 0)
                yield return other + " blendshape" + (other == 1 ? "" : "s") + " your avatar's animations or settings move on “" + mesh.Path + "” " +
                             (other == 1 ? "is" : "are") + " not on " + version + "'s body (" + Some(mesh.Shapes.Except(mesh.FaceTracking).ToList()) +
                             "): those animations no longer change it.";
        }
    }

    private static string Some(IReadOnlyList<string> names) =>
        string.Join(", ", names.Take(4)) + (names.Count > 4 ? " and " + (names.Count - 4) + " more" : "");

    // ---- What reaches the avatar's animations -----------------------------------------------------------------

    /// <summary>
    /// Every clip the avatar reaches, with whether it plays in a face tracking controller: the descriptor's layers, Animators,
    /// and any controller, override or clip a component on the avatar refers to (VRCFury's Full Controller, Modular Avatar's
    /// Merge Animator, templates' prefabs: merged only at build time).
    /// </summary>
    internal static IEnumerable<(AnimationClip clip, bool faceTracking)> Clips(Transform root)
    {
        var seen = new HashSet<Object>();
        var clips = new Dictionary<AnimationClip, bool>();
        void Add(AnimationClip clip, bool faceTracking)
        {
            if (clip == null) return;
            clips[clip] = clips.TryGetValue(clip, out bool was) && was || faceTracking;
        }
        void Controller(RuntimeAnimatorController controller)
        {
            if (controller == null || !seen.Add(controller)) return;
            bool faceTracking = controller is AnimatorController editable && editable.parameters.Any(p => IsFaceTrackingParameter(p.name));
            if (controller is AnimatorOverrideController overrides)
            {
                Controller(overrides.runtimeAnimatorController);
                faceTracking = overrides.runtimeAnimatorController is AnimatorController inner && inner.parameters.Any(p => IsFaceTrackingParameter(p.name));
            }
            foreach (var clip in controller.animationClips) Add(clip, faceTracking);
        }
        foreach (var component in root.GetComponentsInChildren<Component>(true))
        {
            if (component == null || component is Transform || component is Renderer) continue;
            if (component is Animator animator) { Controller(animator.runtimeAnimatorController); continue; }
            using (var serialized = new SerializedObject(component))
            {
                var property = serialized.GetIterator();
                bool enter = true;
                while (property.Next(enter))
                {
                    enter = property.propertyType != SerializedPropertyType.String;
                    if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                    var value = property.objectReferenceValue;
                    if (value is RuntimeAnimatorController controller) Controller(controller);
                    else if (value is AnimationClip clip) Add(clip, false);
                }
            }
        }
        return clips.Select(p => (p.Key, p.Value));
    }

    /// <summary>
    /// A parameter VRCFaceTracking or a face tracking template drives: Unified Expressions and its v1/v2 prefixes
    /// ("FT/v2/JawOpen", "v2/EyeLidLeft"), the tracking switches, SRanipal's legacy names.
    /// </summary>
    internal static bool IsFaceTrackingParameter(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        // OSCmooth's copies keep the name after their own prefix ("OSCm/Proxy/FT/v2/JawOpen").
        if (name.Contains("v2/") || name.Contains("v1/")) return true;
        string bare = name.Substring(name.LastIndexOf('/') + 1);
        return bare == "EyeTrackingActive" || bare == "LipTrackingActive" || bare == "ExpressionTrackingActive" ||
               bare.StartsWith("EyesDilation", StringComparison.Ordinal) || bare.StartsWith("EyeLid", StringComparison.Ordinal);
    }

    // The renderer's shapes the descriptor names, whatever the field: visemes, jaw flap and native face tracking (by name),
    // eyelids (by index).
    private static void NamedBy(VRCAvatarDescriptor descriptor, SkinnedMeshRenderer renderer, HashSet<string> names, Driven driven)
    {
        var eyes = descriptor.customEyeLookSettings;
        if (descriptor.enableEyeLook && eyes.eyelidType == VRCAvatarDescriptor.EyelidType.Blendshapes && eyes.eyelidsSkinnedMesh == renderer && eyes.eyelidsBlendshapes != null)
            foreach (int index in eyes.eyelidsBlendshapes)
                if (index >= 0 && index < renderer.sharedMesh.blendShapeCount)
                {
                    driven.Shapes.Add(renderer.sharedMesh.GetBlendShapeName(index));
                    driven.Descriptor.Add(renderer.sharedMesh.GetBlendShapeName(index));
                }
        var found = new List<(string path, string name)>();
        bool refers = false;
        using (var serialized = new SerializedObject(descriptor))
        {
            var property = serialized.GetIterator();
            bool enter = true;
            while (property.Next(enter))
            {
                enter = property.propertyType != SerializedPropertyType.String;
                if (property.propertyType == SerializedPropertyType.ObjectReference) refers |= property.objectReferenceValue == renderer;
                else if (property.propertyType == SerializedPropertyType.String && names.Contains(property.stringValue))
                    found.Add((property.propertyPath, property.stringValue));
            }
        }
        if (!refers) return;
        foreach (var (path, name) in found)
        {
            driven.Shapes.Add(name);
            driven.Descriptor.Add(name);
            // Newer SDKs' native face tracking keeps its shapes under a field of their own.
            if (path.IndexOf("aceTracking", StringComparison.Ordinal) >= 0 || path.IndexOf("unifiedExpression", StringComparison.OrdinalIgnoreCase) >= 0)
                driven.FaceTracking.Add(name);
        }
    }
}

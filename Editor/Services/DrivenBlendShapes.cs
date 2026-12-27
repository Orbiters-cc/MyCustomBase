using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Orbiters.Toolkit.Editor.VRChat;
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
        /// <summary>
        /// What moves each shape, as the person knows it: the avatar's top object holding it ("Face Tracking UE Debug"; null
        /// on the avatar's root) and the controller or clip ("FX - Cheek_Interactions").
        /// </summary>
        public readonly Dictionary<string, HashSet<(string holder, string name)>> Sources = new Dictionary<string, HashSet<(string holder, string name)>>(StringComparer.Ordinal);
    }

    /// <summary>Shapes a version's mesh no longer has, on one renderer.</summary>
    internal sealed class Lost
    {
        public string Path;
        public List<string> Shapes = new List<string>();
        public List<string> FaceTracking = new List<string>();
        public int FaceTrackingBefore;
        /// <summary>What moves each lost shape (see <see cref="Driven.Sources"/>).</summary>
        public Dictionary<string, HashSet<(string holder, string name)>> Sources = new Dictionary<string, HashSet<(string holder, string name)>>(StringComparer.Ordinal);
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
        foreach (var renderer in AvatarScope.Components<SkinnedMeshRenderer>(root))
        {
            var mesh = renderer.sharedMesh;
            if (mesh == null || mesh.blendShapeCount == 0) continue;
            var driven = new Driven { Path = AnimationUtility.CalculateTransformPath(renderer.transform, root), Mesh = mesh };
            var names = new HashSet<string>(Enumerable.Range(0, mesh.blendShapeCount).Select(mesh.GetBlendShapeName), StringComparer.Ordinal);
            if (byPath.TryGetValue(renderer.name, out var animated))
                foreach (var pair in animated.Where(p => names.Contains(p.Key)))
                {
                    driven.Shapes.Add(pair.Key);
                    if (pair.Value.FaceTracking) driven.FaceTracking.Add(pair.Key);
                    driven.Sources[pair.Key] = new HashSet<(string holder, string name)>(pair.Value.Sources);
                }
            if (descriptor != null) NamedBy(descriptor, renderer, names, driven);
            if (driven.Shapes.Count > 0) result.Add(driven);
        }
        return result;
    }

    /// <summary>The blendshapes the animations under <paramref name="root"/> move, by the name of the renderer holding them.</summary>
    internal static ILookup<string, string> Animated(Transform root) =>
        Bound(root).SelectMany(r => r.Value.Keys.Select(shape => (renderer: r.Key, shape))).ToLookup(x => x.renderer, x => x.shape, StringComparer.Ordinal);

    /// <summary>How the avatar moves one shape: whether face tracking does, and what (see <see cref="Driven.Sources"/>).</summary>
    private sealed class Use
    {
        public bool FaceTracking;
        public readonly HashSet<(string holder, string name)> Sources = new HashSet<(string holder, string name)>();
    }

    // Shapes the avatar's clips animate, by the renderer name their path ends with (components' clips are relative to where
    // they merge: the renderer's own name is what they share).
    private static Dictionary<string, Dictionary<string, Use>> Bound(Transform root)
    {
        var byPath = new Dictionary<string, Dictionary<string, Use>>(StringComparer.Ordinal);
        foreach (var (clip, faceTracking, source) in Clips(root))
            foreach (var (name, shape) in ShapesOf(clip))
            {
                if (!byPath.TryGetValue(name, out var shapes)) byPath[name] = shapes = new Dictionary<string, Use>(StringComparer.Ordinal);
                if (!shapes.TryGetValue(shape, out var use)) shapes[shape] = use = new Use();
                use.FaceTracking |= faceTracking;
                if (source.name != null) use.Sources.Add(source);
            }
        return byPath;
    }

    // ---- Read once, again only once changed ------------------------------------------------------------------
    // A warning checks itself after each change to its avatar: what the avatar's assets and components hold is read again
    // only once their dirty count moved (an edit), not on every check.

    private static readonly Dictionary<int, (int dirty, (string renderer, string shape)[] shapes)> ClipShapes = new Dictionary<int, (int, (string, string)[])>();
    private static readonly Dictionary<int, (int dirty, AnimationClip[] clips)> ControllerClips = new Dictionary<int, (int, AnimationClip[])>();
    private static readonly Dictionary<int, (int dirty, (AnimationClip[] clips, HashSet<string> reads)[] layers)> ControllerLayers = new Dictionary<int, (int, (AnimationClip[], HashSet<string>)[])>();
    private static readonly Dictionary<int, (int dirty, Object[] references)> ComponentReferences = new Dictionary<int, (int, Object[])>();

    [InitializeOnLoadMethod]
    private static void ForgetOnProjectChange() => EditorApplication.projectChanged += () => { ClipShapes.Clear(); ControllerClips.Clear(); ControllerLayers.Clear(); ComponentReferences.Clear(); };

    // The blendshapes a clip animates, by the renderer name its path ends with.
    private static (string renderer, string shape)[] ShapesOf(AnimationClip clip)
    {
        int id = clip.GetInstanceID(), dirty = EditorUtility.GetDirtyCount(clip);
        if (ClipShapes.TryGetValue(id, out var known) && known.dirty == dirty) return known.shapes;
        var shapes = AnimationUtility.GetCurveBindings(clip)
            .Where(b => b.type == typeof(SkinnedMeshRenderer) && b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal))
            .Select(b => (b.path.Substring(b.path.LastIndexOf('/') + 1), b.propertyName.Substring("blendShape.".Length))).ToArray();
        ClipShapes[id] = (dirty, shapes);
        return shapes;
    }

    // The clips a controller plays.
    private static AnimationClip[] ClipsOf(RuntimeAnimatorController controller)
    {
        int id = controller.GetInstanceID(), dirty = EditorUtility.GetDirtyCount(controller);
        if (ControllerClips.TryGetValue(id, out var known) && known.dirty == dirty) return known.clips;
        var clips = controller.animationClips.Where(c => c != null).Distinct().ToArray();
        ControllerClips[id] = (dirty, clips);
        return clips;
    }

    // Each layer's clips and the tracked values it reads (FaceTrackingSetups.Reads).
    private static (AnimationClip[] clips, HashSet<string> reads)[] LayersOf(AnimatorController controller)
    {
        int id = controller.GetInstanceID(), dirty = EditorUtility.GetDirtyCount(controller);
        if (ControllerLayers.TryGetValue(id, out var known) && known.dirty == dirty) return known.layers;
        var layers = (controller.layers ?? new AnimatorControllerLayer[0]).Where(l => l.stateMachine != null)
            .Select(l => (MachineClips(l.stateMachine).Distinct().ToArray(), FaceTrackingSetups.Reads(l.stateMachine))).ToArray();
        ControllerLayers[id] = (dirty, layers);
        return layers;
    }

    private static IEnumerable<AnimationClip> MachineClips(AnimatorStateMachine machine)
    {
        IEnumerable<AnimationClip> Motion(Motion motion) =>
            motion is BlendTree tree ? tree.children.SelectMany(c => Motion(c.motion)) : motion is AnimationClip clip ? new[] { clip } : Enumerable.Empty<AnimationClip>();
        return machine.states.Where(s => s.state != null).SelectMany(s => Motion(s.state.motion))
            .Concat(machine.stateMachines.Where(m => m.stateMachine != null).SelectMany(m => MachineClips(m.stateMachine)));
    }

    // The controllers and clips a component refers to.
    private static Object[] ReferencesOf(Component component)
    {
        int id = component.GetInstanceID(), dirty = EditorUtility.GetDirtyCount(component);
        if (ComponentReferences.TryGetValue(id, out var known) && known.dirty == dirty) return known.references;
        var references = new List<Object>();
        using (var serialized = new SerializedObject(component))
        {
            var property = serialized.GetIterator();
            bool enter = true;
            while (property.Next(enter))
            {
                enter = property.propertyType != SerializedPropertyType.String;
                if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                var value = property.objectReferenceValue;
                if (value is RuntimeAnimatorController || value is AnimationClip) references.Add(value);
            }
        }
        var found = references.ToArray();
        ComponentReferences[id] = (dirty, found);
        return found;
    }

    /// <summary>
    /// What each captured mesh's shapes became once a version replaced the mesh: the ones its new mesh lacks that something
    /// still moves (the previous version's logic, which the install removed, no longer counts).
    /// </summary>
    internal static List<Lost> Missing(Transform root, IEnumerable<Driven> before)
    {
        var lost = new List<Lost>();
        if (root == null || before == null) return lost;
        Dictionary<string, Dictionary<string, Use>> now = null;
        // The descriptor's shapes the install pointed at the version's own (Viseme_AA → AA_V_AA) still move.
        var remapped = new HashSet<string>(AvatarScope.Components<MyCustomBase>(root).SelectMany(o => o.descriptorShapes ?? new List<DescriptorShapeMemory>())
            .Where(m => !string.IsNullOrEmpty(m.set)).Select(m => m.own), StringComparer.Ordinal);
        foreach (var driven in before)
        {
            var renderer = (string.IsNullOrEmpty(driven.Path) ? root : root.Find(driven.Path))?.GetComponent<SkinnedMeshRenderer>();
            var mesh = renderer != null ? renderer.sharedMesh : null;
            // Gone, or the same mesh: nothing of the version's to compare.
            if (mesh == null || mesh == driven.Mesh) continue;
            now = now ?? Bound(root);
            now.TryGetValue(renderer.name, out var animated);
            // Still moved: by an animation the avatar has now, or by the descriptor (visemes, eyelids, native face tracking).
            bool Moved(string shape) => animated != null && animated.ContainsKey(shape) || driven.Descriptor.Contains(shape) && !remapped.Contains(shape);
            // Moved by face tracking still: a face tracking controller the avatar has now (one left out of uploads moves nothing),
            // or the descriptor's native face tracking.
            bool FaceTrackingNow(string shape) => animated != null && animated.TryGetValue(shape, out var use) && use.FaceTracking
                                                  || driven.FaceTracking.Contains(shape) && driven.Descriptor.Contains(shape);
            var missing = driven.Shapes.Where(s => mesh.GetBlendShapeIndex(s) < 0 && Moved(s)).OrderBy(s => s, StringComparer.Ordinal).ToList();
            if (missing.Count == 0) continue;
            var sources = new Dictionary<string, HashSet<(string holder, string name)>>(StringComparer.Ordinal);
            foreach (string shape in missing)
            {
                var from = new HashSet<(string holder, string name)>();
                if (animated != null && animated.TryGetValue(shape, out var use)) from.UnionWith(use.Sources);
                else if (driven.Sources.TryGetValue(shape, out var was)) from.UnionWith(was);
                if (from.Count == 0 && driven.Descriptor.Contains(shape)) from.Add((null, DescriptorSource));
                sources[shape] = from;
            }
            lost.Add(new Lost { Path = driven.Path, Shapes = missing, FaceTracking = missing.Where(FaceTrackingNow).ToList(), FaceTrackingBefore = driven.FaceTracking.Count, Sources = sources });
        }
        return lost;
    }

    /// <summary>What a lost shape's descriptor field is to the person (an eyelid, a viseme, the jaw flap).</summary>
    internal const string DescriptorSource = "Lip sync and blinking";

    /// <summary>
    /// What the install changed in what the avatar's own animations move, per mesh, said as MCB's window and the issue
    /// reports say it; empty when nothing was lost. Face tracking is left to its own card (<see cref="FaceTrackingCard"/>,
    /// from the verdict My Avatar shows too): it was made for the previous body's shape names, and the version's face has its own.
    /// </summary>
    internal static IEnumerable<(string message, string details)> Notes(IEnumerable<Lost> lost, string body)
    {
        string version = string.IsNullOrEmpty(body) ? "this version's body" : body + "'s body";
        foreach (var mesh in lost)
        {
            var other = mesh.Shapes.Except(mesh.FaceTracking).ToList();
            if (other.Count == 0) continue;
            // By what moves them, as the person knows it: their gesture or ear controller, the FX layer, lip sync and blinking.
            var groups = other.GroupBy(s => mesh.Sources.TryGetValue(s, out var from) && from.Any(f => !string.IsNullOrEmpty(f.name))
                    ? from.Select(f => f.name).Where(f => !string.IsNullOrEmpty(f)).OrderBy(f => f, StringComparer.Ordinal).First() : "Other animations")
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
            // The sentence names what moves them; the shapes themselves are in the details (the window's tooltip, the log).
            string listed = Some(groups.Select(g => g.Key).ToList(), 3);
            string details = "Shapes not on " + version + ": " + string.Join("; ", groups.Select(g => g.Key + " (" + string.Join(", ", g) + ")")) + ".";
            yield return ("A few of your own animations move shapes " + version + " doesn't have, so they no longer change “" + mesh.Path + "”: " + listed + ".", details);
        }
    }

    private static string Some(IReadOnlyList<string> names, int shown = 4) =>
        string.Join(", ", names.Take(shown)) + (names.Count > shown ? " and " + (names.Count - shown) + " more" : "");

    // ---- What reaches the avatar's animations -----------------------------------------------------------------

    /// <summary>
    /// Every clip the avatar reaches, with whether it plays in a face tracking setup's controller and what holds it (see
    /// <see cref="Driven.Sources"/>): the descriptor's layers, Animators, and any controller, override or clip a component
    /// on the avatar refers to (VRCFury's Full Controller, Modular Avatar's Merge Animator, templates' prefabs: merged only
    /// at build time). Objects left out of uploads (tagged EditorOnly) move nothing. Face tracking is what brings the tracked
    /// values (<see cref="FaceTrackingSetups"/>, the definition My Avatar uses): the controllers of an object declaring them
    /// that read them, and under that object what reads them (a template's debug display); a controller elsewhere reading
    /// tracked values (ears following a smile, a cheek squish) is one of the avatar's own animations.
    /// </summary>
    internal static IEnumerable<(AnimationClip clip, bool faceTracking, (string holder, string name) source)> Clips(Transform root)
    {
        var seen = new HashSet<Object>();
        var clips = new Dictionary<AnimationClip, (bool faceTracking, HashSet<(string holder, string name)> sources)>();
        void Add(AnimationClip clip, bool faceTracking, (string holder, string name) source)
        {
            if (clip == null) return;
            if (!clips.TryGetValue(clip, out var was)) clips[clip] = was = (false, new HashSet<(string holder, string name)>());
            was.sources.Add(source);
            clips[clip] = (was.faceTracking || faceTracking, was.sources);
        }
        var setups = FaceTrackingSetups.Find(root).Where(s => !s.Native).ToList();
        // The tracked values a controller moves shapes with, when it is a setup's: one of the controllers it reads its values
        // with, or (under its object) one reading them.
        HashSet<string> TrackedIn(AnimatorController read, Transform at)
        {
            HashSet<string> values = null;
            foreach (var s in setups)
                if (s.Controllers.Contains(read) || s.Object.transform != root && at != null && at.IsChildOf(s.Object.transform) && FaceTrackingSetups.PartOf(s, read))
                    (values = values ?? new HashSet<string>(StringComparer.Ordinal)).UnionWith(s.Values);
            return values;
        }
        void Controller(RuntimeAnimatorController controller, string holder, Transform at)
        {
            if (controller == null || !seen.Add(controller)) return;
            var overrides = controller as AnimatorOverrideController;
            if (overrides != null) Controller(overrides.runtimeAnimatorController, holder, at);
            // Face tracking per layer: a layer reading tracked values (in its blend trees or conditions) moves its shapes with
            // them; the controller's other layers (a toggle merged into the same FX) are the avatar's own animations.
            var tracking = new HashSet<AnimationClip>();
            var read = overrides != null ? overrides.runtimeAnimatorController as AnimatorController : controller as AnimatorController;
            if (read != null && TrackedIn(read, at) is HashSet<string> values)
            {
                var swapped = new Dictionary<AnimationClip, AnimationClip>();
                if (overrides != null)
                {
                    var pairs = new List<KeyValuePair<AnimationClip, AnimationClip>>();
                    overrides.GetOverrides(pairs);
                    foreach (var pair in pairs) if (pair.Key != null && pair.Value != null) swapped[pair.Key] = pair.Value;
                }
                foreach (var (layerClips, reads) in LayersOf(read))
                    if (reads.Overlaps(values))
                        foreach (var clip in layerClips) tracking.Add(swapped.TryGetValue(clip, out var to) ? to : clip);
            }
            foreach (var clip in ClipsOf(controller)) Add(clip, tracking.Contains(clip), (holder, controller.name));
        }
        if (root.GetComponent<VRCAvatarDescriptor>() is VRCAvatarDescriptor descriptor)
            foreach (var layer in (descriptor.baseAnimationLayers ?? new VRCAvatarDescriptor.CustomAnimLayer[0]).Concat(descriptor.specialAnimationLayers ?? new VRCAvatarDescriptor.CustomAnimLayer[0]))
                if (!layer.isDefault) Controller(layer.animatorController, null, root);
        foreach (var component in AvatarScope.Components<Component>(root))
        {
            if (component is Transform || component is Renderer || AvatarScope.LeftOut(component.transform, root)) continue;
            // Under the avatar's root: the object the person put there (a template's prefab), named as they see it.
            string holder = Holder(component.transform, root);
            if (component is Animator animator) { Controller(animator.runtimeAnimatorController, holder, component.transform); continue; }
            foreach (var value in ReferencesOf(component))
            {
                if (value is RuntimeAnimatorController controller) Controller(controller, holder, component.transform);
                else if (value is AnimationClip clip) Add(clip, false, (holder, clip.name));
            }
        }
        foreach (var pair in clips)
        {
            foreach (var source in pair.Value.sources) yield return (pair.Key, pair.Value.faceTracking, source);
        }
    }

    // The avatar's top object holding this one ("Face Tracking UE Debug"); null on the root itself (its controllers are named instead).
    private static string Holder(Transform transform, Transform root)
    {
        if (transform == root) return null;
        while (transform.parent != null && transform.parent != root) transform = transform.parent;
        return transform.name;
    }


    // The renderer's shapes the descriptor uses, whatever the field: visemes or the jaw flap (by lip sync style) and native
    // face tracking (by name), eyelids (by index, when eye look moves them).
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
        // Lip sync uses its visemes or its jaw flap shape, by its style: the other field is left as it was, unused.
        bool visemes = descriptor.lipSync == VRC.SDKBase.VRC_AvatarDescriptor.LipSyncStyle.VisemeBlendShape;
        bool jaw = descriptor.lipSync == VRC.SDKBase.VRC_AvatarDescriptor.LipSyncStyle.JawFlapBlendShape;
        foreach (var (path, name) in found)
        {
            if (!visemes && path.StartsWith("VisemeBlendShapes", StringComparison.Ordinal) || !jaw && path == "MouthOpenBlendShapeName") continue;
            driven.Shapes.Add(name);
            driven.Descriptor.Add(name);
            // Newer SDKs' native face tracking keeps its shapes under a field of their own.
            if (path.IndexOf("aceTracking", StringComparison.Ordinal) >= 0 || path.IndexOf("unifiedExpression", StringComparison.OrdinalIgnoreCase) >= 0)
                driven.FaceTracking.Add(name);
        }
    }
}

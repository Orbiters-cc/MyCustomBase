#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using Orbiters.Toolkit.Editor.VRChat.BlendShapes;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

/// <summary>
/// The avatar descriptor names face shapes on one mesh: the 15 visemes and the jaw flap by name, the eyelids (blink,
/// looking up, looking down) by index. When MCB gives that renderer another mesh (a version's, or the original back), each
/// keeps its shape:
/// <list type="bullet">
/// <item>an eyelid index follows its shape's name (Ultirex's mesh has "Throat" and "TailSkinny" where Rexouium had "LookUp"
/// and "LookDown");</item>
/// <item>a shape the new mesh lacks becomes the new mesh's own shape for the same thing: its viseme by VRChat's viseme names
/// (Rexouium 1.7 names "Viseme_AA", Ultirex V5 has "AA_V_AA"), else the shape with the same name once a prefix like
/// "Facial_Blends." is left out. With none, an eyelid is off and a viseme keeps its name (VRChat skips it). Lip sync on a
/// name the mesh lacks also made VRCFury's Blendshape Optimizer bake the real viseme shapes away.</item>
/// </list>
/// What the descriptor named before is kept on the avatar's <see cref="MyCustomBase"/> (<see cref="DescriptorShapeMemory"/>),
/// recorded for Undo with the change. That record is the person's own and always comes back once the mesh has it, whatever
/// lip sync and eye look use by then. Otherwise a name follows when the descriptor uses it (the visemes with viseme lip sync,
/// the jaw flap with jaw flap lip sync); a name not in use stays exactly as it is. The eyelids are indices into the mesh, so
/// they always follow their shape's name: an index never ends up on another shape. A value the person set while a version
/// was on is theirs.
/// </summary>
public static class DescriptorFaceShapes
{
    private const string UndoName = "Keep face shapes";

    /// <summary>Gives <paramref name="renderer"/> <paramref name="mesh"/>, keeping the descriptor's face shapes. Record the renderer for Undo first.</summary>
    public static void Assign(SkinnedMeshRenderer renderer, Mesh mesh)
    {
        var previous = renderer.sharedMesh;
        renderer.sharedMesh = mesh;
        Follow(renderer, previous, mesh);
    }

    public static void Follow(SkinnedMeshRenderer renderer, Mesh from, Mesh to)
    {
        if (renderer == null || from == null || to == null || from == to) return;
        var descriptor = renderer.GetComponentInParent<VRCAvatarDescriptor>(true);
        if (descriptor == null) return;
        var owner = descriptor.GetComponentInChildren<MyCustomBase>(true);
        var memory = owner != null ? owner.descriptorShapes ?? new List<DescriptorShapeMemory>() : new List<DescriptorShapeMemory>();
        var kept = memory.Select(m => new DescriptorShapeMemory { slot = m.slot, own = m.own, set = m.set }).ToList();
        var names = Enumerable.Range(0, to.blendShapeCount).Select(to.GetBlendShapeName).ToArray();
        var has = new HashSet<string>(names, StringComparer.Ordinal);
        bool Recorded(string slot) => kept.Any(m => m.slot == slot);

        bool onMesh = descriptor.VisemeSkinnedMesh == renderer;
        var lipSync = descriptor.lipSync;
        string[] visemes = descriptor.VisemeBlendShapes;
        if (onMesh && visemes != null)
        {
            bool used = lipSync == VRC.SDKBase.VRC_AvatarDescriptor.LipSyncStyle.VisemeBlendShape;
            var followed = (string[])visemes.Clone();
            for (int v = 0; v < followed.Length && v < VisemeShapes.Visemes.Length; v++)
            {
                string slot = "viseme " + VisemeShapes.Visemes[v];
                if (!used && !Recorded(slot)) continue;
                int at = v;
                string current = followed[v] ?? "", shape = Keep(kept, slot, current, has, own => VisemeShapes.Find(names, at) ?? SameName(names, own), true);
                if (shape != current) followed[v] = shape;
            }
            if (followed.SequenceEqual(visemes)) followed = visemes;
            visemes = followed;
        }
        string jaw = descriptor.MouthOpenBlendShapeName;
        if (onMesh && (lipSync == VRC.SDKBase.VRC_AvatarDescriptor.LipSyncStyle.JawFlapBlendShape || Recorded("jaw")))
        {
            string mouth = jaw ?? "", opened = Keep(kept, "jaw", mouth, has, own => SameName(names, own), true);
            if (opened != mouth) jaw = opened;
        }

        var eyes = descriptor.customEyeLookSettings;
        int[] eyelids = eyes.eyelidsBlendshapes;
        if (eyes.eyelidsSkinnedMesh == renderer && eyelids != null && eyelids.Length > 0)
        {
            eyelids = (int[])eyelids.Clone();
            for (int i = 0; i < eyelids.Length; i++)
            {
                string current = eyelids[i] >= 0 && eyelids[i] < from.blendShapeCount ? from.GetBlendShapeName(eyelids[i]) : "";
                string shape = Keep(kept, "eyelid " + i, current, has, own => SameName(names, own), false);
                eyelids[i] = string.IsNullOrEmpty(shape) ? (eyelids[i] < 0 && current.Length == 0 ? eyelids[i] : -1) : to.GetBlendShapeIndex(shape);
            }
            if (eyelids.SequenceEqual(eyes.eyelidsBlendshapes)) eyelids = eyes.eyelidsBlendshapes;
        }

        bool descriptorChanged = visemes != descriptor.VisemeBlendShapes || jaw != descriptor.MouthOpenBlendShapeName || eyelids != eyes.eyelidsBlendshapes;
        if (descriptorChanged)
        {
            Undo.RecordObject(descriptor, UndoName);
            descriptor.VisemeBlendShapes = visemes;
            descriptor.MouthOpenBlendShapeName = jaw;
            eyes.eyelidsBlendshapes = eyelids;
            descriptor.customEyeLookSettings = eyes;
            EditorUtility.SetDirty(descriptor);
            PrefabUtility.RecordPrefabInstancePropertyModifications(descriptor);
        }
        if (owner != null && !Same(kept, memory))
        {
            Undo.RecordObject(owner, UndoName);
            owner.descriptorShapes = kept;
            EditorUtility.SetDirty(owner);
            PrefabUtility.RecordPrefabInstancePropertyModifications(owner);
        }
    }

    /// <summary>
    /// The shape one descriptor field names on the new mesh. <paramref name="current"/> is what it names now ("" for none).
    /// The person's own name comes first (remembered while MCB named another, unless they changed the field since), then the
    /// current one, then <paramref name="match"/> from the person's own name (a mesh between may have lacked it).
    /// <paramref name="keepMissing"/>: a name with no match stays (a viseme);
    /// otherwise the field is emptied (an eyelid is off).
    /// </summary>
    private static string Keep(List<DescriptorShapeMemory> memory, string slot, string current, HashSet<string> has, Func<string, string> match, bool keepMissing)
    {
        var remembered = memory.FirstOrDefault(m => m.slot == slot);
        // Changed by the person since MCB set it: theirs now.
        if (remembered != null && remembered.set != current)
        {
            memory.Remove(remembered);
            remembered = null;
        }
        string own = remembered != null ? remembered.own : current;
        if (string.IsNullOrEmpty(own)) return current;
        if (has.Contains(own))
        {
            if (remembered != null) memory.Remove(remembered);
            return own;
        }
        if (current.Length > 0 && has.Contains(current)) return current;
        string found = match(own);
        if (string.IsNullOrEmpty(found) && keepMissing)
        {
            if (remembered != null) memory.Remove(remembered);
            return own;
        }
        string result = found ?? "";
        if (remembered != null) remembered.set = result;
        else memory.Add(new DescriptorShapeMemory { slot = slot, own = own, set = result });
        return result;
    }

    // The mesh's shape with the same name once letters and digits only are compared, prefixes before the last '.' or '/'
    // left out ("Facial_Blends.Jaw_Down" is "Jaw_Down").
    private static string SameName(string[] names, string name)
    {
        string key = Key(name);
        if (key.Length == 0) return null;
        return names.Where(n => Key(n) == key).OrderBy(n => n.Length).FirstOrDefault();
    }

    private static string Key(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        string last = name.Substring(Math.Max(name.LastIndexOf('.'), name.LastIndexOf('/')) + 1);
        return new string(last.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    }

    private static bool Same(List<DescriptorShapeMemory> a, List<DescriptorShapeMemory> b) =>
        a.Count == b.Count && a.Zip(b, (x, y) => x.slot == y.slot && x.own == y.own && x.set == y.set).All(s => s);

    /// <summary>
    /// The descriptor's shape names an install pointed at the version's own shapes (visemes, jaw flap, eyelids), with the
    /// person's own: "Viseme_AA → AA_V_AA".
    /// </summary>
    internal static IEnumerable<string> Remapped(MyCustomBase owner) =>
        (owner?.descriptorShapes ?? new List<DescriptorShapeMemory>()).Where(m => !string.IsNullOrEmpty(m.set)).Select(m => m.own + " → " + m.set);
}
#endif

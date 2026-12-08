#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Where the model's top-level objects (its armature) go on an avatar. Their values are relative to the avatar's root,
/// whatever objects of the person's hold them: root/Model at 2/Armature at 50 is the model's root/Armature at 100. Every
/// step that writes the armature (going back to the base model's rest, a version's skeleton and its pose, in metres or
/// in other units) places it through here, so its local values under the person's objects are never overwritten with
/// the model's.
/// </summary>
internal static class RootPlacement
{
    // An axis this much longer than another, or this far from square with it, is uneven (float noise is not).
    private const float Uneven = 1e-4f;

    /// <summary>The objects between the avatar's root and <paramref name="parent"/>, from their local values.</summary>
    public static Matrix4x4 Above(Transform root, Transform parent)
    {
        // From the local values (not the world matrices): the same avatar gives the same numbers wherever it stands.
        var above = Matrix4x4.identity;
        for (var t = parent; t != null && t != root; t = t.parent) above = Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale) * above;
        return above;
    }

    /// <summary>A transform relative to the avatar's root, from local values.</summary>
    public static Matrix4x4 Of(Transform root, Transform t) => Above(root, t.parent) * Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale);

    /// <summary>
    /// The local values under <paramref name="target"/>'s parent that put it at position, rotation and scale relative to the
    /// avatar's root. Right under the root they are the values themselves, bit for bit. False when none can: objects above
    /// it that stretch unevenly and turn would skew it. With <paramref name="keepScale"/> it keeps its own size relative to
    /// the root (an armature the person rescaled with its bones) and only its place and turn follow.
    /// </summary>
    public static bool TryLocal(Transform root, Transform target, Vector3 position, Quaternion rotation, Vector3 scale, bool keepScale,
        out Vector3 localPosition, out Quaternion localRotation, out Vector3 localScale)
    {
        localPosition = position; localRotation = rotation; localScale = keepScale ? target.localScale : scale;
        if (target.parent == null || target.parent == root) return true;
        var above = Above(root, target.parent);
        if (keepScale)
        {
            var now = Of(root, target);
            scale = new Vector3(((Vector3)now.GetColumn(0)).magnitude, ((Vector3)now.GetColumn(1)).magnitude, ((Vector3)now.GetColumn(2)).magnitude);
        }
        return Decompose(above.inverse * Matrix4x4.TRS(position, rotation, scale), out localPosition, out localRotation, out localScale);
    }

    /// <summary>
    /// Places <paramref name="target"/> at position, rotation and scale relative to the avatar's root. Throws, naming the
    /// object to fix, when no local values can place it. True when it was written. With <paramref name="keepWhenThere"/>
    /// nothing is written when it is there already within float noise: an armature a conversion was made from (whose
    /// place the conversion took from it) keeps its values exactly.
    /// </summary>
    public static bool Place(Transform root, Transform target, Vector3 position, Quaternion rotation, Vector3 scale, string undo, bool keepWhenThere = false)
    {
        if (!TryLocal(root, target, position, rotation, scale, false, out var p, out var r, out var s))
            throw new InvalidOperationException(UnevenMessage(root, target) + " Nothing was changed. Give it the same scale on all three axes (Inspector, Transform), then try again.");
        if (keepWhenThere && Same(Of(root, target), Matrix4x4.TRS(position, rotation, scale))) return false;
        if (target.localPosition.Equals(p) && target.localRotation.Equals(r) && target.localScale.Equals(s)) return false;
        Undo.RecordObject(target, undo);
        target.localPosition = p; target.localRotation = r; target.localScale = s;
        EditorUtility.SetDirty(target);
        return true;
    }

    /// <summary>Two placements equal within float noise (relative to their size).</summary>
    public static bool Same(Matrix4x4 a, Matrix4x4 b)
    {
        float size = 1f;
        for (int row = 0; row < 3; row++) for (int column = 0; column < 4; column++) size = Mathf.Max(size, Mathf.Abs(a[row, column]));
        for (int row = 0; row < 3; row++) for (int column = 0; column < 4; column++)
            if (!(Mathf.Abs(a[row, column] - b[row, column]) <= 1e-5f * size)) return false;
        return true;
    }

    /// <summary>
    /// What makes an armature's place uneven, for the person: the first object above it (then the armature itself) whose
    /// own scale is uneven, named with its scale; else the armature with the turn of the objects above it.
    /// </summary>
    public static string UnevenMessage(Transform root, Transform armature)
    {
        Transform culprit = null;
        for (var t = armature.parent; t != null && t != root; t = t.parent) if (IsUneven(t.localScale)) culprit = t;
        if (culprit == null && IsUneven(armature.localScale)) culprit = armature;
        string Path(Transform t) => "'" + AnimationUtility.CalculateTransformPath(t, root) + "'";
        string Scale(Vector3 s) => $"{s.x:0.###}, {s.y:0.###}, {s.z:0.###}";
        if (culprit == null)
            return $"Your avatar's armature {Path(armature)} is stretched unevenly by the objects above it (their turns and scales together).";
        return culprit == armature
            ? $"Your avatar's armature {Path(armature)} is stretched unevenly (scale {Scale(armature.localScale)})."
            : $"The object {Path(culprit)} above your avatar's armature is stretched unevenly (scale {Scale(culprit.localScale)}).";
    }

    private static bool IsUneven(Vector3 s)
    {
        float a = Mathf.Abs(s.x), b = Mathf.Abs(s.y), c = Mathf.Abs(s.z);
        float small = Mathf.Min(a, Mathf.Min(b, c)), large = Mathf.Max(a, Mathf.Max(b, c));
        return small <= 0f || large / small - 1f > Uneven;
    }

    // Local values from a matrix that has some (square axes, no mirror); false otherwise.
    private static bool Decompose(Matrix4x4 m, out Vector3 position, out Quaternion rotation, out Vector3 scale)
    {
        Vector3 x = m.GetColumn(0), y = m.GetColumn(1), z = m.GetColumn(2);
        scale = new Vector3(x.magnitude, y.magnitude, z.magnitude);
        position = m.GetColumn(3);
        rotation = Quaternion.identity;
        if (scale.x < 1e-9f || scale.y < 1e-9f || scale.z < 1e-9f || m.determinant <= 0f) return false;
        x /= scale.x; y /= scale.y; z /= scale.z;
        if (Mathf.Abs(Vector3.Dot(x, y)) > Uneven || Mathf.Abs(Vector3.Dot(x, z)) > Uneven || Mathf.Abs(Vector3.Dot(y, z)) > Uneven) return false;
        rotation = Quaternion.LookRotation(z, y);
        return true;
    }
}
#endif

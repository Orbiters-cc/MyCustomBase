#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

[PreferBinarySerialization]
public class NativeMeshPayloadAsset : ScriptableObject
{
    public int payloadVersion = 1;
    public string sourceFbxPath;
    public string sourceFbxHash;
    public string payloadHash;
    public string payloadCompression;
    public List<NativeMeshPayloadRenderer> renderers = new List<NativeMeshPayloadRenderer>();
    public List<NativeMeshPayloadBone> bones = new List<NativeMeshPayloadBone>();
    public List<NativeMeshPayloadAuthoringPoseBone> authoringPoseBones = new List<NativeMeshPayloadAuthoringPoseBone>();
    // Set on a payload's copy in the units of an avatar whose armature is at another scale (see NativeMeshPayloadUnits).
    public NativeMeshPayloadUnits units = new NativeMeshPayloadUnits();
}

/// <summary>
/// A version's skeleton in the units of an avatar whose armature is the version's top bone at another uniform scale, and
/// maybe turned or moved (a model exported in centimetres: armature at scale 100, its bones a hundredth as far apart).
/// The conversion is the avatar armature's inverse times the version's top bone, both from the avatar's root: a move
/// (<see cref="position"/>), a turn (<see cref="rotation"/>) and a uniform scale (<see cref="factor"/>, 0.01 on a centimetre
/// rig). The armature keeps its own pose; every bone under it then lands where it is on the version's own skeleton.
/// </summary>
[Serializable]
public class NativeMeshPayloadUnits
{
    // The version's top bone (a payload path); the armature it is on the avatar.
    public string armaturePath;
    // The version's lengths to the avatar's; 0 on a payload in its own units.
    public float factor;
    public Vector3 position;
    public Quaternion rotation = Quaternion.identity;
    // The payload this one converts, and the conversion's key in its file name.
    public string sourceHash;
    public string key;

    public bool Converts => factor > 0f;

    /// <summary>The conversion's numbers as its key and <see cref="SameConversion"/> read them (a turn's sign and -0 made one).</summary>
    public IEnumerable<float> Numbers()
    {
        float Zero(float v) => v == 0f ? 0f : v;
        var q = rotation.w < 0f ? new Quaternion(-rotation.x, -rotation.y, -rotation.z, -rotation.w) : rotation;
        return new[] { Zero(factor), Zero(position.x), Zero(position.y), Zero(position.z), Zero(q.x), Zero(q.y), Zero(q.z), Zero(q.w) };
    }

    /// <summary>Exactly the same conversion of the same payload (every number equal, not within a tolerance).</summary>
    public bool SameConversion(NativeMeshPayloadUnits other) =>
        other != null && armaturePath == other.armaturePath && (sourceHash ?? "") == (other.sourceHash ?? "")
        && System.Linq.Enumerable.SequenceEqual(Numbers(), other.Numbers());

    /// <summary>A payload bone path's depth under the armature: 0 the armature itself, 1 its children, -1 outside it.</summary>
    public int Depth(string path)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(armaturePath)) return -1;
        if (path == armaturePath) return 0;
        if (!path.StartsWith(armaturePath + "/", StringComparison.Ordinal)) return -1;
        return path.Substring(armaturePath.Length + 1).Split('/').Length;
    }

    /// <summary>A transform's depth under the avatar's armature, as <see cref="Depth(string)"/> (2 for any deeper bone).</summary>
    public static int Depth(Transform armature, Transform bone)
    {
        if (armature == null || bone == null) return -1;
        if (bone == armature) return 0;
        if (bone.parent == armature) return 1;
        return bone.IsChildOf(armature) ? 2 : -1;
    }

    /// <summary>A bone's local position on the version's skeleton, in the avatar's units.</summary>
    public Vector3 Position(int depth, Vector3 local) => depth == 1 ? position + rotation * (local * factor) : depth > 1 ? local * factor : local;

    /// <summary>A bone's local position in the avatar's units, back on the version's skeleton.</summary>
    public Vector3 VersionPosition(int depth, Vector3 local) =>
        depth == 1 ? Quaternion.Inverse(rotation) * (local - position) / factor : depth > 1 ? local / factor : local;

    /// <summary>A difference of local positions (an offset), in the avatar's units.</summary>
    public Vector3 Offset(int depth, Vector3 offset) => depth == 1 ? rotation * (offset * factor) : depth > 1 ? offset * factor : offset;

    public Quaternion Rotation(int depth, Quaternion local) => depth == 1 ? rotation * local : local;

    /// <summary>
    /// A bind pose for a bone at that depth: the armature's frame is its own (the conversion goes in its bind pose), every
    /// bone under it is the version's bone scaled by the inverse factor (its bind pose takes the factor).
    /// </summary>
    public Matrix4x4 BindPose(int depth, Matrix4x4 bindPose) =>
        depth == 0 ? Matrix4x4.TRS(position, rotation, Vector3.one * factor) * bindPose
        : depth > 0 ? Matrix4x4.Scale(Vector3.one * factor) * bindPose : bindPose;
}

[Serializable]
public class NativeMeshPayloadRenderer
{
    public string avatarPath;
    public string fbxMeshPath;
    public string meshName;
    public string rendererName;
    public Mesh mesh;
    public Vector3 localPosition;
    public Quaternion localRotation = Quaternion.identity;
    public Vector3 localScale = Vector3.one;
    public string rootBonePath;
    public List<string> bonePaths = new List<string>();
}

[Serializable]
public class NativeMeshPayloadBone
{
    public string path;
    public Vector3 localPosition;
    public Quaternion localRotation;
    public Vector3 localScale;
}

[Serializable]
public class NativeMeshPayloadAuthoringPoseBone
{
    public string path;
    public Vector3 localPositionOffset;
    public Quaternion localRotationDelta = Quaternion.identity;
    public Vector3 localScaleMultiplier = Vector3.one;
}
#endif

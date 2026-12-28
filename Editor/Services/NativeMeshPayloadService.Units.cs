#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

// A version made on a skeleton at one scale, put on an avatar whose armature is at another (a model exported in centimetres).
public static partial class NativeMeshPayloadService
{
    // An armature within 1% of the version's top bone's scale is in the version's units: the version installs as it is.
    private const float SameUnits = 0.01f;
    // Uneven or skewed beyond float noise (a relative difference): no uniform scale relates the armature to the version.
    private const float Uneven = 1e-4f;

    /// <summary>
    /// The payload in the avatar's units: itself when the avatar's armature is at the scale of the version's top bone,
    /// else its copy saved beside it ("&lt;payload&gt;.units-&lt;key&gt;.asset", made once per conversion). The copy's bones
    /// under the armature are the version's seen from the avatar's armature, which keeps its own pose (the copy never
    /// writes it), and its meshes' bind poses follow: every bone, mesh and bound lands at the same size and place as on the
    /// version's own skeleton, and everything of the avatar's on its bones keeps its size. The copy depends only on the
    /// payload and the conversion its name holds, never on the avatar that made it: an avatar whose armature sits under a
    /// scaled object of its own (root/Model at 2/Armature at 50) shares the file of one at root/Armature at 100. An
    /// armature stretched unevenly, mirrored or flattened is refused before anything changes.
    /// </summary>
    internal static NativeMeshPayloadAsset InAvatarUnits(Transform avatarRoot, NativeMeshPayloadAsset payload)
    {
        if (avatarRoot == null || payload == null || payload.units != null && payload.units.Converts) return payload;
        var top = TopBone(payload);
        var armature = top == null ? null : ResolveAvatarTransform(avatarRoot, top.path);
        if (armature == null || armature == avatarRoot) return payload;
        var units = UnitsBetween(avatarRoot, armature, top);
        if (units == null) return payload;
        units.sourceHash = payload.payloadHash ?? "";

        string source = AssetDatabase.GetAssetPath(payload);
        if (string.IsNullOrEmpty(source))
        {
            var unsaved = ScriptableObject.CreateInstance<NativeMeshPayloadAsset>();
            Convert(payload, units, top, unsaved);
            return unsaved;
        }
        string path = source.Substring(0, source.Length - ".asset".Length) + ".units-" + units.key + ".asset";
        var step = System.Diagnostics.Stopwatch.StartNew();
        // The file's name is a hash: everything the conversion makes is compared exactly with what the file holds, and what
        // differs (a file copied over it, an edit, another conversion) is put right in place. Its meshes stay the same
        // objects: a renderer showing one keeps it.
        var existing = LoadPayloadAsset(path);
        if (existing != null)
        {
            var repaired = Convert(payload, units, top, existing);
            if (repaired.Count == 0) return existing;
            EditorUtility.SetDirty(existing);
            AssetDatabase.SaveAssetIfDirty(existing);
            MCBLogger.Log($"[NativeMeshPayload] {path} did not hold exactly the conversion its name stands for ({string.Join(", ", repaired.Take(6))}"
                + $"{(repaired.Count > 6 ? ", ..." : "")}): put right in place ({step.Elapsed.TotalMilliseconds:F0} ms).");
            return existing;
        }
        // Something there that is no payload: made again.
        DeleteAssetFile(path);
        var converted = ScriptableObject.CreateInstance<NativeMeshPayloadAsset>();
        Convert(payload, units, top, converted);
        AssetDatabase.CreateAsset(converted, path);
        foreach (var record in converted.renderers) if (record?.mesh != null) AssetDatabase.AddObjectToAsset(record.mesh, converted);
        AssetDatabase.SetMainObject(converted, path);
        EditorUtility.SetDirty(converted);
        AssetDatabase.SaveAssetIfDirty(converted);
        MCBLogger.Log($"[NativeMeshPayload] Your avatar's armature '{armature.name}' is at {1f / units.factor:0.###} times the version's scale: "
            + $"the version's skeleton and meshes were converted to it once ({path}, {step.Elapsed.TotalMilliseconds:F0} ms).");
        return converted;
    }

    // The version's top bone: a root-level bone with bones under it (the armature).
    private static NativeMeshPayloadBone TopBone(NativeMeshPayloadAsset payload) =>
        (payload?.bones ?? new List<NativeMeshPayloadBone>()).FirstOrDefault(b => b != null && !string.IsNullOrWhiteSpace(b.path) && b.path.IndexOf('/') < 0
            && payload.bones.Any(c => c != null && c.path != null && c.path.StartsWith(b.path + "/", StringComparison.Ordinal)));

    /// <summary>
    /// The conversion from the version's top bone to the avatar's armature (both seen from the avatar's root), or null when
    /// the armature is at the version's scale. Throws for an armature no uniform scale relates to the version's.
    /// </summary>
    internal static NativeMeshPayloadUnits UnitsBetween(Transform avatarRoot, Transform armature, NativeMeshPayloadBone top)
    {
        var have = RootPlacement.Of(avatarRoot, armature);
        var wanted = Matrix4x4.TRS(top.localPosition, Normalized(top.localRotation), top.localScale);
        var conversion = have.inverse * wanted;
        var axes = new[] { (Vector3)conversion.GetColumn(0), (Vector3)conversion.GetColumn(1), (Vector3)conversion.GetColumn(2) };
        float x = axes[0].magnitude, y = axes[1].magnitude, z = axes[2].magnitude;
        string name = "'" + AnimationUtility.CalculateTransformPath(armature, avatarRoot) + "'";
        var scale = armature.localScale;
        string shown = $"{scale.x:0.###}, {scale.y:0.###}, {scale.z:0.###}";
        // A mirror keeps every axis's length (scale -1, 1, 1): only the determinant shows it, whatever the size.
        if (conversion.determinant < 0f)
            throw new InvalidOperationException($"Your avatar's armature {name} is mirrored (scale {shown}). Nothing was changed. "
                + "Give it a positive scale on all three axes (Inspector, Transform), then install again.");
        float smallest = Mathf.Min(x, Mathf.Min(y, z)), largest = Mathf.Max(x, Mathf.Max(y, z));
        if (smallest < 1e-4f || largest > 1e4f || float.IsNaN(smallest) || float.IsNaN(largest))
            throw new InvalidOperationException($"Your avatar's armature {name} has a scale of {shown}, too far from this version's skeleton to install on. "
                + "Nothing was changed. Set the armature's scale back to what its model gives it (Inspector, Transform), then install again.");
        // Uneven first, whatever the size: (0.991, 1.009, 1) is within 1% of 1 on each axis, and still stretched.
        bool square = Mathf.Abs(Vector3.Dot(axes[0] / x, axes[1] / y)) <= Uneven && Mathf.Abs(Vector3.Dot(axes[0] / x, axes[2] / z)) <= Uneven
            && Mathf.Abs(Vector3.Dot(axes[1] / y, axes[2] / z)) <= Uneven;
        if (largest / smallest - 1f > Uneven || !square)
            throw new InvalidOperationException(RootPlacement.UnevenMessage(avatarRoot, armature) + " Nothing was changed. "
                + "Give it the same scale on all three axes (Inspector, Transform), then install again.");
        if (Mathf.Abs(x - 1f) <= SameUnits && Mathf.Abs(y - 1f) <= SameUnits && Mathf.Abs(z - 1f) <= SameUnits) return null;

        float factor = (x + y + z) / 3f;
        var units = new NativeMeshPayloadUnits
        {
            armaturePath = top.path, factor = factor, position = conversion.GetColumn(3),
            rotation = Normalized(Quaternion.LookRotation(axes[2] / z, axes[1] / y)),
        };
        units.key = UnitsKey(units);
        return units;
    }

    private static Quaternion Normalized(Quaternion q)
    {
        float length = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
        return length < 1e-9f ? Quaternion.identity : new Quaternion(q.x / length, q.y / length, q.z / length, q.w / length);
    }

    // The file of a conversion: a 64-bit hash of every number of it, exactly (their bits, not rounded). The file holds the
    // conversion too, and it is compared exactly when loaded (NativeMeshPayloadUnits.SameConversion).
    internal static string UnitsKey(NativeMeshPayloadUnits units)
    {
        var text = new StringBuilder(units.armaturePath ?? "").Append('|');
        foreach (float value in units.Numbers()) text.Append(BitConverter.SingleToInt32Bits(value).ToString("x8")).Append('|');
        ulong hash = 14695981039346656037UL;
        foreach (char c in text.ToString()) { hash ^= c; hash *= 1099511628211UL; }
        return hash.ToString("x16");
    }

    /// <summary>
    /// The avatar's armature relative to the avatar's root as the conversion gives it: the version's top bone times the
    /// conversion's inverse. It depends on the version and the conversion only (on what the file's name holds), so every
    /// avatar sharing the file gets the same one. Installs place it through <see cref="RootPlacement"/>, which finds the
    /// armature there already and writes nothing.
    /// </summary>
    private static NativeMeshPayloadBone ArmatureBone(NativeMeshPayloadBone top, NativeMeshPayloadUnits units)
    {
        var place = Matrix4x4.TRS(top.localPosition, Normalized(top.localRotation), top.localScale)
                    * Matrix4x4.TRS(units.position, units.rotation, Vector3.one * units.factor).inverse;
        Vector3 x = place.GetColumn(0), y = place.GetColumn(1), z = place.GetColumn(2);
        return new NativeMeshPayloadBone
        {
            path = top.path, localPosition = place.GetColumn(3),
            localRotation = Normalized(Quaternion.LookRotation(z / z.magnitude, y / y.magnitude)), localScale = new Vector3(x.magnitude, y.magnitude, z.magnitude),
        };
    }

    /// <summary>
    /// Makes <paramref name="into"/> the conversion of <paramref name="payload"/> (a new payload, or the file of a conversion
    /// made before), writing only what differs from it, exactly (bit for bit). Its meshes stay the same objects: one whose
    /// geometry differs from the version's mesh (vertex, triangle, blendshape or bone counts, bounds) takes the version's
    /// mesh again, one whose bind poses differ takes the converted ones. The vertices themselves are not compared (that would
    /// read every mesh, hundreds of MB): they are copied from the version's mesh when the mesh is made or its geometry
    /// differs. Returns what had to be put right (empty when the file held exactly this conversion).
    /// </summary>
    private static List<string> Convert(NativeMeshPayloadAsset payload, NativeMeshPayloadUnits units, NativeMeshPayloadBone top, NativeMeshPayloadAsset into)
    {
        var fixes = new List<string>();
        bool persistent = EditorUtility.IsPersistent(into);
        void Set<T>(ref T field, T value, string what)
        {
            if (Equals(field, value)) return;
            field = value;
            fixes.Add(what);
        }
        if (into.name != payload.name) { into.name = payload.name; fixes.Add("name"); }
        Set(ref into.payloadVersion, payload.payloadVersion, "payload version");
        Set(ref into.sourceFbxPath, payload.sourceFbxPath, "source model");
        Set(ref into.sourceFbxHash, payload.sourceFbxHash, "source model hash");
        Set(ref into.payloadHash, payload.payloadHash, "payload hash");
        Set(ref into.payloadCompression, payload.payloadCompression, "compression");
        if (into.units == null || !into.units.SameConversion(units) || into.units.key != units.key)
        {
            into.units = units;
            fixes.Add("conversion");
        }

        var bones = (payload.bones ?? new List<NativeMeshPayloadBone>()).Select(bone =>
        {
            if (bone == null) return null;
            int depth = units.Depth(bone.path);
            return depth == 0 ? ArmatureBone(top, units)
                : new NativeMeshPayloadBone { path = bone.path, localPosition = units.Position(depth, bone.localPosition),
                    localRotation = units.Rotation(depth, bone.localRotation), localScale = bone.localScale };
        }).ToList();
        bool SameBone(NativeMeshPayloadBone a, NativeMeshPayloadBone b) => a == null ? b == null : b != null && a.path == b.path
            && a.localPosition.Equals(b.localPosition) && a.localRotation.Equals(b.localRotation) && a.localScale.Equals(b.localScale);
        if (into.bones == null || into.bones.Count != bones.Count || bones.Where((b, i) => !SameBone(b, into.bones[i])).Any())
        {
            into.bones = bones;
            fixes.Add("bones");
        }

        var poses = (payload.authoringPoseBones ?? new List<NativeMeshPayloadAuthoringPoseBone>()).Select(pose =>
        {
            if (pose == null) return null;
            int depth = units.Depth(pose.path);
            // The armature keeps its own pose: what a pose wrote on the version's top bone does not apply to it.
            return depth == 0 ? new NativeMeshPayloadAuthoringPoseBone { path = pose.path }
                : new NativeMeshPayloadAuthoringPoseBone { path = pose.path, localPositionOffset = units.Offset(depth, pose.localPositionOffset),
                    localRotationDelta = pose.localRotationDelta, localScaleMultiplier = pose.localScaleMultiplier };
        }).ToList();
        bool SamePose(NativeMeshPayloadAuthoringPoseBone a, NativeMeshPayloadAuthoringPoseBone b) => a == null ? b == null : b != null && a.path == b.path
            && a.localPositionOffset.Equals(b.localPositionOffset) && a.localRotationDelta.Equals(b.localRotationDelta) && a.localScaleMultiplier.Equals(b.localScaleMultiplier);
        if (into.authoringPoseBones == null || into.authoringPoseBones.Count != poses.Count || poses.Where((p, i) => !SamePose(p, into.authoringPoseBones[i])).Any())
        {
            into.authoringPoseBones = poses;
            fixes.Add("authoring pose");
        }

        var records = payload.renderers ?? new List<NativeMeshPayloadRenderer>();
        var had = into.renderers ?? new List<NativeMeshPayloadRenderer>();
        var renderers = new List<NativeMeshPayloadRenderer>();
        for (int r = 0; r < records.Count; r++)
        {
            var record = records[r];
            if (record == null) { renderers.Add(null); continue; }
            Mesh mesh = null;
            if (record.mesh != null)
            {
                var bindPoses = record.mesh.bindposes;
                for (int i = 0; i < bindPoses.Length; i++)
                    bindPoses[i] = units.BindPose(record.bonePaths != null && i < record.bonePaths.Count ? units.Depth(record.bonePaths[i]) : -1, bindPoses[i]);
                mesh = r < had.Count && had[r]?.mesh != null && (!persistent || AssetDatabase.GetAssetPath(had[r].mesh) == AssetDatabase.GetAssetPath(into)) ? had[r].mesh : null;
                string label = "mesh '" + record.mesh.name + "'";
                if (mesh == null)
                {
                    mesh = UnityEngine.Object.Instantiate(record.mesh);
                    mesh.name = record.mesh.name;
                    mesh.bindposes = bindPoses;
                    if (persistent) { AssetDatabase.AddObjectToAsset(mesh, into); fixes.Add(label + " missing"); }
                }
                else
                {
                    int before = fixes.Count;
                    if (!SameGeometry(mesh, record.mesh))
                    {
                        EditorUtility.CopySerialized(record.mesh, mesh);
                        fixes.Add(label + " geometry");
                    }
                    if (mesh.name != record.mesh.name) { mesh.name = record.mesh.name; fixes.Add(label + " name"); }
                    var have = mesh.bindposes;
                    if (have.Length != bindPoses.Length || bindPoses.Where((m, i) => !m.Equals(have[i])).Any())
                    {
                        mesh.bindposes = bindPoses;
                        fixes.Add(label + " bind poses");
                    }
                    if (persistent && fixes.Count > before) EditorUtility.SetDirty(mesh);
                }
            }
            var converted = new NativeMeshPayloadRenderer
            {
                avatarPath = record.avatarPath, fbxMeshPath = record.fbxMeshPath, meshName = record.meshName, rendererName = record.rendererName,
                mesh = mesh, localPosition = record.localPosition, localRotation = record.localRotation, localScale = record.localScale,
                rootBonePath = record.rootBonePath, bonePaths = new List<string>(record.bonePaths ?? new List<string>()),
            };
            var old = r < had.Count ? had[r] : null;
            if (old == null || old.avatarPath != converted.avatarPath || old.fbxMeshPath != converted.fbxMeshPath || old.meshName != converted.meshName
                || old.rendererName != converted.rendererName || old.mesh != converted.mesh || !old.localPosition.Equals(converted.localPosition)
                || !old.localRotation.Equals(converted.localRotation) || !old.localScale.Equals(converted.localScale) || old.rootBonePath != converted.rootBonePath
                || !(old.bonePaths ?? new List<string>()).SequenceEqual(converted.bonePaths))
                fixes.Add("renderer " + r);
            renderers.Add(converted);
        }
        // Meshes the file holds that no renderer of the conversion uses any more.
        if (persistent)
            foreach (var extra in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(into)).OfType<Mesh>().Where(m => !renderers.Any(r => r?.mesh == m)).ToList())
            {
                AssetDatabase.RemoveObjectFromAsset(extra);
                UnityEngine.Object.DestroyImmediate(extra, true);
                fixes.Add("unused mesh");
            }
        if (fixes.Count > 0) into.renderers = renderers;
        return fixes;
    }

    // What a mesh copy can be compared on without reading its vertices.
    private static bool SameGeometry(Mesh a, Mesh b)
    {
        if (a.vertexCount != b.vertexCount || a.subMeshCount != b.subMeshCount || a.blendShapeCount != b.blendShapeCount
            || a.bindposes.Length != b.bindposes.Length || !a.bounds.Equals(b.bounds) || a.indexFormat != b.indexFormat) return false;
        for (int i = 0; i < a.subMeshCount; i++)
        {
            var sa = a.GetSubMesh(i); var sb = b.GetSubMesh(i);
            if (sa.indexCount != sb.indexCount || sa.indexStart != sb.indexStart || sa.topology != sb.topology || sa.baseVertex != sb.baseVertex) return false;
        }
        for (int i = 0; i < a.blendShapeCount; i++) if (a.GetBlendShapeName(i) != b.GetBlendShapeName(i)) return false;
        return true;
    }

    /// <summary>
    /// The conversion of the version installed on this avatar, with the avatar's armature, when its meshes are in other units
    /// than the version's (see <see cref="InAvatarUnits"/>); (null, null) otherwise. It is what the install recorded on the
    /// avatar's My Custom Base (<see cref="RecordUnits"/>), once that record is known to be this avatar's
    /// (<see cref="OwnReferences.Verify"/>, <see cref="CheckRecordedUnits"/>): its values may have been pasted from another
    /// avatar, units and all.
    /// </summary>
    internal static (NativeMeshPayloadUnits units, Transform armature) UnitsOf(Transform avatarRoot)
    {
        if (avatarRoot == null) return (null, null);
        var owner = avatarRoot.GetComponentInChildren<MyCustomBase>(true);
        if (owner == null) return (null, null);
        // The record is this avatar's only when everything the component recorded is, its units included: values pasted
        // from another avatar carry that avatar's units, whether they say converted or not, and nothing goes on with them.
        OwnReferences.Verify(owner);
        var applied = owner.appliedUnits;
        if (applied == null || !(applied.factor > 0f)) return (null, null);
        // Values pasted from another avatar name its armature: this avatar's armature at the same place is the one. One that
        // is gone (that avatar deleted) is this avatar's at the recorded path.
        var armature = applied.armature == null ? AtPath(avatarRoot, applied.armaturePath) : OwnReferences.Own(avatarRoot, applied.armature);
        if (armature == null)
            throw new InvalidOperationException($"'{avatarRoot.name}' had its MCB version converted to its armature's units, but that armature " +
                $"('{applied.armaturePath}') is no longer on the avatar. Put the armature back, or go back to the original base and install the version again.");
        return (new NativeMeshPayloadUnits
        {
            armaturePath = applied.armaturePath, factor = applied.factor, position = applied.position, rotation = applied.rotation,
            sourceHash = applied.sourceHash, key = applied.key,
        }, armature);
    }

    /// <summary>
    /// Throws, changing nothing, when the units <paramref name="owner"/> recorded are not the ones the version went on this
    /// avatar in. For each renderer the install wrote, the renderer at its recorded path under this avatar (whatever the
    /// stored reference says) is looked at: when it shows a mesh of the version's own payload file, the version went on in
    /// its own units; when it shows a mesh of one of its converted copies ("&lt;payload&gt;.units-&lt;key&gt;.asset"), it went on
    /// in that copy's conversion. A record that says otherwise was pasted from an avatar in other units (a metre avatar's
    /// on a centimetre one, or the other way round), and nothing goes on with it: the rest of what was pasted (the poses
    /// going back puts back, the objects modes switched) is that avatar's as well, so it is not corrected either. Any other
    /// mesh (an edited copy, the person's own, none) and a renderer that is gone or moved say nothing; with nothing said
    /// at all, the record stands.
    /// </summary>
    internal static void CheckRecordedUnits(MyCustomBase owner, Transform avatarRoot)
    {
        var applied = owner != null ? owner.appliedUnits : null;
        if (applied?.renderers == null || applied.renderers.Count == 0 || avatarRoot == null) return;
        bool converts = applied.factor > 0f;
        foreach (var installed in applied.renderers)
        {
            if (installed?.path == null) continue;
            var renderer = RendererAt(avatarRoot, installed.path);
            var shown = renderer != null ? renderer.sharedMesh : null;
            var units = VersionMeshUnits(shown, installed.mesh, out bool isVersionMesh);
            if (!isVersionMesh) continue;
            if (units == null ? !converts : converts && units.key == applied.key) continue;
            throw new InvalidOperationException($"My Custom Base on '{avatarRoot.name}' says the version on this avatar was {InUnits(converts ? applied.factor : 0f)}, " +
                $"but this avatar's '{installed.path}' shows it {InUnits(units?.factor ?? 0f)}. This happens when its values are pasted from another avatar " +
                "whose armature is in other units. Nothing was changed. Undo the paste (Ctrl+Z), or duplicate the installed avatar instead (Ctrl+D), " +
                "which keeps everything pointing at the copy's own objects.");
        }
    }

    // The conversion a mesh of the version shows: null for a mesh of its own payload file, the copy's conversion for a mesh
    // of one of its converted copies. isVersionMesh is false for any other mesh (an edited copy, someone else's), and for a
    // payload of another version than the one recorded (the recorded mesh's payload file, converted or not, is the version's).
    private static NativeMeshPayloadUnits VersionMeshUnits(Mesh shown, Mesh recorded, out bool isVersionMesh)
    {
        isVersionMesh = false;
        if (shown == null) return null;
        string path = AssetDatabase.GetAssetPath(shown);
        if (string.IsNullOrEmpty(path) || AssetDatabase.GetMainAssetTypeAtPath(path) != typeof(NativeMeshPayloadAsset)) return null;
        string recordedPath = recorded != null ? AssetDatabase.GetAssetPath(recorded) : null;
        if (!string.IsNullOrEmpty(recordedPath) && WithoutUnits(recordedPath) != WithoutUnits(path)) return null;
        var payload = AssetDatabase.LoadAssetAtPath<NativeMeshPayloadAsset>(path);
        if (payload?.renderers == null || !payload.renderers.Any(r => r != null && r.mesh == shown)) return null;
        isVersionMesh = true;
        return payload.units != null && payload.units.Converts ? payload.units : null;
    }

    /// <summary>The skinned renderer on the object at exactly <paramref name="path"/> under <paramref name="root"/>, or null.</summary>
    internal static SkinnedMeshRenderer RendererAt(Transform root, string path)
    {
        var at = AtPath(root, path);
        return at != null ? at.GetComponent<SkinnedMeshRenderer>() : null;
    }

    /// <summary>The object at exactly <paramref name="path"/> under <paramref name="root"/> ("" is the root itself), or null.</summary>
    internal static Transform AtPath(Transform root, string path) =>
        root == null || path == null ? null : path.Length == 0 ? root : FindTransformByRelativePath(root, path);

    // How a version was put on an avatar, for a message: in its own units, or converted for an armature at another scale.
    private static string InUnits(float factor) => factor > 0f
        ? $"converted for an armature at {1f / factor:0.###} times its scale"
        : "in its own units";

    /// <summary>
    /// Records on the avatar's My Custom Base the units a payload was installed in: its conversion and the avatar's armature
    /// it was made for, or none when the version is in the avatar's own units, and the renderers it put the version's
    /// meshes on (<see cref="CheckRecordedUnits"/>).
    /// </summary>
    private static void RecordUnits(Transform avatarRoot, NativeMeshPayloadAsset used, IEnumerable<SkinnedMeshRenderer> renderers)
    {
        var owner = avatarRoot.GetComponentInChildren<MyCustomBase>(true);
        if (owner == null) return;
        var units = used?.units != null && used.units.Converts ? used.units : null;
        var armature = units == null ? null : ResolveAvatarTransform(avatarRoot, units.armaturePath);
        var record = units == null || armature == null ? new AppliedUnits() : new AppliedUnits
        {
            armaturePath = units.armaturePath, factor = units.factor, position = units.position, rotation = units.rotation,
            sourceHash = units.sourceHash, key = units.key, armature = armature,
        };
        var had = owner.appliedUnits ?? new AppliedUnits();
        var written = renderers.Where(r => r != null).Distinct().ToList();
        // A version comes as several payloads (one per mesh file), each installed in turn: the renderers the others wrote
        // stay listed.
        record.renderers = (had.renderers ?? new List<InstalledRenderer>()).Where(r => r?.renderer != null && !written.Contains(r.renderer))
            .Concat(written.Select(r => new InstalledRenderer
            {
                renderer = r, mesh = r.sharedMesh, path = r.transform == avatarRoot ? "" : AnimationUtility.CalculateTransformPath(r.transform, avatarRoot),
            })).ToList();
        bool same = had.renderers != null && had.renderers.Count == record.renderers.Count && record.renderers.Select((r, i) => had.renderers[i] != null
            && had.renderers[i].renderer == r.renderer && had.renderers[i].mesh == r.mesh && had.renderers[i].path == r.path).All(x => x);
        if (JsonUtility.ToJson(record) == JsonUtility.ToJson(had) && record.armature == had.armature && same) return;
        Undo.RecordObject(owner, "Record Version Units");
        owner.appliedUnits = record;
        EditorUtility.SetDirty(owner);
    }

    /// <summary>A converted payload's path as the payload it converts: "&lt;payload&gt;.units-&lt;key&gt;.asset" is "&lt;payload&gt;.asset".</summary>
    internal static string WithoutUnits(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        int units = path.IndexOf(".units-", StringComparison.Ordinal);
        if (units < 0) return path;
        int end = path.IndexOf('.', units + ".units-".Length);
        return path.Substring(0, units) + (end < 0 ? "" : path.Substring(end));
    }

    /// <summary>Bone position offsets (path to offset, in the version's units) in the units of the avatar's armature.</summary>
    internal static void OffsetsInAvatarUnits(Transform avatarRoot, Dictionary<string, Vector3> offsets)
    {
        // A bone the avatar keeps on its own holder, and what is under it, is animated at its path there. In the avatar's units
        // where the version has it first; then, the bone itself, below that holder.
        var held = HeldBones(avatarRoot);
        var (units, armature) = UnitsOf(avatarRoot);
        foreach (string path in offsets.Keys.ToList())
        {
            string there = OnAvatar(held, path);
            var on = held.FirstOrDefault(h => h.VersionPath == path);
            if (there != path && offsets.ContainsKey(there)) continue;
            var offset = offsets[path];
            int depth = units == null ? 0 : VersionUnitsBuild.Depth(armature, AvatarPaths.Find(avatarRoot, there), on);
            if (depth > 0) offset = units.Offset(depth, offset);
            if (on != null) offset = on.Holder.DirectionBelow(offset);
            offsets.Remove(path);
            offsets[there] = offset;
        }
    }
}
#endif

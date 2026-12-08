using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

// A version made on a skeleton in metres, installed on an avatar whose armature is at another scale (a model exported in
// centimetres: armature at scale 100). The version lands at the same size and place as on a metre rig, the avatar keeps
// its armature and everything of its own keeps its size, and going back puts it back exactly.
public class ArmatureUnitsTests
{
    private readonly List<Object> owned = new List<Object>();

    [TearDown] public void Dispose()
    {
        foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
        owned.Clear();
    }

    private T Own<T>(T o) where T : Object { owned.Add(o); return o; }

    // The version's skeleton (a Blender export: armature turned -90° about X, Z up under it): Spine is longer than the
    // base's, Tail sits elsewhere and turned, and Horn is a bone the base lacks. (Reparented bones need a humanoid to be
    // recognised: the live Rexouium tests cover them.)
    private static readonly (string path, Vector3 position, Vector3 euler)[] VersionBones =
    {
        ("Armature", Vector3.zero, new Vector3(-90, 0, 0)),
        ("Armature/Hips", new Vector3(0, 0.01f, 1.05f), new Vector3(90, 0, 0)),
        ("Armature/Hips/Spine", new Vector3(0, 0.25f, 0), Vector3.zero),
        ("Armature/Hips/Spine/Head", new Vector3(0, 0.5f, 0.02f), new Vector3(10, 0, 0)),
        ("Armature/Hips/Spine/Head/Horn", new Vector3(0, 0.1f, 0.05f), new Vector3(0, 0, 20)),
        ("Armature/Hips/Tail", new Vector3(0, -0.2f, -0.35f), new Vector3(-40, 0, 0)),
    };

    private NativeMeshPayloadAsset Payload()
    {
        var payload = Own(ScriptableObject.CreateInstance<NativeMeshPayloadAsset>());
        payload.payloadHash = "raw:units-test";
        // The version's model, to bind its mesh: one vertex near each bone, each on its own bone.
        var model = Own(new GameObject("VersionModel")).transform;
        var frames = new List<Transform>();
        foreach (var (path, position, euler) in VersionBones)
        {
            int slash = path.LastIndexOf('/');
            var parent = slash < 0 ? model : model.Find(path.Substring(0, slash));
            var bone = new GameObject(path.Substring(slash + 1)).transform;
            bone.SetParent(parent, false); bone.localPosition = position; bone.localEulerAngles = euler;
            frames.Add(bone);
            payload.bones.Add(new NativeMeshPayloadBone { path = path, localPosition = position, localRotation = Quaternion.Euler(euler), localScale = Vector3.one });
            payload.authoringPoseBones.Add(new NativeMeshPayloadAuthoringPoseBone { path = path });
        }
        var mesh = Own(new Mesh { name = "Body" });
        mesh.vertices = frames.Select(f => f.TransformPoint(new Vector3(0.01f, 0.02f, 0.03f))).ToArray();
        mesh.boneWeights = frames.Select((f, i) => new BoneWeight { boneIndex0 = i, weight0 = 1 }).ToArray();
        mesh.bindposes = frames.Select(f => f.worldToLocalMatrix * model.localToWorldMatrix).ToArray();
        mesh.triangles = new[] { 0, 1, 2, 3, 4, 5 };
        payload.renderers.Add(new NativeMeshPayloadRenderer { avatarPath = "Body", meshName = "Body", rendererName = "Body", mesh = mesh,
            localRotation = Quaternion.identity, localScale = Vector3.one, rootBonePath = "Armature/Hips", bonePaths = VersionBones.Select(b => b.path).ToList() });
        return payload;
    }

    // A Rexouium-like base: Armature/Hips/{Spine/Head, Tail}, its armature at `scale` (its bones a 1/scale as far apart), with
    // the person's own sphere collider on the head and a prop on the hips.
    private GameObject Avatar(string name, float scale, Quaternion armatureRotation, Vector3 armaturePosition)
    {
        var root = Own(new GameObject(name));
        root.AddComponent<MyCustomBase>();
        var armature = new GameObject("Armature").transform; armature.SetParent(root.transform, false);
        armature.localPosition = armaturePosition; armature.localRotation = armatureRotation; armature.localScale = Vector3.one * scale;
        Transform Bone(Transform parent, string bone, Vector3 metres, Vector3 euler)
        {
            var t = new GameObject(bone).transform; t.SetParent(parent, false); t.localPosition = metres / scale; t.localEulerAngles = euler; return t;
        }
        var hips = Bone(armature, "Hips", new Vector3(0, 0.01f, 1.0f), new Vector3(90, 0, 0));
        var spine = Bone(hips, "Spine", new Vector3(0, 0.2f, 0), Vector3.zero);
        var head = Bone(spine, "Head", new Vector3(0, 0.5f, 0), Vector3.zero);
        Bone(hips, "Tail", new Vector3(0, -0.1f, -0.3f), new Vector3(-30, 0, 0));
        var collider = head.gameObject.AddComponent<SphereCollider>(); collider.radius = 0.05f / scale;
        var prop = Bone(hips, "Prop", new Vector3(0.1f, 0, 0), Vector3.zero); prop.localScale = Vector3.one * 0.3f;
        var body = new GameObject("Body"); body.transform.SetParent(root.transform, false);
        body.AddComponent<SkinnedMeshRenderer>();
        return root;
    }

    private static Vector3[] Baked(GameObject avatar)
    {
        var renderer = avatar.transform.Find("Body").GetComponent<SkinnedMeshRenderer>();
        var baked = new Mesh();
        try { renderer.BakeMesh(baked, true); return baked.vertices.Select(v => renderer.transform.TransformPoint(v)).ToArray(); }
        finally { Object.DestroyImmediate(baked); }
    }

    private static void Install(GameObject avatar, NativeMeshPayloadAsset payload)
    {
        NativeMeshPayloadService.ApplyPayloadToAvatar(avatar.transform, payload);
        NativeMeshPayloadService.ApplyPayloadAuthoringPose(avatar.transform, payload);
        // What an install records on the avatar: a version is on it.
        avatar.GetComponent<MyCustomBase>().appliedCustomBaseAssetId = 7;
    }

    // A payload saved as a file (its conversions are files beside it).
    private NativeMeshPayloadAsset SavedPayload(string folder)
    {
        if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder("Assets", folder.Substring("Assets/".Length));
        var payload = Payload();
        owned.Remove(payload);
        foreach (var record in payload.renderers) owned.Remove(record.mesh);
        AssetDatabase.CreateAsset(payload, folder + "/payload.asset");
        foreach (var record in payload.renderers) AssetDatabase.AddObjectToAsset(record.mesh, payload);
        AssetDatabase.SaveAssetIfDirty(payload);
        return payload;
    }

    private static Dictionary<string, Matrix4x4> Frames(GameObject avatar) => avatar.GetComponentsInChildren<Transform>(true)
        .Where(t => t != avatar.transform).ToDictionary(t => AnimationUtility.CalculateTransformPath(t, avatar.transform), t => t.localToWorldMatrix);

    [TestCase(100f, 0f, 0f, TestName = "CentimetreArmatureGetsTheVersionAtItsMetreSize")]
    [TestCase(2.5f, 90f, 0.1f, TestName = "AnyUniformScaleTurnAndPlaceOfTheArmature")]
    [TestCase(0.01f, 0f, 0f, TestName = "AnArmatureAHundredTimesSmallerToo")]
    public void TheVersionLandsWhereItDoesOnAMetreRig(float scale, float turn, float lift)
    {
        var payload = Payload();
        var metre = Avatar("Metre", 1f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
        Install(metre, payload);
        var expected = Baked(metre);

        var armatureRotation = Quaternion.Euler(-90 + turn, 0, 0);
        var avatar = Avatar("Other units", scale, armatureRotation, new Vector3(0, lift, 0));
        var armature = avatar.transform.Find("Armature");
        var head = avatar.transform.Find("Armature/Hips/Spine/Head");
        var collider = head.GetComponent<SphereCollider>();
        float colliderRadius = collider.radius * head.lossyScale.x;
        var prop = avatar.transform.Find("Armature/Hips/Prop");
        Vector3 propSize = prop.lossyScale;
        Install(avatar, payload);

        // The armature keeps the person's scale, turn and place.
        Assert.That(armature.localScale, Is.EqualTo(Vector3.one * scale));
        Assert.That(Quaternion.Angle(armature.localRotation, armatureRotation), Is.LessThan(1e-3f));
        Assert.That(Vector3.Distance(armature.localPosition, new Vector3(0, lift, 0)), Is.LessThan(1e-6f));
        // Every version bone (added and moved ones too) is where it is on the metre rig, at the armature's scale.
        var want = Frames(metre);
        foreach (var path in VersionBones.Select(b => b.path).Skip(1))
        {
            var bone = avatar.transform.Find(path);
            Assert.That(bone, Is.Not.Null, path);
            Assert.That(Vector3.Distance(bone.position, want[path].GetColumn(3)), Is.LessThan(1e-5f), path);
            Assert.That(Vector3.Angle(bone.forward, want[path].GetColumn(2)), Is.LessThan(0.01f), path);
            Assert.That(bone.lossyScale.x, Is.EqualTo(scale).Within(scale * 1e-4f), path);
        }
        // The skinned mesh lands vertex for vertex where it does on the metre rig.
        var baked = Baked(avatar);
        for (int i = 0; i < expected.Length; i++) Assert.That(Vector3.Distance(baked[i], expected[i]), Is.LessThan(1e-5f), "vertex " + i);
        // The person's own things on the bones keep their size.
        Assert.That(collider.radius * head.lossyScale.x, Is.EqualTo(colliderRadius).Within(1e-6f));
        Assert.That(Vector3.Distance(prop.lossyScale, propSize), Is.LessThan(1e-4f));
        // The payload's meshes keep their bind poses: the conversion has its own.
        Assert.That(payload.renderers[0].mesh.bindposes[1], Is.EqualTo(Payload().renderers[0].mesh.bindposes[1]));
        var units = NativeMeshPayloadService.UnitsOf(avatar.transform);
        Assert.That(units.armature, Is.SameAs(armature));
        // Relative: a float factor of 100 is 100.000008 at best.
        Assert.That(units.units.factor, Is.EqualTo(1f / scale).Within(1e-4).Percent);
        Assert.That(NativeMeshPayloadService.UnitsOf(metre.transform).units, Is.Null, "a metre rig installs the version as it is");
    }

    [Test]
    public void GoingBackPutsTheCentimetreRigBackExactly()
    {
        var payload = Payload();
        var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
        var model = Avatar("Model", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
        var owner = avatar.GetComponent<MyCustomBase>();
        // The person posed the tail.
        avatar.transform.Find("Armature/Hips/Tail").localRotation *= Quaternion.Euler(0, 15, 0);
        var before = avatar.GetComponentsInChildren<Transform>(true).ToDictionary(t => t, t => (t.parent, t.GetSiblingIndex(), t.localPosition, t.localRotation, t.localScale));
        var renderer = avatar.transform.Find("Body").GetComponent<SkinnedMeshRenderer>();
        for (int cycle = 0; cycle < 3; cycle++)
        {
            var snapshot = VersionPoseLedgerService.Capture(avatar.transform, new[] { model });
            Install(avatar, payload);
            VersionPoseLedgerService.CarryPose(snapshot);
            VersionPoseLedgerService.Record(owner, snapshot);
            Assert.That(owner.nativeMeshGeneratedBones.Count, Is.EqualTo(1), "Horn, once (cycle " + cycle + ": "
                + string.Join(", ", owner.nativeMeshGeneratedBones.Select(b => b == null ? "null" : AnimationUtility.CalculateTransformPath(b.transform, avatar.transform))) + ")");
            var pending = VersionPoseLedgerService.BeginRestore(owner, avatar.transform);
            // The reset machinery.
            NativeMeshPayloadService.RestoreOriginalBoneParents(owner);
            NativeMeshPayloadService.RemoveGeneratedBones(owner);
            renderer.sharedMesh = null; renderer.bones = Array.Empty<Transform>(); renderer.rootBone = null;
            VersionPoseLedgerService.FinishRestore(owner, pending);
            var now = avatar.GetComponentsInChildren<Transform>(true);
            Assert.That(now.Length, Is.EqualTo(before.Count), "cycle " + cycle);
            foreach (var pair in before)
            {
                Assert.That(pair.Key.parent, Is.SameAs(pair.Value.Item1), pair.Key.name);
                Assert.That(pair.Key.GetSiblingIndex(), Is.EqualTo(pair.Value.Item2), pair.Key.name);
                Assert.That(pair.Key.localPosition, Is.EqualTo(pair.Value.Item3), pair.Key.name);
                Assert.That(pair.Key.localRotation, Is.EqualTo(pair.Value.Item4), pair.Key.name);
                Assert.That(pair.Key.localScale, Is.EqualTo(pair.Value.Item5), pair.Key.name);
            }
        }
    }

    // The tester's case: armatures at 3.40576267 and 3.26051521 got the same file, and the second the first's conversion.
    [Test]
    public void EachConversionHasItsOwnFileAndAFileHoldingAnotherIsMadeAgain()
    {
        const string folder = "Assets/__McbUnitsCacheTest";
        try
        {
            var payload = SavedPayload(folder);
            var avatar = Avatar("Scaled", 1f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            var armature = avatar.transform.Find("Armature");
            var made = new Dictionary<float, NativeMeshPayloadAsset>();
            foreach (float scale in new[] { 3.40576267f, 3.26051521f })
            {
                armature.localScale = Vector3.one * scale;
                var converted = NativeMeshPayloadService.InAvatarUnits(avatar.transform, payload);
                Assert.That(converted.units.factor, Is.EqualTo(1f / scale).Within(1e-4).Percent, "scale " + scale);
                made[scale] = converted;
            }
            string first = AssetDatabase.GetAssetPath(made[3.40576267f]), second = AssetDatabase.GetAssetPath(made[3.26051521f]);
            Assert.That(first, Is.Not.EqualTo(second));
            Assert.That(System.IO.Path.GetFileName(first), Does.Match(@"^payload\.units-[0-9a-f]{16}\.asset$"));
            // A file under a conversion's name holding another one (a collision, or a file copied over it) is made again.
            Assert.That(AssetDatabase.DeleteAsset(second), Is.True);
            Assert.That(AssetDatabase.CopyAsset(first, second), Is.True);
            armature.localScale = Vector3.one * 3.26051521f;
            var again = NativeMeshPayloadService.InAvatarUnits(avatar.transform, payload);
            Assert.That(AssetDatabase.GetAssetPath(again), Is.EqualTo(second));
            Assert.That(again.units.factor, Is.EqualTo(1f / 3.26051521f).Within(1e-4).Percent);
            // The same conversion, asked again, is the file there.
            Assert.That(NativeMeshPayloadService.InAvatarUnits(avatar.transform, payload), Is.SameAs(again));
            // Where the avatar stands does not change its conversion's file.
            avatar.transform.position = new Vector3(123.456f, -7.89f, 0.1234f);
            avatar.transform.rotation = Quaternion.Euler(0, 33, 0);
            Assert.That(NativeMeshPayloadService.InAvatarUnits(avatar.transform, payload), Is.SameAs(again));
        }
        finally { AssetDatabase.DeleteAsset(folder); }
    }

    [Test]
    public void AnArmatureNoUniformScaleRelatesToTheVersionIsRefusedBeforeAnyChange()
    {
        var payload = Payload();
        var top = payload.bones[0];
        // (0.991, 1.009, 1) is within 1% of the version's scale on each axis, and still stretched: refused like any other.
        foreach (var (scale, says) in new[] { (new Vector3(100, 100, 50), "unevenly"), (new Vector3(-100, 100, 100), "mirrored"),
            (new Vector3(-1, 1, 1), "mirrored"), (Vector3.one * 1e-6f, "too far"), (new Vector3(0.991f, 1.009f, 1f), "unevenly"),
            (new Vector3(0, 1, 1), "too far") })
        {
            var avatar = Avatar("Odd " + says, 1f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            var armature = avatar.transform.Find("Armature");
            armature.localScale = scale;
            var hips = armature.Find("Hips").localPosition;
            var error = Assert.Throws<InvalidOperationException>(() => NativeMeshPayloadService.ApplyPayloadToAvatar(avatar.transform, payload));
            Assert.That(error.Message, Does.Contain("'Armature'").And.Contain(says).And.Contain("Nothing was changed").And.Contain("Transform"));
            Assert.That(armature.localScale, Is.EqualTo(scale));
            Assert.That(armature.Find("Hips").localPosition, Is.EqualTo(hips));
            Assert.That(avatar.transform.Find("Armature/Hips/Spine/Head/Horn"), Is.Null);
        }
        // Within 1% of the version's scale, the version installs as it is.
        var near = Avatar("Near", 1f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
        near.transform.Find("Armature").localScale = Vector3.one * 1.005f;
        Assert.That(NativeMeshPayloadService.UnitsBetween(near.transform, near.transform.Find("Armature"), top), Is.Null);
        // Float noise is no stretch: a centimetre armature a few ulps uneven converts.
        var noisy = Avatar("Noisy", 1f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
        noisy.transform.Find("Armature").localScale = new Vector3(100.00001f, 100f, 99.99999f);
        Assert.That(NativeMeshPayloadService.UnitsBetween(noisy.transform, noisy.transform.Find("Armature"), top).factor, Is.EqualTo(0.01f).Within(1e-4).Percent);
    }

    // The tester's case: a conversion made for root/Armature at 100 was reused for root/Model at 2/Armature at 50 (the same
    // conversion), and wrote the first avatar's local scale 100 over 50: the armature ended at 200 in the world. The file
    // holds nothing of the avatar that made it, and the armature keeps its own pose under whatever holds it.
    [Test]
    public void AnArmatureUnderAScaledObjectSharesTheConversionAndKeepsItsOwnScale()
    {
        const string folder = "Assets/__McbUnitsNestedTest";
        try
        {
            var payload = SavedPayload(folder);
            var direct = Avatar("Direct", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(direct, payload);
            var nested = Avatar("Nested", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            var armature = nested.transform.Find("Armature");
            var model = new GameObject("Model").transform; model.SetParent(nested.transform, false); model.localScale = Vector3.one * 2;
            armature.SetParent(model, false); armature.localScale = Vector3.one * 50;
            // The person's body skinned to the armature: how MCB finds an armature that is not right under the root.
            var skin = nested.transform.Find("Body").GetComponent<SkinnedMeshRenderer>();
            skin.rootBone = armature.Find("Hips"); skin.bones = new[] { armature.Find("Hips") };
            Install(nested, payload);
            Assert.That(AssetDatabase.GetAssetPath(skin.sharedMesh), Does.Contain(".units-"), "converted");
            Assert.That(armature.localScale, Is.EqualTo(Vector3.one * 50), "the armature's own scale");
            Assert.That(model.localScale, Is.EqualTo(Vector3.one * 2));
            Assert.That(armature.lossyScale.x, Is.EqualTo(100f).Within(1e-3f));
            var mesh = nested.transform.Find("Body").GetComponent<SkinnedMeshRenderer>().sharedMesh;
            Assert.That(mesh, Is.SameAs(direct.transform.Find("Body").GetComponent<SkinnedMeshRenderer>().sharedMesh), "one conversion, one file");
            var file = AssetDatabase.LoadAssetAtPath<NativeMeshPayloadAsset>(AssetDatabase.GetAssetPath(mesh));
            Assert.That(file.bones[0].localScale.x, Is.EqualTo(100f).Within(1e-3f), "the armature relative to the root, as the conversion gives it");
            // Every version bone lands at the same place relative to the root on both.
            foreach (var path in VersionBones.Select(b => b.path).Skip(1))
            {
                var under = path.Substring("Armature/".Length);
                var a = direct.transform.Find("Armature").Find(under); var b = armature.Find(under);
                Assert.That(Vector3.Distance(direct.transform.InverseTransformPoint(a.position), nested.transform.InverseTransformPoint(b.position)), Is.LessThan(1e-5f), path);
                Assert.That(b.lossyScale.x, Is.EqualTo(100f).Within(1e-2f), path);
            }
            for (int i = 0; i < 6; i++) Assert.That(Vector3.Distance(Baked(direct)[i], Baked(nested)[i]), Is.LessThan(1e-5f), "vertex " + i);
        }
        finally { AssetDatabase.DeleteAsset(folder); }
    }

    // The tester's case: a metre Digi's armature put under an object of the person's (moved, turned 30 degrees, at scale
    // 2, the armature keeping its place in the world) went from scale 1 to 2 on install, and every vertex moved: the
    // version's armature values were written as its local values under the holder. The armature's place relative to the
    // root is the version's, whatever holds it, in metres as in other units.
    [TestCase(1f, TestName = "AMetreArmatureUnderAnObjectOfThePersonsStaysWhereItIs")]
    [TestCase(100f, TestName = "ACentimetreArmatureUnderAnObjectOfThePersonsStaysWhereItIs")]
    public void AnArmatureUnderAMovedTurnedScaledObjectStaysWhereItIs(float scale)
    {
        const string folder = "Assets/__McbUnitsHeldTest";
        try
        {
            var payload = SavedPayload(folder);
            var plain = Avatar("Plain", scale, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(plain, payload);
            var expected = Baked(plain);
            var held = Avatar("Held", scale, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            var armature = held.transform.Find("Armature");
            var holder = new GameObject("Holder").transform; holder.SetParent(held.transform, false);
            holder.localPosition = new Vector3(.3f, .11f, .07f); holder.localRotation = Quaternion.Euler(0, 30, 0); holder.localScale = Vector3.one * 2;
            armature.SetParent(holder, true);
            var skin = held.transform.Find("Body").GetComponent<SkinnedMeshRenderer>();
            skin.rootBone = armature.Find("Hips"); skin.bones = new[] { armature.Find("Hips") };
            var world = armature.localToWorldMatrix;
            Install(held, payload);
            for (int i = 0; i < 16; i++) Assert.That(armature.localToWorldMatrix[i], Is.EqualTo(world[i]).Within(1e-4f * scale), "the armature's place, matrix " + i);
            Assert.That(holder.localScale, Is.EqualTo(Vector3.one * 2));
            var baked = Baked(held);
            Assert.That(baked.Length, Is.EqualTo(expected.Length));
            for (int i = 0; i < expected.Length; i++) Assert.That(Vector3.Distance(baked[i], expected[i]), Is.LessThan(1e-5f), "vertex " + i);
        }
        finally { AssetDatabase.DeleteAsset(folder); }
    }

    // The tester's case: a conversion's file whose factor was wrong was made again, and a second renderer showing its mesh
    // lost it; a hip position altered from 0.01 to 77 was used as it was. Everything the conversion makes is compared
    // exactly, and what differs is put right in place: its meshes stay the same objects.
    [Test]
    public void AConversionFileIsCheckedAndPutRightInPlace()
    {
        const string folder = "Assets/__McbUnitsRepairTest";
        try
        {
            var payload = SavedPayload(folder);
            var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            var converted = NativeMeshPayloadService.InAvatarUnits(avatar.transform, payload);
            var mesh = converted.renderers[0].mesh;
            var second = new GameObject("Second").AddComponent<SkinnedMeshRenderer>(); second.transform.SetParent(avatar.transform, false);
            second.sharedMesh = mesh;
            var hips = converted.bones[1].localPosition;
            var poses = mesh.bindposes;
            void Save() { EditorUtility.SetDirty(converted); EditorUtility.SetDirty(mesh); AssetDatabase.SaveAssetIfDirty(converted); }

            Assert.That(NativeMeshPayloadService.InAvatarUnits(avatar.transform, payload), Is.SameAs(converted));
            Assert.That(EditorUtility.IsDirty(converted), Is.False, "a file holding exactly the conversion is used as it is");

            converted.bones[1].localPosition = Vector3.up * 77; Save();
            Assert.That(NativeMeshPayloadService.InAvatarUnits(avatar.transform, payload), Is.SameAs(converted));
            Assert.That(converted.bones[1].localPosition, Is.EqualTo(hips), "an altered bone");

            converted.units.factor = 9; Save();
            Assert.That(NativeMeshPayloadService.InAvatarUnits(avatar.transform, payload), Is.SameAs(converted));
            Assert.That(converted.units.factor, Is.EqualTo(0.01f).Within(1e-4).Percent, "another conversion");

            var wrong = mesh.bindposes; wrong[2] = Matrix4x4.identity; mesh.bindposes = wrong; Save();
            Assert.That(NativeMeshPayloadService.InAvatarUnits(avatar.transform, payload), Is.SameAs(converted));
            Assert.That(mesh.bindposes, Is.EqualTo(poses), "altered bind poses");

            Assert.That(converted.renderers[0].mesh, Is.SameAs(mesh), "the same mesh object");
            Assert.That(second.sharedMesh, Is.SameAs(mesh), "a renderer showing it keeps it");
            Assert.That(AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(converted)).OfType<Mesh>().Count(), Is.EqualTo(1));
        }
        finally { AssetDatabase.DeleteAsset(folder); }
    }

    // The units a version went on in are what its install recorded, whatever renderers show afterwards: a metre avatar
    // wearing an accessory, or a replacement body under its clothing (MyClothing/Body), whose mesh is a conversion copied
    // from a centimetre avatar is still in metres, and a centimetre avatar whose body the person replaced is still in
    // centimetres.
    [Test]
    public void WhichMeshesRenderersShowNeverChangesTheUnitsAnInstallRecorded()
    {
        var payload = Payload();
        var centimetres = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
        Install(centimetres, payload);
        var converted = centimetres.transform.Find("Body").GetComponent<SkinnedMeshRenderer>().sharedMesh;
        Assert.That(NativeMeshPayloadService.UnitsOf(centimetres.transform).units, Is.Not.Null);

        var metre = Avatar("Metre", 1f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
        var accessory = new GameObject("Accessory").AddComponent<SkinnedMeshRenderer>();
        accessory.transform.SetParent(metre.transform.Find("Armature/Hips"), false);
        accessory.sharedMesh = converted;
        Assert.That(NativeMeshPayloadService.UnitsOf(metre.transform).units, Is.Null, "nothing installed");
        Install(metre, payload);
        Assert.That(NativeMeshPayloadService.UnitsOf(metre.transform).units, Is.Null, "a version installed in the version's units");
        Assert.DoesNotThrow(() => VersionUnitsBuild.ConvertBeforeBuild(metre));
        // The person's own body under their clothing, showing the centimetre mesh, the version's Body gone.
        var clothing = new GameObject("MyClothing").transform; clothing.SetParent(metre.transform, false);
        var body = metre.transform.Find("Body");
        body.SetParent(clothing, false);
        body.GetComponent<SkinnedMeshRenderer>().sharedMesh = converted;
        Assert.That(NativeMeshPayloadService.UnitsOf(metre.transform).units, Is.Null, "a renderer of the person's says nothing");
        body.SetParent(metre.transform, false);
        body.GetComponent<SkinnedMeshRenderer>().sharedMesh = Own(new Mesh { name = "Someone's body" });
        Assert.That(NativeMeshPayloadService.UnitsOf(metre.transform).units, Is.Null, "nor does the version's renderer showing a mesh that is not the version's");

        // The centimetre avatar's body replaced by one of the person's: still centimetres.
        var cmBody = centimetres.transform.Find("Body");
        var cmClothing = new GameObject("MyClothing").transform; cmClothing.SetParent(centimetres.transform, false);
        cmBody.SetParent(cmClothing, false);
        cmBody.GetComponent<SkinnedMeshRenderer>().sharedMesh = payload.renderers[0].mesh;
        var (units, armature) = NativeMeshPayloadService.UnitsOf(centimetres.transform);
        Assert.That(units, Is.Not.Null);
        Assert.That(armature, Is.SameAs(centimetres.transform.Find("Armature")));
        // The recorded conversion alone says it: not whether a version is said to be on the avatar (Redo once brought the
        // body and its conversion back without that), and going back, which clears the record, forgets them.
        centimetres.GetComponent<MyCustomBase>().appliedCustomBaseAssetId = 0;
        Assert.That(NativeMeshPayloadService.UnitsOf(centimetres.transform).units, Is.Not.Null);
        centimetres.GetComponent<MyCustomBase>().appliedUnits = new AppliedUnits();
        Assert.That(NativeMeshPayloadService.UnitsOf(centimetres.transform).units, Is.Null);
    }

    // Mode animations (Ultirex's dog ears) and the version's logic animations (its tongue) are written on its own skeleton.
    [Test]
    public void TheVersionsBonePositionsInModesAndAnimationsFollowTheArmature()
    {
        var payload = Payload();
        var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
        Install(avatar, payload);
        var horn = avatar.transform.Find("Armature/Hips/Spine/Head/Horn");
        var hips = avatar.transform.Find("Armature/Hips");
        var x = EditorCurveBinding.FloatCurve("Armature/Hips/Spine/Head/Horn", typeof(Transform), "m_LocalPosition.x");
        var y = EditorCurveBinding.FloatCurve("Armature/Hips/Spine/Head/Horn", typeof(Transform), "m_LocalPosition.y");
        var hipsZ = EditorCurveBinding.FloatCurve("Armature/Hips", typeof(Transform), "m_LocalPosition.z");
        var values = new Dictionary<EditorCurveBinding, float> { [x] = 0.02f, [y] = 0.12f, [hipsZ] = 0.5f };
        ModeService.InAvatarUnits(avatar.transform, values, new[] { x, y });
        Assert.That(values[x], Is.EqualTo(0.0002f).Within(1e-7f));
        Assert.That(values[y], Is.EqualTo(0.0012f).Within(1e-7f));
        Assert.That(values[hipsZ], Is.EqualTo(0.5f), "the avatar's own value stays");

        var units = NativeMeshPayloadService.UnitsOf(avatar.transform);
        // A version animation: Horn out 2 cm from its rest on the version's skeleton.
        var versionClip = Own(new AnimationClip());
        versionClip.SetCurve("Armature/Hips/Spine/Head/Horn", typeof(Transform), "m_LocalPosition.y", AnimationCurve.Linear(0, 0.1f, 1, 0.12f));
        // The avatar's own animation: Hips raised 2 cm in its own units.
        var ownClip = Own(new AnimationClip());
        ownClip.SetCurve("Armature/Hips", typeof(Transform), "m_LocalPosition.z", AnimationCurve.Linear(0, hips.localPosition.z, 1, hips.localPosition.z + 0.0002f));
        Assert.That(VersionUnitsBuild.Convert(p => avatar.transform.Find(p), units.armature, units.units, versionClip, null), Is.True);
        var converted = AnimationUtility.GetEditorCurve(versionClip, y);
        Assert.That(converted.Evaluate(1), Is.EqualTo(0.0012f).Within(1e-7f));
        Assert.That(horn.localPosition.y, Is.EqualTo(0.001f).Within(1e-7f));
    }

    // The build: on the build copy, before VRCFury, the version's animations are swapped for copies in the avatar's units.
    // Whose an animation is comes from what it is, never from its values (the tester's curve, 0 to 0.1 on an axis whose
    // rest is 0 on both skeletons, stayed in metres: 10 m, not 10 cm).
    private const string BuildFolder = "Assets/__McbUnitsBuildTest";
    private const string HornPath = "Armature/Hips/Spine/Head/Horn";

    private static T Saved<T>(T asset, string name) where T : Object
    {
        if (!AssetDatabase.IsValidFolder(BuildFolder)) AssetDatabase.CreateFolder("Assets", "__McbUnitsBuildTest");
        AssetDatabase.CreateAsset(asset, BuildFolder + "/" + name);
        return asset;
    }

    private static UnityEditor.Animations.AnimatorController Controller(AnimationClip clip, string name) =>
        UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPathWithClip(BuildFolder + "/" + name + ".controller", clip);

    private static AnimationClip Clip(string name, string path, float end)
    {
        var clip = new AnimationClip { name = name };
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0, 0, 1, end));
        return clip;
    }

    // An in-memory controller playing one clip (another build tool's copy).
    private UnityEditor.Animations.AnimatorController InMemory(AnimationClip clip)
    {
        var controller = Own(new UnityEditor.Animations.AnimatorController { name = "Copied" });
        controller.AddLayer("Base");
        controller.layers[0].stateMachine.AddState(clip.name).motion = clip;
        return controller;
    }

    // The avatar's playable layers: FX the person's, Gesture the version's (as VRCFury's Full Controller would merge it).
    private static VRC.SDK3.Avatars.Components.VRCAvatarDescriptor Layers(GameObject avatar, RuntimeAnimatorController fx, RuntimeAnimatorController gesture)
    {
        var descriptor = avatar.AddComponent<VRC.SDK3.Avatars.Components.VRCAvatarDescriptor>();
        descriptor.customizeAnimationLayers = true;
        descriptor.baseAnimationLayers = new[]
        {
            new VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.CustomAnimLayer { type = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.AnimLayerType.FX, animatorController = fx },
            new VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.CustomAnimLayer { type = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.AnimLayerType.Gesture, animatorController = gesture },
        };
        return descriptor;
    }

    private static float End(AnimationClip clip, string path) =>
        AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(Transform), "m_LocalPosition.x")).Evaluate(1);

    private static float End(RuntimeAnimatorController controller, string path) => End(controller.animationClips.Single(), path);

    // The tester's first case: the person's animation, key for key the version's, is the person's (in the rig's units) and
    // stays; the version's is converted. Nothing is changed but the build copy's references.
    [Test]
    public void TheVersionsAnimationsAreConvertedBeforeTheBuildAndTheOthersNever()
    {
        try
        {
            var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(avatar, Payload());
            var (units, armature) = NativeMeshPayloadService.UnitsOf(avatar.transform);
            Assert.That(avatar.transform.Find(HornPath).localPosition.x, Is.Zero);
            var versionClip = Saved(Clip("Version", HornPath, 0.1f), "Version.anim");
            var ownClip = Saved(Clip("Own", HornPath, 0.1f), "Own.anim");
            var version = Controller(versionClip, "VersionController");
            var own = Controller(ownClip, "OwnController");
            var descriptor = Layers(avatar, own, version);
            var versionAssets = new HashSet<Object> { versionClip, version };
            var swap = new VersionUnitsBuild.Swap(avatar.transform, armature, units, versionAssets.Contains, new[] { versionClip });
            swap.Run();
            var fx = descriptor.baseAnimationLayers[0].animatorController;
            var gesture = descriptor.baseAnimationLayers[1].animatorController;
            Assert.That(fx, Is.SameAs(own), "the person's controller, as it is");
            Assert.That(End(fx, HornPath), Is.EqualTo(0.1f), "the person's animation: 0.1 in the rig's units");
            Assert.That(gesture, Is.Not.SameAs(version), "a copy for the build");
            Assert.That(End(gesture, HornPath), Is.EqualTo(0.001f).Within(1e-9f), "10 cm on this rig, not 10 m");
            Assert.That(End(version, HornPath), Is.EqualTo(0.1f), "the version's asset is never changed");
            Assert.That(swap.Report.Converted, Is.EqualTo(new[] { "Version" }));
            Assert.That(gesture.animationClips.Any(versionAssets.Contains), Is.False, "nothing the build copy holds is the version's animation as it is");
        }
        finally { AssetDatabase.DeleteAsset(BuildFolder); }
    }

    // Another tool made its own copy of the version's animation, which is no asset any more: every curve it has is, key for
    // key, one of the version's, so it is the version's and converted. A copy that tool also changed (0.1 to 0.12) is not
    // provably the version's any more: it is left as it is.
    [Test]
    public void AVersionAnimationAnEarlierToolCopiedIsKnownByItsCurves()
    {
        try
        {
            var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(avatar, Payload());
            var (units, armature) = NativeMeshPayloadService.UnitsOf(avatar.transform);
            var versionClip = Saved(Clip("Version", HornPath, 0.1f), "Version.anim");
            var ownClip = Saved(Clip("Own", "Armature/Hips/Spine", 0.001f), "Own.anim");
            var copied = Own(Object.Instantiate(versionClip)); copied.name = "Version";
            var changed = Own(Object.Instantiate(versionClip)); changed.name = "Changed";
            AnimationUtility.SetEditorCurve(changed, EditorCurveBinding.FloatCurve(HornPath, typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0, 0, 1, 0.12f));
            var descriptor = Layers(avatar, Controller(ownClip, "OwnController"), InMemory(copied));
            var other = new GameObject("Other tool").AddComponent<Animator>(); other.transform.SetParent(avatar.transform, false);
            var otherController = InMemory(changed);
            other.runtimeAnimatorController = otherController;
            new VersionUnitsBuild.Swap(avatar.transform, armature, units, a => a == versionClip, new[] { versionClip }).Run();
            Assert.That(End(descriptor.baseAnimationLayers[1].animatorController, HornPath), Is.EqualTo(0.001f).Within(1e-9f), "10 cm, never 10 m");
            Assert.That(End(descriptor.baseAnimationLayers[0].animatorController, "Armature/Hips/Spine"), Is.EqualTo(0.001f), "the person's");
            Assert.That(End(copied, HornPath), Is.EqualTo(0.1f), "the other tool's copy itself is not changed");
            Assert.That(other.runtimeAnimatorController, Is.SameAs(otherController), "a changed copy is not provably the version's");
            Assert.That(End(otherController, HornPath), Is.EqualTo(0.12f));
        }
        finally { AssetDatabase.DeleteAsset(BuildFolder); }
    }

    // The tester's case: the person's animation keys Horn at 0.003 on the centimetre rig, an earlier build tool put a copy
    // of it in place of their controller, and the version animates Horn too. Moving the same bone does not make the copy
    // the version's: its curves are not the version's, so it stays in the rig's units (it was shrunk to 0.00003).
    [Test]
    public void APersonsAnimationAnEarlierToolCopiedStaysInTheRigsUnits()
    {
        try
        {
            var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(avatar, Payload());
            var (units, armature) = NativeMeshPayloadService.UnitsOf(avatar.transform);
            var versionClip = Saved(Clip("Version", HornPath, 0.2f), "Version.anim");
            var user = Saved(Clip("User", HornPath, 0.003f), "User.anim");
            var copy = Own(Object.Instantiate(user)); copy.name = "User(Clone)";
            var copied = InMemory(copy);
            var descriptor = Layers(avatar, copied, Controller(versionClip, "VersionController"));
            new VersionUnitsBuild.Swap(avatar.transform, armature, units, a => a == versionClip, new[] { versionClip }).Run();
            Assert.That(descriptor.baseAnimationLayers[0].animatorController, Is.SameAs(copied), "the person's, as the earlier tool left it");
            Assert.That(End(copy, HornPath), Is.EqualTo(0.003f));
            Assert.That(End(descriptor.baseAnimationLayers[1].animatorController, HornPath), Is.EqualTo(0.002f).Within(1e-9f), "the version's, converted");
        }
        finally { AssetDatabase.DeleteAsset(BuildFolder); }
    }

    // The tester's case: a build tool copied the version's animation and changed it a little (its key 0.2 baked to
    // 0.20001): no curve is the version's key for key any more, and it went into the build 100 times too large. It has the
    // shape of the version's animation and of none of the person's: it is the version's. A copy with other keys (every
    // key resampled) does not have the version's shape: whether its curves coincide cannot be told, it is left as it is.
    [Test]
    public void AVersionAnimationAToolChangedSlightlyIsStillTheVersions()
    {
        try
        {
            var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(avatar, Payload());
            var (units, armature) = NativeMeshPayloadService.UnitsOf(avatar.transform);
            var versionClip = Saved(Clip("Version", HornPath, 0.2f), "Version.anim");
            var user = Saved(Clip("User", HornPath, 0.003f), "User.anim");
            var binding = EditorCurveBinding.FloatCurve(HornPath, typeof(Transform), "m_LocalPosition.x");
            var nudged = Own(Object.Instantiate(versionClip)); nudged.name = "Baked";
            AnimationUtility.SetEditorCurve(nudged, binding, AnimationCurve.Linear(0, 0, 1, 0.20001f));
            var resampled = Own(Object.Instantiate(versionClip)); resampled.name = "Resampled";
            var keys = Enumerable.Range(0, 61).Select(i => new Keyframe(i / 60f, 0.2f * i / 60f, 0.2f, 0.2f)).ToArray();
            AnimationUtility.SetEditorCurve(resampled, binding, new AnimationCurve(keys));
            var userCopy = Own(Object.Instantiate(user)); userCopy.name = "User(Clone)";
            var descriptor = Layers(avatar, InMemory(nudged), InMemory(resampled));
            var personal = new GameObject("Personal").AddComponent<Animator>(); personal.transform.SetParent(avatar.transform, false);
            var personalController = InMemory(userCopy);
            personal.runtimeAnimatorController = personalController;
            new VersionUnitsBuild.Swap(avatar.transform, armature, units, a => a == versionClip, new[] { versionClip }).Run();
            Assert.That(End(descriptor.baseAnimationLayers[0].animatorController, HornPath), Is.EqualTo(0.0020001f).Within(1e-8f), "nudged, converted");
            Assert.That(End(descriptor.baseAnimationLayers[1].animatorController, HornPath), Is.EqualTo(0.2f).Within(1e-8f), "resampled: other keys, left as it is");
            Assert.That(End(nudged, HornPath), Is.EqualTo(0.20001f), "the tool's copy itself is not changed");
            Assert.That(personal.runtimeAnimatorController, Is.SameAs(personalController), "the person's 0.003 copy stays");
        }
        finally { AssetDatabase.DeleteAsset(BuildFolder); }
    }

    // The tester's case: two branches each have a bone named Horn, and a version animation moves both. A copy whose second
    // Horn was changed from 0.4 to 4.0 was taken for the version's (only the first Horn's curve was compared) and built at
    // 0.04. Each curve is compared with the one of the same bone by its place: the change stops the build, and a copy
    // within the shape of both is still the version's, both converted.
    [TestCase(4.0f, TestName = "ACopyChangedOnTheSecondOfTwoSameNameBonesStopsTheBuild")]
    [TestCase(0.40001f, TestName = "ACopyWithinTheShapeOnBothSameNameBonesIsTheVersions")]
    public void TwoBonesOfTheSameNameOnOtherBranches(float second)
    {
        try
        {
            var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(avatar, Payload());
            var tail = avatar.transform.Find("Armature/Hips/Tail");
            var tailHorn = new GameObject("Horn").transform; tailHorn.SetParent(tail, false);
            const string TailHorn = "Armature/Hips/Tail/Horn";
            var (units, armature) = NativeMeshPayloadService.UnitsOf(avatar.transform);
            var clip = new AnimationClip { name = "Horns" };
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(HornPath, typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0, 0, 1, 0.2f));
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(TailHorn, typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0, 0, 1, 0.4f));
            var versionClip = Saved(clip, "Horns.anim");
            var copy = Own(Object.Instantiate(versionClip)); copy.name = "Horns (copy)";
            AnimationUtility.SetEditorCurve(copy, EditorCurveBinding.FloatCurve(TailHorn, typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0, 0, 1, second));
            var descriptor = Layers(avatar, InMemory(copy), Controller(versionClip, "VersionController"));
            var swap = new VersionUnitsBuild.Swap(avatar.transform, armature, units, a => a == versionClip, new[] { versionClip });
            if (second > 1f)
            {
                var error = Assert.Throws<InvalidOperationException>(() => swap.Run());
                Assert.That(error.Message, Does.Contain("is not the version's while others are"));
                Assert.That(error.Message, Does.Contain(TailHorn), "the bone named by its place");
                Assert.That(End(copy, TailHorn, "x"), Is.EqualTo(4.0f), "nothing converted");
                return;
            }
            swap.Run();
            var built = descriptor.baseAnimationLayers[0].animatorController.animationClips.Single();
            Assert.That(End(built, HornPath, "x"), Is.EqualTo(0.002f).Within(1e-8f));
            Assert.That(End(built, TailHorn, "x"), Is.EqualTo(0.0040001f).Within(1e-8f));
        }
        finally { AssetDatabase.DeleteAsset(BuildFolder); }
    }

    // The tester's case: My Custom Base's values pasted from a centimetre avatar onto another, metre avatar built it in the
    // centimetre avatar's units (Tongue1 a hundred times too short): only the armature was looked at, and the other avatar
    // has one at the same place. What the component recorded is the other avatar's and this one has no place for it: the
    // build stops with the message going back gives, and converts nothing. A copy made with Ctrl+D is its own and builds.
    [Test]
    public void ABuildOnValuesPastedFromAnotherAvatarStops()
    {
        var payload = Payload();
        var centimetres = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
        Install(centimetres, payload);
        Assert.That(centimetres.GetComponent<MyCustomBase>().appliedUnits?.factor, Is.GreaterThan(0f), "a centimetre install records its units");

        var duplicate = Own(Object.Instantiate(centimetres));
        var (_, armature) = NativeMeshPayloadService.UnitsOf(duplicate.transform);
        Assert.That(armature, Is.SameAs(duplicate.transform.Find("Armature")), "a duplicate's record is its own");

        var metre = Avatar("Metre", 1f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
        metre.transform.Find("Armature/Hips").name = "Pelvis";
        EditorUtility.CopySerialized(centimetres.GetComponent<MyCustomBase>(), metre.GetComponent<MyCustomBase>());
        var spine = metre.transform.Find("Armature/Pelvis/Spine");
        var before = spine.localPosition;

        var units = Assert.Throws<InvalidOperationException>(() => NativeMeshPayloadService.UnitsOf(metre.transform));
        var build = Assert.Throws<InvalidOperationException>(() => VersionUnitsBuild.ConvertBeforeBuild(metre));
        var back = Assert.Throws<InvalidOperationException>(() => OwnReferences.Adopt(metre.GetComponent<MyCustomBase>()));
        Assert.That(build.Message, Is.EqualTo(back.Message), "the build stops with the message going back gives");
        Assert.That(units.Message, Is.EqualTo(back.Message));
        Assert.That(build.Message, Does.Contain("another avatar ('Centimetres')"));
        Assert.That(build.Message, Does.Contain("Undo the paste (Ctrl+Z)"));
        Assert.That(spine.localPosition, Is.EqualTo(before), "nothing converted");
    }

    // The tester's cases: two avatars of the same hierarchy, one in centimetres and one in metres, each with the version
    // installed from its files, and My Custom Base's values pasted from one onto the other. Every object has its
    // counterpart, so the paste was taken over, and the build converted in the other avatar's units. The meshes the version
    // put on the avatar say which units it went on in (the version's own file, or its converted copy): the record says
    // otherwise, so the build, going back and the modes stop with the paste's message, changing nothing. The same paste with
    // the other avatar deleted afterwards still stops: the renderers are found at their recorded paths. A duplicate's record
    // is its own and still builds.
    [TestCase(true, false, TestName = "AMetreRecordPastedOnACentimetreInstallStops")]
    [TestCase(false, false, TestName = "ACentimetreRecordPastedOnAMetreInstallWithTheSameHierarchyStops")]
    [TestCase(true, true, TestName = "AMetreRecordPastedOnACentimetreInstallStopsWithTheOtherAvatarDeleted")]
    public void UnitsPastedFromAnInstallInOtherUnits(bool ontoCentimetres, bool donorDeleted)
    {
        const string folder = "Assets/__McbUnitsPasteTest";
        try
        {
            var payload = SavedPayload(folder);
            var centimetres = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            var metre = Avatar("Metre", 1f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(centimetres, payload);
            Install(metre, payload);
            var installed = centimetres.GetComponent<MyCustomBase>().appliedUnits.renderers.Single();
            Assert.That(installed.renderer, Is.SameAs(centimetres.transform.Find("Body").GetComponent<SkinnedMeshRenderer>()));
            Assert.That(installed.path, Is.EqualTo("Body"));
            Assert.That(AssetDatabase.GetAssetPath(installed.mesh), Does.Contain(".units-"), "the centimetre avatar shows the converted copy");
            var (donor, target) = ontoCentimetres ? (metre, centimetres) : (centimetres, metre);
            var owner = target.GetComponent<MyCustomBase>();
            EditorUtility.CopySerialized(donor.GetComponent<MyCustomBase>(), owner);
            var duplicate = Own(Object.Instantiate(donor));
            if (donorDeleted) { owned.Remove(donor); Object.DestroyImmediate(donor); }
            string before = EditorJsonUtility.ToJson(owner);

            var build = Assert.Throws<InvalidOperationException>(() => VersionUnitsBuild.ConvertBeforeBuild(target));
            var units = Assert.Throws<InvalidOperationException>(() => NativeMeshPayloadService.UnitsOf(target.transform));
            var back = Assert.Throws<InvalidOperationException>(() => OwnReferences.Adopt(owner));
            Assert.That(units.Message, Is.EqualTo(build.Message));
            Assert.That(back.Message, Is.EqualTo(build.Message), "going back and changing a mode stop the same way");
            Assert.That(build.Message, Does.Contain(ontoCentimetres ? "was in its own units" : "was converted for an armature at 100 times its scale"));
            Assert.That(build.Message, Does.Contain("'Body' shows it " + (ontoCentimetres ? "converted for an armature at 100 times its scale" : "in its own units")));
            Assert.That(build.Message, Does.Contain("Undo the paste (Ctrl+Z)"));
            Assert.That(EditorJsonUtility.ToJson(owner), Is.EqualTo(before), "nothing changed, nothing taken over");

            var (duplicateUnits, _) = NativeMeshPayloadService.UnitsOf(duplicate.transform);
            if (ontoCentimetres) Assert.That(duplicateUnits, Is.Null, "the metre avatar's duplicate: in the version's units");
            else Assert.That(duplicateUnits.factor, Is.EqualTo(0.01f).Within(1e-6f), "the centimetre avatar's duplicate: its conversion");
        }
        finally { AssetDatabase.DeleteAsset(folder); }
    }

    // What the person does to their own installed avatar says nothing about units, and changes nothing: the tester's
    // metre Digi with its Body replaced by an edited copy (one bind pose moved a millimetre) could not build, change a mode
    // or go back. A body moved under the person's clothing showing another mesh of the version, and the converted copy
    // made again (new mesh objects of the same conversion), keep the record too.
    [Test]
    public void ThePersonsOwnEditsKeepTheRecord()
    {
        const string folder = "Assets/__McbUnitsEditTest";
        try
        {
            var payload = SavedPayload(folder);
            var metre = Avatar("Metre", 1f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            var centimetres = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(metre, payload);
            Install(centimetres, payload);
            var body = metre.transform.Find("Body").GetComponent<SkinnedMeshRenderer>();
            var edited = Own(Object.Instantiate(body.sharedMesh));
            var poses = edited.bindposes; poses[poses.Length - 1] *= Matrix4x4.Translate(new Vector3(0, 0.001f, 0)); edited.bindposes = poses;
            body.sharedMesh = edited;
            Assert.That(NativeMeshPayloadService.UnitsOf(metre.transform).units, Is.Null, "an edited copy of the body says nothing");
            Assert.DoesNotThrow(() => VersionUnitsBuild.ConvertBeforeBuild(metre));
            Assert.DoesNotThrow(() => OwnReferences.Adopt(metre.GetComponent<MyCustomBase>()), "going back and modes go on");

            // The centimetre body under the person's clothing showing the version's own (metre) mesh: still centimetres.
            var cmBody = centimetres.transform.Find("Body");
            var cmRenderer = cmBody.GetComponent<SkinnedMeshRenderer>();
            var clothing = new GameObject("MyClothing").transform; clothing.SetParent(centimetres.transform, false);
            cmBody.SetParent(clothing, false);
            var converted = cmRenderer.sharedMesh;
            cmRenderer.sharedMesh = payload.renderers[0].mesh;
            Assert.That(NativeMeshPayloadService.UnitsOf(centimetres.transform).units.factor, Is.EqualTo(0.01f).Within(1e-6f));
            cmBody.SetParent(centimetres.transform, false);
            cmRenderer.sharedMesh = converted;

            // The converted copy made again: new mesh objects of the same conversion.
            string copy = AssetDatabase.GetAssetPath(converted);
            Assert.That(AssetDatabase.DeleteAsset(copy), Is.True);
            var again = NativeMeshPayloadService.InAvatarUnits(centimetres.transform, payload);
            Assert.That(AssetDatabase.GetAssetPath(again), Is.EqualTo(copy));
            cmRenderer.sharedMesh = again.renderers[0].mesh;
            Assert.That(NativeMeshPayloadService.UnitsOf(centimetres.transform).units.factor, Is.EqualTo(0.01f).Within(1e-6f));
            Assert.DoesNotThrow(() => OwnReferences.Adopt(centimetres.GetComponent<MyCustomBase>()));
        }
        finally { AssetDatabase.DeleteAsset(folder); }
    }

    // A version comes as several payloads, one per mesh file, installed in turn: the record lists the renderers of all of
    // them (it listed only the last one's, the tail, and a pasted record was checked on the tail alone).
    [Test]
    public void TheRendererOfEveryPayloadOfAnInstallIsListed()
    {
        var centimetres = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
        var extra = new GameObject("Extra"); extra.transform.SetParent(centimetres.transform, false); extra.AddComponent<SkinnedMeshRenderer>();
        var first = Payload();
        var second = Payload(); second.payloadHash = "raw:units-test-second"; second.renderers[0].avatarPath = "Extra"; second.renderers[0].rendererName = "Extra";
        Install(centimetres, first);
        Install(centimetres, second);
        var listed = centimetres.GetComponent<MyCustomBase>().appliedUnits.renderers;
        Assert.That(listed.Select(r => r.path), Is.EquivalentTo(new[] { "Body", "Extra" }));
        Assert.That(listed.All(r => r.renderer.sharedMesh == r.mesh), Is.True, "each with the mesh it got");
    }

    // The tester's live case: Digi's values (metres, nothing converted) pasted on installed Jax (centimetres), which has
    // two objects named like Digi's tail mesh. The record said nothing was converted, and the build never looked further:
    // Jax built in metres. A record that is not this avatar's stops the build whatever it says about units.
    [Test]
    public void ARecordSayingNothingConvertedThatIsNotThisAvatarsStopsTheBuild()
    {
        var payload = Payload();
        var centimetres = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
        var metre = Avatar("Metre", 1f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
        Install(centimetres, payload);
        Install(metre, payload);
        new GameObject("Body").transform.SetParent(centimetres.transform, false);
        EditorUtility.CopySerialized(metre.GetComponent<MyCustomBase>(), centimetres.GetComponent<MyCustomBase>());
        Assert.That(centimetres.GetComponent<MyCustomBase>().appliedUnits.factor, Is.Zero, "the pasted record says nothing was converted");
        var build = Assert.Throws<InvalidOperationException>(() => VersionUnitsBuild.ConvertBeforeBuild(centimetres));
        Assert.That(build.Message, Does.Contain("another avatar ('Metre')").And.Contain("Undo the paste (Ctrl+Z)"));
        Assert.Throws<InvalidOperationException>(() => NativeMeshPayloadService.UnitsOf(centimetres.transform));
    }

    private AnimationClip Channels(string name, string path, Vector3 end)
    {
        var clip = new AnimationClip { name = name };
        for (int axis = 0; axis < 3; axis++)
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(Transform), "m_LocalPosition." + "xyz"[axis]),
                AnimationCurve.Linear(0, 0, 1, end[axis]));
        return clip;
    }

    private static float End(AnimationClip clip, string path, string axis) =>
        AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve(path, typeof(Transform), "m_LocalPosition." + axis)).Evaluate(1);

    // The tester's case (Blep_OutOnly): a tool changed one key of one channel of a version animation slightly and left its
    // other channels exactly as they were. Every channel is exact or within the shape of that one version animation: it
    // is the version's, every channel converted. A channel changed beyond that, next to exact ones, still stops the build.
    [TestCase(0.30001f, TestName = "AnEditWithinToleranceToOneChannelOfAVersionAnimationIsStillTheVersions")]
    [TestCase(0.45f, TestName = "AChannelChangedBeyondTheShapeNextToExactOnesStopsTheBuild")]
    public void OneChannelOfAVersionAnimationChanged(float y)
    {
        try
        {
            var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(avatar, Payload());
            var (units, armature) = NativeMeshPayloadService.UnitsOf(avatar.transform);
            var versionClip = Saved(Channels("Blep", HornPath, new Vector3(0.2f, 0.3f, 0.4f)), "Blep.anim");
            var copy = Own(Object.Instantiate(versionClip)); copy.name = "Blep (copy)";
            AnimationUtility.SetEditorCurve(copy, EditorCurveBinding.FloatCurve(HornPath, typeof(Transform), "m_LocalPosition.y"), AnimationCurve.Linear(0, 0, 1, y));
            var copied = InMemory(copy);
            var descriptor = Layers(avatar, copied, Controller(versionClip, "VersionController"));
            var swap = new VersionUnitsBuild.Swap(avatar.transform, armature, units, a => a == versionClip, new[] { versionClip });
            if (y > 0.4f)
            {
                var error = Assert.Throws<InvalidOperationException>(() => swap.Run());
                Assert.That(error.Message, Does.Contain("is not the version's while others are"));
                return;
            }
            swap.Run();
            var built = descriptor.baseAnimationLayers[0].animatorController.animationClips.Single();
            Assert.That(End(built, HornPath, "x"), Is.EqualTo(0.002f).Within(1e-8f));
            Assert.That(End(built, HornPath, "y"), Is.EqualTo(0.0030001f).Within(1e-8f));
            Assert.That(End(built, HornPath, "z"), Is.EqualTo(0.004f).Within(1e-8f));
        }
        finally { AssetDatabase.DeleteAsset(BuildFolder); }
    }

    // The tester's real case: Blep_OutOnly's tongue position is 0 on one axis (3.6e-20) and 0.0004 on another, and a tool
    // nudged the zero axis by 1e-8. A thousandth of that axis's own largest value took the nudge for a change; it is
    // measured against the bone's position on every axis, and the copy is the version's.
    [Test]
    public void ANudgeToAnAxisAtZeroIsMeasuredAgainstTheBonesPosition()
    {
        try
        {
            var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(avatar, Payload());
            var (units, armature) = NativeMeshPayloadService.UnitsOf(avatar.transform);
            var versionClip = Saved(Channels("Blep", HornPath, new Vector3(3.6e-20f, 0.0004f, 0.0002f)), "Blep.anim");
            var copy = Own(Object.Instantiate(versionClip)); copy.name = "Blep(Clone)";
            AnimationUtility.SetEditorCurve(copy, EditorCurveBinding.FloatCurve(HornPath, typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0, 1e-8f, 1, 3.6e-20f));
            var descriptor = Layers(avatar, InMemory(copy), Controller(versionClip, "VersionController"));
            new VersionUnitsBuild.Swap(avatar.transform, armature, units, a => a == versionClip, new[] { versionClip }).Run();
            var built = descriptor.baseAnimationLayers[0].animatorController.animationClips.Single();
            Assert.That(End(built, HornPath, "y"), Is.EqualTo(0.000004f).Within(1e-10f), "converted");
        }
        finally { AssetDatabase.DeleteAsset(BuildFolder); }
    }

    // The tester's case: the same keys with other tangents reach 0.40625 where the version's curve reaches 0.05. Sampled
    // densely between the keys, the curves do not coincide: not the version's shape, left as it is.
    [Test]
    public void TheSameKeysWithOtherTangentsAreNotTheVersionsShape()
    {
        try
        {
            var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(avatar, Payload());
            var (units, armature) = NativeMeshPayloadService.UnitsOf(avatar.transform);
            var binding = EditorCurveBinding.FloatCurve(HornPath, typeof(Transform), "m_LocalPosition.x");
            var versionClip = new AnimationClip { name = "Version" };
            AnimationUtility.SetEditorCurve(versionClip, binding, new AnimationCurve(new Keyframe(0, 0, 0, 0), new Keyframe(1, 0.05f, 0, 0)));
            Saved(versionClip, "Version.anim");
            var copy = Own(Object.Instantiate(versionClip)); copy.name = "Steep";
            AnimationUtility.SetEditorCurve(copy, binding, new AnimationCurve(new Keyframe(0, 0, 0, 3), new Keyframe(1, 0.05f, -3, 0)));
            Assert.That(VersionUnitsBuild.Swap.SameShape(AnimationUtility.GetEditorCurve(copy, binding), AnimationUtility.GetEditorCurve(versionClip, binding)), Is.False);
            var copied = InMemory(copy);
            var descriptor = Layers(avatar, copied, Controller(versionClip, "VersionController"));
            new VersionUnitsBuild.Swap(avatar.transform, armature, units, a => a == versionClip, new[] { versionClip }).Run();
            Assert.That(descriptor.baseAnimationLayers[0].animatorController, Is.SameAs(copied), "not the version's");
            Assert.That(VersionUnitsBuild.Swap.SameShape(AnimationCurve.Linear(0, 0, 1, 0.2f), new AnimationCurve(new Keyframe(0, 0), new Keyframe(0.5f, 0.1f), new Keyframe(1, 0.2f))),
                Is.False, "other keys");
        }
        finally { AssetDatabase.DeleteAsset(BuildFolder); }
    }

    // A copy with the shape of two of the version's animations: the version's either way when both are put in the
    // armature's units alike; when they would be converted differently (one moves the hips under the turned armature, the
    // other a bone the avatar does not have) MCB cannot tell which it is and the build stops.
    [TestCase(true, TestName = "ACopyLikeTwoVersionAnimationsConvertedAlikeIsConverted")]
    [TestCase(false, TestName = "ACopyLikeTwoVersionAnimationsConvertedDifferentlyStopsTheBuild")]
    public void ACopyLikeTwoVersionAnimations(bool alike)
    {
        try
        {
            var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(avatar, Payload());
            var (units, armature) = NativeMeshPayloadService.UnitsOf(avatar.transform);
            string path = alike ? HornPath : "Armature/Hips";
            var first = Saved(Clip("First", path, 0.2f), "First.anim");
            var second = Saved(Clip("Second", alike ? path : "Elsewhere/Hips", 0.20002f), "Second.anim");
            var copy = Own(Object.Instantiate(first)); copy.name = "Baked";
            AnimationUtility.SetEditorCurve(copy, EditorCurveBinding.FloatCurve(path, typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0, 0, 1, 0.20001f));
            var copied = InMemory(copy);
            var descriptor = Layers(avatar, copied, Controller(first, "VersionController"));
            var swap = new VersionUnitsBuild.Swap(avatar.transform, armature, units, a => a == first || a == second, new[] { first, second });
            if (!alike)
            {
                var error = Assert.Throws<InvalidOperationException>(() => swap.Run());
                Assert.That(error.Message, Does.Contain("'First' and 'Second'").And.Contain("Nothing was built"));
                return;
            }
            swap.Run();
            Assert.That(End(descriptor.baseAnimationLayers[0].animatorController, HornPath), Is.EqualTo(0.0020001f).Within(1e-8f));
        }
        finally { AssetDatabase.DeleteAsset(BuildFolder); }
    }

    // What a changed copy cannot tell stops the build: it has the shape of the version's animation and of the person's
    // alike, or the version animation's name with other values (changed beyond telling).
    [TestCase(true, TestName = "ACopyShapedLikeTheVersionsAndThePersonsStopsTheBuild")]
    [TestCase(false, TestName = "ACopyNamedAsTheVersionsWithOtherValuesStopsTheBuild")]
    public void AChangedCopyNothingTellsApartStopsTheBuild(bool alike)
    {
        try
        {
            var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(avatar, Payload());
            var (units, armature) = NativeMeshPayloadService.UnitsOf(avatar.transform);
            var versionClip = Saved(Clip("Version", HornPath, 0.2f), "Version.anim");
            var own = Saved(Clip("Own", HornPath, alike ? 0.2f : 0.003f), "Own.anim");
            var copy = Own(Object.Instantiate(versionClip)); copy.name = alike ? "Baked" : "Version(Clone)";
            AnimationUtility.SetEditorCurve(copy, EditorCurveBinding.FloatCurve(HornPath, typeof(Transform), "m_LocalPosition.x"),
                AnimationCurve.Linear(0, 0, 1, alike ? 0.20001f : 0.15f));
            var copied = InMemory(copy);
            var descriptor = Layers(avatar, Controller(own, "OwnController"), copied);
            int loose = Loose();
            var error = Assert.Throws<InvalidOperationException>(() =>
                new VersionUnitsBuild.Swap(avatar.transform, armature, units, a => a == versionClip, new[] { versionClip }).Run());
            Assert.That(error.Message, Does.Contain("'" + copy.name + "'").And.Contain("Nothing was built")
                .And.Contain(alike ? "your own animation 'Own' alike" : "the name of the version's animation 'Version'"));
            Assert.That(descriptor.baseAnimationLayers[1].animatorController, Is.SameAs(copied), "nothing swapped");
            Assert.That(Loose(), Is.EqualTo(loose), "no copy left alive");
        }
        finally { AssetDatabase.DeleteAsset(BuildFolder); }
    }

    // The tester's case: converting a clip failed in the middle of copying a version controller (a state, its machine and
    // two nested blend trees already made), and those five objects were left alive. Everything the copy makes is
    // destroyed as it stops, and the swap leaves the build copy as it was.
    [Test]
    public void AControllerCopyStoppedPartWayLeavesNothingAlive()
    {
        try
        {
            var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(avatar, Payload());
            var (units, armature) = NativeMeshPayloadService.UnitsOf(avatar.transform);
            var versionClip = Saved(Clip("Version", HornPath, 0.2f), "Version.anim");
            var controller = UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPath(BuildFolder + "/Nested.controller");
            var inner = new UnityEditor.Animations.BlendTree { name = "Inner" };
            var outer = new UnityEditor.Animations.BlendTree { name = "Outer" };
            AssetDatabase.AddObjectToAsset(inner, controller); AssetDatabase.AddObjectToAsset(outer, controller);
            inner.AddChild(versionClip); outer.AddChild(inner);
            controller.layers[0].stateMachine.AddState("Nested").motion = outer;
            AssetDatabase.SaveAssetIfDirty(controller);
            var animator = new GameObject("Holder").AddComponent<Animator>(); animator.transform.SetParent(avatar.transform, false);
            animator.runtimeAnimatorController = controller;

            // The copy itself, its clip copy failing.
            int loose = Loose();
            Assert.Throws<InvalidOperationException>(() => Orbiters.Toolkit.Editor.Animations.AnimatorControllerCopy.Of(controller,
                clip => throw new InvalidOperationException("a clip that cannot be copied")));
            Assert.That(Loose(), Is.EqualTo(loose), "the copy left nothing alive");

            // The swap, its conversion of that clip failing.
            var swap = new VersionUnitsBuild.Swap(avatar.transform, armature, units, a => a == versionClip || a == controller, new[] { versionClip });
            var resolvers = (Dictionary<AnimationClip, Func<string, Transform>>)typeof(VersionUnitsBuild.Swap)
                .GetField("resolvers", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(swap);
            resolvers[versionClip] = path => throw new InvalidOperationException("a conversion that fails");
            loose = Loose();
            Assert.Throws<InvalidOperationException>(() => swap.Run());
            Assert.That(Loose(), Is.EqualTo(loose), "the swap left nothing alive");
            Assert.That(animator.runtimeAnimatorController, Is.SameAs(controller));
        }
        finally { AssetDatabase.DeleteAsset(BuildFolder); }
    }

    // In-memory animation objects a build swap could leave behind (controllers, their states and machines, clips, trees).
    private static int Loose() =>
        Resources.FindObjectsOfTypeAll<Motion>().Cast<Object>().Concat(Resources.FindObjectsOfTypeAll<RuntimeAnimatorController>())
            .Concat(Resources.FindObjectsOfTypeAll<UnityEditor.Animations.AnimatorState>()).Concat(Resources.FindObjectsOfTypeAll<UnityEditor.Animations.AnimatorStateMachine>())
            .Count(o => o != null && !EditorUtility.IsPersistent(o));

    // A copy no asset tells apart: its curve is the version's and the person's own alike, or only some of its curves are
    // the version's. The build stops with a message instead of leaving it 100 times too large (or too small), before
    // anything is copied: a version controller another component holds is not swapped, and no copy is left alive.
    [Test]
    public void AnAnimationNothingTellsApartStopsTheBuildLeavingNothing()
    {
        try
        {
            var avatar = Avatar("Centimetres", 100f, Quaternion.Euler(-90, 0, 0), Vector3.zero);
            Install(avatar, Payload());
            var (units, armature) = NativeMeshPayloadService.UnitsOf(avatar.transform);
            var versionClip = Saved(Clip("Version", HornPath, 0.1f), "Version.anim");
            var ownClip = Saved(Clip("Own", HornPath, 0.1f), "Own.anim");
            var version = Controller(versionClip, "VersionController");
            var first = new GameObject("First").AddComponent<Animator>(); first.transform.SetParent(avatar.transform, false);
            first.runtimeAnimatorController = version;
            var copy = Own(Object.Instantiate(versionClip)); copy.name = "Copy";
            var descriptor = Layers(avatar, Controller(ownClip, "OwnController"), InMemory(copy));
            int loose = Loose();
            var error = Assert.Throws<InvalidOperationException>(() =>
                new VersionUnitsBuild.Swap(avatar.transform, armature, units, a => a == versionClip || a == version, new[] { versionClip }).Run());
            Assert.That(error.Message, Does.Contain("'Copy'").And.Contain("'" + HornPath + "'").And.Contain("Nothing was built"));
            Assert.That(End(copy, HornPath), Is.EqualTo(0.1f));
            Assert.That(first.runtimeAnimatorController, Is.SameAs(version), "nothing swapped");
            Assert.That(Loose(), Is.EqualTo(loose), "no copy left alive");

            // Partly the version's: its Horn curve is, its Spine curve is not.
            var mixed = Own(Object.Instantiate(versionClip)); mixed.name = "Mixed";
            AnimationUtility.SetEditorCurve(mixed, EditorCurveBinding.FloatCurve("Armature/Hips/Spine", typeof(Transform), "m_LocalPosition.x"), AnimationCurve.Linear(0, 0, 1, 0.5f));
            descriptor.baseAnimationLayers[0].animatorController = Controller(Saved(Clip("Elsewhere", "Armature/Hips/Tail", 0.1f), "Elsewhere.anim"), "Elsewhere");
            descriptor.baseAnimationLayers[1].animatorController = InMemory(mixed);
            loose = Loose();
            error = Assert.Throws<InvalidOperationException>(() =>
                new VersionUnitsBuild.Swap(avatar.transform, armature, units, a => a == versionClip || a == version, new[] { versionClip }).Run());
            Assert.That(error.Message, Does.Contain("'Mixed'").And.Contain("'Armature/Hips/Spine'"));
            Assert.That(first.runtimeAnimatorController, Is.SameAs(version));
            Assert.That(Loose(), Is.EqualTo(loose));
        }
        finally { AssetDatabase.DeleteAsset(BuildFolder); }
    }

    // The build works on a copy of the avatar, where the installed version's record (not serialized) is gone: its folder
    // comes from the fields the avatar keeps (the first hidden build of the live check converted nothing because of it).
    [Test]
    public void ABuildCopyFindsTheVersionsFolder()
    {
        var avatar = Own(new GameObject("Installed"));
        var owner = avatar.AddComponent<MyCustomBase>();
        owner.appliedCustomBaseAssetId = 7; owner.appliedCustomBaseVersionString = "5.0.0"; owner.appliedCustomBaseDefaultAviVersion = "1.0.0";
        owner.appliedCustomBaseVersion = new CustomBaseVersion { assetId = 7, version = "5.0.0", defaultAviVersion = "1.0.0" };
        var copy = Own(Object.Instantiate(avatar)).GetComponent<MyCustomBase>();
        Assert.That(copy.appliedCustomBaseVersion, Is.Null, "the record is not serialized");
        Assert.That(VersionUnitsBuild.VersionFolder(copy), Is.EqualTo(MCBUtils.ASSET_VERSIONS_FOLDER + "/7/versions/u5.0.0d1.0.0"));
        Assert.That(VersionUnitsBuild.VersionFolder(copy), Is.EqualTo(VersionUnitsBuild.VersionFolder(owner)));
    }

    // An armature turned against the version's (here a quarter turn about its Z): one of the avatar's axes takes another
    // of the version's. Its hips' curves are written on every axis that depends on an animated one, exactly.
    private (GameObject avatar, Transform armature, NativeMeshPayloadUnits units) Turned()
    {
        var avatar = Avatar("Turned", 100f, Quaternion.Euler(-90, 0, 0) * Quaternion.Euler(0, 0, 90), Vector3.zero);
        Install(avatar, Payload());
        var (units, armature) = NativeMeshPayloadService.UnitsOf(avatar.transform);
        Assert.That(VersionUnitsBuild.Turns(units), Is.True);
        return (avatar, armature, units);
    }

    private static readonly string[] PositionAxes = { "m_LocalPosition.x", "m_LocalPosition.y", "m_LocalPosition.z" };
    private static readonly string[] RotationParts = { "m_LocalRotation.x", "m_LocalRotation.y", "m_LocalRotation.z", "m_LocalRotation.w" };
    private static readonly float[] Moments = { 0f, 0.1f, 0.25f, 0.4f, 0.5f, 0.66f, 0.9f, 1f, 1.3f };

    private static Vector3 UnitAxis(int axis) => axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;

    // The axis of the version's skeleton the turn moves onto another axis.
    private static int MovedAxis(NativeMeshPayloadUnits units) =>
        Enumerable.Range(0, 3).First(a => Mathf.Abs(Vector3.Dot(units.rotation * UnitAxis(a), UnitAxis(a))) < 0.5f);

    [Test]
    public void UnderATurnedArmatureTheHipsMoveOnTheAxesTheTurnGivesThem()
    {
        var (avatar, armature, units) = Turned();
        var hips = avatar.transform.Find("Armature/Hips");
        int axis = MovedAxis(units);
        var rest = units.VersionPosition(1, hips.localPosition);
        foreach (var (name, curve) in new[]
                 {
                     ("smooth", new AnimationCurve(new Keyframe(0, rest[axis], 0, 0.3f), new Keyframe(0.4f, rest[axis] + 0.05f, -0.2f, 0.1f), new Keyframe(1, rest[axis] - 0.02f, 0.5f, 0))),
                     ("stepped", new AnimationCurve(new Keyframe(0, rest[axis], 0, float.PositiveInfinity), new Keyframe(0.5f, rest[axis] + 0.05f, float.PositiveInfinity, float.PositiveInfinity), new Keyframe(1, rest[axis] - 0.02f, float.PositiveInfinity, 0))),
                 })
        {
            var clip = Own(new AnimationClip { name = name });
            var binding = EditorCurveBinding.FloatCurve("Armature/Hips", typeof(Transform), PositionAxes[axis]);
            AnimationUtility.SetEditorCurve(clip, binding, curve);
            var report = new VersionUnitsBuild.Report();
            Assert.That(VersionUnitsBuild.Convert(p => avatar.transform.Find(p), armature, units, clip, report), Is.True, name);
            Assert.That(report.Sampled, Is.Empty, name + ": converted key for key");
            var written = AnimationUtility.GetCurveBindings(clip).Where(b => b.path == "Armature/Hips").ToDictionary(b => Array.IndexOf(PositionAxes, b.propertyName));
            var moved = units.rotation * UnitAxis(axis);
            for (int a = 0; a < 3; a++)
                Assert.That(written.ContainsKey(a), Is.EqualTo(Mathf.Abs(moved[a]) > 1e-4f), name + ": axis " + a + " written where the turn puts the movement");
            foreach (float t in Moments)
            {
                var source = rest; source[axis] = curve.Evaluate(t);
                var want = units.Position(1, source);
                for (int a = 0; a < 3; a++)
                {
                    float got = written.TryGetValue(a, out var b) ? AnimationUtility.GetEditorCurve(clip, b).Evaluate(t) : hips.localPosition[a];
                    Assert.That(got, Is.EqualTo(want[a]).Within(1e-6f), $"{name}: axis {a} at {t}");
                }
            }
        }
    }

    // Right under a turned armature a bone's turn becomes r·q (left product: the bones below are in its frame). Deeper bones
    // keep theirs, and no bone's scale changes.
    [Test]
    public void UnderATurnedArmatureOnlyTheHipsTurnsChangeAndNoScale()
    {
        var (avatar, armature, units) = Turned();
        var clip = Own(new AnimationClip { name = "Turns" });
        var a = Quaternion.Euler(10, 0, 0); var b = Quaternion.Euler(0, 30, 5); var c = Quaternion.Euler(-20, 10, 40);
        for (int i = 0; i < 4; i++)
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("Armature/Hips", typeof(Transform), RotationParts[i]),
                new AnimationCurve(new Keyframe(0, a[i], 0, 0.2f), new Keyframe(0.5f, b[i], 0.1f, -0.3f), new Keyframe(1, c[i])));
        var spine = EditorCurveBinding.FloatCurve("Armature/Hips/Spine", typeof(Transform), "m_LocalRotation.x");
        var spineCurve = AnimationCurve.Linear(0, 0.1f, 1, 0.3f);
        AnimationUtility.SetEditorCurve(clip, spine, spineCurve);
        var scale = EditorCurveBinding.FloatCurve("Armature/Hips", typeof(Transform), "m_LocalScale.y");
        AnimationUtility.SetEditorCurve(clip, scale, AnimationCurve.Linear(0, 1, 1, 1.4f));
        var before = Own(Object.Instantiate(clip));
        Assert.That(VersionUnitsBuild.Convert(p => avatar.transform.Find(p), armature, units, clip, null), Is.True);
        foreach (float t in Moments)
        {
            var q = new Quaternion(); var q0 = new Quaternion();
            for (int i = 0; i < 4; i++)
            {
                q[i] = AnimationUtility.GetEditorCurve(clip, EditorCurveBinding.FloatCurve("Armature/Hips", typeof(Transform), RotationParts[i])).Evaluate(t);
                q0[i] = AnimationUtility.GetEditorCurve(before, EditorCurveBinding.FloatCurve("Armature/Hips", typeof(Transform), RotationParts[i])).Evaluate(t);
            }
            var want = units.rotation * q0;
            for (int i = 0; i < 4; i++) Assert.That(q[i], Is.EqualTo(want[i]).Within(1e-6f), $"hips part {i} at {t}");
            Assert.That(AnimationUtility.GetEditorCurve(clip, spine).Evaluate(t), Is.EqualTo(spineCurve.Evaluate(t)), "a deeper bone's turn");
            Assert.That(AnimationUtility.GetEditorCurve(clip, scale).Evaluate(t), Is.EqualTo(AnimationUtility.GetEditorCurve(before, scale).Evaluate(t)), "scale");
        }
    }

    // The modes' path: a mode moving the hips on one axis of the version's skeleton sets every axis the turn gives it, and
    // remembers the avatar's values of the axes it adds to give them back.
    [Test]
    public void AModeMovingTheHipsUnderATurnedArmatureSetsEveryAxisAndKeepsTheirOriginals()
    {
        var (avatar, armature, units) = Turned();
        var hips = avatar.transform.Find("Armature/Hips");
        int axis = MovedAxis(units);
        var rest = units.VersionPosition(1, hips.localPosition);
        var moved = EditorCurveBinding.FloatCurve("Armature/Hips", typeof(Transform), PositionAxes[axis]);
        var values = new Dictionary<EditorCurveBinding, float> { [moved] = rest[axis] + 0.05f };
        var asked = new List<string>();
        ModeService.InAvatarUnits(avatar.transform, values, new[] { moved }, b => { asked.Add(b.propertyName); return hips.localPosition[Array.IndexOf(PositionAxes, b.propertyName)]; });
        var source = rest; source[axis] += 0.05f;
        var want = units.Position(1, source);
        for (int a = 0; a < 3; a++)
            Assert.That(values[EditorCurveBinding.FloatCurve("Armature/Hips", typeof(Transform), PositionAxes[a])], Is.EqualTo(want[a]).Within(1e-6f), "axis " + a);
        Assert.That(asked, Is.EquivalentTo(PositionAxes), "the avatar's value of every axis, from before the modes");
    }


    [Test]
    public void AConvertedPayloadCountsAsThePayloadItConverts()
    {
        Assert.That(NativeMeshPayloadService.WithoutUnits("Assets/MCB/generated/advancedMeshPayloads/7/shared-2022.3.22f1/0fd0462f58d9a75a.units-1a2b3c4d.asset"),
            Is.EqualTo("Assets/MCB/generated/advancedMeshPayloads/7/shared-2022.3.22f1/0fd0462f58d9a75a.asset"));
        Assert.That(NativeMeshPayloadService.WithoutUnits("a/b.units-1a2b3c4d.humanoid-0123456789abcdef.asset"), Is.EqualTo("a/b.humanoid-0123456789abcdef.asset"));
        Assert.That(NativeMeshPayloadService.WithoutUnits("a/b.asset"), Is.EqualTo("a/b.asset"));
        Assert.That(BlenderExportImport.IsPreviewFile(new string('a', 32) + ".units-1a2b3c4d.asset"), Is.True);
        Assert.That(BlenderExportImport.IsPreviewFile(new string('a', 32) + ".units-1a2b3c4d.humanoid-" + new string('b', 16) + ".asset"), Is.True);
    }
}

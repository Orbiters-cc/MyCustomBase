using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

public class FbxHierarchyRestoreTests
{
    private readonly List<Object> owned = new List<Object>();

    [Test]
    public void MissingSubtreeIsSkippedWhileMatchingPoseIsRestored()
    {
        var fbx = Rig("Original"); var avatar = Rig("Avatar");
        Child(Child(fbx.transform, "ExtraArmature"), "Left shoulder");
        var shoulder = avatar.transform.Find("Armature/Hips/Chest/Left shoulder");
        shoulder.localPosition = new Vector3(3, 4, 5);
        Assert.That(SmrPathService.RestoreTargetTransformHierarchyFromFbxRoot(avatar.transform, fbx.transform,
            out string failure, "Assets/Base.fbx"), Is.EqualTo(6));
        Assert.That(failure, Is.Null);
        Assert.That(shoulder.localPosition, Is.EqualTo(new Vector3(.1f, .2f, 0)));
    }

    [Test]
    public void DuplicateTargetSkipsItsSubtree()
    {
        var fbx = Rig("Original"); var avatar = Rig("Avatar");
        Child(Child(fbx.transform, "Armature"), "Left shoulder").localPosition = Vector3.one;
        Assert.That(SmrPathService.RestoreTargetTransformHierarchyFromFbxRoot(avatar.transform, fbx.transform), Is.EqualTo(6));
        Assert.That(avatar.transform.Find("Armature/Hips/Chest/Left shoulder").localPosition, Is.EqualTo(new Vector3(.1f, .2f, 0)));
    }

    [Test]
    public void NoMatchingTransformsReportsModelAndTransform()
    {
        var fbx = Own(new GameObject("Original")); var avatar = Own(new GameObject("Avatar"));
        Child(fbx.transform, "Missing");
        Assert.That(SmrPathService.RestoreTargetTransformHierarchyFromFbxRoot(avatar.transform, fbx.transform, out var failure, "Assets/Base.fbx"), Is.Zero);
        Assert.That(failure, Does.Contain("'Missing'").And.Contain("'Assets/Base.fbx'"));
    }

    [Test]
    public void CycleRefusesAllPoseChanges()
    {
        var fbx = Own(new GameObject("Original")); var avatar = Own(new GameObject("Avatar"));
        Child(Child(Child(fbx.transform, "Armature"), "A"), "B");
        var b = Child(Child(avatar.transform, "Armature"), "B"); var a = Child(b, "A"); a.localPosition = Vector3.one;
        Assert.That(SmrPathService.RestoreTargetTransformHierarchyFromFbxRoot(avatar.transform, fbx.transform, out var failure, "Assets/Base.fbx"), Is.Zero);
        Assert.That(failure, Does.Contain("hierarchy cycle").And.Contain("'Armature/A/B'").And.Contain("Assets/Base.fbx"));
        Assert.That(a.localPosition, Is.EqualTo(Vector3.one));
    }

    [Test]
    public void MissingRendererBoneStillRefusesMeshReplacement()
    {
        var fbx = Rig("Original"); var avatar = Rig("Avatar");
        var source = Renderer(fbx.transform, "Body", Own(new Mesh()));
        source.bones = new[] { Child(fbx.transform, "RequiredBone") };
        var oldMesh = Own(new Mesh()); var target = Renderer(avatar.transform, "Body", oldMesh);
        // A bone the body is skinned to that the avatar lacks refuses the whole restoration, naming it.
        Assert.That(SmrPathService.RestoreTargetTransformHierarchyFromFbxRoot(avatar.transform, fbx.transform, out string failure, "Assets/Base.fbx"), Is.Zero);
        Assert.That(failure, Does.Contain("'RequiredBone'"));
        Assert.Throws<System.InvalidOperationException>(() => SmrPathService.RestoreTargetStateFromFbxRoot(avatar.transform, fbx.transform, null));
        Assert.That(target.sharedMesh, Is.SameAs(oldMesh));
    }

    // The tester's case, live on a centimetre Jax: the person put the armature under an object of their own (root/Model at
    // 2/Armature at 50, the same 100 as the model's). Restoring the model's rest gives the armature the model's place
    // relative to the root, not its local values: it stays at 50 (the model's 100 written over it made the avatar twice
    // as large). Holders that stretch unevenly leave the values as they are.
    [Test]
    public void AnArmatureUnderAnObjectOfThePersonsKeepsTheModelsPlaceRelativeToTheRoot()
    {
        var avatar = Own(new GameObject("Avatar")).transform;
        var holder = Child(Child(avatar, "Model"), "Inner"); holder.parent.localScale = Vector3.one * 2; holder.parent.localRotation = Quaternion.Euler(0, 30, 0);
        holder.localPosition = new Vector3(0, .5f, 0);
        var armature = Child(holder, "Armature");
        Vector3 position = new Vector3(0, .1f, 0), scale = Vector3.one * 100; var rotation = Quaternion.Euler(-90, 0, 0);
        Assert.That(RootPlacement.Place(avatar, armature, position, rotation, scale, "test"), Is.True);
        Assert.That(armature.localScale.x, Is.EqualTo(50f).Within(1e-3f), "the person's 50");
        var have = avatar.worldToLocalMatrix * armature.localToWorldMatrix;
        var want = Matrix4x4.TRS(position, rotation, scale);
        for (int i = 0; i < 16; i++) Assert.That(have[i], Is.EqualTo(want[i]).Within(1e-3f), "matrix " + i);
        // Already there, for a conversion made from it: nothing is written, its values stay bit for bit.
        var local = (armature.localPosition, armature.localRotation, armature.localScale);
        Assert.That(RootPlacement.Place(avatar, armature, position, rotation, scale, "test", keepWhenThere: true), Is.False);
        Assert.That((armature.localPosition, armature.localRotation, armature.localScale), Is.EqualTo(local));
        // The person's own scale kept (an armature rescaled with its bones): only the place and turn follow.
        armature.localScale = Vector3.one;
        Assert.That(RootPlacement.TryLocal(avatar, armature, Vector3.zero, Quaternion.identity, Vector3.one * 100, true, out _, out _, out var kept), Is.True);
        Assert.That(kept.x, Is.EqualTo(1f).Within(1e-5f));
        // Right under the root: the values themselves.
        var top = Child(avatar, "Top");
        Assert.That(RootPlacement.TryLocal(avatar, top, position, rotation, scale, false, out var p1, out var r1, out var s1), Is.True);
        Assert.That(p1.Equals(position) && r1.Equals(rotation) && s1.Equals(scale), Is.True);
        // Stretched unevenly and turned: no local values give the model's place. Nothing is written and the message
        // names the object to fix.
        holder.parent.localScale = new Vector3(2, 1, 1);
        local = (armature.localPosition, armature.localRotation, armature.localScale);
        var error = Assert.Throws<System.InvalidOperationException>(() => RootPlacement.Place(avatar, armature, position, rotation, scale, "test"));
        StringAssert.Contains("'Model'", error.Message);
        StringAssert.Contains("scale 2, 1, 1", error.Message);
        Assert.That((armature.localPosition, armature.localRotation, armature.localScale), Is.EqualTo(local));
    }

    // An uneven holder evened out by the armature under it (Model at 2, 1, 1 holding Armature at 0.5, 1, 1, nothing turned):
    // the armature's place is even and it is placed; turned under it, the message names the holder, never "1, 1, 1".
    [Test]
    public void AnUnevenHolderTheArmatureEvensOutIsNamedWhenItCannotBePlaced()
    {
        var avatar = Own(new GameObject("Avatar")).transform;
        var holder = Child(avatar, "Model"); holder.localScale = new Vector3(2, 1, 1);
        var armature = Child(holder, "Armature"); armature.localScale = new Vector3(0.5f, 1, 1);
        Assert.That(RootPlacement.Place(avatar, armature, Vector3.zero, Quaternion.identity, Vector3.one, "test"), Is.False, "already there");
        Assert.That(RootPlacement.Place(avatar, armature, new Vector3(0, 1, 0), Quaternion.identity, Vector3.one, "test"), Is.True);
        Assert.That(armature.localPosition, Is.EqualTo(new Vector3(0, 1, 0)));
        var error = Assert.Throws<System.InvalidOperationException>(() => RootPlacement.Place(avatar, armature, Vector3.zero, Quaternion.Euler(0, 30, 0), Vector3.one, "test"));
        StringAssert.Contains("The object 'Model' above your avatar's armature is stretched unevenly (scale 2, 1, 1)", error.Message);
    }

    [TearDown] public void Clean() { foreach (var item in owned) if (item != null) Object.DestroyImmediate(item); owned.Clear(); }

    // An Ultirex-applied Rexouium: the shoulder moved under ChestUp (its original parent was not recorded) and the
    // installed logic prefab carries same-named "Target Bones". Reset must restore the FBX hierarchy and pose anyway.
    [Test]
    public void ResetRestoresMovedBonesUnderTheirFbxParentsDespiteSameNamedLogicObjects()
    {
        var fbx = Rig("Original");
        var avatar = Rig("Avatar");
        var shoulder = avatar.transform.Find("Armature/Hips/Chest/Left shoulder");
        shoulder.SetParent(avatar.transform.Find("Armature/Hips/Chest/ChestUp"), true);
        shoulder.localPosition = new Vector3(0, .3f, .1f);
        var logicArm = Child(Child(Child(avatar.transform, "mcb logic"), "Target Bones"), "Left arm");
        logicArm.localPosition = new Vector3(5, 5, 5);

        Assert.That(SmrPathService.RestoreTargetTransformHierarchyFromFbxRoot(avatar.transform, fbx.transform), Is.GreaterThan(0));
        Assert.That(shoulder.parent, Is.SameAs(avatar.transform.Find("Armature/Hips/Chest")));
        Assert.That(shoulder.localPosition, Is.EqualTo(new Vector3(.1f, .2f, 0)));
        Assert.That(shoulder.Find("Left arm").localPosition, Is.EqualTo(new Vector3(.2f, 0, 0)));
        Assert.That(logicArm.localPosition, Is.EqualTo(new Vector3(5, 5, 5)), "Logic objects are not bones.");
    }

    // A replaced renderer the user deleted: the others are still restored and the missing one is reported.
    [Test]
    public void RestoreSkipsReplacedRenderersTheAvatarNoLongerHas()
    {
        var fbx = Rig("Original");
        var avatar = Rig("Avatar");
        var bodyMesh = Own(new Mesh { name = "Body" });
        Renderer(fbx.transform, "Body", bodyMesh);
        Renderer(fbx.transform, "Hair", Own(new Mesh { name = "Hair" }));
        var body = Renderer(avatar.transform, "Body", Own(new Mesh { name = "Payload" }));
        var entries = new[] { "Body", "Hair" }.Select(path => new ModelFileSmrPathData
            { avatarPath = path, fbxMeshPath = path, meshName = path, rendererName = path }).ToList();

        Assert.That(SmrPathService.RestoreTargetStateFromFbxRoot(avatar.transform, fbx.transform, entries), Is.EqualTo(0));
        var missing = new List<string>();
        Assert.That(SmrPathService.RestoreTargetStateFromFbxRoot(avatar.transform, fbx.transform, entries,
            skipMissingRenderers: true, missingRenderers: missing), Is.EqualTo(1));
        Assert.That(body.sharedMesh, Is.SameAs(bodyMesh));
        Assert.That(missing, Is.EqualTo(new[] { "Hair" }));
    }

    private T Own<T>(T item) where T : Object { owned.Add(item); return item; }

    private static SkinnedMeshRenderer Renderer(Transform parent, string name, Mesh mesh)
    {
        var renderer = Child(parent, name).gameObject.AddComponent<SkinnedMeshRenderer>();
        renderer.sharedMesh = mesh;
        return renderer;
    }

    private GameObject Rig(string name)
    {
        var root = new GameObject(name); owned.Add(root);
        var chest = Child(Child(Child(root.transform, "Armature"), "Hips"), "Chest");
        Child(chest, "ChestUp").localPosition = new Vector3(0, .05f, 0);
        var shoulder = Child(chest, "Left shoulder"); shoulder.localPosition = new Vector3(.1f, .2f, 0);
        Child(shoulder, "Left arm").localPosition = new Vector3(.2f, 0, 0);
        return root;
    }

    private static Transform Child(Transform parent, string name)
    {
        var child = new GameObject(name).transform;
        child.SetParent(parent, false);
        return child;
    }
}

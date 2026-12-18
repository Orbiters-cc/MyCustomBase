using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

// Ultirex's mesh orders its blendshapes differently from Rexouium's and names its visemes its own way: the descriptor's
// eyelids, visemes and jaw flap must keep their shapes on the new mesh, and get the person's own back on going back.
public class DescriptorFaceShapesTests
{
    private readonly List<Object> owned = new List<Object>();

    [TearDown]
    public void Clean()
    {
        foreach (var o in owned) if (o != null) Object.DestroyImmediate(o);
        owned.Clear();
    }

    [Test]
    public void EyelidShapesFollowTheirNamesOntoTheNewMesh()
    {
        var (descriptor, body) = Avatar(Mesh("Smile", "Blink", "LookDown", "LookUp"), withOwner: false);
        var version = Mesh("Throat", "TailSkinny", "LookUp", "Blink", "Smile");

        DescriptorFaceShapes.Assign(body, version);

        Assert.AreSame(version, body.sharedMesh);
        Assert.AreEqual(new[] { 3, 2, -1 }, descriptor.customEyeLookSettings.eyelidsBlendshapes, "Blink and LookUp follow; LookDown is gone, so it is off");
    }

    // Rexouium 1.7 names "Viseme_AA" and "Facial_Blends.Jaw_Down"; Ultirex V5 has "AA_V_AA" and "Jaw_Down".
    [Test]
    public void VisemesAndJawFlapTakeTheNewMeshsOwnShapesAndGoingBackRestoresThemExactly()
    {
        var original = Mesh("Smile", "Blink", "LookDown", "LookUp", "Viseme_AA", "Viseme_E_Eh", "Viseme_PP", "Facial_Blends.Jaw_Down");
        var (descriptor, body) = Avatar(original, withOwner: true);
        var version = Mesh("Throat", "AA_V_AA", "AA_V_EE", "Blink", "LookUp", "Jaw_Down", "Smile");
        var visemes = new string[15];
        visemes[1] = "Viseme_PP"; visemes[10] = "Viseme_AA"; visemes[11] = "Viseme_E_Eh";
        descriptor.VisemeBlendShapes = (string[])visemes.Clone();
        descriptor.MouthOpenBlendShapeName = "Facial_Blends.Jaw_Down";

        DescriptorFaceShapes.Assign(body, version);

        Assert.AreEqual("AA_V_AA", descriptor.VisemeBlendShapes[10], "the aa viseme by VRChat's viseme names");
        Assert.AreEqual("AA_V_EE", descriptor.VisemeBlendShapes[11], "E is often written ee");
        Assert.AreEqual("Viseme_PP", descriptor.VisemeBlendShapes[1], "no PP on the new mesh: the name stays, VRChat skips it");
        Assert.AreEqual("Facial_Blends.Jaw_Down", descriptor.MouthOpenBlendShapeName, "lip sync by visemes doesn't use the jaw flap shape: it stays");
        Assert.AreEqual(new[] { 3, 4, -1 }, descriptor.customEyeLookSettings.eyelidsBlendshapes);
        var owner = body.GetComponentInParent<VRCAvatarDescriptor>().GetComponentInChildren<MyCustomBase>();
        Assert.That(DescriptorFaceShapes.Remapped(owner), Is.EquivalentTo(new[] { "Viseme_AA → AA_V_AA", "Viseme_E_Eh → AA_V_EE" }));

        DescriptorFaceShapes.Assign(body, original);

        Assert.AreEqual(visemes, descriptor.VisemeBlendShapes, "going back names the person's own visemes again");
        Assert.AreEqual("Facial_Blends.Jaw_Down", descriptor.MouthOpenBlendShapeName);
        Assert.AreEqual(new[] { 1, 3, 2 }, descriptor.customEyeLookSettings.eyelidsBlendshapes, "LookDown, off on the version, comes back");
        Assert.That(owner.descriptorShapes, Is.Empty);
    }

    // With jaw flap lip sync, the jaw flap shape follows the same way.
    [Test]
    public void TheJawFlapShapeFollowsWhenLipSyncUsesIt()
    {
        var original = Mesh("Blink", "LookUp", "LookDown", "Facial_Blends.Jaw_Down");
        var (descriptor, body) = Avatar(original, withOwner: true);
        descriptor.lipSync = VRCAvatarDescriptor.LipSyncStyle.JawFlapBlendShape;
        descriptor.MouthOpenBlendShapeName = "Facial_Blends.Jaw_Down";

        DescriptorFaceShapes.Assign(body, Mesh("Blink", "Jaw_Down"));
        Assert.AreEqual("Jaw_Down", descriptor.MouthOpenBlendShapeName, "the same name without its prefix");
        DescriptorFaceShapes.Assign(body, original);
        Assert.AreEqual("Facial_Blends.Jaw_Down", descriptor.MouthOpenBlendShapeName);
    }

    // Lip sync by bones (or none) doesn't use the viseme and jaw flap names: an install leaves them exactly as they are (a
    // null list stays null). Eyelids are indices into the mesh: in use or not, each keeps its shape, and going back gives
    // exactly the person's own.
    [Test]
    public void NamesNotInUseStayAndEyelidIndicesAlwaysKeepTheirShape()
    {
        var original = Mesh("Viseme_AA", "Facial_Blends.Jaw_Down", "Blink", "LookUp", "LookDown");
        var (descriptor, body) = Avatar(original, withOwner: true);
        descriptor.lipSync = VRCAvatarDescriptor.LipSyncStyle.JawFlapBone;
        descriptor.VisemeBlendShapes = null;
        descriptor.MouthOpenBlendShapeName = "Facial_Blends.Jaw_Down";
        descriptor.enableEyeLook = false;
        var eyes = descriptor.customEyeLookSettings;
        eyes.eyelidType = VRCAvatarDescriptor.EyelidType.Bones;
        descriptor.customEyeLookSettings = eyes;
        var owner = descriptor.GetComponentInChildren<MyCustomBase>();

        DescriptorFaceShapes.Assign(body, Mesh("AA_V_AA", "Jaw_Down", "Other", "Blink"));

        Assert.IsNull(descriptor.VisemeBlendShapes, "no visemes stays no visemes");
        Assert.AreEqual("Facial_Blends.Jaw_Down", descriptor.MouthOpenBlendShapeName);
        Assert.AreEqual(new[] { 3, -1, -1 }, descriptor.customEyeLookSettings.eyelidsBlendshapes, "Blink keeps Blink; no index lands on another shape");
        Assert.That(DescriptorFaceShapes.Remapped(owner), Is.Empty, "nothing named another shape");

        DescriptorFaceShapes.Assign(body, original);

        Assert.AreEqual(new[] { 2, 3, 4 }, descriptor.customEyeLookSettings.eyelidsBlendshapes);
        Assert.That(owner.descriptorShapes, Is.Empty);
    }

    // What the install recorded is the person's own: it comes back on going back even after lip sync and eye look were
    // switched while the version was on. A field that came into use meanwhile follows by name as an install does.
    [Test]
    public void WhatTheInstallRecordedComesBackWhateverTheModesAreNow()
    {
        var original = Mesh("Throat", "Tail", "Blink", "LookUp", "LookDown", "Viseme_AA", "Viseme_E_Eh", "Facial_Blends.Jaw_Down");
        var (descriptor, body) = Avatar(original, withOwner: true);
        var visemes = new string[15];
        visemes[10] = "Viseme_AA"; visemes[11] = "Viseme_E_Eh";
        descriptor.VisemeBlendShapes = (string[])visemes.Clone();
        descriptor.MouthOpenBlendShapeName = "";
        var owner = descriptor.GetComponentInChildren<MyCustomBase>();
        DescriptorFaceShapes.Assign(body, Mesh("Blink", "LookUp", "AA_V_AA", "AA_V_EE", "Jaw_Down"));
        Assert.AreEqual("AA_V_AA", descriptor.VisemeBlendShapes[10]);
        Assert.AreEqual(new[] { 0, 1, -1 }, descriptor.customEyeLookSettings.eyelidsBlendshapes);

        descriptor.lipSync = VRCAvatarDescriptor.LipSyncStyle.JawFlapBlendShape;
        descriptor.MouthOpenBlendShapeName = "Jaw_Down";
        descriptor.enableEyeLook = false;
        DescriptorFaceShapes.Assign(body, original);

        Assert.AreEqual(visemes, descriptor.VisemeBlendShapes, "the visemes the install changed come back");
        Assert.AreEqual(new[] { 2, 3, 4 }, descriptor.customEyeLookSettings.eyelidsBlendshapes, "Blink, LookUp, LookDown: never Throat or Tail");
        Assert.AreEqual("Facial_Blends.Jaw_Down", descriptor.MouthOpenBlendShapeName, "the jaw flap set on the version follows by name");
        Assert.That(owner.descriptorShapes.Select(m => m.slot), Is.EquivalentTo(new[] { "jaw" }), "only the jaw is the version's name now");
    }

    // On an avatar that is a prefab instance, the change and MCB's record are overrides of the instance: a merge with the
    // prefab (what saving and reopening the scene does) keeps them.
    [Test]
    public void OnAPrefabInstanceTheChangeSurvivesAMergeWithThePrefab()
    {
        const string folder = "Assets/__McbDescriptorFaceShapesTest";
        try
        {
            AssetDatabase.CreateFolder("Assets", "__McbDescriptorFaceShapesTest");
            var original = Mesh("Blink", "LookUp", "LookDown", "Viseme_AA");
            var version = Mesh("Throat", "Blink", "LookUp", "AA_V_AA");
            AssetDatabase.CreateAsset(original, folder + "/original.asset");
            AssetDatabase.CreateAsset(version, folder + "/version.asset");
            owned.Remove(original); owned.Remove(version);
            var (made, _) = Avatar(original, withOwner: true);
            made.VisemeBlendShapes = new string[15];
            made.VisemeBlendShapes[10] = "Viseme_AA";
            var prefab = PrefabUtility.SaveAsPrefabAsset(made.gameObject, folder + "/Avatar.prefab");
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab); owned.Add(instance);
            var descriptor = instance.GetComponent<VRCAvatarDescriptor>();
            var body = instance.GetComponentInChildren<SkinnedMeshRenderer>();

            Undo.RecordObject(body, "Install");
            DescriptorFaceShapes.Assign(body, version);
            PrefabUtility.RecordPrefabInstancePropertyModifications(body);
            PrefabUtility.MergeAllPrefabInstances(prefab);

            Assert.AreEqual("AA_V_AA", descriptor.VisemeBlendShapes[10]);
            Assert.AreEqual(new[] { 1, 2, -1 }, descriptor.customEyeLookSettings.eyelidsBlendshapes);
            Assert.That(DescriptorFaceShapes.Remapped(instance.GetComponent<MyCustomBase>()), Is.EquivalentTo(new[] { "Viseme_AA → AA_V_AA" }));
            Assert.AreEqual(2, instance.GetComponent<MyCustomBase>().descriptorShapes.Count, "the viseme and LookDown are recorded");
        }
        finally
        {
            AssetDatabase.DeleteAsset(folder);
        }
    }

    // A version lacked the person's shape (the field off or unmatched); the next has it under another prefix: it is found
    // from the person's own name, not from what the field said on the version between.
    [Test]
    public void AShapeTheVersionBetweenLackedIsFoundFromThePersonsOwnName()
    {
        var original = Mesh("Blink", "LookUp", "LookDown");
        var (descriptor, body) = Avatar(original, withOwner: true);

        DescriptorFaceShapes.Assign(body, Mesh("Blink", "LookUp"));
        Assert.AreEqual(new[] { 0, 1, -1 }, descriptor.customEyeLookSettings.eyelidsBlendshapes);
        DescriptorFaceShapes.Assign(body, Mesh("Blink", "LookUp", "Facial_Blends.LookDown"));
        Assert.AreEqual(new[] { 0, 1, 2 }, descriptor.customEyeLookSettings.eyelidsBlendshapes, "LookDown comes back as Facial_Blends.LookDown");
        DescriptorFaceShapes.Assign(body, original);
        Assert.AreEqual(new[] { 0, 1, 2 }, descriptor.customEyeLookSettings.eyelidsBlendshapes);
        Assert.That(descriptor.GetComponentInChildren<MyCustomBase>().descriptorShapes, Is.Empty);
    }

    // A field the person changed while the version was on is theirs: going back leaves it.
    [Test]
    public void AFieldThePersonChangedOnTheVersionIsKept()
    {
        var original = Mesh("Viseme_AA", "Smile", "Blink", "LookDown", "LookUp");
        var (descriptor, body) = Avatar(original, withOwner: true);
        descriptor.VisemeBlendShapes = new string[15];
        descriptor.VisemeBlendShapes[10] = "Viseme_AA";
        var version = Mesh("AA_V_AA", "Smile", "Grin");
        DescriptorFaceShapes.Assign(body, version);
        descriptor.VisemeBlendShapes[10] = "Smile";

        DescriptorFaceShapes.Assign(body, original);

        Assert.AreEqual("Smile", descriptor.VisemeBlendShapes[10]);
    }

    // The install's Undo takes the descriptor and what MCB remembered back together.
    [Test]
    public void UndoTakesTheRemapBack()
    {
        var original = Mesh("Viseme_AA", "Smile", "Blink", "LookDown", "LookUp");
        var (descriptor, body) = Avatar(original, withOwner: true);
        descriptor.VisemeBlendShapes = new string[15];
        descriptor.VisemeBlendShapes[10] = "Viseme_AA";
        var owner = descriptor.GetComponentInChildren<MyCustomBase>();
        Undo.IncrementCurrentGroup();
        int group = Undo.GetCurrentGroup();
        Undo.RecordObject(body, "Install");
        DescriptorFaceShapes.Assign(body, Mesh("AA_V_AA", "Blink"));
        Undo.CollapseUndoOperations(group);
        Assert.AreEqual("AA_V_AA", descriptor.VisemeBlendShapes[10]);

        Undo.PerformUndo();

        Assert.AreSame(original, body.sharedMesh);
        Assert.AreEqual("Viseme_AA", descriptor.VisemeBlendShapes[10]);
        Assert.That(owner.descriptorShapes, Is.Empty);
        Undo.PerformRedo();
        Assert.AreEqual("AA_V_AA", descriptor.VisemeBlendShapes[10]);
        Assert.That(owner.descriptorShapes.Single(m => m.slot == "viseme aa").own, Is.EqualTo("Viseme_AA"));
    }

    private (VRCAvatarDescriptor descriptor, SkinnedMeshRenderer body) Avatar(Mesh mesh, bool withOwner)
    {
        var avatar = new GameObject("Avatar"); owned.Add(avatar);
        var descriptor = avatar.AddComponent<VRCAvatarDescriptor>();
        var body = new GameObject("Body").AddComponent<SkinnedMeshRenderer>();
        body.transform.SetParent(avatar.transform, false);
        body.sharedMesh = mesh;
        descriptor.lipSync = VRCAvatarDescriptor.LipSyncStyle.VisemeBlendShape;
        descriptor.VisemeSkinnedMesh = body;
        descriptor.enableEyeLook = true;
        var eyes = descriptor.customEyeLookSettings;
        eyes.eyelidType = VRCAvatarDescriptor.EyelidType.Blendshapes;
        eyes.eyelidsSkinnedMesh = body;
        eyes.eyelidsBlendshapes = new[] { mesh.GetBlendShapeIndex("Blink"), mesh.GetBlendShapeIndex("LookUp"), mesh.GetBlendShapeIndex("LookDown") };
        descriptor.customEyeLookSettings = eyes;
        if (withOwner) avatar.AddComponent<MyCustomBase>();
        return (descriptor, body);
    }

    private Mesh Mesh(params string[] shapes)
    {
        var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.up, Vector3.right }, triangles = new[] { 0, 1, 2 } };
        owned.Add(mesh);
        foreach (var shape in shapes) mesh.AddBlendShapeFrame(shape, 100, new Vector3[3], null, null);
        return mesh;
    }
}
